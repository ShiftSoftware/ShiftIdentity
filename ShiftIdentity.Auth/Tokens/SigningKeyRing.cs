using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Tokens;

/// <summary>The issuer's keys: the one that signs, and the ones whose tokens are still accepted.</summary>
public sealed class SigningKeyRingOptions
{
    /// <summary>The key that signs new tokens: a Base64 PKCS#1 RSA private key.</summary>
    public string PrivateKeyBase64 { get; set; } = "";

    /// <summary>
    /// Base64 PKCS#1 public keys whose tokens are accepted besides the signing key's. To rotate without signing anyone
    /// out: first add the next key's public half here on every service, then make it the signing key and list the old
    /// key's public half here until the old tokens have expired, then remove it.
    /// </summary>
    public IList<string> AcceptedPublicKeysBase64 { get; } = new List<string>();
}

/// <summary>
/// Signs access tokens with the current key and names the key in each token's <c>kid</c> header.
/// </summary>
/// <remarks>
/// The token's payload is exactly what the caller passes; signing through the ring adds only the <c>kid</c> to the
/// header. Services that check tokens with a single key and no key ID accept such a token, because a key ID no key
/// carries leads to every configured key being tried.
/// </remarks>
public sealed class SigningKeyRing
{
    private readonly byte[] privateKey;

    /// <exception cref="InvalidOperationException">A key is missing or malformed.</exception>
    public SigningKeyRing(SigningKeyRingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using var rsa = RSA.Create();

        try
        {
            privateKey = Convert.FromBase64String(options.PrivateKeyBase64 ?? "");
            rsa.ImportRSAPrivateKey(privateKey, out _);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            throw new InvalidOperationException("The signing key is not a Base64 PKCS#1 RSA private key.", e);
        }

        CurrentKeyId = AuthSigningKeys.KeyIdOf(rsa);

        var publicKeys = new List<string> { Convert.ToBase64String(rsa.ExportRSAPublicKey()) };
        var keyIds = new HashSet<string>(StringComparer.Ordinal) { CurrentKeyId };

        for (var i = 0; i < options.AcceptedPublicKeysBase64.Count; i++)
        {
            string keyId;

            try
            {
                keyId = AuthSigningKeys.FromPublicKey(options.AcceptedPublicKeysBase64[i]).KeyId;
            }
            catch (ArgumentException e)
            {
                throw new InvalidOperationException(
                    $"Accepted public key {i + 1} of {options.AcceptedPublicKeysBase64.Count} is not a Base64 PKCS#1 RSA public key.", e);
            }

            if (keyIds.Add(keyId))
                publicKeys.Add(options.AcceptedPublicKeysBase64[i].Trim());
        }

        PublicKeysBase64 = publicKeys.AsReadOnly();
        ValidationKeys = publicKeys.Select(k => (SecurityKey)AuthSigningKeys.FromPublicKey(k)).ToList().AsReadOnly();
    }

    /// <summary>
    /// The accepted public keys as security keys, each with its key ID, built once: for an issuer that checks its own
    /// tokens without building validation parameters each time.
    /// </summary>
    public IReadOnlyList<SecurityKey> ValidationKeys { get; }

    /// <summary>The key ID new tokens carry.</summary>
    public string CurrentKeyId { get; }

    /// <summary>The public keys whose tokens are accepted: the signing key's first, then the accepted ones.</summary>
    public IReadOnlyList<string> PublicKeysBase64 { get; }

    /// <summary>
    /// Writes and signs a token (RS256) with the current key. The arguments are those of
    /// <see cref="JwtSecurityToken"/>'s constructor and land in the payload unchanged: a null audience or start
    /// writes no <c>aud</c> or <c>nbf</c>.
    /// </summary>
    public string WriteToken(string issuer, string? audience, IEnumerable<Claim> claims, DateTime? notBefore, DateTime expires)
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(privateKey, out _);

        var key = new RsaSecurityKey(rsa)
        {
            KeyId = CurrentKeyId,
            // The RSA object lives for this call only, so no signature provider may outlive it in a cache.
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };

        // A blank audience is none, as it is when the token is checked.
        var token = new JwtSecurityToken(issuer, string.IsNullOrWhiteSpace(audience) ? null : audience, claims, notBefore, expires,
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>The validation options that accept every token this ring signs or still accepts.</summary>
    public AuthTokenValidationOptions CreateValidationOptions(string issuer, string? audience = null)
    {
        var options = new AuthTokenValidationOptions
        {
            Issuer = issuer,
            Audience = audience,
        };

        foreach (var key in PublicKeysBase64)
            options.PublicKeysBase64.Add(key);

        return options;
    }
}
