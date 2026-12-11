using System.Security.Cryptography;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>Shared operation binding, proof budgets and step transitions, always under SQL admission.</summary>
internal static class AdmissionOperations
{
    internal sealed record Reference(Guid ID, long UserID, byte[] Digest, AuthenticationOperationPurpose Purpose);

    internal static async Task<Reference?> ReadAsync(
        IdentityAdmissionServices services,
        string? handle,
        AuthenticationOperationPurpose purpose,
        CancellationToken ct) =>
        await ReadAnyAsync(services, handle, ct, purpose);

    internal static async Task<Reference?> ReadAnyAsync(
        IdentityAdmissionServices services,
        string? handle,
        CancellationToken ct,
        params AuthenticationOperationPurpose[] purposes)
    {
        if (!OperationCredential.TryRead(handle, services.Options.OperationKey, out var id, out var digest))
            return null;

        var found = await services.Store.ReadOperationAsync(id, ct);

        return found is not null &&
            purposes.Contains(found.Purpose) &&
            CryptographicOperations.FixedTimeEquals(found.HandleDigest, digest)
                ? new(id, found.UserID, digest, found.Purpose)
                : null;
    }

    internal static AuthenticationRefused? Check(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        Reference reference,
        string verifier,
        AuthenticationOperationPurpose purpose,
        params AuthenticationOperationState[] states)
    {
        var op = unit.Operation;

        if (op is null ||
            op.ID != reference.ID ||
            op.UserID != unit.User.ID ||
            op.Purpose != purpose ||
            !CryptographicOperations.FixedTimeEquals(op.HandleDigest, reference.Digest) ||
            op.ClientID != services.Client.ID ||
            op.Audience != services.Client.Audience ||
            op.External != services.Client.External ||
            !OperationCredential.VerifyChallenge(op.CodeChallenge, verifier))
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (op.State == AuthenticationOperationState.Locked)
            return Refuse(AuthenticationFailure.AttemptsExhausted);

        if (!states.Contains(op.State))
            return Refuse(AuthenticationFailure.InvalidGrant);

        var now = services.Clock.GetUtcNow();

        if (now >= op.ExpiresAt || now < op.CreatedAt)
        {
            Finish(op, now, cancelled: true);

            return Refuse(AuthenticationFailure.Expired);
        }

        var common = CommonRefusal(services, unit, op.SecurityVersion, op.PolicyRevision);

        if (common is not null)
            return common;

        if (unit.Security.FactorGeneration != op.FactorGeneration)
            return Refuse(AuthenticationFailure.StaleOperation);

        if (purpose == AuthenticationOperationPurpose.PasswordChange &&
            op.PasswordChangeOrigin is not (PasswordChangeOrigin.Voluntary or PasswordChangeOrigin.RequiredLogin))
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (op.PasswordProvenAt is { } proven &&
            (proven < op.CreatedAt || proven > now || now >= proven.AddMinutes(5)))
        {
            Finish(op, now, cancelled: true);

            return Refuse(AuthenticationFailure.Expired);
        }

        if (op.MfaProvenAt is { } mfa &&
            (mfa < op.CreatedAt ||
                mfa > now ||
                now >= mfa.AddMinutes(5) ||
                (purpose != AuthenticationOperationPurpose.MfaReplacement &&
                    (op.PasswordProvenAt is not { } password || mfa < password))))
        {
            Finish(op, now, cancelled: true);

            return Refuse(AuthenticationFailure.Expired);
        }

        if (purpose == AuthenticationOperationPurpose.MfaRecovery &&
            (!unit.Security.LocalMfaRecoveryRequired ||
                op.ParentID is not { } root ||
                unit.Security.MfaRecoveryOperationID != root))
            return Refuse(AuthenticationFailure.StaleOperation);

        // Local password and MFA failures do not block a provider sign-in, or an administrator confirmation waiting for
        // Microsoft; their own MFA step, if any, is checked here again.
        if (purpose != AuthenticationOperationPurpose.ProviderLogin &&
            op.State != AuthenticationOperationState.AwaitingProviderCompletion &&
            (services.ProofBudget.IsExhausted(unit.Security) || op.FailedAttempts >= 5 || unit.User.LockDownUntil > now.UtcDateTime))
            return Refuse(AuthenticationFailure.AttemptsExhausted);

        return null;
    }

    internal static ChallengeRequired Create(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        AuthenticationOperationPurpose purpose,
        AuthenticationOperationState state,
        string codeChallenge,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        PasswordChangeOrigin? origin = null,
        DateTimeOffset? passwordProvenAt = null,
        bool prepareNewFactor = false,
        Guid? parentID = null,
        int failedAttempts = 0,
        byte[]? sourceSessionDigest = null,
        SignInProvider? sessionProvider = null,
        string? sessionTenant = null)
    {
        var credential = OperationCredential.Create(services.Options.OperationKey);

        var op = new AuthenticationOperation
        {
            ID = credential.ID,
            UserID = unit.User.ID,
            Purpose = purpose,
            State = state,
            SecurityVersion = unit.Security.SecurityVersion,
            FactorGeneration = unit.Security.FactorGeneration,
            PolicyRevision = unit.Policy.Revision,
            ClientID = services.Client.ID,
            Audience = services.Client.Audience,
            External = services.Client.External,
            HandleDigest = credential.Digest,
            CodeChallenge = codeChallenge,
            CreatedAt = createdAt,
            ExpiresAt = expiresAt,
            PasswordChangeOrigin = origin,
            PasswordProvenAt = passwordProvenAt,
            ParentID = parentID,
            FailedAttempts = failedAttempts,
            SourceSessionDigest = sourceSessionDigest,
            SessionProvider = sessionProvider,
            SessionTenant = sessionTenant,
        };

        var setup = prepareNewFactor ? MfaMaterial.Prepare(services, unit, op) : null;

        unit.AddOperation(op);

        unit.Audit(
            purpose == AuthenticationOperationPurpose.Login
                ? "LoginChallenge"
                : purpose == AuthenticationOperationPurpose.PasswordChange
                    ? "PasswordChangeStarted"
                    : purpose == AuthenticationOperationPurpose.AdministratorConfirmation
                        ? "AdministratorConfirmationStarted"
                        : "MfaOperationStarted",
            createdAt,
            op.ID);

        return Challenge(op, credential.Handle, setup);
    }

