using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using Xunit;

namespace ShiftIdentity.Auth.Tests;

/// <summary>
/// The lifetime check of <see cref="AuthTokenValidation.CreateParameters"/>: no skew on expiry, a tolerance on
/// <c>nbf</c> for a service whose clock runs behind the issuer's. Every case runs under both token handlers, because
/// ASP.NET Core's bearer scheme uses one and the Azure Functions authorization package the other.
/// </summary>
public sealed class TokenLifetimeTests
{
    private const string Issuer = "https://identity.invalid";

    private static readonly SigningKeyRing Ring = new(new SigningKeyRingOptions { PrivateKeyBase64 = TestKeys.First.PrivateBase64 });

    private static Claim[] Claims() => [new(ClaimTypes.NameIdentifier, "user-1")];

    private static TokenValidationParameters Parameters(TimeSpan? tolerance = null, TimeProvider? clock = null)
    {
        var options = Ring.CreateValidationOptions(Issuer);

        if (tolerance is not null)
            options.NotBeforeTolerance = tolerance.Value;

        if (clock is not null)
            options.Clock = clock;

        return AuthTokenValidation.CreateParameters(options);
    }

    private static string Token(DateTime? notBefore, DateTime expires) =>
        Ring.WriteToken(Issuer, null, Claims(), notBefore, expires);

    // A token with no exp at all, which the key ring never writes.
    private static string TokenWithoutExpiry(DateTime? notBefore)
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(Convert.FromBase64String(TestKeys.First.PrivateBase64), out _);

        var key = new RsaSecurityKey(rsa)
        {
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
        };

        var token = new JwtSecurityToken(
            Issuer,
            null,
            Claims(),
            notBefore,
            null,
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    // The refusal, or null when the token is accepted.
    private static async Task<Exception?> Refusal(TokenValidationParameters parameters, string token, bool jwtHandler)
    {
        if (!jwtHandler)
            return (await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters)).Exception;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_token_without_nbf_and_one_whose_nbf_has_passed_are_accepted(bool jwtHandler)
    {
        var now = DateTime.UtcNow;

        Assert.Null(await Refusal(Parameters(), Token(null, now.AddMinutes(10)), jwtHandler));
        Assert.Null(await Refusal(Parameters(), Token(now.AddSeconds(-5), now.AddMinutes(10)), jwtHandler));
        Assert.Null(await Refusal(Parameters(TimeSpan.Zero), Token(now.AddSeconds(-5), now.AddMinutes(10)), jwtHandler));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_nbf_ahead_of_the_clock_is_accepted_within_the_tolerance_and_refused_beyond_it(bool jwtHandler)
    {
        var now = DateTime.UtcNow;

        Assert.Equal(TimeSpan.FromMinutes(5), new AuthTokenValidationOptions().NotBeforeTolerance);
        Assert.Null(await Refusal(Parameters(), Token(now.AddMinutes(4), now.AddMinutes(10)), jwtHandler));

        var beyond = await Refusal(Parameters(), Token(now.AddMinutes(6), now.AddMinutes(10)), jwtHandler);
        Assert.IsType<SecurityTokenNotYetValidException>(beyond);

        var exact = await Refusal(Parameters(TimeSpan.Zero), Token(now.AddMinutes(1), now.AddMinutes(10)), jwtHandler);
        Assert.IsType<SecurityTokenNotYetValidException>(exact);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expiry_has_no_tolerance_and_is_refused_as_expired(bool jwtHandler)
    {
        var now = DateTime.UtcNow;

        var expired = await Refusal(Parameters(TimeSpan.FromHours(1)), Token(now.AddMinutes(-10), now.AddSeconds(-1)), jwtHandler);

        Assert.IsType<SecurityTokenExpiredException>(expired);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_token_without_exp_is_refused(bool jwtHandler)
    {
        var refusal = await Refusal(Parameters(), TokenWithoutExpiry(DateTime.UtcNow.AddSeconds(-5)), jwtHandler);

        Assert.IsType<SecurityTokenNoExpirationException>(refusal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turning_lifetime_off_skips_expiry_nbf_and_the_need_for_exp(bool jwtHandler)
    {
        var now = DateTime.UtcNow;
        var parameters = Parameters();
        parameters.ValidateLifetime = false;
        parameters.RequireExpirationTime = false;

        Assert.Null(await Refusal(parameters, Token(now.AddMinutes(-10), now.AddSeconds(-1)), jwtHandler));
        Assert.Null(await Refusal(parameters, Token(now.AddHours(1), now.AddHours(2)), jwtHandler));
        Assert.Null(await Refusal(parameters, TokenWithoutExpiry(null), jwtHandler));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_check_reads_the_clock_of_the_options(bool jwtHandler)
    {
        var now = DateTime.UtcNow;
        var token = Token(now.AddSeconds(-5), now.AddMinutes(10));

        var later = Parameters(clock: new FixedClock(now.AddHours(1)));
        var earlier = Parameters(clock: new FixedClock(now.AddMinutes(-6)));

        Assert.IsType<SecurityTokenExpiredException>(await Refusal(later, token, jwtHandler));
        Assert.IsType<SecurityTokenNotYetValidException>(await Refusal(earlier, token, jwtHandler));
    }

    [Fact]
    public void A_negative_tolerance_stops_at_construction()
    {
        Assert.Throws<InvalidOperationException>(() => Parameters(TimeSpan.FromSeconds(-1)));
    }

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }
}
