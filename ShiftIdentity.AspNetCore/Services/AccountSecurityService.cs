using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>Staged account mutations, using the same locked admission and proof rules as login.</summary>
internal static partial class AccountSecurityService
{
    internal static Task<AuthOutcome> BeginPasswordChangeAsync(IdentityAdmissionServices services, string? authorization,
        StartPasswordChangeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request) || !OperationCredential.IsChallenge(request.CodeChallenge))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var proof = signedIn.Proof;

        return await services.Store.AdmitAsync<AuthOutcome>(proof.UserID, null, services.Client, unit =>
        {
            var refusal = SignedInRefusal(services, unit, signedIn);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            // An account held to a trusted tenant has no password of its own to change.
            if (RequiredTenant(services, unit.User) is not null)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.PasswordSignInDisabled));

            var now = services.Clock.GetUtcNow();
            var deadline = now.AddMinutes(5) < signedIn.ExpiresAt ? now.AddMinutes(5) : signedIn.ExpiresAt;

            // Existing access/MFA claims establish context only. Fresh password proof follows this operation's creation.
            return Task.FromResult<AuthOutcome>(AdmissionOperations.Create(
                services,
                unit,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingPassword,
                request.CodeChallenge,
                now,
                deadline,
                PasswordChangeOrigin.Voluntary));
        }, ct);
    });

    internal static Task<AuthOutcome> ProvePasswordAsync(IdentityAdmissionServices services, string? handle,
        PasswordChangeProofRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var read = await ReadSnapshot(services, reference, request.CodeVerifier, AuthenticationOperationState.AwaitingPassword, ct);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;
        var check = services.PasswordSignIn.Check(snapshot.User, request.CurrentPassword);
        var provenAt = services.Clock.GetUtcNow();

        services.Observe?.Invoke("PasswordChangeProof");

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                request.CodeVerifier,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingPassword);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            if (!SameCredential(snapshot, unit) || unit.Operation!.PasswordChangeOrigin != PasswordChangeOrigin.Voluntary)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));

            var now = services.Clock.GetUtcNow();

            refusal = new IdentityPasswordChangeFlow(services, unit, now).AcceptPassword(check);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            unit.Operation.PasswordProvenAt = provenAt;

            var next = LocalStep(unit, false, ignorePasswordChange: true);

            if (next is AuthenticationStep.MfaRecovery)
                return Task.FromResult<AuthOutcome>(StopRestricted(unit, next.Value, now));

            unit.Audit("PasswordChangePasswordProven", now, reference.ID);

            var step = NextStep(next, hasNewPassword: false)!.Value;

            return Task.FromResult<AuthOutcome>(AdmissionOperations.Advance(services, unit.Operation, AdmissionOperations.Awaiting(step)));
        }, ct);
    });

    internal static Task<AuthOutcome> CompletePasswordChangeAsync(IdentityAdmissionServices services, string? handle,
        CompletePasswordChangeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var read = await ReadSnapshot(services, reference, request.CodeVerifier, AuthenticationOperationState.AwaitingNewPassword, ct);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;

        // Expensive KDF runs outside the SQL lock; the original credential and all bindings are checked again below.
        var prepared = services.Passwords.Prepare(
            snapshot.User,
            snapshot.Security,
            snapshot.User.Username,
            request.NewPassword);

        if (prepared.Failure is { } failure)
            return new AuthenticationRefused(
                AuthenticationFailure.InvalidNewPassword,
                IdentityAdmissionServices.PolicyFailure(failure));

        var candidate = prepared.Password!;

        services.Observe?.Invoke("PasswordPrepared");

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                request.CodeVerifier,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingNewPassword);

            if (refusal is not null)
                return refusal;

            if (!services.Passwords.IsCurrent(prepared, unit.User, unit.Security) || unit.Operation!.PasswordProvenAt is null)
                return Refuse(AuthenticationFailure.StaleOperation);

            var op = unit.Operation;
            var now = services.Clock.GetUtcNow();
            var next = LocalStep(unit, op.MfaProvenAt is not null, ignorePasswordChange: true);

            if (next is AuthenticationStep.MfaRecovery)
                return StopRestricted(unit, next.Value, now);

            if (NextStep(next, hasNewPassword: true) is not { } step)
                return await ApplyPasswordChangeAsync(services, unit, candidate, now, ct);

            // Kept on the operation until the step that is owed.
            op.PendingPasswordHash = candidate.Hash;
            op.PendingPasswordSalt = candidate.Salt;

            return step == AuthOperationStep.NewMfa
                ? PrepareNewFactor(services, unit)
                : AdmissionOperations.Advance(services, op, AdmissionOperations.Awaiting(step));
        }, ct);
    });

    internal static Task<AuthOutcome> CompleteMfaAsync(IdentityAdmissionServices services, string? handle,
        CompleteMfaRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                request.CodeVerifier,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingMfa);

            if (refusal is not null)
                return refusal;

            var op = unit.Operation!;

            if (op.PasswordProvenAt is null || LocalStep(unit, false, ignorePasswordChange: true) != AuthenticationStep.ExistingMfa)
                return Refuse(AuthenticationFailure.StaleOperation);

            refusal = AdmissionOperations.VerifyMfa(services, unit, request.Code);

            if (refusal is not null)
                return refusal;

            var password = op.PendingPasswordHash is { } hash && op.PendingPasswordSalt is { } salt
                ? new AuthHashedPassword(hash, salt)
                : null;

            // The code was the last thing owed besides the new password.
            return NextStep(null, hasNewPassword: password is not null) is { } step
                ? AdmissionOperations.Advance(services, op, AdmissionOperations.Awaiting(step))
                : await ApplyPasswordChangeAsync(services, unit, password!, services.Clock.GetUtcNow(), ct);
        }, ct);
    });

    /// <summary>
    /// What the ready-made endpoint that gives a step up runs for a user of the authority: the stored operation ends, whichever
    /// step it waits for. <paramref name="cancelled"/> gets its user.
    /// </summary>
    internal static async Task<AuthOutcome> CancelAsync(IdentityAdmissionServices services, string handle, string codeVerifier,
        Action<Data.Entities.User> cancelled, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAnyAsync(
            services,
            handle,
            ct,
            AuthenticationOperationPurpose.PasswordChange,
            AuthenticationOperationPurpose.Login,
            AuthenticationOperationPurpose.MfaEnrollment,
            AuthenticationOperationPurpose.MfaReplacement,
            AuthenticationOperationPurpose.MfaRecovery,
            AuthenticationOperationPurpose.AdministratorConfirmation);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
                reference.Purpose,
                AuthenticationOperationState.AwaitingPassword,
                AuthenticationOperationState.AwaitingNewPassword,
                AuthenticationOperationState.AwaitingMfa,
                AuthenticationOperationState.AwaitingNewFactor);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            AdmissionOperations.Finish(unit.Operation!, services.Clock.GetUtcNow(), cancelled: true);

            unit.Audit("OperationCancelled", services.Clock.GetUtcNow(), reference.ID);

            cancelled(unit.User);

            return Task.FromResult<AuthOutcome>(new OperationCancelled());
        }, ct);
    }

    // The raised security version ends the device's previous session at its next refresh, and every other one.
    private static async Task<AuthOutcome> ApplyPasswordChangeAsync(IdentityAdmissionServices services, IdentitySecurityTransaction unit,
        AuthHashedPassword password, DateTimeOffset now, CancellationToken ct)
    {
        var op = unit.Operation!;

        new IdentityPasswordChangeFlow(services, unit, now).Set(password);

        services.Observe?.Invoke("PasswordMutation");

        AdmissionOperations.Finish(op, now);

        unit.Audit("PasswordChanged", now, op.ID);

        var remaining = LocalStep(unit, op.MfaProvenAt is not null);

        AuthOutcome continuation = remaining is { } step
            ? RestrictedForOperation(op, step)
            : await IssueAsync(services, unit, Proof(unit, services, op.MfaProvenAt is not null, op.PasswordProvenAt!.Value), now, ct);

        return new PasswordChanged(continuation);
    }

    // What the user owes, as the shared order of a password change takes it. A verified email is asked for after the change.
    private static AuthOperationStep? NextStep(AuthenticationStep? owed, bool hasNewPassword) => AuthPasswordChangeFlow.NextStep(
        owesCode: owed == AuthenticationStep.ExistingMfa,
        owesNewAuthenticator: owed == AuthenticationStep.NewMfa,
        hasNewPassword);

    private static ChallengeRequired StopRestricted(IdentitySecurityTransaction unit, AuthenticationStep step, DateTimeOffset now)
    {
        AdmissionOperations.Finish(unit.Operation!, now, cancelled: true);

        return RestrictedForOperation(unit.Operation!, step);
    }

    private static ChallengeRequired RestrictedForOperation(AuthenticationOperation op, AuthenticationStep step) =>
        new(new(step, null, op.ExpiresAt, op.Purpose));

    private static bool SameCredential(IdentityProofSnapshot snapshot, IdentitySecurityTransaction unit) =>
        snapshot.Security.SecurityVersion == unit.Security.SecurityVersion &&
        CryptographicOperations.FixedTimeEquals(snapshot.User.PasswordHash, unit.User.PasswordHash) &&
        CryptographicOperations.FixedTimeEquals(snapshot.User.Salt, unit.User.Salt);

    private sealed record SnapshotResult(IdentityProofSnapshot? Snapshot, AuthenticationRefused? Failure);

    private static Task<SnapshotResult> ReadSnapshot(
        IdentityAdmissionServices services,
        AdmissionOperations.Reference reference,
        string verifier,
        AuthenticationOperationState state,
        CancellationToken ct,
        AuthenticationOperationPurpose purpose = AuthenticationOperationPurpose.PasswordChange) =>
        services.Store.AdmitAsync(reference.UserID, reference.ID, services.Client, unit =>
        {
            var failure = AdmissionOperations.Check(services, unit, reference, verifier, purpose, state);

            return Task.FromResult(new SnapshotResult(failure is null ? new(unit.User, unit.Security, unit.Policy) : null, failure));
        }, ct);
}
