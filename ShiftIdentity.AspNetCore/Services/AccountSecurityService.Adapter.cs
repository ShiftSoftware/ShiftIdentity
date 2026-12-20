using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Data;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data.Services;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>Why the legacy adapter refused a save. The host translates it into the response envelope.</summary>
internal sealed class AdmissionRefusedException(AuthenticationFailure code, AdmissionRefusalReason reason, string? field = null)
    : Exception($"Admission refused: {code} ({reason}).")
{
    public AuthenticationFailure Code { get; } = code;

    public AdmissionRefusalReason Reason { get; } = reason;

    /// <summary>The DTO property the refusal is about, when there is one.</summary>
    public string? Field { get; } = field;

    /// <summary>With <see cref="AdmissionRefusalReason.NotCovered"/>: each target the operator doesn't cover, and what it holds beyond them.</summary>
    public IReadOnlyList<(string Username, Dictionary<ShiftSoftware.TypeAuth.Core.Actions.ActionBase, string> Uncovered)> Uncovered { get; init; } = [];

    /// <summary>The save changed several users, so the refusal says none of them was changed.</summary>
    public bool Bulk { get; init; }
}

internal enum AdmissionRefusalReason
{
    Operator,
    Self,
    Protected,
    Deleted,
    Stale,
    Duplicate,
    Invalid,
    Unavailable,
    NotCovered,
}

/// <summary>
/// The v2 boundary for the legacy administrator writers. One admission per repository save: the operator and every
/// target are locked in ID order inside the repository's transaction, each target's tracked row is checked against
/// the database under the lock, the requested changes are applied through the shared mutation bodies, each changed
/// target's SecurityVersion is incremented once and every change is audited with the operator.
/// </summary>
internal static partial class AccountSecurityService
{
    /// <summary>
    /// Identifies the operator of the current request. A staged v2 access token is validated strictly and gives a full
    /// proof; a legacy host-authenticated principal gives only its user ID. A v2 token the strict validator refuses
    /// never falls back to the host's principal.
    /// </summary>
    internal static AdminActor? ReadActor(IdentityAdmissionServices services, HttpContext? http)
    {
        if (http is null)
            return null;

        var session = ReadSignedIn(services, http.Request.Headers.Authorization.ToString());

        if (session is not null)
            return new(session.Proof.UserID, session);

        if (http.User.FindFirst(AdmissionTokenCodec.Schema) is not null)
            return null;

        var id = http.User.GetUserID(services.HashIds);

        return id is > 0 ? new(id.Value, null) : null;
    }

