using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>
/// Signing out with a refresh token, for every kind of host: the token is read, its session found and ended. It needs no
/// access token, so it works after that one has expired. ShiftIdentity's own sign-in and the ready-made endpoints both run
/// it.
/// </summary>
/// <remarks>A host with more to do derives from it and overrides a step. The order of the steps stays.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class AuthSignOutFlow<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private readonly AuthSessions<TSession, TAccount> sessions;

    public AuthSignOutFlow(AuthSessions<TSession, TAccount> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        this.sessions = sessions;
    }

    /// <summary>
    /// Ends the session the token belongs to. The token is the session's current one or the one it replaced, expired or
    /// not; with an older one, an unknown one, or a session that has ended already, nothing changes.
    /// </summary>
    /// <returns>True when this call ended a session.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> SignOutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);

        var token = Read(refreshToken);

        if (token is not { SessionID: { } sessionID, TokenID: { } tokenID })
            return await SignOutWithoutSessionAsync(refreshToken, token, cancellationToken);

        if (await sessions.FindAsync(token.AccountID, sessionID, cancellationToken) is null)
            return false;

        return await EndAsync(
            token.AccountID,
            () => sessions.SignOutAsync(token.AccountID, sessionID, tokenID, cancellationToken),
            cancellationToken);
    }

    /// <summary>What the token says; null when it is not one of the host's signed tokens.</summary>
    protected virtual AuthRefreshToken? Read(string refreshToken) => sessions.ReadRefreshToken(refreshToken);

    /// <summary>
    /// Ends the session by calling <paramref name="signOut"/>, which answers whether it did. A host whose sessions are saved
    /// in its own transaction opens it around the call, and adds its own record of the sign-out there.
    /// </summary>
    protected virtual Task<bool> EndAsync(long accountID, Func<Task<bool>> signOut, CancellationToken cancellationToken) => signOut();

    /// <summary>
    /// Signs out with a token that names no session: one of an older format, which the session options can read
    /// (<see cref="AuthSessionOptions{TAccount}.LegacyRefreshTokens"/>), or one the host itself issued without a session.
    /// </summary>
    /// <param name="refreshToken">The token.</param>
    /// <param name="token">What it says; null when <see cref="Read"/> could not read it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>True when it ended a session.</returns>
    protected virtual async Task<bool> SignOutWithoutSessionAsync(string refreshToken, AuthRefreshToken? token, CancellationToken cancellationToken)
    {
        var session = await sessions.FindByRefreshTokenAsync(refreshToken, cancellationToken);

        if (session is null)
            return false;

        return await EndAsync(
            session.AccountID,
            () => sessions.SignOutAsync(refreshToken, cancellationToken),
            cancellationToken);
    }
}
