using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public sealed partial class AuthenticationFlow
{
    // Signed-in devices. The Identity host maps these routes only while it rotates refresh tokens, when devices are
    // stored; without them every call answers Unavailable and the screens show nothing about devices. Only then does an
    // access token name its device's session (sid), so the list is not asked for without one: the answer would be a 404,
    // which browsers log on every page load. After the host changes the setting, this follows at the next refresh.

    /// <summary>
    /// The devices the signed-in account is signed in on, or <paramref name="userKey"/>'s for an operator who can read
    /// users. <see cref="SignedInDevicesRead"/>, or a refusal: <see cref="AuthenticationFailure.Unavailable"/> also when
    /// the host keeps no device list.
    /// </summary>
    public async Task<AuthOutcome> ReadDevicesAsync(string access, string? userKey = null)
    {
        if (!NamesSession(access)) return new AuthenticationRefused(AuthenticationFailure.Unavailable);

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

    private static bool NamesSession(string access)
    {
        try { return new JsonWebToken(access).TryGetPayloadValue<string>("sid", out var session) && !string.IsNullOrEmpty(session); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Signs out one of the signed-in account's own devices. <see cref="DevicesSignedOut"/> on success.</summary>
    public Task<AuthOutcome> SignOutDeviceAsync(string access, long sessionID) =>
        SecurityRequestAsync("sessions/sign-out", new SignOutDeviceRequest(sessionID), result => result is DevicesSignedOut, access);

    /// <summary>
    /// Signs out every other device of the signed-in account. The host needs this device's refresh token too, of the same
    /// stored session as the access token. This device gets new tokens, which replace the stored ones; the answer is
    /// <see cref="SessionIssued"/>. When another tab logged out, signed in or renewed the session meanwhile, what it left
    /// stored stays.
    /// </summary>
    public async Task<AuthOutcome> SignOutOtherDevicesAsync(string access, string refreshToken)
    {
        var sent = await store.ReadCheckpointAsync() with { Access = access, Refresh = refreshToken };

        return await SendAsync(() =>
        {
            var request = Request("sessions/sign-out-others", new SignOutOtherDevicesRequest(refreshToken));
            request.Headers.Authorization = new("Bearer", access);
            return request;
        }, replaces: sent);
    }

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
