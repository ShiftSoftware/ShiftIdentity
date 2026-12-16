using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>Signs only admitted immutable state; v2 refresh validation never upgrades missing context.</summary>
internal sealed class AdmissionTokenCodec(IdentityAdmissionOptions options, TimeProvider clock)
{
    internal const string Version = "shift_sv";
    internal const string Policy = "shift_policy";
    internal const string Client = "shift_client";
    internal const string Resource = "shift_resource";
    internal const string External = "shift_external";
    internal const string Purpose = "shift_purpose";
    internal const string Schema = "shift_schema";
    internal const string Factor = "shift_factor";
    internal const string Mfa = "shift_mfa";
    internal const string Route = "shift_route";
    internal const string UserID = "shift_uid";
    internal const string AppBinding = "shift_app";
    internal const string LegacyCompatibility = "shift_legacy_until";
    // The Microsoft tenant of a Microsoft session's account. Only Microsoft sessions carry it.
    internal const string Tenant = "shift_tenant";
    // A provider session whose authentication time is a fresh sign-in at that provider, made to confirm an administrator.
    internal const string Confirmed = "shift_confirmed";
    // The signed-in device's session. Only tokens issued with refresh token rotation on carry it: an access token, and a
    // refresh token, whose jti is then the session's current token ID.
    internal const string SessionID = "sid";

    /// <summary>
    /// Both tokens with rotation off: signed, the refresh token carrying the sign-in, and no session (no <c>sid</c>).
    /// </summary>
    public TokenDTO Issue(IssuanceDecision decision)
    {
        var proof = decision.Proof;
        var now = decision.AdmittedAt;

        CheckIssuable(proof, now);

        var common = CommonClaims(proof);
        var accessClaims = common.Concat(decision.Claims).Append(new Claim(Purpose, "access"));
        var accessExpiresAt = Deadline(now, options.AccessLifetimeSeconds, proof.LegacyCompatibilityExpiresAt);
        var refreshExpiresAt = Deadline(now, options.RefreshLifetimeSeconds, proof.LegacyCompatibilityExpiresAt);

        // The access token is signed through the key ring, so its header names the key (kid); the payload is as before.
        var access = AccessKeys.WriteToken(
            options.Issuer,
            proof.Audience,
            Stamped(accessClaims, now),
            now.UtcDateTime,
            accessExpiresAt.UtcDateTime);

        var refresh = Encode(common.Append(new Claim(Purpose, "refresh")), options.RefreshAudience, now, refreshExpiresAt,
            new SigningCredentials(new SymmetricSecurityKey(options.RefreshKey), SecurityAlgorithms.HmacSha512));

        return new TokenDTO
        {
            Token = access,
            RefreshToken = refresh,
            TokenLifeTimeInSeconds = Lifetime(now, accessExpiresAt, options.AccessLifetimeSeconds, proof.LegacyCompatibilityExpiresAt),
            RefreshTokenLifeTimeInSeconds = Lifetime(now, refreshExpiresAt, options.RefreshLifetimeSeconds, proof.LegacyCompatibilityExpiresAt),
            UserData = UserData(decision),
        };
    }

    /// <summary>
    /// A session's access token: the subject, the audience and every claim the signed format carried; the sessions add
    /// <c>sid</c>, <c>jti</c>, <c>iat</c>, <c>nbf</c> and <c>exp</c>.
    /// </summary>
    public AuthAccessToken AccessToken(IssuanceDecision decision)
    {
        var proof = decision.Proof;

        CheckIssuable(proof, decision.AdmittedAt);

        var claims = CommonClaims(proof)
            .Where(x => x.Type != "sub")
            .Concat(decision.Claims)
            .Append(new Claim(Purpose, "access"))
            .ToList();

        return new(proof.Subject, claims)
        {
            Audience = proof.Audience,
        };
    }

