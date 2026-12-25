using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// Signed-in devices: an administrator's list and sign-outs for a user, and what the account's own list reads. The account's
/// own sign-outs are the ready-made endpoints over <see cref="IdentityDevicesFlow"/> and <see cref="IdentitySignOutFlow"/>.
/// Every change runs in an admission, under the user's lock, and is audited. Devices are stored only while refresh tokens are
/// rotated: with rotation off the list is empty and a sign-out has no device to end, while an administrator's sign-out
/// everywhere still ends every device through the security version.
/// </summary>
internal static partial class AccountSecurityService
{
    /// <summary>The devices of a user, for an operator who can read users.</summary>
    internal static Task<AuthOutcome> ReadDevicesAsync(IdentityAdmissionServices services, string? authorization,
        string userKey, CancellationToken ct) => AtBoundary(async () =>
    {
        var signedIn = ReadSignedIn(services, authorization);

        if (signedIn is null || signedIn.Proof.External)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var target = UserFromKey(services, userKey);

        if (target <= 0)
            return Refuse(AuthenticationFailure.InvalidRequest);

        var read = await DevicesOfAsync(services, signedIn, target, ct);

        if (read.Refusal is { } refusal)
            return refusal;

        var current = target == signedIn.Proof.UserID ? signedIn.SessionID : null;

        return new SignedInDevicesRead(read.Devices
            .Select(x => DeviceView(services, x, read.Apps, current))
            .ToList());
    });

    /// <summary>
    /// The devices of the signed-in account itself, or of another user when the account can read users, with the names of the
    /// apps they signed in to.
    /// </summary>
    internal static async Task<DevicesRead> DevicesOfAsync(IdentityAdmissionServices services, SignedInContext signedIn, long target,
        CancellationToken ct)
    {
        var self = target == signedIn.Proof.UserID;

        var refusal = await services.Store.AdmitAdminAsync<AuthenticationRefused?>(signedIn.Proof.UserID, target, services.Client,
            (actor, _) => Task.FromResult(self
                ? SignedInRefusal(services, actor, signedIn)
                : ActorRefusal(services, actor, signedIn, permissions => permissions.CanRead(ShiftIdentityActions.Users), requireRecent: false)),
            ct);

        var none = new Dictionary<string, string>();

        if (refusal is not null || !services.Options.RotateRefreshTokens)
            return new(refusal, [], none);

        var sessions = await services.Sessions.ListAsync(target, ct);
        var apps = await services.Store.ReadAppNamesAsync(sessions.Select(x => x.ClientID).Distinct().ToList(), ct);

        return new(null, sessions, apps);
    }

    internal sealed record DevicesRead(
        AuthenticationRefused? Refusal,
        IReadOnlyList<UserSession> Devices,
        IReadOnlyDictionary<string, string> Apps);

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
        var device = DescribeDevice(services, session, apps);

        return new SignedInDeviceView(
            session.ID,
            device.App,
            session.Provider,
            device.Browser,
            device.OperatingSystem,
            session.SignedInAt,
            session.LastSeenAt,
            session.ID == current);
    }

    /// <summary>What the list says of a device: its app, and the browser and system its User-Agent names.</summary>
    internal static (string App, string? Browser, string? OperatingSystem) DescribeDevice(IdentityAdmissionServices services,
        UserSession session, IReadOnlyDictionary<string, string> apps)
    {
        var (browser, operatingSystem) = UserAgentReader.Read(session.UserAgent);

        return (AppName(services, session.ClientID, apps), browser, operatingSystem);
    }

    // A screen signed in with a code is named as the host named its client; an app by its display name.
    private static string AppName(IdentityAdmissionServices services, string clientID, IReadOnlyDictionary<string, string> apps)
    {
        if (services.Device?.Clients.TryGetValue(clientID, out var screen) == true)
            return screen;

        return apps.TryGetValue(clientID, out var app) ? app : clientID;
    }
}
