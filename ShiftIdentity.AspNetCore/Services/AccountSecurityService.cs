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
    /// <summary>What the ready-made endpoint that starts a password change runs for a user of the authority.</summary>
    internal static async Task<AuthOutcome> BeginPasswordChangeAsync(IdentityAdmissionServices services, SignedInContext signedIn,
        string codeChallenge, CancellationToken ct)
    {
        return await services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, unit =>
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
                codeChallenge,
                now,
                deadline,
                PasswordChangeOrigin.Voluntary));
        }, ct);
    }

    /// <summary>
    /// The current password in a password change: the user as it was read outside the lock for the slow hash, and the decision in
    /// the admission.
    /// </summary>
    internal static async Task<AuthOutcome> ProvePasswordAsync(IdentityAdmissionServices services, string handle, string currentPassword,
        string codeVerifier, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var read = await ReadSnapshot(services, reference, codeVerifier, AuthenticationOperationState.AwaitingPassword, ct);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;
        var check = services.PasswordSignIn.Check(snapshot.User, currentPassword);
        var provenAt = services.Clock.GetUtcNow();

        services.Observe?.Invoke("PasswordChangeProof");

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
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
    }

    /// <summary>
    /// The new password of a password change, saved unless the user owes a step first. <paramref name="canSignIn"/> is asked for a
    /// sign-in that owed the new password, and <paramref name="changed"/> gets the user whose password was saved.
    /// </summary>
    internal static async Task<AuthOutcome> CompletePasswordChangeAsync(IdentityAdmissionServices services, string handle, string newPassword,
        string codeVerifier, Func<Data.Entities.User, Task<bool>> canSignIn, Action<Data.Entities.User> changed, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var read = await ReadSnapshot(services, reference, codeVerifier, AuthenticationOperationState.AwaitingNewPassword, ct);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;

        // Expensive KDF runs outside the SQL lock; the original credential and all bindings are checked again below.
        var prepared = services.Passwords.Prepare(
            snapshot.User,
            snapshot.Security,
            snapshot.User.Username,
            newPassword);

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
                codeVerifier,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingNewPassword);

            if (refusal is not null)
                return refusal;

            if (unit.Operation!.PasswordChangeOrigin == PasswordChangeOrigin.RequiredLogin && !await canSignIn(unit.User))
                return Refuse(AuthenticationFailure.AccountUnavailable);

            if (!services.Passwords.IsCurrent(prepared, unit.User, unit.Security) || unit.Operation!.PasswordProvenAt is null)
                return Refuse(AuthenticationFailure.StaleOperation);

            var op = unit.Operation;
            var now = services.Clock.GetUtcNow();
            var next = LocalStep(unit, op.MfaProvenAt is not null, ignorePasswordChange: true);

            if (next is AuthenticationStep.MfaRecovery)
                return StopRestricted(unit, next.Value, now);

            if (NextStep(next, hasNewPassword: true) is not { } step)
            {
                changed(unit.User);

                return await ApplyPasswordChangeAsync(services, unit, candidate, now, ct);
            }

            // Kept on the operation until the step that is owed.
            op.PendingPasswordHash = candidate.Hash;
            op.PendingPasswordSalt = candidate.Salt;

            return step == AuthOperationStep.NewMfa
                ? PrepareNewFactor(services, unit)
                : AdmissionOperations.Advance(services, op, AdmissionOperations.Awaiting(step));
        }, ct);
    }

    /// <summary>
    /// The code in a password change, which saves the new password when it was given before. <paramref name="canSignIn"/> and
    /// <paramref name="changed"/> are as in <see cref="CompletePasswordChangeAsync"/>.
    /// </summary>
    internal static async Task<AuthOutcome> CompleteMfaAsync(IdentityAdmissionServices services, string handle, string code,
        string codeVerifier, Func<Data.Entities.User, Task<bool>> canSignIn, Action<Data.Entities.User> changed, CancellationToken ct)
    {
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.PasswordChange, ct);

        if (reference is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
        {
            var refusal = AdmissionOperations.Check(
                services,
                unit,
                reference,
                codeVerifier,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingMfa);

            if (refusal is not null)
                return refusal;

            if (unit.Operation!.PasswordChangeOrigin == PasswordChangeOrigin.RequiredLogin && !await canSignIn(unit.User))
                return Refuse(AuthenticationFailure.AccountUnavailable);

            var op = unit.Operation!;

            if (op.PasswordProvenAt is null || LocalStep(unit, false, ignorePasswordChange: true) != AuthenticationStep.ExistingMfa)
                return Refuse(AuthenticationFailure.StaleOperation);

            refusal = AdmissionOperations.VerifyMfa(services, unit, code);

            if (refusal is not null)
                return refusal;

            var password = op.PendingPasswordHash is { } hash && op.PendingPasswordSalt is { } salt
                ? new AuthHashedPassword(hash, salt)
                : null;

            // The code was the last thing owed besides the new password.
            if (NextStep(null, hasNewPassword: password is not null) is { } step)
                return AdmissionOperations.Advance(services, op, AdmissionOperations.Awaiting(step));

            changed(unit.User);

            return await ApplyPasswordChangeAsync(services, unit, password!, services.Clock.GetUtcNow(), ct);
        }, ct);
    }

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