    /// <summary>
    /// The answer to a sign-in or a refresh with rotation on, in the shape it always had: the session's access token, and
    /// a signed refresh token carrying the sign-in as before, plus the session (<c>sid</c>) and the session's current
    /// token ID (<c>jti</c>), which the session holds as a hash.
    /// </summary>
    public TokenDTO Answer(IssuanceDecision decision, AuthTokens tokens, long sessionID)
    {
        var now = decision.AdmittedAt;
        var deadline = decision.Proof.LegacyCompatibilityExpiresAt;
        var refreshExpiresAt = tokens.RefreshTokenExpiresAt ?? Deadline(now, options.RefreshLifetimeSeconds, deadline);

        var claims = CommonClaims(decision.Proof)
            .Append(new Claim(Purpose, "refresh"))
            .Append(new Claim(SessionID, sessionID.ToString(CultureInfo.InvariantCulture)));

        var refresh = Encode(
            claims,
            options.RefreshAudience,
            now,
            refreshExpiresAt,
            new SigningCredentials(new SymmetricSecurityKey(options.RefreshKey), SecurityAlgorithms.HmacSha512),
            tokens.RefreshTokenID);

        return new TokenDTO
        {
            Token = tokens.AccessToken,
            RefreshToken = refresh,
            TokenLifeTimeInSeconds = Lifetime(now, tokens.AccessTokenExpiresAt, options.AccessLifetimeSeconds, deadline),
            RefreshTokenLifeTimeInSeconds = Lifetime(now, refreshExpiresAt, options.RefreshLifetimeSeconds, deadline),
            UserData = UserData(decision),
        };
    }

    private void CheckIssuable(SessionProof proof, DateTimeOffset now)
    {
        if (proof.UserID <= 0 || string.IsNullOrWhiteSpace(proof.Subject) || proof.SecurityVersion < 1 || proof.PolicyRevision != options.PolicyRevision ||
            options.AccessLifetimeSeconds is < 1 or > 900 || options.RefreshLifetimeSeconds < 1 ||
            options.RefreshKey.Length < 64 || options.OperationKey.Length < 32 ||
            proof.LegacyCompatibilityExpiresAt is { } compatibilityDeadline && compatibilityDeadline <= now ||
            proof.Tenant is not null && (proof.Provider != Core.Authentication.SignInProvider.Microsoft || !IsTenant(proof.Tenant)) ||
            proof.ProviderConfirmed && proof.Provider is null)
            throw new InvalidOperationException("Invalid admission configuration.");
    }

