using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using static ShiftSoftware.ShiftIdentity.Auth.ExternalLogins.ProviderClaims;

namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>
/// Sign in with Google: where the browser goes and what a validated ID token says. Any Google account may sign in;
/// which account it reaches is the host's decision.
/// </summary>
public static class GoogleLogin
{
    /// <summary>Google's issuer, and the directory every Google identity is recorded under.</summary>
    public const string Issuer = "https://accounts.google.com";

    /// <summary>Google's issuer as some tokens carry it, without the scheme.</summary>
    public const string ShortIssuer = "accounts.google.com";

    private const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    /// <summary>
    /// The authorize URL of a sign-in. Only the email is asked for, and no offline access: the host never calls Google
    /// again. Google asks which account to use, so a shared computer never continues as whoever signed in there last.
    /// </summary>
    public static string AuthorizeUrl(string clientId, string state, string nonce, string codeChallenge, string redirectUri) =>
        AuthorizeEndpoint + QueryString.Create(new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        }).ToUriComponent();

    /// <summary>
    /// The authorize URL of a re-authentication. Google has no <c>prompt=login</c>: <c>max_age=0</c> asks it to
    /// authenticate the person again, and the <c>claims</c> request asks for <c>auth_time</c> in the ID token, which
    /// Google sends only when asked.
    /// </summary>
    public static string ReauthenticationUrl(string clientId, string state, string nonce, string codeChallenge, string redirectUri, string? loginHint) =>
        AuthorizeEndpoint + QueryString.Create(new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
            ["max_age"] = "0",
            ["login_hint"] = loginHint,
            ["claims"] = """{"id_token":{"auth_time":{"essential":true}}}""",
        }.Where(x => x.Value is not null)).ToUriComponent();

    /// <summary>
    /// The identity in a validated token, bound to Google's issuer and <c>sub</c> (stable, never reused, the same for
    /// every OAuth client). The email counts as verified when Google says so (<c>email_verified</c>): a Gmail or
    /// Workspace address, or another address Google checked when the account was made. An account in a Workspace or
    /// Cloud Identity organization (<c>hd</c>) is a work or school account.
    /// </summary>
    public static ProviderIdentity? Read(ClaimsIdentity claims)
    {
        if (One(claims, "iss") is not (Issuer or ShortIssuer))
            return null;

        var subject = One(claims, "sub");

        if (subject is not { Length: > 0 and <= 255 } || subject.Any(x => x is < '!' or > '~'))
            return null;

        var email = ReadEmail(claims);
        var verified = email is not null && IsTrue(One(claims, "email_verified"));
        var workspace = !string.IsNullOrWhiteSpace(One(claims, "hd"));

        return new(Issuer, subject, email, verified, !workspace) { AuthenticatedAt = ReadAuthenticationTime(claims) };
    }
}

/// <summary>Redeems the code at Google's token endpoint and validates the ID token against Google's published keys.</summary>
/// <param name="client">The host's OAuth client.</param>
/// <param name="http">The client for Google's endpoints.</param>
/// <param name="metadata">Where Google's signing keys come from; by default its published OpenID Connect metadata.</param>
public sealed class GoogleTokenClient(ProviderClient client, HttpClient http,
    IConfigurationManager<OpenIdConnectConfiguration>? metadata = null) : IProviderTokenClient
{
    private readonly IConfigurationManager<OpenIdConnectConfiguration> metadata = metadata ??
        new ConfigurationManager<OpenIdConnectConfiguration>(
            GoogleLogin.Issuer + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(http) { RequireHttps = true });

    /// <inheritdoc />
    public async Task<ProviderIdentity?> RedeemAsync(string code, string codeVerifier, string redirectUri, string nonce, CancellationToken cancellationToken)
    {
        var request = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = client.ClientId,
            ["client_secret"] = client.ClientSecret,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
        });

        using var response = await http.PostAsync("https://oauth2.googleapis.com/token", request, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return null;

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);

        if (body?.IdToken is not { Length: > 0 } idToken)
            return null;

        return await ValidateAsync(idToken, nonce, cancellationToken);
    }

    /// <summary>
    /// Validates an ID token (signature, audience, issuer, lifetime, nonce, authorized party) and reads it: one this client
    /// redeemed, or one a native app of the host got from Google itself (<see cref="ProviderClient.AppClientIds"/>), with
    /// the nonce the host gave the app for this sign-in.
    /// </summary>
    public async Task<ProviderIdentity?> ValidateAsync(string idToken, string nonce, CancellationToken cancellationToken)
    {
        var configuration = await metadata.GetConfigurationAsync(cancellationToken);
        var accepted = client.AcceptedClientIds;

        var parameters = new TokenValidationParameters
        {
            ValidAudiences = accepted,
            ValidateAudience = true,
            ValidIssuers = [GoogleLogin.Issuer, GoogleLogin.ShortIssuer],
            ValidateIssuer = true,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        };

        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(idToken, parameters);

        if (!result.IsValid || !NonceMatches(result.ClaimsIdentity, nonce))
            return null;

        // The party the token was issued to, when named, is this client or one of the host's apps.
        var parties = result.ClaimsIdentity.FindAll("azp").ToArray();

        if (parties.Length > 1 || parties is [var party] && !accepted.Contains(party.Value, StringComparer.Ordinal))
            return null;

        return GoogleLogin.Read(result.ClaimsIdentity);
    }

    private sealed record TokenResponse([property: JsonPropertyName("id_token")] string? IdToken);
}
