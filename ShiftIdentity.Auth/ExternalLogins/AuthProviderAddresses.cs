using Microsoft.AspNetCore.Http;

namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>
/// The addresses of a sign-in by redirect, the same on every host: the provider's name in them, where the provider sends the
/// browser back to, and what the app's page finds in its own address after that.
/// </summary>
public static class AuthProviderAddresses
{
    /// <summary>The provider's name in a route and in the fragment of the app's page.</summary>
    public static string NameOf(AuthProvider provider) => provider switch
    {
        AuthProvider.Microsoft => "microsoft",
        AuthProvider.Google => "google",
        _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown sign-in provider."),
    };

    /// <summary>The provider of a name in a route; null when it is none.</summary>
    public static AuthProvider? Find(string? name) => name switch
    {
        "microsoft" => AuthProvider.Microsoft,
        "google" => AuthProvider.Google,
        _ => null,
    };

    /// <summary>
    /// This host's own address of <paramref name="path"/>, as the request reached it. It is HTTPS except on a loopback host: behind
    /// a proxy the request itself often is not, and a provider takes nothing else.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="path">The path under the host's own base, with its slash.</param>
    public static string CallbackOf(HttpRequest request, string path)
    {
        var host = request.Host.Host;
        var scheme = host is "localhost" or "127.0.0.1" or "[::1]" ? request.Scheme : "https";

        var port = request.Host.Port is { } value && !(scheme == "https" && value == 443) && !(scheme == "http" && value == 80)
            ? ":" + value
            : "";

        return $"{scheme}://{host}{port}{request.PathBase}{path}";
    }

    /// <summary>
    /// The app's page with the handle that completes the sign-in. It is in the fragment, which never reaches a server or a referrer.
    /// </summary>
    public static string WithHandle(string page, AuthProvider provider, string handle) =>
        $"{page}#{NameOf(provider)}={Uri.EscapeDataString(handle)}";

    /// <summary>The app's page with why there is no handle.</summary>
    public static string WithFailure(string page, AuthProvider provider, string failure) =>
        $"{page}#{NameOf(provider)}-error={failure}";
}