    private static List<Claim> CommonClaims(SessionProof proof)
    {
        var common = new List<Claim>
        {
            new("sub", proof.Subject), new(UserID, proof.UserID.ToString(CultureInfo.InvariantCulture)),
            new(Schema, "2"), new(Version, proof.SecurityVersion.ToString(CultureInfo.InvariantCulture)),
            new(Policy, proof.PolicyRevision.ToString(CultureInfo.InvariantCulture)),
            new(Factor, proof.FactorGeneration.ToString(CultureInfo.InvariantCulture)),
            new(Mfa, proof.MfaSatisfied ? "true" : "false"), new(Route, RouteOf(proof.Provider)),
            new(Client, proof.ClientID), new(Resource, proof.Audience),
            new(External, proof.External ? "true" : "false"),
            new("auth_time", proof.AuthenticatedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
        };
        if (proof.AppBinding is not null) common.Add(new(AppBinding, proof.AppBinding));
        if (proof.Tenant is not null) common.Add(new(Tenant, proof.Tenant));
        if (proof.ProviderConfirmed) common.Add(new(Confirmed, "true"));
        if (proof.LegacyCompatibilityExpiresAt is { } legacyDeadline)
            common.Add(new(LegacyCompatibility, legacyDeadline.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        return common;
    }

    private static TokenUserDataDTO UserData(IssuanceDecision decision) => new()
    {
        ID = decision.Proof.UserID.ToString(CultureInfo.InvariantCulture),
        Username = decision.Username,
        FullName = decision.FullName,
        CompanyType = decision.CompanyType,
        Emails = decision.Email is null ? null! : [new EmailDTO { Email = decision.Email }],
        Phones = decision.Phone is null ? null! : [new PhoneDTO { Phone = decision.Phone }],
        UserSignature = string.IsNullOrWhiteSpace(decision.Signature) ? null :
            JsonSerializer.Deserialize<IEnumerable<ShiftSoftware.ShiftEntity.Model.Dtos.ShiftFileDTO>>(decision.Signature),
    };

    public SessionProof? ValidateRefresh(string token, AuthenticationClient client) => ValidateCredential(token, client, false)?.Proof;

    // The deployed refresh request has no AppId. Read its context only after signature and schema validation.
    public SessionProof? ValidateRefresh(string token) => ValidateCredential(token, null, false)?.Proof;

    /// <summary>
    /// A refresh token with its session and token ID when it has them, checked as <see cref="ValidateRefresh(string)"/>
    /// checks it except that an expired one is returned too, with its expiry, so that its session can be ended.
    /// </summary>
    public SignedInContext? ReadRefresh(string token) => ValidateCredential(token, null, false, allowExpired: true);

    public SignedInContext? ValidateAccess(string token, AuthenticationClient client) => ValidateCredential(token, client, true);

    private SignedInContext? ValidateCredential(string token, AuthenticationClient? client, bool access, bool allowExpired = false)
    {
        try
        {
            if (string.IsNullOrEmpty(token) || token.Length > 16384) return null;

            // An access token is checked against the ring's keys: the signing key's and any key still accepted during
            // a rotation. A token without kid (issued before key IDs) is tried against each of them.
            IEnumerable<SecurityKey> keys = access ? AccessKeys.ValidationKeys : [new SymmetricSecurityKey(options.RefreshKey)];

            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16384 };
            // JWT libraries may collapse duplicate JSON properties. Refuse them before relying on claims.
            var pieces = token.Split('.');
            if (pieces.Length != 3) return null;
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(pieces[1]));
            if (payload.RootElement.ValueKind != JsonValueKind.Object) return null;
            var names = payload.RootElement.EnumerateObject().Select(x => x.Name).ToArray();
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length) return null;

            var parameters = new TokenValidationParameters
            {
                ValidIssuer = options.Issuer,
                ValidAudience = access ? client!.Audience : options.RefreshAudience,
                IssuerSigningKeys = keys,
                TryAllIssuerSigningKeys = true,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateIssuerSigningKey = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [access ? SecurityAlgorithms.RsaSha256 : SecurityAlgorithms.HmacSha512],
                ClockSkew = TimeSpan.Zero,
                LifetimeValidator = (nbf, exp, _, _) =>
                    nbf is not null &&
                    exp is not null &&
                    nbf <= clock.GetUtcNow().UtcDateTime &&
                    (allowExpired || exp > clock.GetUtcNow().UtcDateTime),
            };

            var principal = handler.ValidateToken(token, parameters, out _);

            string? Single(string type) => principal.FindAll(type).Select(c => c.Value).ToArray() is [var value] ? value : null;
            if (Single(Client) is not { Length: > 0 and <= 255 } clientID || string.IsNullOrWhiteSpace(clientID) ||
                Single(Resource) is not { Length: > 0 and <= 255 } audience || string.IsNullOrWhiteSpace(audience) ||
                Single(External) is not ("true" or "false")) return null;
            client ??= new(clientID, audience, Single(External) == "true");
            if (Single(Schema) != "2" || Single(Purpose) != (access ? "access" : "refresh") || !TryReadRoute(Single(Route), out var provider) ||
                Single(Client) != client.ID || Single(Resource) != client.Audience ||
                Single(External) != (client.External ? "true" : "false")) return null;
            if (string.IsNullOrWhiteSpace(Single("sub")) || !long.TryParse(Single(UserID), out var userID) || userID <= 0 ||
                !long.TryParse(Single(Version), out var version) || version < 1 ||
                !long.TryParse(Single(Policy), out var policy) || policy < 1 ||
                !long.TryParse(Single(Factor), out var factor) || factor < 1 ||
                !long.TryParse(Single("auth_time"), out var authenticated) || !long.TryParse(Single("exp"), out var expiry) ||
                Single(Mfa) is not ("true" or "false")) return null;
            var authTime = DateTimeOffset.FromUnixTimeSeconds(authenticated);
            if (authTime > clock.GetUtcNow()) return null;
            var appBindings = principal.FindAll(AppBinding).Select(c => c.Value).ToArray();
            if (appBindings.Length > 1 || (appBindings.Length == 1 &&
                (!client.External || appBindings[0].Length != 64 || !appBindings[0].All(char.IsAsciiHexDigit)))) return null;
            var compatibilityClaims = principal.FindAll(LegacyCompatibility).Select(c => c.Value).ToArray();
            DateTimeOffset? compatibilityDeadline = null;
            if (compatibilityClaims.Length > 1) return null;
            if (compatibilityClaims.Length == 1)
            {
                if (!long.TryParse(compatibilityClaims[0], NumberStyles.None, CultureInfo.InvariantCulture, out var deadlineSeconds))
                    return null;
                compatibilityDeadline = DateTimeOffset.FromUnixTimeSeconds(deadlineSeconds);
                if ((!allowExpired && compatibilityDeadline <= clock.GetUtcNow()) || DateTimeOffset.FromUnixTimeSeconds(expiry) > compatibilityDeadline)
                    return null;
            }
            var tenants = principal.FindAll(Tenant).Select(c => c.Value).ToArray();
            if (tenants.Length > 1 || (tenants.Length == 1 &&
                (provider != Core.Authentication.SignInProvider.Microsoft || !IsTenant(tenants[0])))) return null;
            var confirmed = principal.FindAll(Confirmed).Select(c => c.Value).ToArray();
            if (confirmed.Length > 1 || (confirmed.Length == 1 && (confirmed[0] != "true" || provider is null))) return null;
            // A token issued with rotation on names its session; a refresh token's jti is then the session's token ID.
            var sessions = principal.FindAll(SessionID).Select(c => c.Value).ToArray();
            long? sessionID = null;
            string? tokenID = null;
            if (sessions.Length > 1) return null;
            if (sessions.Length == 1)
            {
                if (!long.TryParse(sessions[0], NumberStyles.None, CultureInfo.InvariantCulture, out var sid) || sid < 1)
                    return null;
                sessionID = sid;
                if (!access && (tokenID = Single("jti")) is not { Length: > 0 and <= 128 })
                    return null;
            }
            return new(new(userID, version, policy, factor, Single(Mfa) == "true", authTime, client.ID, client.Audience,
                client.External, Single("sub")!, appBindings.SingleOrDefault(), compatibilityDeadline, provider, tenants.SingleOrDefault(),
                confirmed.Length == 1), DateTimeOffset.FromUnixTimeSeconds(expiry), sessionID, tokenID);
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException or FormatException or JsonException)
        {
            return null;
        }
    }

