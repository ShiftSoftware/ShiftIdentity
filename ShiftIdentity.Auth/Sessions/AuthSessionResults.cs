namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>The tokens a sign-in or a refresh returns.</summary>
/// <param name="AccessToken">The signed access token.</param>
/// <param name="AccessTokenExpiresAt">When the access token expires.</param>
/// <param name="RefreshToken">The refresh token to send next time: a new one with rotation, the same one without.</param>
public sealed record AuthTokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken);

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
}

/// <summary>The result of a refresh.</summary>
public sealed record AuthRefreshResult<TSession>(
    AuthRefreshStatus Status,
    TSession? Session = null,
    AuthTokens? Tokens = null,
    SessionRevokeReason? Reason = null)
    where TSession : AuthSession<TSession>;

/// <summary>The session table could not be read or written; nothing was changed.</summary>
public sealed class AuthSessionUnavailableException(string message, Exception innerException) : Exception(message, innerException);
