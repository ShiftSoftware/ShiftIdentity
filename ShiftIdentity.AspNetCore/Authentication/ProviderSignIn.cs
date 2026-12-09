using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// One sign-in provider for one host: its OAuth client, where the browser goes and where it comes back. The protocol
/// (authorize URLs, redeeming the code, validating the ID token) is ShiftIdentity.Auth's; this class adds the
/// identity's routes and screens. Which Shift account a provider identity reaches is decided by admission, never here.
/// </summary>
internal abstract class ProviderSignIn(SignInProvider provider, string clientId, string? redirectUri, bool requireShiftMfa,
    string? frontEndUrl, IProviderTokenClient tokens)
{
    public SignInProvider Provider { get; } = provider;
    /// <summary>The provider's name in its routes, its return fragment and the session's route claim.</summary>
    public string Name { get; } = RouteName(provider);
    public string ClientId { get; } = clientId.Trim();
    public bool RequireShiftMfa { get; } = requireShiftMfa;
    public IProviderTokenClient Tokens { get; } = tokens;

    /// <summary>The configured callback, or this API's as the request reached it: HTTPS except on a loopback host.</summary>
    public string CallbackUri(HttpRequest request)
    {
        if (!string.IsNullOrWhiteSpace(redirectUri)) return redirectUri.Trim();
        var host = request.Host.Host;
        var loopback = host is "localhost" or "127.0.0.1" or "[::1]";
        var scheme = loopback ? request.Scheme : "https";
        var port = request.Host.Port is { } value && !(scheme == "https" && value == 443) && !(scheme == "http" && value == 80) ? ":" + value : "";
        return $"{scheme}://{host}{port}{request.PathBase}/api/identity/v2/providers/{Name}/callback";
    }

    public abstract string AuthorizeUrl(string state, string nonce, string codeChallenge, string redirectUri);

    /// <summary>
    /// The authorize URL for an administrator confirmation: the provider must authenticate the person again rather than
    /// reuse its own session, pointed at the account's email (and, for Microsoft, its domain).
    /// </summary>
    public abstract string ConfirmationUrl(string state, string nonce, string codeChallenge, string redirectUri, string? loginHint, string? domainHint);

    /// <summary>
    /// The page an administrator confirmation's popup returns to: it tells the dashboard that opened it how the provider
    /// sign-in went (<c>#result=ok</c> or <c>#error=</c> and the failure, then <c>&amp;provider=</c> and its name for the
    /// page's text) and closes. It carries no credential.
    /// </summary>
    public string ConfirmationReturnUrl(AuthenticationFailure? failure) =>
        (string.IsNullOrWhiteSpace(frontEndUrl) ? "" : frontEndUrl.Trim().TrimEnd('/')) +
        "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/provider-confirmation.html#" +
        (failure is null ? "result=ok" : "error=" + failure) + "&provider=" + Name;

    /// <summary>
    /// The login screen, or the app page the sign-in started from, that the browser returns to: a handle to complete with,
    /// or why there is none. Both travel in the fragment.
    /// </summary>
    public string ReturnUrl(string? handle, AuthenticationFailure? failure, string? callbackUrl = null)
    {
        var login = callbackUrl ?? (string.IsNullOrWhiteSpace(frontEndUrl) ? "" : frontEndUrl.Trim().TrimEnd('/')) + "/" + Core.Constants.IdentityRoutePreifix + "/login";
        return handle is not null
            ? login + "#" + Name + "=" + Uri.EscapeDataString(handle)
            : login + "#" + Name + "-error=" + (failure ?? AuthenticationFailure.InvalidGrant);
    }

    internal static string RouteName(SignInProvider provider) => provider switch
    {
        SignInProvider.Microsoft => "microsoft",
        SignInProvider.Google => "google",
        _ => throw new InvalidOperationException("Unknown sign-in provider.")
    };

    internal static SignInProvider? FromRouteName(string? name) => name switch
    {
        "microsoft" => SignInProvider.Microsoft,
        "google" => SignInProvider.Google,
        _ => null
    };
}

/// <summary>The identity's wire enum at the package's boundary: the two enums share their values, which the link table stores.</summary>
internal static class ProviderIdentityExtensions
{
    /// <summary>The tenant a Microsoft session carries: the issuing tenant, unless the account is a guest there.</summary>
    internal static string? SessionTenant(this ProviderIdentity identity, SignInProvider provider) =>
        identity.SessionTenant((AuthProvider)provider);
}
