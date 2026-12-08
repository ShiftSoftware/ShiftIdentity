using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using Xunit;

namespace ShiftIdentity.Auth.Tests;

public sealed class SigningKeyRingTests
{
    private const string Issuer = "https://identity.invalid";
    private static readonly DateTime Expires = DateTime.UtcNow.AddMinutes(10);

    private static SigningKeyRing Ring(TestKeys.KeyPair current, params TestKeys.KeyPair[] accepted)
    {
        var options = new SigningKeyRingOptions { PrivateKeyBase64 = current.PrivateBase64 };
        foreach (var key in accepted)
            options.AcceptedPublicKeysBase64.Add(key.PublicBase64);
        return new SigningKeyRing(options);
    }

    private static Claim[] Claims() => [new(ClaimTypes.NameIdentifier, "user-1"), new(ClaimTypes.Name, "someone"), new("team", "a"), new("team", "b")];

    // The way ShiftIdentity signs today: one RSA key, no key ID.
    private static string WrittenWithoutKeyId(TestKeys.KeyPair key, DateTime expires, string? audience = null)
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(Convert.FromBase64String(key.PrivateBase64), out _);
        // The RSA object is disposed after this call; a cached signature provider would outlive it.
        var credentials = new SigningCredentials(
            new RsaSecurityKey(rsa) { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } },
            SecurityAlgorithms.RsaSha256);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, audience, Claims(), null, expires, credentials));
    }

    private static async Task<bool> Accepts(TokenValidationParameters parameters, string token) =>
        (await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters)).IsValid;

    [Fact]
    public void The_key_id_is_the_RFC_7638_thumbprint_and_the_same_for_the_same_key()
    {
        using var rsa = RSA.Create();
        rsa.ImportRSAPublicKey(Convert.FromBase64String(TestKeys.First.PublicBase64), out _);
        var thumbprint = Base64UrlEncoder.Encode(
            JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(false))).ComputeJwkThumbprint());

        Assert.Equal(thumbprint, AuthSigningKeys.KeyIdOf(rsa));
        Assert.Equal(thumbprint, AuthSigningKeys.FromPublicKey(TestKeys.First.PublicBase64).KeyId);
        Assert.Equal(thumbprint, Ring(TestKeys.First).CurrentKeyId);
        Assert.Equal(thumbprint, Ring(TestKeys.First, TestKeys.Second).CurrentKeyId);
        Assert.NotEqual(thumbprint, Ring(TestKeys.Second).CurrentKeyId);
    }

    [Fact]
    public void A_token_names_the_current_key_and_its_payload_is_unchanged()
    {
        var ring = Ring(TestKeys.First, TestKeys.Second);
        var expires = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var token = ring.WriteToken(Issuer, null, Claims(), null, expires);
        var before = WrittenWithoutKeyId(TestKeys.First, expires);

        var header = new JwtSecurityTokenHandler().ReadJwtToken(token).Header;
        Assert.Equal(ring.CurrentKeyId, header.Kid);
        Assert.Equal(SecurityAlgorithms.RsaSha256, header.Alg);
        // Byte for byte the payload ShiftIdentity writes today: no nbf, aud, jti or iat added.
        Assert.Equal(before.Split('.')[1], token.Split('.')[1]);
    }

    [Fact]
    public async Task Keys_rotate_without_refusing_a_token_in_either_direction()
    {
        // Before the switch: the first key signs, the second is accepted. After: the reverse.
        var before = Ring(TestKeys.First, TestKeys.Second);
        var after = Ring(TestKeys.Second, TestKeys.First);
        var checkBefore = AuthTokenValidation.CreateParameters(before.CreateValidationOptions(Issuer));
        var checkAfter = AuthTokenValidation.CreateParameters(after.CreateValidationOptions(Issuer));

        var oldToken = before.WriteToken(Issuer, null, Claims(), null, Expires);
        var newToken = after.WriteToken(Issuer, null, Claims(), null, Expires);

        Assert.True(await Accepts(checkBefore, oldToken));
        Assert.True(await Accepts(checkBefore, newToken));
        Assert.True(await Accepts(checkAfter, oldToken));
        Assert.True(await Accepts(checkAfter, newToken));
    }

    [Fact]
    public async Task A_token_without_a_key_id_is_checked_against_every_key()
    {
        var parameters = AuthTokenValidation.CreateParameters(Ring(TestKeys.Second, TestKeys.First).CreateValidationOptions(Issuer));

        Assert.True(await Accepts(parameters, WrittenWithoutKeyId(TestKeys.First, Expires)));
        Assert.False(await Accepts(parameters, WrittenWithoutKeyId(TestKeys.Stranger, Expires)));
    }

    [Fact]
    public async Task A_token_from_a_key_the_ring_does_not_hold_is_refused()
    {
        var parameters = AuthTokenValidation.CreateParameters(Ring(TestKeys.First, TestKeys.Second).CreateValidationOptions(Issuer));

        Assert.False(await Accepts(parameters, Ring(TestKeys.Stranger).WriteToken(Issuer, null, Claims(), null, Expires)));
    }

    [Fact]
    public async Task Issuer_lifetime_and_a_set_audience_are_checked()
    {
        var ring = Ring(TestKeys.First);
        var parameters = AuthTokenValidation.CreateParameters(ring.CreateValidationOptions(Issuer));
        var withAudience = AuthTokenValidation.CreateParameters(ring.CreateValidationOptions(Issuer, "api"));

        Assert.False(await Accepts(parameters, ring.WriteToken("https://other.invalid", null, Claims(), null, Expires)));
        Assert.False(await Accepts(parameters, ring.WriteToken(Issuer, null, Claims(), DateTime.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddSeconds(-1))));
        Assert.True(await Accepts(parameters, ring.WriteToken(Issuer, "anything", Claims(), null, Expires)));
        Assert.True(await Accepts(withAudience, ring.WriteToken(Issuer, "api", Claims(), null, Expires)));
        Assert.False(await Accepts(withAudience, ring.WriteToken(Issuer, "other", Claims(), null, Expires)));
        Assert.False(await Accepts(withAudience, ring.WriteToken(Issuer, null, Claims(), null, Expires)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_audience_is_no_audience_when_a_token_is_written_and_when_it_is_checked(string blank)
    {
        var ring = Ring(TestKeys.First);
        var options = ring.CreateValidationOptions(Issuer, blank);
        var token = ring.WriteToken(Issuer, blank, Claims(), null, Expires);

        Assert.Null(options.Audience);
        Assert.Empty(new JwtSecurityTokenHandler().ReadJwtToken(token).Audiences);
        Assert.True(await Accepts(AuthTokenValidation.CreateParameters(options), token));
    }

    [Fact]
    public void An_accepted_key_given_twice_or_equal_to_the_signing_key_is_kept_once()
    {
        var ring = Ring(TestKeys.First, TestKeys.First, TestKeys.Second, TestKeys.Second);

        Assert.Equal([TestKeys.First.PublicBase64, TestKeys.Second.PublicBase64], ring.PublicKeysBase64);
    }

    [Fact]
    public void Malformed_keys_stop_at_construction()
    {
        Assert.Throws<InvalidOperationException>(() => new SigningKeyRing(new SigningKeyRingOptions()));
        Assert.Throws<InvalidOperationException>(() => new SigningKeyRing(new SigningKeyRingOptions { PrivateKeyBase64 = "not base64!" }));
        // A public key where the private key belongs.
        Assert.Throws<InvalidOperationException>(() => new SigningKeyRing(new SigningKeyRingOptions { PrivateKeyBase64 = TestKeys.First.PublicBase64 }));

        var options = new SigningKeyRingOptions { PrivateKeyBase64 = TestKeys.First.PrivateBase64 };
        options.AcceptedPublicKeysBase64.Add("bm90IGEga2V5");
        var e = Assert.Throws<InvalidOperationException>(() => new SigningKeyRing(options));
        Assert.Contains("Accepted public key 1 of 1", e.Message);
    }

    [Fact]
    public void Validation_needs_an_issuer_and_a_usable_key()
    {
        Assert.Throws<InvalidOperationException>(() => AuthTokenValidation.CreateParameters(new AuthTokenValidationOptions { PublicKeysBase64 = { TestKeys.First.PublicBase64 } }));
        Assert.Throws<InvalidOperationException>(() => AuthTokenValidation.CreateParameters(new AuthTokenValidationOptions { Issuer = Issuer }));
        Assert.Throws<InvalidOperationException>(() => AuthTokenValidation.CreateParameters(new AuthTokenValidationOptions { Issuer = Issuer, PublicKeysBase64 = { "bm90IGEga2V5" } }));
    }
}
