using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>
/// The secrets one provider sign-in carries: a PKCE verifier the server keeps (in the state it gives the browser) and
/// whose challenge goes to the provider, and the nonce the ID token must return.
/// </summary>
/// <param name="Verifier">The PKCE code verifier, sent with the code when it is redeemed.</param>
/// <param name="Nonce">The nonce the ID token must carry.</param>
public sealed record ProviderAuthorization(string Verifier, string Nonce)
{
    /// <summary>A new verifier and nonce, 256 random bits each.</summary>
    public static ProviderAuthorization Create()
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        return new(verifier, nonce);
    }

    /// <summary>The PKCE challenge of <see cref="Verifier"/> (<c>S256</c>), for the authorize URL.</summary>
    public string Challenge => WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
}

/// <summary>Reading the claims of a validated provider ID token.</summary>
internal static class ProviderClaims
{
    /// <summary>The single value of a claim, or null when it is missing or repeated.</summary>
    internal static string? One(ClaimsIdentity claims, string type) =>
        claims.FindAll(type).Select(x => x.Value).ToArray() is [var value] ? value : null;

    /// <summary>The token's email when it is a plain, well-formed address; null otherwise.</summary>
    internal static string? ReadEmail(ClaimsIdentity claims)
    {
        var email = One(claims, "email")?.Trim();

        if (email is null || email.Length is 0 or > 255)
            return null;

        if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email)
            return null;

        return email;
    }

    internal static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

    /// <summary><c>auth_time</c> from a validated token, or null when it is missing or malformed.</summary>
    internal static DateTimeOffset? ReadAuthenticationTime(ClaimsIdentity claims)
    {
        var parsed = long.TryParse(
            One(claims, "auth_time"),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out var seconds);

        return parsed ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    /// <summary>The token carries exactly one nonce, and it is the one this sign-in sent.</summary>
    internal static bool NonceMatches(ClaimsIdentity claims, string nonce)
    {
        if (claims.FindAll("nonce").ToArray() is not [var claim])
            return false;

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(claim.Value), Encoding.UTF8.GetBytes(nonce));
    }
}
