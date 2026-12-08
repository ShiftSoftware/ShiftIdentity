using System.Net.Http;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

/// <summary>
/// The HTTP client for the identity API's sign-in addresses: the code exchange and the session renewal. Its base
/// address is the API root, and it has no bearer handler: each request carries its own credential, and a renewal must
/// not run through the handler that asks for one.
/// </summary>
public class ShiftIdentityHttpClient : HttpClient
{
    public ShiftIdentityHttpClient() { }

    public ShiftIdentityHttpClient(HttpMessageHandler handler) : base(handler) { }

    /// <summary>
    /// The identity API root for the configured identity API base URL. The base URL ends with the <c>api/</c> segment
    /// that the older relative routes live under (<c>https://identity.example/api/</c>). The v2 addresses start at the
    /// root above it (<c>https://identity.example/api/identity/v2/…</c>). A base URL without that segment is taken as
    /// the root itself.
    /// </summary>
    internal static Uri ApiRootOf(string identityApiBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(identityApiBaseUrl))
        {
            throw new ArgumentException("The identity API base URL is required.", nameof(identityApiBaseUrl));
        }

        var url = identityApiBaseUrl.EndsWith('/') ? identityApiBaseUrl : identityApiBaseUrl + "/";

        if (url.EndsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            url = url[..^4];
        }

        return new Uri(url, UriKind.Absolute);
    }
}
