using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// Signed-in devices: an account's own list and sign-outs, an administrator's for a user, and logging out by refresh
/// token. Every change runs in an admission, under the user's lock, and is audited. Devices are stored only while refresh
/// tokens are rotated: with rotation off the list is empty and a sign-out has no device to end, while an administrator's
/// sign-out everywhere still ends every device through the security version.
/// </summary>
internal static partial class AccountSecurityService
{
    /// <summary>
    /// The signed-in account's devices, or, with <paramref name="userKey"/>, a user's for an operator who can read users.
    /// </summary>
    internal static Task<AuthOutcome> ReadDevicesAsync(IdentityAdmissionServices services, string? authorization,
        string? userKey, CancellationToken ct) => AtBoundary(async () =>
    {
        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var target = userKey is null ? signedIn.Proof.UserID : UserFromKey(services, userKey);

        if (target <= 0)
            return Refuse(AuthenticationFailure.InvalidRequest);

        var self = target == signedIn.Proof.UserID;

        var refusal = await services.Store.AdmitAdminAsync<AuthenticationRefused?>(signedIn.Proof.UserID, target, services.Client,
            (actor, _) => Task.FromResult(self
                ? SignedInRefusal(services, actor, signedIn)
                : ActorRefusal(services, actor, signedIn, permissions => permissions.CanRead(ShiftIdentityActions.Users), requireRecent: false)),
            ct);

        if (refusal is not null)
            return refusal;

        if (!services.Options.RotateRefreshTokens)
            return new SignedInDevicesRead([]);

        var sessions = await services.Sessions.ListAsync(target, ct);
        var apps = await services.Store.ReadAppNamesAsync(sessions.Select(x => x.ClientID).Distinct().ToList(), ct);
        var current = self ? signedIn.SessionID : null;

        return new SignedInDevicesRead(sessions
            .Select(x => DeviceView(services, x, apps, current))
            .ToList());
    });

