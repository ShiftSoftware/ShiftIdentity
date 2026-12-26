using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// Device sign-in (the OAuth 2.0 Device Authorization Grant, RFC 8628) for devices that have only a remote control: the shared
/// <see cref="IdentityDeviceSignInFlow"/>, with the authority's requests and answers. A person opens the code on a phone, sees
/// which device asks and which code it shows, and types the username and password of the account the device should use, or
/// denies it. The phone never signs in. Only an account that allows device sign-in can be used. The device receives an
/// ordinary session of that account, bound to this host's own client, which renews through v2/refresh.
/// </summary>
public partial class AuthService
{
    internal static Task<AuthOutcome> StartDeviceAuthorizationAsync(IdentityAdmissionServices services,
        StartDeviceAuthorizationRequest request, string address, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var start = await new IdentityDeviceSignInFlow(services).StartAsync(request.ClientId, address, ct);

        if (start.Status != AuthDeviceSignInStatus.Done)
            return IdentityDeviceSignInFlow.RefusalOf(start.Status);

        var device = services.Device!;

        return new DeviceAuthorizationStarted(
            start.DeviceCode,
            start.UserCode,
            device.VerificationUri,
            device.VerificationUri + "?code=" + start.UserCode,
            device.LifetimeSeconds,
            device.IntervalSeconds);
    });

    /// <summary>The screen's poll. Every refusal carries its OAuth error code.</summary>
    internal static async Task<AuthOutcome> PollDeviceAuthorizationAsync(IdentityAdmissionServices services,
        DeviceTokenRequest request, string address, CancellationToken ct)
    {
        if (!Valid(request))
            return DeviceRefusal(AuthenticationFailure.InvalidRequest);

        var flow = new IdentityDeviceSignInFlow(services);

        try
        {
            var status = await flow.PollAsync(request.DeviceCode, address, ct);

            return status switch
            {
                AuthDeviceSignInStatus.Done => flow.Answer!,
                AuthDeviceSignInStatus.Refused => DeviceRefusal(((AuthenticationRefused)flow.Answer!).Code),
                AuthDeviceSignInStatus.Pending => DeviceRefusal(AuthenticationFailure.AuthorizationPending),
                AuthDeviceSignInStatus.SlowDown => DeviceRefusal(AuthenticationFailure.SlowDown),
                AuthDeviceSignInStatus.Denied => DeviceRefusal(AuthenticationFailure.AccessDenied),
                AuthDeviceSignInStatus.Expired => DeviceRefusal(AuthenticationFailure.ExpiredToken),
                _ => DeviceRefusal(IdentityDeviceSignInFlow.RefusalOf(status).Code),
            };
        }
        // A conflict or an unavailable store is temporary: the screen keeps its code and polls again.
        catch (Exception error) when (error is IdentitySecurityConflictException or IdentitySecurityUnavailableException
            or CryptographicException or OperationCanceledException)
        {
            return DeviceRefusal(AuthenticationFailure.Unavailable);
        }
    }

    /// <summary>What the phone shows about a code before anything is typed. It needs no sign-in and involves no account.</summary>
    internal static Task<AuthOutcome> ReadDeviceAuthorizationAsync(IdentityAdmissionServices services, string? userCode,
        string address, CancellationToken ct) => AtBoundary(async () =>
        ViewOf(await new IdentityDeviceSignInFlow(services).LookUpAsync(userCode, address, ct)));

    /// <summary>
    /// Refuses the code a device shows. It needs no sign-in: anyone who can see the code may deny it, and the device then asks
    /// for a new one.
    /// </summary>
    internal static Task<AuthOutcome> DenyDeviceAuthorizationAsync(IdentityAdmissionServices services,
        DeviceUserCodeRequest request, string address, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        return ViewOf(await new IdentityDeviceSignInFlow(services).DenyAsync(request.UserCode, address, ct));
    });

    /// <summary>
    /// Signs the device that shows the code in as the account whose username and password are typed on the phone. The
    /// phone itself never signs in. The password is checked as the login checks it: a wrong one counts against the
    /// account, and an account out of attempts is refused. Only after a correct password is the account asked whether
    /// it allows device sign-in, so the answer never tells a stranger which accounts do. An account that owes a step
    /// (a password change, a recovery, a verified email) must sign in normally first; it is never asked for MFA here.
    /// The lock order is the account, then the row, as for the issue.
    /// </summary>
    internal static Task<AuthOutcome> ApproveDeviceAuthorizationAsync(IdentityAdmissionServices services,
        ApproveDeviceRequest request, string address, CancellationToken ct) => AtBoundary(async () =>
    {
        var startedAt = services.Clock.GetUtcNow();

        if (request is null)
            return Refuse(AuthenticationFailure.InvalidRequest);

        request = request with { Username = request.Username?.Trim()! };

        if (!Valid(request))
            return Refuse(AuthenticationFailure.InvalidRequest);

        var devices = new IdentityDeviceSignInFlow(services);
        var found = await devices.FindAsync(request.UserCode, address, ct);

        if (found.Row is not { ID: var deviceID })
            return IdentityDeviceSignInFlow.RefusalOf(found.Status);

        // The password is checked as the login checks it. What follows runs in the same admission, after a right one.
        var password = new IdentityDevicePasswordFlow(services, startedAt, deviceID, async (unit, provenAt, now) =>
        {
            // A device signs in with the account's password, which an account held to a trusted tenant does not use.
            var notAllowed = SignInMethodRefusal(services, unit.User, null, null) ??
                (unit.User.AllowDeviceSignIn ? null : Refuse(AuthenticationFailure.DeviceSignInNotAllowed));

            if (notAllowed is not null)
            {
                unit.Audit("DeviceSignInRefused", now, deviceID);

                return notAllowed;
            }

            // The device's session must be able to renew, so the account may owe nothing.
            if (LocalStep(unit, false) is { } step)
                return Restricted(step, now);

            var approved = found;

            if (await devices.ApproveAsync(found, unit, provenAt, now, x => approved = x, ct) is { } refusal)
                return refusal;

            services.ProofBudget.Clear(unit.Security);

            unit.Audit("DeviceApproved", now, deviceID);

            return ViewOf(approved, unit.User.FullName);
        });

        return await password.RunAsync(request.Username, request.Password, ct);
    });

    // The account's name is shown to the one who approved, and to nobody who only has the code.
    private static AuthOutcome ViewOf(AuthDeviceSignInLookup<DeviceAuthorization> found, string? accountName = null) =>
        found.Row is { } row
            ? new DeviceAuthorizationView(found.UserCode, found.ClientName, accountName, row.State, row.CreatedAt, row.ExpiresAt)
            : IdentityDeviceSignInFlow.RefusalOf(found.Status);

    /// <summary>A refusal on the device token route, with the OAuth error code that tells the screen what to do next.</summary>
    internal static AuthenticationRefused DeviceRefusal(AuthenticationFailure code) => new(code, Error: code switch
    {
        AuthenticationFailure.AuthorizationPending => "authorization_pending",
        AuthenticationFailure.SlowDown or AuthenticationFailure.AttemptsExhausted => "slow_down",
        AuthenticationFailure.ExpiredToken => "expired_token",
        AuthenticationFailure.InvalidRequest => "invalid_request",
        AuthenticationFailure.InvalidGrant => "invalid_grant",
        AuthenticationFailure.Unavailable => "temporarily_unavailable",
        // Denied, or the account can no longer sign the device in (inactive, deleted, changed, no longer allowed, client removed).
        _ => "access_denied"
    });
}
