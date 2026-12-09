using Microsoft.IdentityModel.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.Validation;

/// <summary>What a service needs to check access tokens: who issues them and the keys they may be signed with.</summary>
public sealed class AuthTokenValidationOptions
{
    /// <summary>The issuer every token must name.</summary>
    public string Issuer { get; set; } = "";

    /// <summary>
    /// The Base64 PKCS#1 public keys whose tokens are accepted: the issuer's current key and, while keys rotate, the
    /// next or the previous one. A token is checked against the key its <c>kid</c> names, and a token without a
    /// <c>kid</c> (issued before key IDs existed) against every key here.
    /// </summary>
    public IList<string> PublicKeysBase64 { get; } = new List<string>();

    /// <summary>The audience a token must name, or null to accept any audience; a blank value (an empty setting) counts as null.</summary>
    public string? Audience { get; set => field = string.IsNullOrWhiteSpace(value) ? null : value; }
}

/// <summary>Builds the token checks every scheme and validator of the package shares.</summary>
public static class AuthTokenValidation
{
    /// <summary>
    /// The validation parameters for <paramref name="options"/>: RS256 only, signature, issuer and lifetime always
    /// checked with no clock skew, audience checked when one is set.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options name no issuer or no usable key.</exception>
    public static TokenValidationParameters CreateParameters(AuthTokenValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Issuer))
            throw new InvalidOperationException("Token validation needs the issuer the tokens name.");

        if (options.PublicKeysBase64.Count == 0)
            throw new InvalidOperationException("Token validation needs at least one public key.");

        var keys = new List<SecurityKey>();

        for (var i = 0; i < options.PublicKeysBase64.Count; i++)
        {
            RsaSecurityKey key;

            try
            {
                key = AuthSigningKeys.FromPublicKey(options.PublicKeysBase64[i]);
            }
            catch (ArgumentException e)
            {
                throw new InvalidOperationException(
                    $"Public key {i + 1} of {options.PublicKeysBase64.Count} is not a Base64 PKCS#1 RSA public key.", e);
            }

            if (!keys.Any(k => k.KeyId == key.KeyId))
                keys.Add(key);
        }

        return new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer.Trim(),
            ValidateAudience = options.Audience is not null,
            ValidAudience = options.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            // A token without a kid, or with a kid no key carries, is checked against every key above.
            TryAllIssuerSigningKeys = true,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero,
        };
    }
}