    // The route names how the session's account was proved: "local" (password, with any MFA) or the sign-in provider.
    internal static string RouteOf(Core.Authentication.SignInProvider? provider) => provider switch
    {
        null => "local",
        { } signedIn => ProviderSignIn.RouteName(signedIn)
    };

    // A tenant is written as Microsoft's lowercase hyphenated GUID, so a trusted tenant matches it exactly.
    private static bool IsTenant(string value) => Guid.TryParseExact(value, "D", out var id) && id.ToString("D") == value;

    private static bool TryReadRoute(string? value, out Core.Authentication.SignInProvider? provider)
    {
        provider = ProviderSignIn.FromRouteName(value);
        return value == "local" || provider is not null;
    }

    internal SigningKeyRing AccessKeys => AccessSigningKeys.For(options.AccessPrivateKey, options.AcceptedAccessPublicKeys);

    // Every token has a jti: a new GUID, or the session's token ID for a refresh token issued with rotation on.
    private static IEnumerable<Claim> Stamped(IEnumerable<Claim> claims, DateTimeOffset now, string? tokenID = null)
    {
        var issuedAt = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        return claims
            .Append(new("jti", tokenID ?? Guid.NewGuid().ToString("N")))
            .Append(new("iat", issuedAt, ClaimValueTypes.Integer64));
    }

    private string Encode(IEnumerable<Claim> claims, string audience, DateTimeOffset now, DateTimeOffset expiresAt, SigningCredentials key,
        string? tokenID = null)
    {
        var jwt = new JwtSecurityToken(options.Issuer, audience, Stamped(claims, now, tokenID), now.UtcDateTime, expiresAt.UtcDateTime, key);

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private static DateTimeOffset Deadline(DateTimeOffset now, int lifetimeSeconds, DateTimeOffset? compatibilityDeadline) =>
        compatibilityDeadline is { } deadline && deadline < now.AddSeconds(lifetimeSeconds)
            ? deadline : now.AddSeconds(lifetimeSeconds);

    private static long Lifetime(DateTimeOffset now, DateTimeOffset expiresAt, int configured, DateTimeOffset? compatibilityDeadline) =>
        compatibilityDeadline is null ? configured : Math.Max(0, expiresAt.ToUnixTimeSeconds() - now.ToUnixTimeSeconds());
}
