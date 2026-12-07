using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using Xunit;

namespace ShiftIdentity.Auth.Tests;

/// <summary>
/// Services already deployed check tokens with the packages they were built with: one RSA key, no key ID. Tokens
/// signed through the ring carry a <c>kid</c>; these tests prove those services still accept them. The parameters
/// below are copies of ShiftIdentity's three validators as they were before the ring (ShiftIdentity 06ff60f):
/// <c>AddShiftIdentity</c> on IMvcBuilder, the Functions <c>AddShiftIdentity</c>, and the authority's own check in
/// <c>AdmissionTokenCodec</c>. Each runs under both JWT handlers, because a host may use either.
/// </summary>
public sealed class DeployedValidationCompatibilityTests
{
    private const string Issuer = "https://identity.invalid";
    private const string Audience = "test-api";

    private static readonly SigningKeyRing Ring = new(new SigningKeyRingOptions { PrivateKeyBase64 = TestKeys.First.PrivateBase64 });

    private static RsaSecurityKey DeployedPublicKey()
    {
        var rsa = RSA.Create();
        rsa.ImportRSAPublicKey(Convert.FromBase64String(TestKeys.First.PublicBase64), out _);
        return new RsaSecurityKey(rsa);
    }

    // ShiftIdentity.AspNetCore, IMvcBuilderExtensions.AddShiftIdentity.
    private static TokenValidationParameters MvcHost() => new()
    {
        ValidateAudience = false,
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        RequireExpirationTime = true,
        IssuerSigningKey = DeployedPublicKey(),
        ValidateIssuerSigningKey = true,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero,
        LifetimeValidator = (notBefore, expires, _, _) =>
        {
            var result = false;
            var now = DateTime.UtcNow;
            if (notBefore != null && now < notBefore) result = false;
            if (expires != null) result = expires > now;
            if (!result) throw new SecurityTokenExpiredException("Token expired");
            return result;
        }
    };

    // ShiftIdentity.AzureFunctions, IFunctionsWorkerApplicationBuilderExtension.AddShiftIdentity, lifetime checked.
    private static TokenValidationParameters FunctionsHost() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        IssuerSigningKey = DeployedPublicKey(),
        ValidateIssuerSigningKey = true,
        ValidateAudience = false,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.Zero,
        LifetimeValidator = (_, expires, _, _) =>
        {
            var result = expires != null && expires > DateTime.UtcNow;
            if (!result) throw new SecurityTokenExpiredException("Token expired");
            return result;
        }
    };

    // ShiftIdentity.AspNetCore, AdmissionTokenCodec.ValidateCredential for an access token: the key is built from the
    // private key, the audience is checked and nbf is required.
    private static TokenValidationParameters Authority()
    {
        var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(Convert.FromBase64String(TestKeys.First.PrivateBase64), out _);
        return new()
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            IssuerSigningKey = new RsaSecurityKey(rsa) { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } },
            ValidateIssuer = true, ValidateAudience = true, ValidateIssuerSigningKey = true,
            ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.Zero,
            LifetimeValidator = (nbf, exp, _, _) => nbf is not null && exp is not null && nbf <= DateTime.UtcNow && exp > DateTime.UtcNow
        };
    }

    public static TheoryData<string> Validators => ["mvc", "functions", "authority"];

    private static (TokenValidationParameters Parameters, string Token) Case(string validator, SigningKeyRing ring)
    {
        Claim[] claims = [new("sub", "user-1"), new(ClaimTypes.Name, "someone")];
        var now = DateTime.UtcNow;
        return validator switch
        {
            // The legacy TokenService writes no audience and no start; the authority writes both.
            "mvc" => (MvcHost(), ring.WriteToken(Issuer, null, claims, null, now.AddMinutes(10))),
            "functions" => (FunctionsHost(), ring.WriteToken(Issuer, null, claims, null, now.AddMinutes(10))),
            "authority" => (Authority(), ring.WriteToken(Issuer, Audience, claims, now.AddSeconds(-1), now.AddMinutes(10))),
            _ => throw new ArgumentOutOfRangeException(nameof(validator))
        };
    }

    [Theory]
    [MemberData(nameof(Validators))]
    public void A_token_with_a_key_id_passes_the_deployed_check_under_the_older_handler(string validator)
    {
        var (parameters, token) = Case(validator, Ring);

        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, parameters, out _);

        Assert.Equal("user-1", principal.FindFirst("sub")?.Value);
    }

    [Theory]
    [MemberData(nameof(Validators))]
    public async Task A_token_with_a_key_id_passes_the_deployed_check_under_the_newer_handler(string validator)
    {
        var (parameters, token) = Case(validator, Ring);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);

        Assert.True(result.IsValid, result.Exception?.Message);
    }

    [Theory]
    [MemberData(nameof(Validators))]
    public async Task The_deployed_check_still_refuses_a_token_from_another_key(string validator)
    {
        var (parameters, token) = Case(validator, new SigningKeyRing(new SigningKeyRingOptions { PrivateKeyBase64 = TestKeys.Stranger.PrivateBase64 }));

        Assert.False((await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters)).IsValid);
        Assert.ThrowsAny<SecurityTokenException>(() => new JwtSecurityTokenHandler().ValidateToken(token, parameters, out _));
    }
}