    internal static async Task AdmitLegacyAsync(IdentityAdmissionServices services, ShiftIdentityDbContext db, AdminActor who,
        IReadOnlyList<UserAccountChange> changes, CancellationToken ct)
    {
        services.Observe?.Invoke("LegacyAdmission");

        var store = SharedStore(services, db);
        var units = await store.AdmitWithinAsync(changes.Select(x => x.User.ID).Append(who.UserID), services.Client, ct);

        services.Observe?.Invoke("AdmissionLock");

        var actor = units[who.UserID];
        var now = services.Clock.GetUtcNow();

        // Every change is checked before any is applied, so a save that changes several users is refused as a whole.
        foreach (var change in changes)
        {
            var unit = units[change.User.ID];

            if (!ReferenceEquals(unit.User, change.User))
                throw new InvalidOperationException("The admitted user is not the tracked row of this save.");

            var refusal = ActorRefusal(services, actor, who, permissions => change.Delete
                ? permissions.CanDelete(ShiftIdentityActions.Users)
                : permissions.CanWrite(ShiftIdentityActions.Users));

            if (refusal is not null)
                throw new AdmissionRefusedException(refusal.Code, AdmissionRefusalReason.Operator);

            if (change.User.ID == who.UserID)
                throw new AdmissionRefusedException(AuthenticationFailure.ClientDenied, AdmissionRefusalReason.Self);

            if (unit.User.IsProtected)
                throw new AdmissionRefusedException(AuthenticationFailure.ClientDenied, AdmissionRefusalReason.Protected);

            if (!change.Delete && unit.User.IsDeleted)
                throw new AdmissionRefusedException(AuthenticationFailure.AccountUnavailable, AdmissionRefusalReason.Deleted);

            // The row as loaded must still be the row in the database: a change that landed after the form loaded
            // it (a self-service change, another operator, a reset) is never overwritten.
            if (!await RowUnchangedAsync(db, change.User, ct))
                throw new AdmissionRefusedException(AuthenticationFailure.StaleOperation, AdmissionRefusalReason.Stale);

            if (services.Options.PolicyRevision != unit.Policy.Revision)
                throw new AdmissionRefusedException(AuthenticationFailure.Unavailable, AdmissionRefusalReason.Unavailable);

            // Before anything is applied: a new password that asks for a change at next sign-in is refused when the
            // account allows device sign-in after this save, whether it allowed it before or this save allows it.
            if (change.Password is not null &&
                ChangeRequestRefusal(
                    change.AllowDeviceSignIn ?? unit.User.AllowDeviceSignIn,
                    change.RequireChangeAtNextLogin) is { } changeRefusal)
            {
                throw new AdmissionRefusedException(
                    changeRefusal.Code,
                    AdmissionRefusalReason.Invalid,
                    nameof(UserDTO.RequireChangeAtNextLogin));
            }

            // An account whose email (after this save) is held to a trusted tenant signs in only with Microsoft: it is
            // given neither a password nor device sign-in.
            var email = change.EmailChanged ? change.Email : unit.User.Email;

            if (change.Password is not null && PasswordUseRefusal(services, email, unit.User) is { } passwordRefusal)
                throw new AdmissionRefusedException(passwordRefusal.Code, AdmissionRefusalReason.Invalid, nameof(UserDTO.Password));

            if (change.AllowDeviceSignIn is true && PasswordUseRefusal(services, email, unit.User) is { } deviceRefusal)
                throw new AdmissionRefusedException(deviceRefusal.Code, AdmissionRefusalReason.Invalid, nameof(UserDTO.AllowDeviceSignIn));
        }

        // Review F16: a change that needs it (UserAccountChange.NeedsCover) needs the operator to cover everything the
        // target holds, read under the lock from the database as sign-in reads it. The refusal names every target not
        // covered, and nothing is applied.
        var covered = changes.Where(x => x.NeedsCover).ToList();

        if (covered.Count > 0)
        {
            var held = await Data.UserCover.HeldTreesAsync(db, covered.Select(x => x.User.ID).ToList(), ct);

            var uncovered = covered
                .Select(x => (x.User.Username, Uncovered: Uncovered(services, actor, held.GetValueOrDefault(x.User.ID) ?? [])))
                .Where(x => x.Uncovered.Count > 0)
                .ToList();

            if (uncovered.Count > 0)
            {
                throw new AdmissionRefusedException(AuthenticationFailure.AccessNotCovered, AdmissionRefusalReason.NotCovered)
                {
                    Uncovered = uncovered,
                    Bulk = changes.Count > 1,
                };
            }
        }

        foreach (var change in changes)
        {
            var unit = units[change.User.ID];
            var startVersion = unit.Security.SecurityVersion;
            var audits = new List<string>();
            var restrictive = false;

            if (change.IsActive is { } active && ApplyStatus(unit, active))
            {
                audits.Add(active ? "AccountActivated" : "AccountDeactivated");

                restrictive = true;
            }

            // Allowing device sign-in restricts nothing, and it clears an owed password change in the same change.
            // Taking it away ends every session, the devices' included.
            if (change.AllowDeviceSignIn is { } allowed && ApplyDeviceSignIn(unit, allowed))
            {
                audits.Add(allowed ? "DeviceSignInAllowed" : "DeviceSignInRemoved");

                restrictive |= !allowed;
            }

            if (change.Username is { } username)
            {
                var (failure, applied) = await ApplyUsernameAsync(services, unit, username, ct);

                if (failure is not null)
                    throw new AdmissionRefusedException(failure.Code, Reason(failure.Code), nameof(User.Username));

                if (applied)
                {
                    audits.Add("AdminUsernameChanged");

                    restrictive = true;
                }
            }

            if (change.EmailChanged)
            {
                var (failure, applied) = await ApplyEmailAsync(services, unit, change.Email, now, ct);

                if (failure is not null)
                    throw new AdmissionRefusedException(failure.Code, Reason(failure.Code), nameof(User.Email));

                if (applied)
                    audits.Add("AdminEmailChanged");
            }

            if (change.PhoneChanged && ApplyPhone(unit, change.Phone))
            {
                audits.Add("AdminPhoneChanged");

                restrictive = true;
            }

            if (change.PermissionsChanged)
            {
                unit.User.AccessTree = change.AccessTree;

                audits.Add("AdminPermissionsChanged");

                restrictive = true;
            }

            if (change.Password is { } candidate)
            {
                var password = new AuthHashedPassword(
                    candidate.PasswordHash,
                    candidate.Salt);

                ApplyPassword(unit, password, change.RequireChangeAtNextLogin);
                Unlock(services, unit);

                audits.Add(PasswordAudit(change.RequireChangeAtNextLogin));

                restrictive = true;
            }

            if (change.VerifyPhone && !string.IsNullOrWhiteSpace(unit.User.Phone) && !unit.User.PhoneVerified)
            {
                // Marking a saved contact verified restricts nothing, so the version stays.
                unit.User.PhoneVerified = true;

                audits.Add("AdminPhoneVerified");
            }

            if (change.Delete)
            {
                if (!unit.User.IsDeleted)
                    throw new InvalidOperationException("The repository default must flag the row before admission.");

                foreach (var link in unit.Links)
                {
                    AdmissionOperations.Finish(link, now, cancelled: true);

                    link.State = AuthenticationOperationState.Superseded;
                }

                // The username and email become free for a new account.
                RecoveryContact.ReleaseLookup(unit.User, unit.Security);

                audits.Add("AccountDeleted");

                restrictive = true;
            }

            // One increment per target per save; an email change already advanced the version inside its body.
            if (restrictive && unit.Security.SecurityVersion == startVersion)
                Bump(unit);

            foreach (var audit in audits)
                unit.Audit(audit, now, actorUserID: who.UserID);
        }

        services.Observe?.Invoke("LegacyMutation");
    }

