using System.Security.Claims;
using System.Text.Json.Serialization;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>The tokens a sign-in or a refresh returns.</summary>
/// <param name="AccessToken">The signed access token.</param>
/// <param name="AccessTokenExpiresAt">When the access token expires: never after the session's own end.</param>
/// <param name="RefreshToken">
/// The refresh token to send next time, a signed JWT that names the account (<c>sub</c> by default), the session (<c>sid</c>) and its
/// own ID (<c>jti</c>). The ID is a new one with rotation and the same one without.
/// </param>
/// <param name="RefreshTokenExpiresAt">
/// The last moment the refresh token can work if it is not used before then (the earliest of the session's end, its idle
/// limit and the token's lifetime); null when none applies.
/// </param>
public sealed record AuthTokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken,
    DateTimeOffset? RefreshTokenExpiresAt = null)
{
    /// <summary>
    /// The refresh token's own ID (<c>jti</c>), whose hash the session holds. Null for a token of the host's old format, returned as it came. Not written to JSON.
    /// </summary>
    [JsonIgnore]
    public string? RefreshTokenID { get; init; }
}

/// <summary>
/// The access token a host shapes for a session: its subject, audience and claims. The package adds <c>sid</c>,
/// <c>jti</c>, <c>iat</c>, <c>iss</c> and <c>exp</c>.
/// </summary>
/// <param name="Subject">The <c>sub</c> claim: how the host's services know the account.</param>
/// <param name="Claims">The host's claims; one of a type the package writes itself is refused.</param>
public sealed record AuthAccessToken(string Subject, IEnumerable<Claim> Claims)
{
    /// <summary>The <c>aud</c> claim for this session, or null for the options' audience.</summary>
    public string? Audience { get; init => field = string.IsNullOrWhiteSpace(value) ? null : value; }
}

/// <summary>What a host's check of a refresh decides.</summary>
public enum AuthRefreshCheckResult
{
    /// <summary>The refresh goes on.</summary>
    Continue = 1,

    /// <summary>The session ends for <see cref="AuthRefreshCheck.Reason"/>.</summary>
    End = 2,

    /// <summary>No tokens now, and the session stays: the host answers the device itself (a step it owes first).</summary>
    Hold = 3,
}

/// <summary>A host's decision on a refresh, after the package's own checks passed.</summary>
public readonly record struct AuthRefreshCheck(AuthRefreshCheckResult Result, SessionRevokeReason? Reason = null)
{
    /// <summary>The refresh goes on.</summary>
    public static AuthRefreshCheck Continue => new(AuthRefreshCheckResult.Continue);

    /// <summary>No tokens now, and the session stays.</summary>
    public static AuthRefreshCheck Hold => new(AuthRefreshCheckResult.Hold);

    /// <summary>The session ends for <paramref name="reason"/>.</summary>
    public static AuthRefreshCheck End(SessionRevokeReason reason) => new(AuthRefreshCheckResult.End, reason);
}

/// <summary>What a host adds to one call: its own fields, its checks and the shape of its access token.</summary>
public sealed class AuthSessionHooks<TSession, TAccount>
    where TSession : AuthSession<TSession>
    where TAccount : class, IAuthAccount
{
    /// <summary>Sets the host's own fields of a new session (platform, app version, push token, sign-in context).</summary>
    public Action<TSession>? Describe { get; init; }

    /// <summary>Updates the host's own fields of the session on a refresh (app version, push token, language).</summary>
    public Action<TSession>? Update { get; init; }

    /// <summary>The host's own checks on a refresh, run after the package's own ones and before anything changes.</summary>
    public Func<TSession, TAccount, ValueTask<AuthRefreshCheck>>? Check { get; init; }

    /// <summary>The access token for the session; null: the account ID as subject, the options' audience and claims.</summary>
    public Func<TSession, TAccount, AuthAccessToken>? AccessToken { get; init; }

    /// <summary>
    /// The host's own values for the refresh token, read back with <see cref="AuthRefreshTokens"/>; null: none. A name the
    /// package writes itself is refused. The package never decides on them.
    /// </summary>
    public Func<TSession, TAccount, IEnumerable<Claim>>? RefreshTokenClaims { get; init; }
}

