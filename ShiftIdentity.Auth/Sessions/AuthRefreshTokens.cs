using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// Writes and reads refresh tokens: signed JWTs that name the account, its session (<c>sid</c>) and the token's own ID
/// (<c>jti</c>), with the host's values beside them. <see cref="AuthSessions{TSession, TAccount}"/> uses it for a session's
/// tokens. A host uses it itself to read a token before it calls the sessions, or to write one that names no session.
/// </summary>
/// <remarks>
/// It says what a token holds, and not whether the token still works: the session's row decides that, or, for a token
/// without a session, the host.
/// </remarks>
public sealed class AuthRefreshTokens
{
    private const int MaxTokenLength = 16384;
    private const int MaxTokenIDLength = 128;

    private readonly AuthRefreshTokenFormat format;
    private readonly SymmetricSecurityKey key;
    private readonly HashSet<string> ownClaims;

    /// <param name="format">How the tokens look; its <see cref="AuthRefreshTokenFormat.SigningKey"/> is required here.</param>
    /// <exception cref="InvalidOperationException">The format is incomplete or out of range.</exception>
    public AuthRefreshTokens(AuthRefreshTokenFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);

        format.Validate();

        this.format = format;

        key = new(format.SigningKey ?? throw new InvalidOperationException("The refresh token format needs a signing key."));
        ownClaims = new(AuthRefreshTokenFormat.PackageClaims, StringComparer.Ordinal) { format.AccountClaim };
    }

    /// <summary>
    /// The tokens of one kind of session: a format without a key of its own gets one made from the host's refresh token key
    /// and the session table's name, so a host with two kinds of account under one key does not accept one kind's token for
    /// the other.
    /// </summary>
    internal static AuthRefreshTokens ForSessions(AuthRefreshTokenFormat format, byte[] refreshTokenKey, string sessionTable) =>
        new(format.SigningKey is not null
            ? format
            : format with
            {
                SigningKey = HMACSHA256.HashData(refreshTokenKey,
                    Encoding.UTF8.GetBytes("ShiftIdentity.Auth refresh token signature v1:" + sessionTable)),
            });

    /// <summary>Signs a refresh token issued at <paramref name="now"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The token could not be read again: it has no ID, an account or session ID below zero, or an end that is not after
    /// <paramref name="now"/> in a format with <see cref="AuthRefreshTokenFormat.NotBefore"/>, or it is too long. Or a value of
    /// the host's uses a name the package writes itself.
    /// </exception>
    public string Write(AuthRefreshToken token, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(token);

        if (token.TokenID is not { Length: > 0 and <= MaxTokenIDLength } tokenID)
            throw new InvalidOperationException($"A refresh token needs an ID of 1 to {MaxTokenIDLength} characters.");

        if (token.AccountID < 0 || token.SessionID < 0)
            throw new InvalidOperationException("The account and the session of a refresh token cannot be below zero.");

        if (format.NotBefore && token.ExpiresAt <= now)
            throw new InvalidOperationException("A refresh token that says from when it is valid has to end after that.");

        var claims = new List<Claim>();

        foreach (var claim in token.Claims)
        {
            if (ownClaims.Contains(claim.Type))
                throw new InvalidOperationException($"The claim '{claim.Type}' is the package's own: the host's refresh token values cannot set it.");

            claims.Add(claim);
        }

        claims.Add(new(format.AccountClaim, token.AccountID.ToString(CultureInfo.InvariantCulture)));

        if (token.SessionID is { } sessionID)
            claims.Add(new(JwtRegisteredClaimNames.Sid, sessionID.ToString(CultureInfo.InvariantCulture)));

        claims.Add(new(JwtRegisteredClaimNames.Jti, tokenID));
        claims.Add(new(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now.UtcDateTime).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        var jwt = new JwtSecurityToken(
            format.Issuer,
            format.Audience,
            claims,
            format.NotBefore ? now.UtcDateTime : null,
            token.ExpiresAt?.UtcDateTime,
            new SigningCredentials(key, format.Algorithm));

        var written = new JwtSecurityTokenHandler().WriteToken(jwt);

        if (written.Length > MaxTokenLength)
            throw new InvalidOperationException($"The refresh token is longer than {MaxTokenLength} characters: give it fewer values.");

        return written;
    }

    /// <summary>
    /// What a refresh token says, or null when it is not one of this format signed with this key. An expired token is read
    /// too (<see cref="AuthRefreshToken.IsExpired"/>): the session's row decides whether the session goes on.
    /// </summary>
    public AuthRefreshToken? Read(string? refreshToken, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(refreshToken) || refreshToken.Length > MaxTokenLength)
            return null;

        try
        {
            return HasRepeatedNames(refreshToken) ? null : ReadSigned(refreshToken, now);
        }
        // InvalidOperationException: a JSON name that is not text, such as half of a surrogate pair.
        catch (Exception e) when (e is SecurityTokenException or ArgumentException or FormatException or OverflowException
            or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private AuthRefreshToken? ReadSigned(string refreshToken, DateTimeOffset now)
    {
        new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = MaxTokenLength }.ValidateToken(
            refreshToken,
            new TokenValidationParameters
            {
                IssuerSigningKey = key,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidAlgorithms = [format.Algorithm],
                ValidIssuer = format.Issuer,
                ValidateIssuer = format.Issuer is not null,
                ValidAudience = format.Audience,
                ValidateAudience = format.Audience is not null,
                // Read below: an expired token is returned, and says so.
                ValidateLifetime = false,
            },
            out var validated);

        var token = (JwtSecurityToken)validated;

        string[] Values(string claim) => token.Claims.Where(x => x.Type == claim).Select(x => x.Value).ToArray();

        // A value that is there once and is a number; null when it is absent. One that is neither refuses the token.
        long? Number(string claim) => Values(claim) switch
        {
            [] => null,
            [var value] => long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"'{claim}' is there more than once."),
        };

        // A time is written in whole seconds, rounded up, so DateTimeOffset.MaxValue is one second past the calendar.
        DateTimeOffset? Time(string claim) => Number(claim) switch
        {
            null => null,
            { } seconds when seconds == DateTimeOffset.MaxValue.ToUnixTimeSeconds() + 1 => DateTimeOffset.MaxValue,
            { } seconds => DateTimeOffset.FromUnixTimeSeconds(seconds),
        };

        if (Number(format.AccountClaim) is not { } accountID)
            return null;

        var notBefore = Time(JwtRegisteredClaimNames.Nbf);

        if (notBefore > now || format.NotBefore && notBefore is null)
            return null;

        var sessionID = Number(JwtRegisteredClaimNames.Sid);
        var tokenID = Values(JwtRegisteredClaimNames.Jti) is [{ Length: > 0 and <= MaxTokenIDLength } id] ? id : null;

        // The session's row knows the token by its ID.
        if (sessionID is not null && tokenID is null)
            return null;

        return new(accountID, sessionID, tokenID, Time(JwtRegisteredClaimNames.Exp))
        {
            Claims = token.Claims.Where(x => !ownClaims.Contains(x.Type)).ToList(),
        };
    }

    // JWT libraries may keep one of two JSON properties of the same name: refuse them before relying on either.
    private static bool HasRepeatedNames(string refreshToken)
    {
        if (refreshToken.Split('.') is not [_, var payload, _])
            return true;

        using var json = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(payload));

        if (json.RootElement.ValueKind != JsonValueKind.Object)
            return true;

        var names = new HashSet<string>(StringComparer.Ordinal);

        return !json.RootElement.EnumerateObject().All(x => names.Add(x.Name));
    }
}

