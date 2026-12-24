using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>
/// Refreshing a session with its refresh token, for every kind of host: the token is read, its session found, and the
/// session gets new tokens or ends. ShiftIdentity's own sign-in and the ready-made endpoints both run it.
/// </summary>
/// <remarks>
/// Which token still refreshes, and what ends the session, is decided by
/// <see cref="AuthSessions{TSession, TAccount}"/> under the account's lock. A host with more to do derives from it and
/// overrides a step. The order of the steps stays.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class AuthRefreshFlow<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private readonly AuthSessions<TSession, TAccount> sessions;

    public AuthRefreshFlow(AuthSessions<TSession, TAccount> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        this.sessions = sessions;
    }

    /// <summary>
    /// Gives the session of the refresh token new tokens. A session that has ended, or ends now (an old token used again,
    /// its account unable to sign in, its security version raised, a lifetime passed), is refused with the reason.
    /// </summary>
    /// <param name="refreshToken">The refresh token the client sent.</param>
    /// <param name="hooks">The host's checks, its fields and the shape of its tokens.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthRefreshResult<TSession>> RefreshAsync(string refreshToken, AuthSessionHooks<TSession, TAccount> hooks,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        ArgumentNullException.ThrowIfNull(hooks);

        var token = Read(refreshToken);

        if (token is not { SessionID: { } sessionID, TokenID: { } tokenID })
            return await RefreshWithoutSessionAsync(refreshToken, token, hooks, cancellationToken);

        var expired = token.IsExpired(sessions.Clock.GetUtcNow());
        var session = await sessions.FindAsync(token.AccountID, sessionID, cancellationToken);

        if (session is null)
            return new(AuthRefreshStatus.UnknownToken);

        if (expired)
            return await RefreshExpiredAsync(session, refreshToken, hooks, cancellationToken);

        return await RenewAsync(
            session,
            hooks,
            use => sessions.RefreshAsync(session.AccountID, session.ID, tokenID, use, cancellationToken),
            cancellationToken);
    }

    /// <summary>What the token says; null when it is not one of the host's signed tokens.</summary>
    protected virtual AuthRefreshToken? Read(string refreshToken) => sessions.ReadRefreshToken(refreshToken);

    /// <summary>
    /// Refreshes the session by calling <paramref name="refresh"/> with the hooks to use. A host whose sessions are saved in
    /// its own transaction opens it around the call, with its own checks before it and its own record after it.
    /// </summary>
    /// <param name="session">The session as it was found, before any lock.</param>
    /// <param name="hooks">The hooks the call came with.</param>
    /// <param name="refresh">Refreshes the session.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    protected virtual Task<AuthRefreshResult<TSession>> RenewAsync(TSession session, AuthSessionHooks<TSession, TAccount> hooks,
        Func<AuthSessionHooks<TSession, TAccount>, Task<AuthRefreshResult<TSession>>> refresh,
        CancellationToken cancellationToken) => refresh(hooks);

    /// <summary>
    /// A token past its own lifetime. Here the session decides: its current token still refreshes it while the session itself
    /// goes on, as it does without rotation for a device that keeps its first token; any other one is refused.
    /// </summary>
    protected virtual Task<AuthRefreshResult<TSession>> RefreshExpiredAsync(TSession session, string refreshToken,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken) =>
        RenewAsync(
            session,
            hooks,
            use => sessions.RefreshAsync(refreshToken, use, cancellationToken),
            cancellationToken);

    /// <summary>
    /// A token that names no session: one of an older format, which the session options can read
    /// (<see cref="AuthSessionOptions{TAccount}.LegacyRefreshTokens"/>), or one the host itself issued without a session.
    /// </summary>
    /// <param name="refreshToken">The token.</param>
    /// <param name="token">What it says; null when <see cref="Read"/> could not read it.</param>
    /// <param name="hooks">The hooks the call came with.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    protected virtual async Task<AuthRefreshResult<TSession>> RefreshWithoutSessionAsync(string refreshToken, AuthRefreshToken? token,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var session = await sessions.FindByRefreshTokenAsync(refreshToken, cancellationToken);

        if (session is null)
            return new(AuthRefreshStatus.UnknownToken);

        return await RenewAsync(
            session,
            hooks,
            use => sessions.RefreshAsync(refreshToken, use, cancellationToken),
            cancellationToken);
    }
}
