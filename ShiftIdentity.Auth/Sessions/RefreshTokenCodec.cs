using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// Writes and reads the package's refresh token: a signed JWT that names the account (<c>sub</c>), its session (<c>sid</c>)
/// and its own ID (<c>jti</c>). It is signed with a key made from the host's refresh token key and the session table's name:
/// no service accepts it as an access token, and a host with two kinds of account under one key does not accept one kind's
/// token for the other.
/// </summary>
internal sealed class RefreshTokenCodec
{
    private const int MaxTokenIDLength = 128;

    private readonly SymmetricSecurityKey key;

    internal RefreshTokenCodec(byte[] refreshTokenKey, string sessionTable) =>
        key = new(HMACSHA256.HashData(refreshTokenKey, Encoding.UTF8.GetBytes("ShiftIdentity.Auth refresh token signature v1:" + sessionTable)));

    /// <summary>Signs the refresh token; <paramref name="expires"/> is null for one that does not expire.</summary>
    internal string Write(long accountID, long sessionID, string tokenID, DateTimeOffset now, DateTimeOffset? expires)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, accountID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Sid, sessionID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Jti, tokenID),
            new(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now.UtcDateTime).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
        };

        var token = new JwtSecurityToken(
            claims: claims,
            expires: expires?.UtcDateTime,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// What a refresh token says, or null when it is not one this key signed. An expired token is read too: the session's
    /// row decides whether the session goes on.
    /// </summary>
    internal SignedRefreshToken? Read(string refreshToken, DateTimeOffset now)
    {
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };

        if (!handler.CanReadToken(refreshToken))
            return null;

        JwtSecurityToken token;

        try
        {
            handler.ValidateToken(refreshToken, new TokenValidationParameters
            {
                IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                RequireExpirationTime = false,
                ValidateLifetime = false,
                ValidateIssuer = false,
                ValidateAudience = false,
            }, out var validated);

            token = (JwtSecurityToken)validated;
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException)
        {
            return null;
        }

        if (Number(token, JwtRegisteredClaimNames.Sub) is not { } accountID || Number(token, JwtRegisteredClaimNames.Sid) is not { } sessionID)
            return null;

        if (token.Id is not { Length: > 0 and <= MaxTokenIDLength })
            return null;

        var expired = token.Payload.Expiration is not null && token.ValidTo <= now.UtcDateTime;

        return new(accountID, sessionID, token.Id, expired);
    }

    private static long? Number(JwtSecurityToken token, string claim) =>
        long.TryParse(token.Claims.FirstOrDefault(x => x.Type == claim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}

/// <summary>What a signed refresh token says: its account, its session, its own ID, and whether its time has passed.</summary>
internal sealed record SignedRefreshToken(long AccountID, long SessionID, string TokenID, bool Expired);
