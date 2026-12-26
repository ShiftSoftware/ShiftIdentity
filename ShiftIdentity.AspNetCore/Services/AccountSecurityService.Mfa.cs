using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

internal static partial class AccountSecurityService
{
    /// <summary>
    /// The signed-in account's authenticator state for the account screens, read under the same admission lock and
    /// current-version, policy, factor and subject checks as every other bearer route. It transitions nothing.
    /// </summary>
    internal static Task<AuthOutcome> ReadAuthenticatorAsync(IdentityAdmissionServices services, SignedInContext signedIn,
        CancellationToken ct) =>
        services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, unit =>
        {
            var refusal = SignedInRefusal(services, unit, signedIn);

            return Task.FromResult<AuthOutcome>(refusal is not null
                ? refusal
                : new AuthenticatorStatus(
                    unit.Security.ProtectedTotpSecret is not null,
                    unit.Security.LocalMfaRecoveryRequired,
                    MfaMandatory(unit),
                    MicrosoftOnly: RequiredTenant(services, unit.User) is not null));
        }, ct);

    /// <summary>
    /// What the ready-made endpoint that starts adding or replacing an authenticator runs for a user of the authority. What the
    /// user owes comes first.
    /// </summary>
    internal static async Task<AuthOutcome> BeginMfaAsync(IdentityAdmissionServices services, SignedInContext signedIn, string codeChallenge,
        bool replace, CancellationToken ct)
    {
        return await services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, unit =>
        {
            var refusal = SignedInRefusal(services, unit, signedIn);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            // An account held to a trusted tenant proves itself with Microsoft, never with a Shift authenticator.
            if (RequiredTenant(services, unit.User) is not null)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.PasswordSignInDisabled));

            var now = services.Clock.GetUtcNow();

            if (unit.Security.LocalMfaRecoveryRequired)
                return Task.FromResult<AuthOutcome>(Restricted(AuthenticationStep.MfaRecovery, now));

            if (unit.User.RequireChangePassword)
                return Task.FromResult<AuthOutcome>(Restricted(AuthenticationStep.PasswordChange, now));

            if (AuthAuthenticatorFlow.FirstStep(unit.Security, replace) is not { } step)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.InvalidGrant));

            return Task.FromResult<AuthOutcome>(AdmissionOperations.Create(
                services,
                unit,
                replace ? AuthenticationOperationPurpose.MfaReplacement : AuthenticationOperationPurpose.MfaEnrollment,
                AdmissionOperations.Awaiting(step),
                codeChallenge,
                now,
                Earlier(now.AddMinutes(10), signedIn.ExpiresAt)));
        }, ct);
    }

    /// <summary>The password in adding a first authenticator. The answer has the new secret.</summary>
    internal static async Task<AuthOutcome> ProveMfaPasswordAsync(IdentityAdmissionServices services, string handle, string currentPassword,
        string codeVerifier, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.MfaEnrollment, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var read = await ReadSnapshot(
            services,
            reference,
            codeVerifier,
            AuthenticationOperationState.AwaitingPassword,
            ct,
            AuthenticationOperationPurpose.MfaEnrollment);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;
        var check = services.PasswordSignIn.Check(snapshot.User, currentPassword);
        var provenAt = services.Clock.GetUtcNow();

        services.Observe?.Invoke("MfaPasswordProof");

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
                AuthenticationOperationPurpose.MfaEnrollment,
                AuthenticationOperationState.AwaitingPassword);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            if (!SameCredential(snapshot, unit) ||
                unit.Security.ProtectedTotpSecret is not null ||
                unit.Security.LocalMfaRecoveryRequired)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));

            var now = services.Clock.GetUtcNow();

            if (now >= provenAt.AddMinutes(5))
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.Expired));

            refusal = new IdentityPasswordChangeFlow(services, unit, now).AcceptPassword(check);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            unit.Operation!.PasswordProvenAt = provenAt;

            return Task.FromResult<AuthOutcome>(PrepareNewFactor(services, unit));
        }, ct);
    }

    /// <summary>A code of the authenticator that is replaced. The answer has the new secret.</summary>
    internal static async Task<AuthOutcome> ProveExistingFactorAsync(IdentityAdmissionServices services, string handle, string code,
        string codeVerifier, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.MfaReplacement, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
                AuthenticationOperationPurpose.MfaReplacement,
                AuthenticationOperationState.AwaitingMfa);

            refusal ??= AdmissionOperations.VerifyMfa(services, unit, code, requireEnabled: false);

            return Task.FromResult<AuthOutcome>(refusal is not null ? refusal : PrepareNewFactor(services, unit));
        }, ct);
    }

    /// <summary>
    /// The first code of a new authenticator, which ends adding or replacing it, a password change that owed one, and a recovery.
    /// <paramref name="confirmed"/> gets its user.
    /// </summary>
    internal static async Task<AuthOutcome> ConfirmNewFactorAsync(IdentityAdmissionServices services, string handle, string code,
        string codeVerifier, Action<Data.Entities.User> confirmed, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAnyAsync(
            services,
            handle,
            ct,
            AuthenticationOperationPurpose.MfaEnrollment,
            AuthenticationOperationPurpose.MfaReplacement,
            AuthenticationOperationPurpose.MfaRecovery,
            AuthenticationOperationPurpose.PasswordChange);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
                reference.Purpose,
                AuthenticationOperationState.AwaitingNewFactor);

            if (refusal is not null)
                return refusal;

            var op = unit.Operation!;
            var replacing = op.Purpose == AuthenticationOperationPurpose.MfaReplacement;
            var recovering = op.Purpose == AuthenticationOperationPurpose.MfaRecovery;

            if (op.ProtectedPendingTotpSecret is null ||
                replacing != (unit.Security.ProtectedTotpSecret is not null) ||
                recovering != unit.Security.LocalMfaRecoveryRequired ||
                (replacing ? op.MfaProvenAt is null : op.PasswordProvenAt is null) ||
                (op.Purpose == AuthenticationOperationPurpose.PasswordChange &&
                    (op.PendingPasswordHash is null || op.PendingPasswordSalt is null)))
                return Refuse(AuthenticationFailure.StaleOperation);

            var now = services.Clock.GetUtcNow();
            var authenticatedAt = replacing ? op.MfaProvenAt!.Value : op.PasswordProvenAt!.Value;

            refusal = new IdentityAuthenticatorFlow(services, unit, now, op).Activate(code);

            if (refusal is not null)
                return refusal;

            services.Observe?.Invoke("MfaMutation");

            confirmed(unit.User);

            unit.Security.LocalMfaRecoveryRequired = false;
            op.MfaProvenAt = now;

            if (op.Purpose == AuthenticationOperationPurpose.PasswordChange)
            {
                var changed = (PasswordChanged)await ApplyPasswordChangeAsync(
                    services,
                    unit,
                    new(op.PendingPasswordHash!, op.PendingPasswordSalt!),
                    now,
                    ct);

                unit.Audit("MfaEnrolled", now, op.ID);

                return new MfaChanged(changed.Continuation, PasswordAlsoChanged: true);
            }

            AdmissionOperations.Finish(op, now);

            unit.Audit(recovering ? "MfaRecovered" : replacing ? "MfaReplaced" : "MfaEnrolled", now, op.ID);

            if (recovering)
            {
                unit.Security.MfaRecoveryOperationID = null;

                return new MfaChanged(new ReturnToLogin());
            }

            var remaining = SessionStep(services, unit, op.SessionProvider, true, op.SessionTenant);

            return new MfaChanged(remaining is { } next
                ? Restricted(next, now)
                : await IssueAsync(services, unit, Proof(unit, services, true, authenticatedAt), now, ct));
        }, ct);
    }

    private static ChallengeRequired PrepareNewFactor(IdentityAdmissionServices services, IdentitySecurityTransaction unit) =>
        AdmissionOperations.Advance(
            services,
            unit.Operation!,
            AuthenticationOperationState.AwaitingNewFactor,
            MfaMaterial.Prepare(services, unit, unit.Operation!));

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
