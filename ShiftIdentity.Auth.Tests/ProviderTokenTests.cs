using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// ID tokens a host's native apps got from Google or Microsoft themselves, checked against a local key that stands in for
/// the provider's published ones.
/// </summary>
public sealed class ProviderTokenTests
{
    private const string Server = "server-client";
    private const string Android = "android-client";
    private const string Ios = "ios-client";
    private const string Tenant = "8f0b6a1c-6f5c-4a43-9b3e-1f2a3b4c5d6e";
    private const string Person = "2c1d5b8e-3a4f-4b6c-8d9e-0a1b2c3d4e5f";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly RsaSecurityKey providerKey = new(RSA.Create(2048)) { KeyId = "provider-key" };

    private StaticConfigurationManager<OpenIdConnectConfiguration> Metadata()
    {
        var configuration = new OpenIdConnectConfiguration();

        configuration.SigningKeys.Add(providerKey);

        return new(configuration);
    }

    private string Token(string issuer, string audience, Dictionary<string, object> claims) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(providerKey, SecurityAlgorithms.RsaSha256),
        });

    private GoogleTokenClient Google(params string[] apps) =>
        new(new(Server, "secret") { AppClientIds = apps }, new HttpClient(), Metadata());

    private static Dictionary<string, object> GoogleClaims(string? azp)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "1234567890",
            ["email"] = "person@example.com",
            ["email_verified"] = true,
            ["nonce"] = "nonce",
        };

        if (azp is not null)
            claims["azp"] = azp;

        return claims;
    }

    [Fact]
    public async Task A_Google_token_from_a_native_app_of_the_host_is_accepted_and_one_from_any_other_app_refused()
    {
        var client = Google(" " + Android + " ", Ios);

        // Android asks for a token for the server: the server is the audience, the app the authorized party.
        Assert.NotNull(await client.ValidateAsync(Token(GoogleLogin.Issuer, Server, GoogleClaims(Android)), "nonce", Ct));

        // An iOS app without a server client: the app is both.
        Assert.NotNull(await client.ValidateAsync(Token(GoogleLogin.Issuer, Ios, GoogleClaims(Ios)), "nonce", Ct));

        Assert.Null(await client.ValidateAsync(Token(GoogleLogin.Issuer, Server, GoogleClaims("another-app")), "nonce", Ct));
        Assert.Null(await client.ValidateAsync(Token(GoogleLogin.Issuer, "another-app", GoogleClaims(null)), "nonce", Ct));
        Assert.Null(await client.ValidateAsync(Token(GoogleLogin.Issuer, Server, GoogleClaims(Android)), "other-nonce", Ct));

        // A host that names no app accepts its server's tokens only, as before.
        Assert.Null(await Google().ValidateAsync(Token(GoogleLogin.Issuer, Server, GoogleClaims(Android)), "nonce", Ct));
        Assert.NotNull(await Google().ValidateAsync(Token(GoogleLogin.Issuer, Server, GoogleClaims(Server)), "nonce", Ct));
    }

    [Fact]
    public async Task A_Microsoft_token_for_a_native_app_of_the_host_is_accepted()
    {
        var claims = new Dictionary<string, object>
        {
            ["tid"] = Tenant,
            ["oid"] = Person,
            ["nonce"] = "nonce",
        };

        var issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0";

        var withApp = new MicrosoftTokenClient(new(Server, "secret") { AppClientIds = [Android] }, new HttpClient(), Metadata());
        var serverOnly = new MicrosoftTokenClient(new(Server, "secret"), new HttpClient(), Metadata());

        Assert.NotNull(await withApp.ValidateAsync(Token(issuer, Android, claims), "nonce", Ct));
        Assert.Null(await serverOnly.ValidateAsync(Token(issuer, Android, claims), "nonce", Ct));
    }
}