/// <summary>What a sign-in did.</summary>
public enum AuthSignInStatus
{
    /// <summary>A session was started and the tokens issued.</summary>
    SignedIn = 1,

    /// <summary>The account cannot sign in (blocked or deleted); nothing was written.</summary>
    AccountUnavailable = 2,
}

/// <summary>The result of a sign-in.</summary>
public sealed record AuthSignInResult<TSession>(AuthSignInStatus Status, TSession? Session = null, AuthTokens? Tokens = null)
    where TSession : AuthSession<TSession>;

/// <summary>What a refresh did.</summary>
public enum AuthRefreshStatus
{
    /// <summary>The tokens were issued.</summary>
    Refreshed = 1,

    /// <summary>The token belongs to no session: the device signs in again.</summary>
    UnknownToken = 2,

    /// <summary>The session has ended, before or by this refresh, for the result's reason: the device signs in again.</summary>
    Ended = 3,

    /// <summary>The host's check held the refresh: no tokens, nothing changed, the session goes on.</summary>
    Held = 4,
}

/// <summary>The result of a refresh.</summary>
/// <param name="Status">What the call did.</param>
/// <param name="Session">The session, when the token belongs to one.</param>
/// <param name="Tokens">The new tokens, when the session goes on.</param>
/// <param name="Reason">Why the session has ended.</param>
/// <param name="EndedBefore">Whether the session had ended already, and not by this refresh.</param>
public sealed record AuthRefreshResult<TSession>(
    AuthRefreshStatus Status,
    TSession? Session = null,
    AuthTokens? Tokens = null,
    SessionRevokeReason? Reason = null,
    bool EndedBefore = false)
    where TSession : AuthSession<TSession>;

/// <summary>What signing out the other devices did.</summary>
public enum AuthSignOutOthersStatus
{
    /// <summary>The other sessions ended and this one got new tokens.</summary>
    SignedOutOthers = 1,

    /// <summary>The refresh token names no session, or is past its own lifetime.</summary>
    UnknownToken = 2,

    /// <summary>This session has ended, before or by this call, for the result's reason; nothing else changed.</summary>
    Ended = 3,

    /// <summary>The host's check held this session (see <see cref="AuthRefreshCheck"/>): nothing changed.</summary>
    Held = 4,
}

/// <summary>The result of signing out the other devices.</summary>
/// <param name="Status">What the call did.</param>
/// <param name="Session">This session, when it exists.</param>
/// <param name="Tokens">This session's new tokens, which replace the ones the device holds.</param>
/// <param name="SignedOut">How many other sessions ended.</param>
/// <param name="Reason">Why this session ended, when it did.</param>
public sealed record AuthSignOutOthersResult<TSession>(
    AuthSignOutOthersStatus Status,
    TSession? Session = null,
    AuthTokens? Tokens = null,
    int SignedOut = 0,
    SessionRevokeReason? Reason = null)
    where TSession : AuthSession<TSession>;

/// <summary>Whether a session is live, and why not.</summary>
/// <param name="Live">Whether it is.</param>
/// <param name="Reason">Why it ended, or ends at its next refresh; null when it is live, and when the account has no such session.</param>
public readonly record struct AuthSessionState(bool Live, SessionRevokeReason? Reason = null);

/// <summary>What a change of the account's security did to the session that asked for it.</summary>
/// <param name="Live">False when the session was no longer live, and nothing changed.</param>
/// <param name="Reason">Why it was not live.</param>
/// <param name="Session">The session that goes on: a new one when the change raised the security version, else the one that asked.</param>
/// <param name="Tokens">The new session's tokens; null when the one that asked goes on.</param>
public sealed record AuthSecurityChangeResult<TSession>(
    bool Live,
    SessionRevokeReason? Reason = null,
    TSession? Session = null,
    AuthTokens? Tokens = null)
    where TSession : AuthSession<TSession>;

/// <summary>The session table could not be read or written; nothing was changed.</summary>
public sealed class AuthSessionUnavailableException(string message, Exception innerException) : Exception(message, innerException);
