using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Services;
using ShiftSoftware.TypeAuth.Core;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The operator behind an administrator mutation. A staged v2 session carries its proof (version, time, factor);
/// a host-authenticated legacy session carries only the user ID, so its checks are limited to current state and
/// current permission.
/// </summary>
internal sealed record AdminActor(long UserID, SignedInContext? Session);

/// <summary>
/// Administrator account mutations. Each runs under the ordered actor/target admission lock, requires Users.Write
/// with recent operator proof, increments the target's SecurityVersion once and never issues a
/// session. Operators cannot target themselves, built-in accounts or deleted accounts. An inactive target accepts
/// every change: an inactive account holds no session, and correcting it must not require activating it first.
/// The mutation bodies are shared with the legacy administrator writers, so each security-relevant change has one
/// implementation.
/// </summary>
internal static partial class AccountSecurityService
{
    internal static Task<AuthOutcome> SetPasswordAsync(IdentityAdmissionServices services, string? authorization,
        AdminSetPasswordRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (signedIn.Proof.UserID == request.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        var who = new AdminActor(signedIn.Proof.UserID, signedIn);

        // First admission checks the operator and captures the target credential; the expensive hash runs outside the lock.
        var read = await services.Store.AdmitAdminAsync(who.UserID, request.UserID, services.Client, (actor, unit) =>
        {
            // A new password always needs cover (UserAccountChange.NeedsCover).
            var refusal = AdminTargetRefusal(services, actor, unit, who, coverRequired: true) ??
                PasswordUseRefusal(services, unit.User.Email, unit.User) ??
                ChangeRequestRefusal(unit, request.RequireChangeAtNextLogin);

            return Task.FromResult(new SnapshotResult(refusal is null ? new(unit.User, unit.Security, unit.Policy) : null, refusal));
        }, ct);

        if (read.Failure is not null)
            return read.Failure;

        var snapshot = read.Snapshot!;

        var prepared = services.Passwords.Prepare(
            snapshot.User,
            snapshot.Security,
            snapshot.User.Username,
            request.NewPassword);

        if (prepared.Failure is { } failure)
            return new AuthenticationRefused(
                AuthenticationFailure.InvalidNewPassword,
                IdentityAdmissionServices.PolicyFailure(failure));

        services.Observe?.Invoke("AdminPasswordPrepared");

        return await services.Store.AdmitAdminAsync<AuthOutcome>(who.UserID, request.UserID, services.Client, (actor, unit) =>
        {
            var refusal = AdminTargetRefusal(services, actor, unit, who, coverRequired: true) ??
                PasswordUseRefusal(services, unit.User.Email, unit.User);

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            // A credential that changed since the snapshot (self-service change, reset, another operator) is never overwritten.
            if (!services.Passwords.IsCurrent(prepared, unit.User, unit.Security))
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));

            // Checked again under this lock: device sign-in may have been allowed since the snapshot.
            if (ChangeRequestRefusal(unit, request.RequireChangeAtNextLogin) is { } changeRefusal)
                return Task.FromResult<AuthOutcome>(changeRefusal);

            var now = services.Clock.GetUtcNow();

            services.Passwords.Set(
                prepared.Password!,
                unit.User,
                unit.Security,
                request.RequireChangeAtNextLogin);

            Unlock(services, unit);

            unit.Audit(PasswordAudit(request.RequireChangeAtNextLogin), now, actorUserID: actor.User.ID);

            services.Observe?.Invoke("AdminAccountMutation");

            return Task.FromResult<AuthOutcome>(new AdminAccountChanged(AdminAccountChange.Password, true, unit.Security.SecurityVersion));
        }, ct);
    });

    internal static Task<AuthOutcome> ChangeUsernameAsync(IdentityAdmissionServices services, string? authorization,
        AdminUsernameChangeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        var username = request?.Username?.Trim();

        if (!Valid(request) || string.IsNullOrEmpty(username) || username.Any(char.IsControl))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (signedIn.Proof.UserID == request!.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        var who = new AdminActor(signedIn.Proof.UserID, signedIn);

        return await services.Store.AdmitAdminAsync<AuthOutcome>(who.UserID, request.UserID, services.Client, async (actor, unit) =>
        {
            var refusal = AdminTargetRefusal(services, actor, unit, who, NeedsCover(unit, user => new()
            {
                User = user,
                Username = string.Equals(user.Username, username, StringComparison.Ordinal) ? null : username,
            }));

            if (refusal is not null)
                return refusal;

            var (failure, applied) = await ApplyUsernameAsync(services, unit, username, ct);

            if (failure is not null)
                return failure;

            if (!applied)
                return new AdminAccountChanged(AdminAccountChange.Username, false, unit.Security.SecurityVersion);

            var now = services.Clock.GetUtcNow();

            Bump(unit);

            unit.Audit("AdminUsernameChanged", now, actorUserID: actor.User.ID);

            services.Observe?.Invoke("AdminAccountMutation");

            return new AdminAccountChanged(AdminAccountChange.Username, true, unit.Security.SecurityVersion);
        }, ct);
    });

    internal static Task<AuthOutcome> ChangeEmailAsync(IdentityAdmissionServices services, string? authorization,
        AdminEmailChangeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();

        if (email is not null && !IsDeliveryAddress(email))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (signedIn.Proof.UserID == request.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        var who = new AdminActor(signedIn.Proof.UserID, signedIn);

        var outcome = await services.Store.AdmitAdminAsync<AuthOutcome>(who.UserID, request.UserID, services.Client, async (actor, unit) =>
        {
            var refusal = AdminTargetRefusal(services, actor, unit, who, NeedsCover(unit, user => new()
            {
                User = user,
                EmailChanged = RecoveryContact.Key(user.Email) != RecoveryContact.Key(email),
                Email = email,
            }));

            if (refusal is not null)
                return refusal;

            var now = services.Clock.GetUtcNow();
            var (failure, applied) = await ApplyEmailAsync(services, unit, email, now, ct);

            if (failure is not null)
                return failure;

            if (!applied)
                return new AdminAccountChanged(AdminAccountChange.Email, false, unit.Security.SecurityVersion);

            unit.Audit("AdminEmailChanged", now, actorUserID: actor.User.ID);

            services.Observe?.Invoke("AdminAccountMutation");

            return new AdminAccountChanged(AdminAccountChange.Email, true, unit.Security.SecurityVersion);
        }, ct);

        if (outcome is not AdminAccountChanged { Applied: true } changed ||
            email is null ||
            !request.SendVerification)
            return outcome;

        // The contact change has committed. Verification is a separate grant with its own budget, audit and awaited handoff.
        return changed with
        {
            Delivery = await AdminSecurityLinkAsync(services, who, request.UserID, AuthenticationOperationPurpose.EmailVerify, ct)
        };
    });

    internal static Task<AuthOutcome> SetActiveAsync(IdentityAdmissionServices services, string? authorization,
        AdminAccountStatusRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (signedIn.Proof.UserID == request.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        var who = new AdminActor(signedIn.Proof.UserID, signedIn);

        return await services.Store.AdmitAdminAsync<AuthOutcome>(who.UserID, request.UserID, services.Client, (actor, unit) =>
        {
            var refusal = AdminTargetRefusal(services, actor, unit, who, NeedsCover(unit, user => new()
            {
                User = user,
                IsActive = user.IsActive == request.Active ? null : request.Active,
            }));

            if (refusal is not null)
                return Task.FromResult<AuthOutcome>(refusal);

            if (!ApplyStatus(unit, request.Active))
                return Task.FromResult<AuthOutcome>(new AdminAccountChanged(AdminAccountChange.Active, false, unit.Security.SecurityVersion));

            var now = services.Clock.GetUtcNow();

            Bump(unit);

            unit.Audit(request.Active ? "AccountActivated" : "AccountDeactivated", now, actorUserID: actor.User.ID);

            services.Observe?.Invoke("AdminAccountMutation");

            return Task.FromResult<AuthOutcome>(new AdminAccountChanged(AdminAccountChange.Active, true, unit.Security.SecurityVersion));
        }, ct);
    });

    // ── Shared mutation bodies ───────────────────────────────────────────────────────────────────────────────────
    // Each writes one kind of security-relevant change to the locked unit and nothing else. The caller decides the
    // version increment and the audit row, so a save that combines several changes increments the version once.

    internal static void ApplyPassword(IdentitySecurityTransaction unit, AuthHashedPassword candidate, bool requireChangeAtNextLogin)
    {
        unit.User.PasswordHash = candidate.Hash;
        unit.User.Salt = candidate.Salt;
        unit.User.RequireChangePassword = requireChangeAtNextLogin;
    }

    /// <summary>
    /// Ends a lock and clears the wrong attempts: the administrator who sets a password lets the account's owner in again.
    /// An administrator who sets passwords again and again gets new guesses at the account's authenticator code each time.
    /// That is accepted: the administrator must already hold everything the account holds, and every password set is audited.
    /// A password set through a reset link, emailed or handed over, does not end a lock: whoever gets the links would get
    /// those guesses without being an administrator.
    /// </summary>
    private static void Unlock(IdentityAdmissionServices services, IdentitySecurityTransaction unit)
    {
        services.ProofBudget.Clear(unit.Security);

        // The lock the direct issuer (an Azure Functions login) keeps on the same account.
        unit.User.LoginAttempts = 0;
        unit.User.LockDownUntil = null;
    }

    internal static string PasswordAudit(bool requireChangeAtNextLogin) =>
        requireChangeAtNextLogin ? "AdminPasswordSetRequiringChange" : "AdminPasswordSet";

    /// <summary>
    /// An account that allows device sign-in never owes a password change at sign-in. A request to set that flag on
    /// such an account is refused, and nothing changes; the request is never dropped silently. The caller passes the
    /// device sign-in choice the change leaves on the account.
    /// </summary>
    internal static AuthenticationRefused? ChangeRequestRefusal(bool allowsDeviceSignIn, bool requireChangeAtNextLogin) =>
        allowsDeviceSignIn && requireChangeAtNextLogin ? Refuse(AuthenticationFailure.RequiredPasswordChangeNotAllowed) : null;

    private static AuthenticationRefused? ChangeRequestRefusal(IdentitySecurityTransaction unit, bool requireChangeAtNextLogin) =>
        ChangeRequestRefusal(unit.User.AllowDeviceSignIn, requireChangeAtNextLogin);

    /// <summary>
    /// Refuses giving a password, a reset or device sign-in to an account held to a trusted tenant: it signs in only with
    /// Microsoft. <paramref name="email"/> is the email the change leaves on the account. The built-in administrator
    /// is never held to a tenant.
    /// </summary>
    internal static AuthenticationRefused? PasswordUseRefusal(IdentityAdmissionServices services, string? email, Data.Entities.User user) =>
        !user.IsProtected && services.TrustedTenants.ForEmail(email) is not null
            ? Refuse(AuthenticationFailure.PasswordSignInDisabled)
            : null;

    /// <summary>
    /// Disables the authenticator and requires individual local recovery, whatever the global MFA policy says: the
    /// factor generation advances, the protected secret and its replay state are cleared, and a password alone can
    /// no longer open an ordinary session. The caller decides whether the account qualifies, increments the version
    /// once and writes the audit row. The retained plaintext column is not touched; recovery keeps the startup copy
    /// from restoring the removed factor.
    /// </summary>
    internal static void DisableActiveFactor(UserSecurityState security)
    {
        AuthAuthenticator.Remove(security);
        security.LocalMfaRecoveryRequired = true;
    }

    /// <summary>Ends the outstanding recovery root and its children. A reissued code starts a new family; turning MFA off leaves none.</summary>
    internal static void SupersedeRecovery(IdentitySecurityTransaction unit, DateTimeOffset now)
    {
        foreach (var previous in unit.RecoveryFamily.Where(x =>
            x.State is AuthenticationOperationState.AwaitingRecoveryProof or AuthenticationOperationState.AwaitingNewFactor))
        {
            AdmissionOperations.Finish(previous, now, cancelled: true);

            previous.State = AuthenticationOperationState.Superseded;
        }
    }

    /// <summary>Renames the account after a range-locked duplicate check. Returns (refusal, applied).</summary>
    internal static async Task<(AuthenticationRefused? Refusal, bool Applied)> ApplyUsernameAsync(IdentityAdmissionServices services,
        IdentitySecurityTransaction unit, string username, CancellationToken ct)
    {
        // Uninitialized lookup keys are an operational gap, not something a request silently repairs.
        if (!RecoveryContact.LookupMatches(unit.User, unit.Security))
            return (Refuse(AuthenticationFailure.Unavailable), false);

        if (string.Equals(unit.User.Username, username, StringComparison.Ordinal))
            return (null, false);

        if (await services.Store.Identifiers.InUseAsync(AuthIdentifierKind.Username, username, unit.User.ID, ct))
            return (Refuse(AuthenticationFailure.DuplicateIdentifier), false);

        unit.User.Username = username;
        unit.Security.UsernameLookupKey = RecoveryContact.Key(username);

        return (null, true);
    }

    /// <summary>
    /// Assigns or removes the saved email with administrator authority: verification is cleared, the contact and
    /// security versions advance, outstanding links are superseded and the admin-assigned recovery provenance is
    /// recorded. The version increment happens inside this change. Returns (refusal, applied).
    /// </summary>
    internal static async Task<(AuthenticationRefused? Refusal, bool Applied)> ApplyEmailAsync(IdentityAdmissionServices services,
        IdentitySecurityTransaction unit, string? email, DateTimeOffset now, CancellationToken ct)
    {
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();

        if (email is not null && !IsDeliveryAddress(email))
            return (Refuse(AuthenticationFailure.InvalidRequest), false);

        if (!RecoveryContact.LookupMatches(unit.User, unit.Security))
            return (Refuse(AuthenticationFailure.Unavailable), false);

        if (RecoveryContact.Key(unit.User.Email) == RecoveryContact.Key(email))
            return (null, false);

        if (email is not null && await services.Store.Identifiers.InUseAsync(AuthIdentifierKind.Email, email, unit.User.ID, ct))
            return (Refuse(AuthenticationFailure.DuplicateIdentifier), false);

        RecoveryContact.ApplyAuthorizedEmailChange(
            unit,
            unit.Security.SecurityVersion,
            unit.Security.ContactRevision,
            email,
            RecoveryEmailProvenance.TrustedAdminAssignment,
            now);

        return (null, true);
    }

    /// <summary>Changes the active status. Re-enabling counts as a change too: credentials issued before deactivation never come back.</summary>
    internal static bool ApplyStatus(IdentitySecurityTransaction unit, bool active)
    {
        if (unit.User.IsActive == active)
            return false;

        unit.User.IsActive = active;

        return true;
    }

    /// <summary>
    /// Changes whether devices can be signed in as the account. The caller ends its sessions when it is turned off.
    /// Allowing it also clears an owed password change in the same change: such an account never owes one. Turning
    /// it off leaves the flag off; an administrator who wants the change asks for it again.
    /// </summary>
    internal static bool ApplyDeviceSignIn(IdentitySecurityTransaction unit, bool allowed)
    {
        if (unit.User.AllowDeviceSignIn == allowed)
            return false;

        unit.User.AllowDeviceSignIn = allowed;

        if (allowed)
            unit.User.RequireChangePassword = false;

        return true;
    }

    /// <summary>Replaces the saved phone (already formatted by the caller) and clears its verification.</summary>
    internal static bool ApplyPhone(IdentitySecurityTransaction unit, string? phone)
    {
        if (string.Equals(unit.User.Phone, phone, StringComparison.Ordinal))
            return false;

        unit.User.Phone = phone;
        unit.User.PhoneVerified = false;

        return true;
    }

    internal static void Bump(IdentitySecurityTransaction unit) =>
        unit.Security.SecurityVersion = checked(unit.Security.SecurityVersion + 1);

    /// <summary>
    /// Current session and permission checks apply to every route. Protected changes also require recent proof.
    /// </summary>
    internal static AuthenticationRefused? ActorRefusal(IdentityAdmissionServices services, IdentitySecurityTransaction actor,
        SignedInContext signedIn, Func<TypeAuthContext, bool> permitted, bool requireRecent = true)
    {
        var refusal = SignedInRefusal(services, actor, signedIn);

        if (refusal is not null)
            return refusal;

        if (!Permitted(actor, permitted))
            return Refuse(AuthenticationFailure.ClientDenied);

        var now = services.Clock.GetUtcNow();
        var step = SessionStep(services, actor, signedIn.Proof.Provider, signedIn.Proof.MfaSatisfied, signedIn.Proof.Tenant);

        if (step is not null && step != AuthenticationStep.ExistingMfa)
            return Refuse(AuthenticationFailure.InvalidProof);

        // A provider sign-in proves no password: protected changes ask for the administrator's own confirmation. A session
        // from a provider confirmation (a fresh sign-in at the provider, in the confirmation popup) is that confirmation.
        if (requireRecent &&
            ((signedIn.Proof.Provider is not null && !signedIn.Proof.ProviderConfirmed) ||
                now < signedIn.Proof.AuthenticatedAt ||
                now >= signedIn.Proof.AuthenticatedAt.AddSeconds(services.Options.AdministratorAuthenticationGraceSeconds) ||
                step == AuthenticationStep.ExistingMfa))
            return Refuse(AuthenticationFailure.ReauthenticationRequired);

        return step is not null ? Refuse(AuthenticationFailure.InvalidProof) : null;
    }

    /// <summary>
    /// The same operator checks for either kind of operator. A legacy session has no version or proof time, so only
    /// current account state, the current policy revision and the current permission can be checked for it.
    /// </summary>
    internal static AuthenticationRefused? ActorRefusal(IdentityAdmissionServices services, IdentitySecurityTransaction actor,
        AdminActor who, Func<TypeAuthContext, bool> permitted, bool requireRecent = true)
    {
        if (who.Session is { } signedIn)
            return ActorRefusal(services, actor, signedIn, permitted, requireRecent);

        if (actor.User.ID != who.UserID)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (!actor.User.IsActive || actor.User.IsDeleted)
            return Refuse(AuthenticationFailure.AccountUnavailable);

        if (services.Options.PolicyRevision != actor.Policy.Revision)
            return Refuse(AuthenticationFailure.Unavailable);

        return Permitted(actor, permitted) ? null : Refuse(AuthenticationFailure.ClientDenied);
    }

    private static bool Permitted(IdentitySecurityTransaction actor, Func<TypeAuthContext, bool> permitted) =>
        permitted(new TypeAuthContext(Data.UserCover.HeldTrees(actor.User), typeof(ShiftIdentityActions)));

    /// <summary>
    /// What <paramref name="held"/> grants that the operator doesn't hold, per action (review F16). The operator's rights are
    /// built from their current trees in the database over every action tree the host registered.
    /// </summary>
    internal static Dictionary<ShiftSoftware.TypeAuth.Core.Actions.ActionBase, string> Uncovered(IdentityAdmissionServices services,
        IdentitySecurityTransaction actor, IEnumerable<string> held) =>
        Data.UserCover.Uncovered(new TypeAuthContext(Data.UserCover.HeldTrees(actor.User), services.ActionTrees), held);

    /// <summary>
    /// Refuses a change to the target's password, sign-in, email or status when the target holds accesses the operator
    /// doesn't: the operator could then sign in as the target. The refusal lists them.
    /// </summary>
    internal static AuthenticationRefused? CoverRefusal(IdentityAdmissionServices services, IdentitySecurityTransaction actor,
        IdentitySecurityTransaction unit) =>
        Uncovered(services, actor, Data.UserCover.HeldTrees(unit.User)) is { Count: > 0 } uncovered
            ? new AuthenticationRefused(AuthenticationFailure.AccessNotCovered)
            {
                Uncovered = uncovered
                    .Select(x => new UncoveredAccess(x.Key.Name ?? x.Key.Path ?? "", x.Value))
                    .ToList()
            }
            : null;

    /// <summary>
    /// Whether a route's change needs the operator to cover the target, by the rule every writer shares
    /// (<see cref="UserAccountChange.NeedsCover"/>). The route describes its change against the locked row.
    /// </summary>
    private static bool NeedsCover(IdentitySecurityTransaction unit, Func<Data.Entities.User, UserAccountChange> change) =>
        change(unit.User).NeedsCover;

    private static AuthenticationRefused? AdminTargetRefusal(IdentityAdmissionServices services, IdentitySecurityTransaction actor,
        IdentitySecurityTransaction unit, AdminActor who, bool coverRequired = false)
    {
        var refusal = ActorRefusal(services, actor, who, permissions => permissions.CanWrite(ShiftIdentityActions.Users));

        if (refusal is not null)
            return refusal;

        if (unit.User.IsDeleted)
            return Refuse(AuthenticationFailure.AccountUnavailable);

        if (unit.User.IsProtected)
            return Refuse(AuthenticationFailure.ClientDenied);

        return coverRequired ? CoverRefusal(services, actor, unit) : null;
    }
}
