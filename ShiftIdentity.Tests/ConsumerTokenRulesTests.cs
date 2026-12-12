using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// A service that accepts ShiftIdentity's tokens through <c>AddShiftIdentity</c>, on ASP.NET Core or on Azure
/// Functions, checks them with the validation package's rules: RS256, the issuer, the listed keys, expiry with no
/// skew and <c>nbf</c> with five minutes. Tokens of every shape ShiftIdentity has issued pass: the legacy issuer's
/// (no <c>nbf</c>, no audience, with or without a key ID) and the authority's (<c>nbf</c> at issue, an audience).
/// </summary>
[Trait("Category", "Policy")]
public sealed class ConsumerTokenRulesTests
{
    private const string Issuer = "https://identity.invalid";

    private static readonly byte[] PrivateKey = NewPrivateKey();

    private static readonly string PublicKey = PublicOf(PrivateKey);

    private static byte[] NewPrivateKey()
    {
        using var rsa = RSA.Create(2048);

        return rsa.ExportRSAPrivateKey();
    }

    private static string PublicOf(byte[] privateKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(privateKey, out _);

        return Convert.ToBase64String(rsa.ExportRSAPublicKey());
    }

    private static Claim[] Claims() => [new(ClaimTypes.NameIdentifier, "42")];

    // Signed with a key ID, as both of ShiftIdentity's issuers sign today.
    private static string Token(DateTime? notBefore, DateTime expires, string? audience = null)
    {
        var ring = new SigningKeyRing(new SigningKeyRingOptions { PrivateKeyBase64 = Convert.ToBase64String(PrivateKey) });

        return ring.WriteToken(Issuer, audience, Claims(), notBefore, expires);
    }

    // Signed the way ShiftIdentity signed before key IDs: no kid, no nbf, no audience.
    private static string TokenWithoutKeyId(DateTime expires)
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(PrivateKey, out _);

        var key = new RsaSecurityKey(rsa)
        {
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
        };

        var token = new JwtSecurityToken(
            Issuer,
            null,
            Claims(),
            null,
            expires,
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static ServiceProvider MvcHost(string issuer, string publicKey)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddControllers().AddShiftIdentity(issuer, o => o.PublicKeysBase64.Add(publicKey));

        return services.BuildServiceProvider();
    }

