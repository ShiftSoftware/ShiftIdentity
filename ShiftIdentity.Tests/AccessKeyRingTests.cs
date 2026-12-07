using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// ShiftIdentity signs access tokens through the ShiftIdentity.Auth key ring: each token names its key (kid), and
/// the checks accept the keys of a rotation. Payload and claims are pinned elsewhere (IssuedSessionClaimsTests);
/// these tests pin the key handling.
/// </summary>
[Trait("Category", "Policy")]
public sealed class AccessKeyRingTests
{
    private const string Issuer = "https://identity.invalid";
    // The host check reads the real clock, so tokens are issued at the real time.
    private readonly ControlledClock clock = new(DateTimeOffset.UtcNow);
    private readonly AuthenticationClient client = new("test-client", "test-api");

    private static (byte[] Private, string Public) NewKey()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportRSAPrivateKey(), Convert.ToBase64String(rsa.ExportRSAPublicKey()));
    }

    private static readonly (byte[] Private, string Public) First = NewKey();
    private static readonly (byte[] Private, string Public) Second = NewKey();

    private static IdentityAdmissionOptions Options((byte[] Private, string Public) key, params string[] accepted) =>
        new(Issuer, "identity-refresh", key.Private, RandomNumberGenerator.GetBytes(64), RandomNumberGenerator.GetBytes(32),
            AcceptedAccessPublicKeys: accepted);

    private string Issue(IdentityAdmissionOptions options)
    {
        var proof = new SessionProof(42, 1, 1, 1, false, clock.GetUtcNow().AddSeconds(-5), client.ID, client.Audience, false, "encoded-user");
        return new AdmissionTokenCodec(options, clock).Issue(new IssuanceDecision(proof, "synthetic", "Synthetic User", [], clock.GetUtcNow())).Token;
    }

    [Fact]
    public void The_authority_names_its_signing_key_in_every_access_token()
    {
        var token = Issue(Options(First));

        Assert.Equal(AuthSigningKeys.FromPublicKey(First.Public).KeyId, new JwtSecurityTokenHandler().ReadJwtToken(token).Header.Kid);
    }

    [Fact]
    public void The_authority_accepts_the_tokens_of_an_accepted_key_and_only_while_it_is_listed()
    {
        var signedByFirst = Issue(Options(First));

        Assert.NotNull(new AdmissionTokenCodec(Options(Second, First.Public), clock).ValidateAccess(signedByFirst, client));
        Assert.Null(new AdmissionTokenCodec(Options(Second), clock).ValidateAccess(signedByFirst, client));
        // The other direction of the same rotation: the new key's tokens while the old key still signs.
        Assert.NotNull(new AdmissionTokenCodec(Options(First, Second.Public), clock).ValidateAccess(Issue(Options(Second)), client));
    }

    [Fact]
    public void The_authority_reads_accepted_keys_from_the_token_settings()
    {
        var configuration = AuthorityRegistrationTestsConfiguration();
        configuration.Token.AcceptedRSAPublicKeysBase64 = [Second.Public, " "];

        var options = IdentityAuthorityRegistration.Create(configuration).Options;

        Assert.Equal([Second.Public], options.AcceptedAccessPublicKeys);
    }

    private static ShiftSoftware.ShiftIdentity.Core.ShiftIdentityConfiguration AuthorityRegistrationTestsConfiguration() => new()
    {
        Token = new() { Issuer = Issuer, Audience = "configured-api", ExpireSeconds = 600, RSAPrivateKeyBase64 = Convert.ToBase64String(First.Private) },
        RefreshToken = new() { Issuer = Issuer, Audience = "configured-refresh", ExpireSeconds = 3600, Key = "legacy-refresh-key-" + new string('x', 60) },
        TemporaryTokenSettings = new() { Issuer = Issuer, Audience = "temporary", ExpireSeconds = 300, Key = "legacy-temporary-key-" + new string('y', 60) },
        Security = new(), SASToken = new() { Key = "sas", ExpiresInSeconds = 3600 },
        HashIdSettings = new() { AcceptUnencodedIds = true, UserIdsSalt = "synthetic", UserIdsMinHashLength = 5 },
        MfaSettings = new() { Enabled = false }, ActionTrees = [],
        FactorProtection = new() { ActiveKeyId = "k1", Keys = new() { ["k1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } },
        Authority = new() { Enabled = true, ClientId = "identity-host", RefreshKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
            OperationKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }
    };

    [Fact]
    public void The_legacy_issuer_names_its_signing_key_too()
    {
        var configuration = AuthorityRegistrationTestsConfiguration();
        var hashIds = new ShiftSoftware.ShiftEntity.Core.HashIdService(Microsoft.Extensions.Options.Options.Create(new ShiftSoftware.ShiftEntity.Core.ShiftEntityOptions()));
        var user = new ShiftSoftware.ShiftIdentity.Data.Entities.User { ID = 42, Username = "synthetic", FullName = "Synthetic User", IsActive = true,
            RegionID = 1, CompanyID = 2, CompanyBranchID = 3 };

        var token = new ShiftSoftware.ShiftIdentity.AspNetCore.Services.TokenService(configuration, hashIds).GenerateToken(user).Token;

        var read = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal(AuthSigningKeys.FromPublicKey(First.Public).KeyId, read.Header.Kid);
        // The legacy payload has no audience and no start, as before.
        Assert.Empty(read.Audiences);
        Assert.False(read.Payload.ContainsKey("nbf"));
    }

    private static ServiceProvider Host(Action<ShiftIdentityBearerOptions> configure)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddControllers().AddShiftIdentity(Issuer, configure);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_host_accepts_every_listed_key_and_keeps_Bearer_as_the_default_unless_told_otherwise()
    {
        using var asDefault = Host(o => { o.PublicKeysBase64.Add(First.Public); o.PublicKeysBase64.Add(Second.Public); });
        var authentication = asDefault.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme, authentication.DefaultAuthenticateScheme);
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme, authentication.DefaultChallengeScheme);

        var parameters = asDefault.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        foreach (var key in new[] { First, Second })
        {
            var token = Issue(Options(key));
            var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);
            Assert.True(result.IsValid, result.Exception?.Message);
        }

        using var notDefault = Host(o => { o.PublicKeysBase64.Add(First.Public); o.UseAsDefaultScheme = false; });
        authentication = notDefault.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Null(authentication.DefaultAuthenticateScheme);
        Assert.Null(authentication.DefaultChallengeScheme);
        Assert.NotNull(await notDefault.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(JwtBearerDefaults.AuthenticationScheme));
    }

    [Fact]
    public void A_host_without_a_key_is_refused_at_registration()
    {
        Assert.Throws<InvalidOperationException>(() => Host(_ => { }));
    }
}
