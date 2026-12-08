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
/// Sign in with Microsoft: where the browser goes and what a validated ID token says. Any work, school or personal
/// Microsoft account may sign in (the "common" endpoint); which account it reaches is the host's decision.
/// </summary>
public static class MicrosoftLogin
{
    /// <summary>The "common" endpoint's OpenID Connect authority.</summary>
    public const string Authority = "https://login.microsoftonline.com/common/v2.0";

    /// <summary>The tenant that holds every personal Microsoft account. Microsoft verifies those accounts' email addresses.</summary>
    public const string ConsumerTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";

    private const string AuthorizeEndpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";

    /// <summary>The authorize URL of a sign-in. Microsoft asks which account to use, so a shared computer never continues as whoever signed in there last.</summary>
    public static string AuthorizeUrl(string clientId, string state, string nonce, string codeChallenge, string redirectUri) =>
        AuthorizeEndpoint + QueryString.Create(new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        }).ToUriComponent();

    /// <summary>
    /// The authorize URL of a re-authentication (an administrator confirmation, for example): the same request, but
    /// Microsoft must authenticate the person again (<c>prompt=login</c>) rather than reuse its own session, and it is
    /// pointed at the account (<paramref name="loginHint"/>) and its domain (<paramref name="domainHint"/>).
    /// </summary>
    public static string ReauthenticationUrl(string clientId, string state, string nonce, string codeChallenge, string redirectUri,
        string? loginHint, string? domainHint) =>
        AuthorizeEndpoint + QueryString.Create(new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "login",
            ["login_hint"] = loginHint,
            ["domain_hint"] = domainHint,
        }.Where(x => x.Value is not null)).ToUriComponent();

    /// <summary>
    /// The identity in a validated token, or null when it has no single valid <c>tid</c> and <c>oid</c>. An email counts
    /// as verified only when Microsoft says so: a personal account's (Microsoft verified it at sign-up), or a work or
    /// school account's with <c>xms_edov</c> true (the domain's owner). A directory administrator can set any unverified
    /// email on a user, so anything else is not proof of the address.
    /// </summary>
    public static ProviderIdentity? Read(ClaimsIdentity claims)
    {
        var tenant = One(claims, "tid");
        var objectID = One(claims, "oid");

        if (!Guid.TryParse(tenant, out var tenantID) || !Guid.TryParse(objectID, out var objectGuid))
            return null;

        var email = ReadEmail(claims);
        var tenantText = tenantID.ToString("D");
        var personal = tenantText == ConsumerTenant;
        var verified = email is not null && (personal || IsTrue(One(claims, "xms_edov")));

        return new(tenantText, objectGuid.ToString("D"), email, verified, personal)
        {
            AuthenticatedAt = ReadAuthenticationTime(claims),
            Guest = IsGuest(claims, tenantText),
        };
    }

    /// <summary>
    /// Whether the account is a guest in the tenant that issued the token: <c>tid</c> is that tenant, while <c>idp</c>
    /// names where the person actually signed in (another tenant, or live.com for a personal account). A tenant's own
    /// users carry no <c>idp</c>, or one naming the tenant itself. A guest is never that tenant's user for the
    /// trusted-tenant rules: its sign-in followed its home's policy, not the tenant's.
    /// </summary>
    internal static bool IsGuest(ClaimsIdentity claims, string tenant) =>
        claims.FindAll("idp").Select(x => x.Value).ToArray() is { Length: > 0 } providers &&
        !providers.All(x => x.Contains(tenant, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Redeems the code at Microsoft's token endpoint and validates the ID token against Microsoft's published keys.</summary>
/// <param name="client">The host's app registration.</param>
/// <param name="http">The client for Microsoft's endpoints.</param>
/// <param name="metadata">Where Microsoft's signing keys come from; by default its published OpenID Connect metadata.</param>
public sealed class MicrosoftTokenClient(ProviderClient client, HttpClient http,
    IConfigurationManager<OpenIdConnectConfiguration>? metadata = null) : IProviderTokenClient
{
    private readonly IConfigurationManager<OpenIdConnectConfiguration> metadata = metadata ??
        new ConfigurationManager<OpenIdConnectConfiguration>(
            MicrosoftLogin.Authority + "/.well-known/openid-configuration",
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
            ["scope"] = "openid profile email",
        });

        using var response = await http.PostAsync("https://login.microsoftonline.com/common/oauth2/v2.0/token", request, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return null;

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);

        if (body?.IdToken is not { Length: > 0 } idToken)
            return null;

        return await ValidateAsync(idToken, nonce, cancellationToken);
    }

    /// <summary>
    /// Validates an ID token (signature, audience, issuer for its own tenant, lifetime, nonce) and reads it: one this client
    /// redeemed, or one a native app of the host got from Microsoft itself (<see cref="ProviderClient.AppClientIds"/>).
    /// </summary>
    public async Task<ProviderIdentity?> ValidateAsync(string idToken, string nonce, CancellationToken cancellationToken)
    {
        var configuration = await metadata.GetConfigurationAsync(cancellationToken);

        var parameters = new TokenValidationParameters
        {
            ValidAudiences = client.AcceptedClientIds,
            ValidateAudience = true,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            // The common endpoint signs for every tenant: the issuer must name the token's own tenant.
            ValidateIssuer = true,
            IssuerValidator = CheckIssuer,
        };

        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(idToken, parameters);

        if (!result.IsValid || !NonceMatches(result.ClaimsIdentity, nonce))
            return null;

        return MicrosoftLogin.Read(result.ClaimsIdentity);
    }

    private static string CheckIssuer(string issuer, SecurityToken token, TokenValidationParameters parameters)
    {
        var matches = token is JsonWebToken jwt &&
            jwt.TryGetPayloadValue<string>("tid", out var tid) &&
            Guid.TryParse(tid, out _) &&
            issuer == $"https://login.microsoftonline.com/{tid}/v2.0";

        if (!matches)
            throw new SecurityTokenInvalidIssuerException("The issuer does not match the token's tenant.");

        return issuer;
    }

    private sealed record TokenResponse([property: JsonPropertyName("id_token")] string? IdToken);
}
