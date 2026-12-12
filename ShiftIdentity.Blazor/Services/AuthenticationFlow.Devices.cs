using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public sealed partial class AuthenticationFlow
{
    // Signed-in devices. The Identity host maps these routes only while it rotates refresh tokens, when devices are
    // stored; without them every call answers Unavailable and the screens show nothing about devices.

    /// <summary>
    /// The devices the signed-in account is signed in on, or <paramref name="userKey"/>'s for an operator who can read
    /// users. <see cref="SignedInDevicesRead"/>, or a refusal: <see cref="AuthenticationFailure.Unavailable"/> also when
    /// the host keeps no device list.
    /// </summary>
    public async Task<AuthOutcome> ReadDevicesAsync(string access, string? userKey = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/identity/v2/sessions" +
                (userKey is null ? "" : "/" + Uri.EscapeDataString(userKey)));
            request.Headers.Authorization = new("Bearer", access);
            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound) return new AuthenticationRefused(AuthenticationFailure.Unavailable);
            var result = await response.Content.ReadFromJsonAsync<AuthOutcome>();
            return response.IsSuccessStatusCode && result is SignedInDevicesRead devices ? devices
                : result as AuthenticationRefused ?? new AuthenticationRefused(AuthenticationFailure.InvalidGrant);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException)
        { return new AuthenticationRefused(AuthenticationFailure.Unavailable); }
    }

    /// <summary>Signs out one of the signed-in account's own devices. <see cref="DevicesSignedOut"/> on success.</summary>
    public Task<AuthOutcome> SignOutDeviceAsync(string access, long sessionID) =>
        SecurityRequestAsync("sessions/sign-out", new SignOutDeviceRequest(sessionID), result => result is DevicesSignedOut, access);

    /// <summary>
    /// Signs out every other device of the signed-in account. This device gets a new session, which is stored as a
    /// sign-in's is; the answer is <see cref="SessionIssued"/>.
    /// </summary>
    public Task<AuthOutcome> SignOutOtherDevicesAsync(string access) => SendAsync(() =>
    {
        var request = Request("sessions/sign-out-others", new { });
        request.Headers.Authorization = new("Bearer", access);
        return request;
    });

    /// <summary>An administrator signs out one device of the user with this encoded key. <see cref="DevicesSignedOut"/> on success.</summary>
    public Task<AuthOutcome> SignOutUserDeviceAsync(string access, string userKey, long sessionID) =>
        SecurityRequestAsync("admin/sessions/sign-out", new AdminSignOutDeviceRequest(0, sessionID, userKey), result => result is DevicesSignedOut, access);

    /// <summary>
    /// An administrator signs the user with this encoded key out everywhere: every device ends, and no token issued
    /// before works past its expiry. <see cref="DevicesSignedOut"/> on success.
    /// </summary>
    public Task<AuthOutcome> SignOutUserEverywhereAsync(string access, string userKey) =>
        SecurityRequestAsync("admin/sessions/sign-out-everywhere", new AdminSignOutEverywhereRequest(0, userKey), result => result is DevicesSignedOut, access);
}
