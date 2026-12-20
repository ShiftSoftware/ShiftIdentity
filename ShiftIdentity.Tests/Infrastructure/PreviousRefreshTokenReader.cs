using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;

namespace ShiftIdentity.Tests.Infrastructure;

/// <summary>
/// How the authority read its refresh tokens when it signed them itself, copied as it was. A server of that version beside
/// a new one, or brought back after it, must read the new server's tokens. Do not bring it up to date with the codec.
/// </summary>
internal static class PreviousRefreshTokenReader
{
    // The names as they were, not the codec's constants: a renamed one must not change this copy.
    private const string Version = "shift_sv";
    private const string Policy = "shift_policy";
    private const string Client = "shift_client";
    private const string Resource = "shift_resource";
    private const string External = "shift_external";
    private const string Purpose = "shift_purpose";
    private const string Schema = "shift_schema";
    private const string Factor = "shift_factor";
    private const string Mfa = "shift_mfa";
    private const string Route = "shift_route";
    private const string UserID = "shift_uid";
    private const string AppBinding = "shift_app";
    private const string LegacyCompatibility = "shift_legacy_until";
    private const string Tenant = "shift_tenant";
    private const string Confirmed = "shift_confirmed";
    private const string SessionID = "sid";

#pragma warning disable CS0162 // Unreachable code: the copy also read access tokens.
    internal static SignedInContext? Read(string token, IdentityAdmissionOptions options, TimeProvider clock, bool allowExpired = true)
    {
        const bool access = false;
        AuthenticationClient? client = null;

        try
        {
            if (string.IsNullOrEmpty(token) || token.Length > 16384) return null;

            IEnumerable<SecurityKey> keys = [new SymmetricSecurityKey(options.RefreshKey)];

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
                ValidAudience = options.RefreshAudience,
                IssuerSigningKeys = keys,
                TryAllIssuerSigningKeys = true,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateIssuerSigningKey = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha512],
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
            if (Single(Schema) != "2" || Single(Purpose) != "refresh" || !TryReadRoute(Single(Route), out var provider) ||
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
                (provider != SignInProvider.Microsoft || !IsTenant(tenants[0])))) return null;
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
#pragma warning restore CS0162

    private static bool IsTenant(string value) => Guid.TryParseExact(value, "D", out var id) && id.ToString("D") == value;

    private static bool TryReadRoute(string? value, out SignInProvider? provider)
    {
        provider = ProviderSignIn.FromRouteName(value);
        return value == "local" || provider is not null;
    }
}