    /// <summary>Signs out one of the signed-in account's own devices: another one, or the one asking.</summary>
    internal static Task<AuthOutcome> SignOutDeviceAsync(IdentityAdmissionServices services, string? authorization,
        SignOutDeviceRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, async unit =>
        {
            if (SignedInRefusal(services, unit, signedIn) is { } refusal)
                return refusal;

            if (!services.Options.RotateRefreshTokens)
                return new DevicesSignedOut(0);

            var reason = request.SessionID == signedIn.SessionID
                ? SessionRevokeReason.SignedOut
                : SessionRevokeReason.SignedOutByAccount;

            var ended = await services.Sessions.RevokeAsync(unit.User.ID, request.SessionID, reason, ct);

            if (ended)
                unit.Audit("DeviceSignedOut", services.Clock.GetUtcNow());

            return new DevicesSignedOut(ended ? 1 : 0);
        }, ct);
    });

    /// <summary>
    /// Signs out every other device of the signed-in account and refreshes the device asking. It sends its refresh token
    /// too, of the same session as its access token: with an access token alone, a thief could keep taking new sessions
    /// from here. The refresh token it sent follows the rules of any refresh. A token that does not match, or has
    /// expired, ends nothing.
    /// </summary>
    internal static Task<AuthOutcome> SignOutOtherDevicesAsync(IdentityAdmissionServices services, string? authorization,
        SignOutOtherDevicesRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (!services.Options.RotateRefreshTokens)
            return await services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, unit =>
                Task.FromResult(SignedInRefusal(services, unit, signedIn) ?? (AuthOutcome)new DevicesSignedOut(0)), ct);

        // An access token from before sessions, or from a time with rotation off, names no device to keep.
        if (signedIn.SessionID is not { } current)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var credential = services.Tokens.ReadRefresh(request.RefreshToken);

        var sameSession = credential is not null
            && credential.Proof.UserID == signedIn.Proof.UserID
            && credential.SessionID == current
            && credential.ExpiresAt > services.Clock.GetUtcNow();

        if (!sameSession)
            return Refuse(AuthenticationFailure.InvalidGrant);

        return await services.Store.AdmitAsync<AuthOutcome>(signedIn.Proof.UserID, null, services.Client, async unit =>
        {
            if (SignedInRefusal(services, unit, signedIn) is { } refusal)
                return refusal;

            return await new AdmissionSessions(services, unit, services.Clock.GetUtcNow())
                .SignOutOthersAsync(current, credential!.TokenID!, ct);
        }, ct);
    });

    /// <summary>An administrator signs out one device of a user (the user-edit right).</summary>
    internal static Task<AuthOutcome> AdminSignOutDeviceAsync(IdentityAdmissionServices services, string? authorization,
        AdminSignOutDeviceRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request) || request.UserID <= 0)
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        // An administrator's own devices are signed out on the account's own routes.
        if (signedIn.Proof.UserID == request.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        return await services.Store.AdmitAdminAsync<AuthOutcome>(signedIn.Proof.UserID, request.UserID, services.Client, async (actor, unit) =>
        {
            if (ActorRefusal(services, actor, signedIn, CanEditUsers, requireRecent: false) is { } refusal)
                return refusal;

            if (!services.Options.RotateRefreshTokens)
                return new DevicesSignedOut(0);

            var ended = await services.Sessions.RevokeAsync(unit.User.ID, request.SessionID, SessionRevokeReason.Administrator, ct);

            if (ended)
                unit.Audit("DeviceSignedOutByAdministrator", services.Clock.GetUtcNow(), actorUserID: actor.User.ID);

            return new DevicesSignedOut(ended ? 1 : 0);
        }, ct);
    });

    /// <summary>
    /// An administrator signs a user out everywhere (the user-edit right): the security version is raised, so no refresh
    /// token issued before refreshes and no access token works past its expiry, and the stored devices are removed. The
    /// count is of the stored devices: none with rotation off.
    /// </summary>
    internal static Task<AuthOutcome> AdminSignOutEverywhereAsync(IdentityAdmissionServices services, string? authorization,
        AdminSignOutEverywhereRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request) || request.UserID <= 0)
            return Refuse(AuthenticationFailure.InvalidRequest);

        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (signedIn.Proof.UserID == request.UserID)
            return Refuse(AuthenticationFailure.ClientDenied);

        return await services.Store.AdmitAdminAsync<AuthOutcome>(signedIn.Proof.UserID, request.UserID, services.Client, async (actor, unit) =>
        {
            if (ActorRefusal(services, actor, signedIn, CanEditUsers, requireRecent: false) is { } refusal)
                return refusal;

            Bump(unit);

            var count = services.Options.RotateRefreshTokens
                ? await services.Sessions.RevokeAllAsync(unit.User.ID, SessionRevokeReason.SignedOutEverywhere, ct)
                : 0;

            unit.Audit("SignedOutEverywhere", services.Clock.GetUtcNow(), actorUserID: actor.User.ID);

            services.Observe?.Invoke("AdminAccountMutation");

            return new DevicesSignedOut(count);
        }, ct);
    });

    /// <summary>
    /// Logs out the device that holds the refresh token. It needs no access token, so a device whose access token expired
    /// still logs out. With rotation on, a token that names a session ends it; a token without one (issued before rotation
    /// was turned on, or while it was off) is recorded as used, so it can no longer start a session, and the session it
    /// started, if any, ends. With rotation off nothing is stored, and there is nothing to end.
    /// </summary>
    internal static Task<AuthOutcome> LogOutAsync(IdentityAdmissionServices services, LogOutRequest request,
        CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        if (!services.Options.RotateRefreshTokens || services.Tokens.ReadRefresh(request.RefreshToken) is not { } credential)
            return new DevicesSignedOut(0);

        if (credential.SessionID is not null)
            return await LogOutSessionAsync(services, credential, ct);

        return await services.Store.AdmitAsync<AuthOutcome>(credential.Proof.UserID, null, services.Client, async unit =>
        {
            var now = services.Clock.GetUtcNow();
            var digest = AuthService.UsedTokenDigest(services, request.RefreshToken);
            var used = await services.Store.FindUsedRefreshTokenAsync(digest, ct);

            if (used is null)
            {
                // An expired token can no longer start a session: nothing to record.
                if (credential.ExpiresAt > now)
                {
                    services.Store.AddUsedRefreshToken(new UsedRefreshToken
                    {
                        UserID = unit.User.ID,
                        TokenDigest = digest,
                        UsedAt = now,
                        ExpiresAt = credential.ExpiresAt,
                    });
                }

                return new DevicesSignedOut(0);
            }

            if (used.UserID != unit.User.ID || used.SessionID is not { } sessionID)
                return new DevicesSignedOut(0);

            var ended = await services.Sessions.RevokeAsync(unit.User.ID, sessionID, SessionRevokeReason.SignedOut, ct);

            if (ended)
                unit.Audit("SignedOut", now);

            return new DevicesSignedOut(ended ? 1 : 0);
        }, ct);
    });

    // Logging out with a refresh token that names its session: the session ends when the token is its current one or
    // the one it replaced.
    private static async Task<AuthOutcome> LogOutSessionAsync(IdentityAdmissionServices services, SignedInContext credential,
        CancellationToken ct)
    {
        var session = await services.Sessions.FindAsync(credential.Proof.UserID, credential.SessionID!.Value, ct);

        if (session is null)
            return new DevicesSignedOut(0);

        return await services.Store.AdmitAsync<AuthOutcome>(session.AccountID, null, services.Client, async unit =>
        {
            var ended = await services.Sessions.SignOutAsync(session.AccountID, session.ID, credential.TokenID!, ct);

            if (ended)
                unit.Audit("SignedOut", services.Clock.GetUtcNow());

            return new DevicesSignedOut(ended ? 1 : 0);
        }, ct);
    }

    private static bool CanEditUsers(ShiftSoftware.TypeAuth.Core.TypeAuthContext permissions) =>
        permissions.CanWrite(ShiftIdentityActions.Users);

    private static long UserFromKey(IdentityAdmissionServices services, string userKey)
    {
        try
        {
            return services.HashIds.Decode<Core.DTOs.User.UserDTO>(userKey);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            return 0;
        }
    }

    private static SignedInDeviceView DeviceView(IdentityAdmissionServices services, UserSession session,
        IReadOnlyDictionary<string, string> apps, long? current)
    {
        var (browser, operatingSystem) = UserAgentReader.Read(session.UserAgent);

        return new SignedInDeviceView(
            session.ID,
            AppName(services, session.ClientID, apps),
            session.Provider,
            browser,
            operatingSystem,
            session.SignedInAt,
            session.LastSeenAt,
            session.ID == current);
    }

    // A screen signed in with a code is named as the host named its client; an app by its display name.
    private static string AppName(IdentityAdmissionServices services, string clientID, IReadOnlyDictionary<string, string> apps)
    {
        if (services.Device?.Clients.TryGetValue(clientID, out var screen) == true)
            return screen;

        return apps.TryGetValue(clientID, out var app) ? app : clientID;
    }
}
