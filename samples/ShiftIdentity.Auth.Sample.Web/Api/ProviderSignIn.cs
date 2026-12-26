namespace ShiftIdentity.Auth.Sample.Web.Api;

/// <summary>Where the browser goes to sign in with Google or Microsoft.</summary>
public record ProviderRedirect(string Url);

/// <summary>
/// A sign-in that is at the provider now. The browser leaves the app for it, so the app keeps this in the tab until it comes back.
/// </summary>
/// <param name="Provider"><c>google</c> or <c>microsoft</c>.</param>
/// <param name="Verifier">What completes the sign-in. The API only knows the hash of it, and nobody else has it.</param>
/// <param name="ReturnTo">The page the customer asked for before they were sent to the sign-in page, or null.</param>
public record StartedSignIn(string Provider, string Verifier, string? ReturnTo);

/// <summary>
/// What the browser came back with, in the fragment of the sign-in page's address: <c>#google=</c> and the handle that completes
/// the sign-in, or <c>#google-error=</c> and why there is none.
/// </summary>
/// <param name="Provider"><c>google</c> or <c>microsoft</c>.</param>
/// <param name="Handle">The handle, or null.</param>
/// <param name="Error">Why there is no handle, as a fixed name, or null.</param>
public record ProviderReturn(string Provider, string? Handle, string? Error)
{
    /// <summary>What the address says; null when it is not one the browser came back to.</summary>
    public static ProviderReturn? Of(string address)
    {
        var fragment = new Uri(address).Fragment.TrimStart('#').Split('=', 2);

        if (fragment is not [var name, var value])
            return null;

        value = Uri.UnescapeDataString(value);

        return name switch
        {
            "google" or "microsoft" => new(name, value, null),
            "google-error" or "microsoft-error" => new(name.Split('-')[0], null, value),
            _ => null,
        };
    }
}