    private static JwtBearerOptions Bearer(ServiceProvider host) =>
        host.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);

    private static async Task<Exception?> RefusalOnMvc(TokenValidationParameters parameters, string token) =>
        (await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters)).Exception;

    // The Azure Functions authorization package checks tokens with JwtSecurityTokenHandler.
    private static Exception? RefusalOnFunctions(TokenValidationParameters parameters, string token)
    {
        try
        {
            new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, parameters, out _);

            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private static TokenValidationParameters FunctionsHost(string issuer, IEnumerable<string> publicKeys, bool validateLifetime = true)
    {
        var services = new ServiceCollection();
        var builder = Substitute.For<IFunctionsWorkerApplicationBuilder>();
        builder.Services.Returns(services);

        builder.AddShiftIdentity(issuer, publicKeys, validateLifetime);

        // The authorization package registers its options type as internal, so it is found by name.
        var optionsType = services
            .Select(d => d.ServiceType)
            .Single(t => t.FullName == "ShiftSoftware.Azure.Functions.AspNetCore.Authorization.AuthorizationOptions");

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var options = scope.ServiceProvider.GetRequiredService(optionsType);

        return (TokenValidationParameters)optionsType.GetProperty("TokenValidationParameters")!.GetValue(options)!;
    }

    [Fact]
    public async Task An_ASP_NET_Core_host_accepts_every_token_shape_ShiftIdentity_issues()
    {
        using var host = MvcHost(Issuer, PublicKey);
        var parameters = Bearer(host).TokenValidationParameters;
        var now = DateTime.UtcNow;

        Assert.Equal([SecurityAlgorithms.RsaSha256], parameters.ValidAlgorithms);
        Assert.All(parameters.IssuerSigningKeys, k => Assert.False(string.IsNullOrEmpty(k.KeyId)));
        Assert.Null(await RefusalOnMvc(parameters, TokenWithoutKeyId(now.AddMinutes(10))));
        Assert.Null(await RefusalOnMvc(parameters, Token(null, now.AddMinutes(10))));
        Assert.Null(await RefusalOnMvc(parameters, Token(now, now.AddMinutes(10), "test-api")));
    }

    [Fact]
    public async Task An_ASP_NET_Core_host_allows_an_issuer_clock_up_to_five_minutes_ahead()
    {
        using var host = MvcHost(Issuer, PublicKey);
        var parameters = Bearer(host).TokenValidationParameters;
        var now = DateTime.UtcNow;

        Assert.Null(await RefusalOnMvc(parameters, Token(now.AddMinutes(1), now.AddMinutes(10))));
        Assert.IsType<SecurityTokenNotYetValidException>(await RefusalOnMvc(parameters, Token(now.AddMinutes(10), now.AddMinutes(20))));
    }

    [Fact]
    public async Task An_expired_token_is_refused_as_expired_and_the_response_says_so()
    {
        using var host = MvcHost(Issuer, PublicKey);
        var bearer = Bearer(host);
        var now = DateTime.UtcNow;

        var expired = await RefusalOnMvc(bearer.TokenValidationParameters, Token(now.AddMinutes(-10), now.AddSeconds(-1)));
        Assert.IsType<SecurityTokenExpiredException>(expired);

        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));

        var afterExpiry = new AuthenticationFailedContext(new DefaultHttpContext(), scheme, bearer) { Exception = expired! };
        await bearer.Events.AuthenticationFailed(afterExpiry);
        Assert.Equal("true", afterExpiry.Response.Headers["IS-TOKEN-EXPIRED"].ToString());

        var otherRefusal = new AuthenticationFailedContext(new DefaultHttpContext(), scheme, bearer)
        {
            Exception = new SecurityTokenNotYetValidException("not yet"),
        };
        await bearer.Events.AuthenticationFailed(otherRefusal);
        Assert.False(otherRefusal.Response.Headers.ContainsKey("IS-TOKEN-EXPIRED"));
    }

    [Fact]
    public void An_ASP_NET_Core_host_without_an_issuer_or_with_a_malformed_key_stops_at_registration()
    {
        Assert.Throws<InvalidOperationException>(() => MvcHost(" ", PublicKey));

        var malformed = Assert.Throws<InvalidOperationException>(() => MvcHost(Issuer, "bm90IGEga2V5"));
        Assert.Contains("Public key 1 of 1", malformed.Message);
    }

    [Fact]
    public void A_Functions_host_checks_tokens_with_the_same_rules()
    {
        var parameters = FunctionsHost(Issuer, [PublicKey]);
        var now = DateTime.UtcNow;

        Assert.Equal([SecurityAlgorithms.RsaSha256], parameters.ValidAlgorithms);
        Assert.All(parameters.IssuerSigningKeys, k => Assert.False(string.IsNullOrEmpty(k.KeyId)));
        Assert.Null(RefusalOnFunctions(parameters, TokenWithoutKeyId(now.AddMinutes(10))));
        Assert.Null(RefusalOnFunctions(parameters, Token(now, now.AddMinutes(10), "test-api")));
        Assert.Null(RefusalOnFunctions(parameters, Token(now.AddMinutes(1), now.AddMinutes(10))));
        Assert.IsType<SecurityTokenNotYetValidException>(RefusalOnFunctions(parameters, Token(now.AddMinutes(10), now.AddMinutes(20))));
        Assert.IsType<SecurityTokenExpiredException>(RefusalOnFunctions(parameters, Token(now.AddMinutes(-10), now.AddSeconds(-1))));
        Assert.IsType<SecurityTokenInvalidIssuerException>(RefusalOnFunctions(FunctionsHost("https://other.invalid", [PublicKey]), Token(null, now.AddMinutes(10))));
    }

    [Fact]
    public void A_Functions_host_that_turns_lifetime_off_accepts_an_expired_token()
    {
        var parameters = FunctionsHost(Issuer, [PublicKey], validateLifetime: false);
        var now = DateTime.UtcNow;

        Assert.Null(RefusalOnFunctions(parameters, Token(now.AddMinutes(-10), now.AddSeconds(-1))));
    }

    [Fact]
    public void A_Functions_host_without_a_key_or_an_issuer_stops_at_registration()
    {
        var noKey = Assert.Throws<InvalidOperationException>(() => FunctionsHost(Issuer, []));
        Assert.Contains("at least one public key", noKey.Message);

        Assert.Throws<InvalidOperationException>(() => FunctionsHost("", [PublicKey]));
    }
}
