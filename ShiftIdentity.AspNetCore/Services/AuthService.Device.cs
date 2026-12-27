using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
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
    /// <summary>The screen's poll. The route's filter says every refusal with its OAuth error code.</summary>
    internal static async Task<AuthOutcome> PollDeviceAuthorizationAsync(IdentityAdmissionServices services, string deviceCode,
        string address, Func<Data.Entities.User, Task<bool>> canSignIn, CancellationToken ct)
    {
        var flow = new IdentityDeviceSignInFlow(services, canSignIn);

        try
        {
            var status = await flow.PollAsync(deviceCode, address, ct);

            return status switch
            {
                AuthDeviceSignInStatus.Done => flow.Answer!,
                AuthDeviceSignInStatus.Refused => flow.Answer!,
                AuthDeviceSignInStatus.Pending => Refuse(AuthenticationFailure.AuthorizationPending),
                AuthDeviceSignInStatus.SlowDown => Refuse(AuthenticationFailure.SlowDown),
                AuthDeviceSignInStatus.Denied => Refuse(AuthenticationFailure.AccessDenied),
                AuthDeviceSignInStatus.Expired => Refuse(AuthenticationFailure.ExpiredToken),
                _ => IdentityDeviceSignInFlow.RefusalOf(status),
            };
        }
        // A conflict or an unavailable store is temporary: the screen keeps its code and polls again.
        catch (Exception error) when (error is IdentitySecurityConflictException or IdentitySecurityUnavailableException
            or CryptographicException or OperationCanceledException)
        {
            return Refuse(AuthenticationFailure.Unavailable);
        }
    }

    /// <summary>
    /// Signs the device that shows the code in as the account whose username and password are typed on the phone. The
    /// phone itself never signs in. The password is checked as the login checks it: a wrong one counts against the
    /// account, and an account out of attempts is refused. Only after a correct password is the account asked whether
    /// it allows device sign-in, so the answer never tells a stranger which accounts do. An account that owes a step
    /// (a password change, a recovery, a verified email) must sign in normally first; it is never asked for MFA here.
    /// The lock order is the account, then the row, as for the issue. It answers a
    /// <see cref="DeviceApproved"/>, a step that is owed, or a refusal.
    /// </summary>
    internal static async Task<AuthOutcome> ApproveDeviceAuthorizationAsync(IdentityAdmissionServices services, string userCode,
        string username, string password, string address, Func<Data.Entities.User, Task<bool>> canApprove,
        CancellationToken ct)
    {
        var startedAt = services.Clock.GetUtcNow();
        var devices = new IdentityDeviceSignInFlow(services);
        var found = await devices.FindAsync(userCode, address, ct);

        if (found.Row is not { ID: var deviceID })
            return IdentityDeviceSignInFlow.RefusalOf(found.Status);

        // The password is checked as the login checks it. What follows runs in the same admission, after a right one.
        var flow = new IdentityDevicePasswordFlow(services, startedAt, deviceID, async (unit, provenAt, now) =>
        {
            // A device signs in with the account's password, which an account held to a trusted tenant does not use.
            var notAllowed = SignInMethodRefusal(services, unit.User, null, null) ??
                (unit.User.AllowDeviceSignIn ? null : Refuse(AuthenticationFailure.DeviceSignInNotAllowed));

            if (notAllowed is not null)
            {
                unit.Audit("DeviceSignInRefused", now, deviceID);

                return notAllowed;
            }

            if (!await canApprove(unit.User))
                return Refuse(AuthenticationFailure.AccountUnavailable);

            // The device's session must be able to renew, so the account may owe nothing.
            if (LocalStep(unit, false) is { } step)
                return Restricted(step, now);

            var approved = found;

            if (await devices.ApproveAsync(found, unit, provenAt, now, x => approved = x, ct) is { } refusal)
                return refusal;

            services.ProofBudget.Clear(unit.Security);

            unit.Audit("DeviceApproved", now, deviceID);

            return new DeviceApproved(approved, unit.User);
        });

        return await flow.RunAsync(username, password, address, ct);
    }

    /// <summary>A device that has its user now. It stays inside the host, which answers what the phone shows.</summary>
    internal sealed record DeviceApproved(AuthDeviceSignInLookup<DeviceAuthorization> Device, Data.Entities.User User) : AuthOutcome;

    /// <summary>A refusal on the device token route, with the OAuth error code that tells the screen what to do next.</summary>
    internal static AuthenticationRefused DeviceRefusal(AuthenticationFailure code) =>
        new(code, Error: DeviceTokenErrors.Of((AuthFailureCode)code));
}
