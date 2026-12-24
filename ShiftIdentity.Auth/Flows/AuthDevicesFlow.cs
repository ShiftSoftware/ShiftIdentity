using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>Who asks, as the access token says: the account, and the session of the device it is signed in on.</summary>
/// <param name="AccountID">The account.</param>
/// <param name="SessionID">The session; null when the host issued the access token without one.</param>
public sealed record AuthSignedInDevice(long AccountID, long? SessionID);

/// <summary>
/// An account signing out its own devices, for every kind of host: one device, or every other one. ShiftIdentity's own
/// sign-in and the ready-made endpoints both run it. The list of devices is
/// <see cref="AuthSessions{TSession, TAccount}.ListAsync"/>.
/// </summary>
/// <remarks>
/// The host has checked the access token and passes who asks. A host with more to do derives from it and overrides a step.
/// The order of the steps stays.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class AuthDevicesFlow<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private readonly AuthSessions<TSession, TAccount> sessions;

    public AuthDevicesFlow(AuthSessions<TSession, TAccount> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        this.sessions = sessions;
    }

    /// <summary>
    /// Signs out one of the account's devices: another one, or the one asking. A session that has ended already, or is not
    /// the account's, changes nothing.
    /// </summary>
    /// <returns>True when this call ended a session.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public Task<bool> SignOutAsync(AuthSignedInDevice asking, long sessionID, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asking);

        var reason = sessionID == asking.SessionID
            ? SessionRevokeReason.SignedOut
            : SessionRevokeReason.SignedOutByAccount;

        return EndAsync(
            asking,
            () => sessions.RevokeAsync(asking.AccountID, sessionID, reason, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Signs out every other device of the account and refreshes the one asking. It takes that device's refresh token too, of
    /// the same session as its access token and not expired: with an access token alone, a thief could keep taking new
    /// sessions from here. Any other token ends nothing (<see cref="AuthSignOutOthersStatus.UnknownToken"/>).
    /// </summary>
    /// <param name="asking">Who asks.</param>
    /// <param name="refreshToken">The refresh token of the device asking.</param>
    /// <param name="hooks">The host's checks, its fields and the shape of its tokens, as for a refresh.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(AuthSignedInDevice asking, string refreshToken,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asking);
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        ArgumentNullException.ThrowIfNull(hooks);

        if (asking.SessionID is not { } current)
            return new(AuthSignOutOthersStatus.UnknownToken);

        var token = Read(refreshToken);

        if (token is not { SessionID: { } sessionID, TokenID: { } tokenID })
            return await SignOutOthersWithoutSessionAsync(asking, refreshToken, hooks, cancellationToken);

        var own = token.AccountID == asking.AccountID
            && sessionID == current
            && !token.IsExpired(sessions.Clock.GetUtcNow());

        if (!own)
            return new(AuthSignOutOthersStatus.UnknownToken);

        return await EndOthersAsync(
            asking,
            hooks,
            use => sessions.SignOutOthersAsync(asking.AccountID, current, tokenID, use, cancellationToken),
            cancellationToken);
    }

    /// <summary>What the refresh token says; null when it is not one of the host's signed tokens.</summary>
    protected virtual AuthRefreshToken? Read(string refreshToken) => sessions.ReadRefreshToken(refreshToken);

    /// <summary>
    /// Ends the session by calling <paramref name="signOut"/>, which answers whether it did. A host whose sessions are saved
    /// in its own transaction opens it around the call, with its own checks before it and its own record after it.
    /// </summary>
    protected virtual Task<bool> EndAsync(AuthSignedInDevice asking, Func<Task<bool>> signOut, CancellationToken cancellationToken) => signOut();

    /// <summary>
    /// Ends the other sessions by calling <paramref name="signOut"/> with the hooks to use, as <see cref="EndAsync"/>.
    /// </summary>
    protected virtual Task<AuthSignOutOthersResult<TSession>> EndOthersAsync(AuthSignedInDevice asking,
        AuthSessionHooks<TSession, TAccount> hooks,
        Func<AuthSessionHooks<TSession, TAccount>, Task<AuthSignOutOthersResult<TSession>>> signOut,
        CancellationToken cancellationToken) => signOut(hooks);

    /// <summary>
    /// Signs out the others with a refresh token that names no session: one of an older format, which the session options can
    /// read (<see cref="AuthSessionOptions{TAccount}.LegacyRefreshTokens"/>), when it is of the session asking.
    /// </summary>
    protected virtual async Task<AuthSignOutOthersResult<TSession>> SignOutOthersWithoutSessionAsync(AuthSignedInDevice asking,
        string refreshToken, AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var session = await sessions.FindByRefreshTokenAsync(refreshToken, cancellationToken);

        if (session is null || session.AccountID != asking.AccountID || session.ID != asking.SessionID)
            return new(AuthSignOutOthersStatus.UnknownToken);

        return await EndOthersAsync(
            asking,
            hooks,
            use => sessions.SignOutOthersAsync(refreshToken, use, cancellationToken),
            cancellationToken);
    }
}