    internal static ChallengeRequired Advance(
        IdentityAdmissionServices services,
        AuthenticationOperation op,
        AuthenticationOperationState state,
        NewAuthenticatorSetup? setup = null)
    {
        var credential = OperationCredential.Rotate(op.ID, services.Options.OperationKey);

        op.HandleDigest = credential.Digest;
        op.State = state;

        return Challenge(op, credential.Handle, setup);
    }

    // The operation defaults to the admitted one; a bridge that adds its row in the same transaction passes that row.
    internal static AuthenticationRefused? VerifyMfa(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        string code,
        bool requireEnabled = true,
        AuthenticationOperation? operation = null)
    {
        var op = operation ?? unit.Operation!;

        if (unit.Security.ProtectedTotpSecret is null ||
            (requireEnabled && !unit.Policy.MfaEnabled) ||
            unit.Security.LocalMfaRecoveryRequired)
            return Refuse(AuthenticationFailure.StaleOperation);

        var now = services.Clock.GetUtcNow();

        if (!ActiveFactorAccepts(services, unit, code, now, out var matchedStep))
        {
            FailedAttempt(services, unit, now, "InvalidMfa", op);

            return Refuse(AuthenticationFailure.InvalidProof);
        }

        unit.Security.LastAcceptedTotpStep = matchedStep;
        op.MfaProvenAt = now;
        unit.Audit("MfaCompleted", now, op.ID);

        return null;
    }

    /// <summary>
    /// A code from the active authenticator: valid within the policy's window and newer than the last accepted code,
    /// so each code is accepted once. The caller records the step and the failure.
    /// </summary>
    internal static bool ActiveFactorAccepts(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        string code,
        DateTimeOffset now,
        out long matchedStep)
    {
        var secret = MfaMaterial.ReadActive(services, unit.Security);

        try
        {
            return new Totp(secret, unit.Policy.TotpPeriodSeconds, totpSize: unit.Policy.TotpDigits)
                .VerifyTotp(
                    now.UtcDateTime,
                    code,
                    out matchedStep,
                    new VerificationWindow(unit.Policy.TotpWindowPast, unit.Policy.TotpWindowFuture)) &&
                matchedStep > (unit.Security.LastAcceptedTotpStep ?? -1);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    internal static void FailedAttempt(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        DateTimeOffset now,
        string outcome,
        AuthenticationOperation? operation = null)
    {
        var op = operation ?? unit.Operation!;

        op.FailedAttempts++;

        if (op.FailedAttempts >= 5)
        {
            op.State = AuthenticationOperationState.Locked;
            op.CompletedAt = now;
            ClearPreparedSecrets(op);
        }

        services.ProofBudget.Fail(unit.Security);

        unit.Audit(outcome, now, op.ID);
    }

    internal static void Finish(AuthenticationOperation op, DateTimeOffset now, bool cancelled = false)
    {
        op.State = cancelled ? AuthenticationOperationState.Cancelled : AuthenticationOperationState.Completed;
        op.CompletedAt = now;
        op.HandleDigest = [];
        op.CodeChallenge = "";

        ClearPreparedSecrets(op);
    }

    private static void ClearPreparedSecrets(AuthenticationOperation op)
    {
        op.PendingPasswordHash = null;
        op.PendingPasswordSalt = null;
        op.ProtectedPendingTotpSecret = null;
        op.RecoveryCodeDigest = null;
        op.OutstandingRecoveryUserID = null;
        op.OutstandingLinkSlot = null;
        op.SourceSessionDigest = null;
        op.Destination = null;
    }

    private static ChallengeRequired Challenge(AuthenticationOperation op, string handle, NewAuthenticatorSetup? setup = null) =>
        new(new(
            op.State switch
            {
                AuthenticationOperationState.AwaitingPassword => AuthenticationStep.Password,
                AuthenticationOperationState.AwaitingNewPassword => AuthenticationStep.PasswordChange,
                AuthenticationOperationState.AwaitingMfa => AuthenticationStep.ExistingMfa,
                AuthenticationOperationState.AwaitingNewFactor => AuthenticationStep.NewMfa,
                // Only an administrator confirmation waits for a provider through a handle the page holds.
                AuthenticationOperationState.AwaitingProviderCompletion
                    when op.Purpose == AuthenticationOperationPurpose.AdministratorConfirmation =>
                    AuthenticationStep.ProviderConfirmation,
                _ => throw new InvalidOperationException("This operation has no pending step."),
            },
            handle,
            op.ExpiresAt,
            op.Purpose,
            setup));
}
