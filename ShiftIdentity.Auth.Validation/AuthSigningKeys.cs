using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.Validation;

/// <summary>
/// The public keys that sign access tokens, and the key ID (<c>kid</c>) each one goes by.
/// </summary>
/// <remarks>
/// The key ID is computed from the key, never configured: it is the RFC 7638 thumbprint of the public key. The
/// issuer and every service that checks its tokens therefore agree on it from the key alone, and a host that
/// already has a key changes no setting.
/// </remarks>
public static class AuthSigningKeys
{
    /// <summary>
    /// Reads a public key given as Base64 PKCS#1, the form ShiftIdentity's settings use, and sets its key ID.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a Base64 PKCS#1 RSA public key.</exception>
    public static RsaSecurityKey FromPublicKey(string publicKeyBase64)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportRSAPublicKey(Convert.FromBase64String(publicKeyBase64 ?? ""), out _);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            rsa.Dispose();
            throw new ArgumentException("The value is not a Base64 PKCS#1 RSA public key.", nameof(publicKeyBase64), e);
        }

        return new RsaSecurityKey(rsa) { KeyId = KeyIdOf(rsa) };
    }

    /// <summary>
    /// The key ID of an RSA key: the RFC 7638 thumbprint of its public half, Base64url without padding.
    /// </summary>
    public static string KeyIdOf(RSA rsa)
    {
        ArgumentNullException.ThrowIfNull(rsa);

        var key = rsa.ExportParameters(false);

        // RFC 7638 §3: the required members in lexicographic order, no white space, values Base64url.
        var canonical = $$"""{"e":"{{Base64UrlEncoder.Encode(key.Exponent)}}","kty":"RSA","n":"{{Base64UrlEncoder.Encode(key.Modulus)}}"}""";
        return Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
