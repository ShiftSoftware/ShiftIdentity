using System.Net.Http.Json;
using System.Text.Json;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public sealed partial class AuthenticationFlow
{
    /// <summary>
    /// The sign-in providers the host turned on. Best effort: whatever goes wrong reading them (an older API without the
    /// route included), the login screen shows no provider and password sign-in is unaffected.
    /// </summary>
    public async Task<SignInProviders> ReadProvidersAsync()
    {
        try { return await http.GetFromJsonAsync<SignInProviders>("api/identity/v2/providers") ?? new(false); }
        catch (Exception) { return new(false); }
    }

    /// <summary>
    /// The provider accounts that can sign in to the signed-in account, or to <paramref name="userKey"/>'s for an
    /// operator. A read only; it changes no pending operation and never touches stored credentials.
    /// </summary>
    public async Task<AuthOutcome> ReadProviderLinksAsync(string access, string? userKey = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/identity/v2/providers/links" +
                (userKey is null ? "" : "/" + Uri.EscapeDataString(userKey)));
            request.Headers.Authorization = new("Bearer", access);
            using var response = await http.SendAsync(request);
            var result = await response.Content.ReadFromJsonAsync<AuthOutcome>();
            return response.IsSuccessStatusCode && result is ProviderLinksRead links ? links
                : result as AuthenticationRefused ?? new AuthenticationRefused(AuthenticationFailure.InvalidGrant);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException)
        { return new AuthenticationRefused(AuthenticationFailure.Unavailable); }
    }

    // The only place each provider's sign-in may send the browser.
    private static string AuthorizeOrigin(SignInProvider provider) => provider switch
    {
        SignInProvider.Microsoft => "https://login.microsoftonline.com/",
        SignInProvider.Google => "https://accounts.google.com/",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };
}