    /// <summary>Records the security state of rows the repository inserted in this transaction, under the operator's lock.</summary>
    internal static async Task RegisterCreatedAsync(IdentityAdmissionServices services, ShiftIdentityDbContext db, AdminActor who,
        IReadOnlyList<UserAccountCreation> created, CancellationToken ct)
    {
        var store = SharedStore(services, db);
        var units = await store.AdmitWithinAsync([who.UserID], services.Client, ct);

        var refusal = ActorRefusal(
            services,
            units[who.UserID],
            who,
            permissions => permissions.CanWrite(ShiftIdentityActions.Users),
            requireRecent: false);

        if (refusal is not null)
            throw new AdmissionRefusedException(refusal.Code, AdmissionRefusalReason.Operator);

        var now = services.Clock.GetUtcNow();

        foreach (var creation in created)
        {
            var user = creation.User;

            if (user.ID <= 0)
                throw new InvalidOperationException("A created user must be flushed before its security state is recorded.");

            // The upsert hook refuses this first, with the same answer. Nothing is committed: the row was only flushed.
            if (ChangeRequestRefusal(user.AllowDeviceSignIn, user.RequireChangePassword) is { } changeRefusal)
            {
                throw new AdmissionRefusedException(
                    changeRefusal.Code,
                    AdmissionRefusalReason.Invalid,
                    nameof(UserDTO.RequireChangeAtNextLogin));
            }

            if (user.AllowDeviceSignIn && PasswordUseRefusal(services, user.Email, user) is { } deviceRefusal)
                throw new AdmissionRefusedException(deviceRefusal.Code, AdmissionRefusalReason.Invalid, nameof(UserDTO.AllowDeviceSignIn));

            var state = new UserSecurityState { UserID = user.ID };

            RecoveryContact.InitializeLookup(user, state);

            // An address assigned by an administrator is recovery-eligible; a verified import keeps its verified flag.
            if (!string.IsNullOrWhiteSpace(user.Email))
                RecoveryContact.RecordOwnership(user, state, RecoveryEmailProvenance.TrustedAdminAssignment);

            db.Set<UserSecurityState>().Add(state);

            db.Set<AuthenticationAuditEvent>().Add(new()
            {
                UserID = user.ID,
                SecurityVersion = state.SecurityVersion,
                Outcome = "AccountCreated",
                CreatedAt = now,
                ActorUserID = who.UserID,
            });

            // A new account that allows device sign-in records who allowed it, as a later edit of the checkbox does.
            if (user.AllowDeviceSignIn)
            {
                db.Set<AuthenticationAuditEvent>().Add(new()
                {
                    UserID = user.ID,
                    SecurityVersion = state.SecurityVersion,
                    Outcome = "DeviceSignInAllowed",
                    CreatedAt = now,
                    ActorUserID = who.UserID,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static SqlIdentitySecurityStore SharedStore(IdentityAdmissionServices services, ShiftIdentityDbContext db) =>
        services.Store is SqlIdentitySecurityStore store && store.Shares(db)
            ? store
            : throw new InvalidOperationException("The legacy writers and the staged authority must share one identity context.");

    private static AdmissionRefusalReason Reason(AuthenticationFailure code) => code switch
    {
        AuthenticationFailure.DuplicateIdentifier => AdmissionRefusalReason.Duplicate,
        AuthenticationFailure.InvalidRequest => AdmissionRefusalReason.Invalid,
        AuthenticationFailure.Unavailable => AdmissionRefusalReason.Unavailable,
        _ => AdmissionRefusalReason.Stale
    };

    // Compares the tracked row's original values with the database row read under the lock.
    private static async Task<bool> RowUnchangedAsync(ShiftIdentityDbContext db, User user, CancellationToken ct)
    {
        var row = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.ID == user.ID)
            .Select(x => new
            {
                x.Username,
                x.Email,
                x.Phone,
                x.IsActive,
                x.AllowDeviceSignIn,
                x.IsDeleted,
                x.IsProtected,
                x.RequireChangePassword,
                x.EmailVerified,
                x.PhoneVerified,
                x.AccessTree,
                x.PasswordHash,
                x.Salt,
                x.VerificationSASToken,
            })
            .SingleOrDefaultAsync(ct);

        if (row is null)
            return false;

        var original = db.Entry(user).OriginalValues;

        return original.GetValue<string>(nameof(User.Username)) == row.Username &&
            original.GetValue<string?>(nameof(User.Email)) == row.Email &&
            original.GetValue<string?>(nameof(User.Phone)) == row.Phone &&
            original.GetValue<bool>(nameof(User.IsActive)) == row.IsActive &&
            original.GetValue<bool>(nameof(User.AllowDeviceSignIn)) == row.AllowDeviceSignIn &&
            original.GetValue<bool>(nameof(User.IsDeleted)) == row.IsDeleted &&
            original.GetValue<bool>(nameof(User.IsProtected)) == row.IsProtected &&
            original.GetValue<bool>(nameof(User.RequireChangePassword)) == row.RequireChangePassword &&
            original.GetValue<bool>(nameof(User.EmailVerified)) == row.EmailVerified &&
            original.GetValue<bool>(nameof(User.PhoneVerified)) == row.PhoneVerified &&
            original.GetValue<string?>(nameof(User.AccessTree)) == row.AccessTree &&
            original.GetValue<string?>(nameof(User.VerificationSASToken)) == row.VerificationSASToken &&
            (original.GetValue<byte[]>(nameof(User.PasswordHash)) ?? []).AsSpan().SequenceEqual(row.PasswordHash) &&
            (original.GetValue<byte[]>(nameof(User.Salt)) ?? []).AsSpan().SequenceEqual(row.Salt);
    }
}