/// <summary>What a refresh token says.</summary>
/// <param name="AccountID">The account.</param>
/// <param name="SessionID">The session; null for a token that names none, which only the host itself can accept.</param>
/// <param name="TokenID">The token's own ID. A token read without a session may have none.</param>
/// <param name="ExpiresAt">When the token expires; null: it does not.</param>
public sealed record AuthRefreshToken(long AccountID, long? SessionID, string? TokenID, DateTimeOffset? ExpiresAt)
{
    /// <summary>The host's own values, as it wrote them. The package never decides on them.</summary>
    public IReadOnlyList<Claim> Claims { get; init; } = [];

    /// <summary>Whether the token's time has passed.</summary>
    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;
}

/// <summary>
/// How refresh tokens look. The default is the package's own format; a host that issued signed refresh tokens before it
/// used the package describes them here, so the tokens its devices hold keep working.
/// </summary>
public sealed record AuthRefreshTokenFormat
{
    // The names the package writes in every format, besides the account's.
    internal static readonly string[] PackageClaims =
    [
        JwtRegisteredClaimNames.Sid,
        JwtRegisteredClaimNames.Jti,
        JwtRegisteredClaimNames.Iat,
        JwtRegisteredClaimNames.Nbf,
        JwtRegisteredClaimNames.Exp,
        JwtRegisteredClaimNames.Iss,
        JwtRegisteredClaimNames.Aud,
    ];

    /// <summary>
    /// The key that signs the tokens. Null: one made from <see cref="AuthSessionOptions{TAccount}.RefreshTokenKey"/> and the
    /// session table's name, so each kind of account has its own. A host that sets it and has two kinds of account gives
    /// each its own key or <see cref="Audience"/>. A host that signs any other token with the same key sets the audience too,
    /// or checks a value of its own: otherwise that token can be read as a refresh token.
    /// </summary>
    public byte[]? SigningKey { get; init; }

    /// <summary>The signature: HMAC with SHA-256 (the default), SHA-384 or SHA-512 (<see cref="SecurityAlgorithms"/>).</summary>
    public string Algorithm { get; init; } = SecurityAlgorithms.HmacSha256;

    /// <summary>The issuer (<c>iss</c>) to write and require; null: none, and it is not checked.</summary>
    public string? Issuer { get; init; }

    /// <summary>The audience (<c>aud</c>) to write and require; null: none, and it is not checked.</summary>
    public string? Audience { get; init; }

    /// <summary>The claim that holds the account's ID; <c>sub</c> by default.</summary>
    public string AccountClaim { get; init; } = JwtRegisteredClaimNames.Sub;

    /// <summary>Whether a token says from when it is valid (<c>nbf</c>, its issue), and one without it is refused.</summary>
    public bool NotBefore { get; init; }

    internal void Validate()
    {
        var keyLength = Algorithm switch
        {
            SecurityAlgorithms.HmacSha256 => 32,
            SecurityAlgorithms.HmacSha384 => 48,
            SecurityAlgorithms.HmacSha512 => 64,
            _ => throw new InvalidOperationException("Refresh tokens are signed with HS256, HS384 or HS512."),
        };

        // The key made from the host's refresh token key has 32 bytes.
        if ((SigningKey?.Length ?? 32) < keyLength)
            throw new InvalidOperationException($"Refresh tokens signed with {Algorithm} need a signing key of at least {keyLength} bytes.");

        // Blank would turn the check off without saying so.
        if (Issuer is not null && string.IsNullOrWhiteSpace(Issuer) || Audience is not null && string.IsNullOrWhiteSpace(Audience))
            throw new InvalidOperationException("The issuer and the audience of refresh tokens are either null (none) or not blank.");

        if (string.IsNullOrWhiteSpace(AccountClaim) || PackageClaims.Contains(AccountClaim))
            throw new InvalidOperationException("The account's claim in refresh tokens needs a name the package does not use for something else.");
    }
}
