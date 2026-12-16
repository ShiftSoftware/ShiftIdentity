using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>
    /// How far ahead of this service's clock a token's <c>nbf</c> (not before) may be. The issuer writes <c>nbf</c> as
    /// the moment it signs, so a service whose clock runs a little behind the issuer's would otherwise refuse tokens
    /// that were just issued. Five minutes by default; zero checks <c>nbf</c> exactly. Expiry has no tolerance.
    /// </summary>
    public TimeSpan NotBeforeTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The clock the lifetime check reads: the system clock, unless a test sets its own.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
}

/// <summary>Builds the token checks every scheme and validator of the package shares.</summary>
public static class AuthTokenValidation
{
    private const string MissingIssuer = "Token validation needs the issuer the tokens name.";

    /// <summary>
    /// The validation parameters for <paramref name="options"/>: RS256 only, signature, issuer and lifetime always
    /// checked, audience checked when one is set. Expiry is checked with no clock skew; <c>nbf</c> may be up to
    /// <see cref="AuthTokenValidationOptions.NotBeforeTolerance"/> ahead.
    /// </summary>
    /// <remarks>
    /// The lifetime check is the parameters' <see cref="TokenValidationParameters.LifetimeValidator"/>. It honours
    /// <see cref="TokenValidationParameters.ValidateLifetime"/> and <see cref="TokenValidationParameters.RequireExpirationTime"/>,
    /// so a host that must not check lifetimes turns those two off and keeps the delegate.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The options name no issuer or no usable key, or a negative tolerance.</exception>
    public static TokenValidationParameters CreateParameters(AuthTokenValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Issuer))
            throw new InvalidOperationException(MissingIssuer);

        return Build(options);
    }

    /// <summary>
    /// <see cref="CreateParameters"/> for a registration, where a missing issuer must not throw: design-time tools
    /// (<c>dotnet ef</c>) run the host's registrations with settings files that may leave the issuer out. The host then
    /// stops when it starts, with the same message, and the parameters returned refuse every token, so a host that is
    /// never started that way accepts none either. The keys are checked now, as <see cref="CreateParameters"/> does.
    /// </summary>
    /// <param name="services">The host's services, which get the check at its start.</param>
    /// <param name="scheme">The scheme the parameters are for.</param>
    /// <param name="options">The issuer, keys and audience to accept.</param>
    internal static TokenValidationParameters CreateAtRegistration(IServiceCollection services, string scheme,
        AuthTokenValidationOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Issuer))
            return CreateParameters(options);

        var parameters = Build(options);

        parameters.ValidIssuer = null;
        parameters.IssuerValidator = (issuer, _, _) =>
            throw new SecurityTokenInvalidIssuerException(MissingIssuer) { InvalidIssuer = issuer };

        services.AddOptions<AuthTokenValidationOptions>(scheme)
            .Validate(_ => false, MissingIssuer)
            .ValidateOnStart();

        return parameters;
    }

    private static TokenValidationParameters Build(AuthTokenValidationOptions options)
    {
        if (options.PublicKeysBase64.Count == 0)
            throw new InvalidOperationException("Token validation needs at least one public key.");

        if (options.NotBeforeTolerance < TimeSpan.Zero)
            throw new InvalidOperationException("The not-before tolerance of token validation cannot be negative.");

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

        var tolerance = options.NotBeforeTolerance;

        var clock = options.Clock;

        return new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer?.Trim(),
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
            LifetimeValidator = (notBefore, expires, _, parameters) => CheckLifetime(notBefore, expires, parameters, tolerance, clock),
        };
    }

    /// <summary>
    /// IdentityModel's own lifetime check with no clock skew, except that <paramref name="notBefore"/> may be up to
    /// <paramref name="tolerance"/> ahead. It throws the exceptions IdentityModel throws, so a host that reacts to
    /// <see cref="SecurityTokenExpiredException"/> keeps working.
    /// </summary>
    private static bool CheckLifetime(DateTime? notBefore, DateTime? expires, TokenValidationParameters parameters, TimeSpan tolerance,
        TimeProvider clock)
    {
        if (!parameters.ValidateLifetime)
            return true;

        if (expires is null && parameters.RequireExpirationTime)
            throw new SecurityTokenNoExpirationException("The token has no expiration time.");

        if (notBefore is not null && expires is not null && notBefore > expires)
        {
            throw new SecurityTokenInvalidLifetimeException("The token's not-before time is after its expiration time.")
            {
                NotBefore = notBefore,
                Expires = expires,
            };
        }

        var now = clock.GetUtcNow().UtcDateTime;

        if (notBefore is not null && notBefore.Value > now + tolerance)
        {
            throw new SecurityTokenNotYetValidException($"The token is not valid before {notBefore.Value:o}.")
            {
                NotBefore = notBefore.Value,
            };
        }

        if (expires is not null && expires.Value < now)
        {
            throw new SecurityTokenExpiredException($"The token expired at {expires.Value:o}.")
            {
                Expires = expires.Value,
            };
        }

        return true;
    }
}
