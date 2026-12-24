using System.Buffers.Text;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Data;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// Sessions of a host's accounts, one per signed-in device, kept in the host's session table: sign-in, refresh with
/// rotation and reuse detection, and every sign-out, each with a reason.
/// </summary>
/// <remarks>
/// Every change runs under a lock on the account on SQL Server (the row version guards it elsewhere). By default each
/// runs in a transaction of its own, so the context must have no pending changes and no open transaction, and nothing a
/// call tracks stays tracked. A host that checks and issues inside its own transaction sets
/// <see cref="AuthSessionOptions{TAccount}.HostTransactions"/>.
/// </remarks>
public sealed class AuthSessions<TSession, TAccount>
    where TSession : AuthSession<TSession>, new()
    where TAccount : class, IAuthAccount
{
    private const string LockPrefix = "AuthSession:";
    private const int ConflictRetries = 3;

    private static readonly HashSet<string> PackageClaims = new(StringComparer.Ordinal)
    {
        JwtRegisteredClaimNames.Sub,
        JwtRegisteredClaimNames.Sid,
        JwtRegisteredClaimNames.Jti,
        JwtRegisteredClaimNames.Iat,
        JwtRegisteredClaimNames.Nbf,
        JwtRegisteredClaimNames.Exp,
        JwtRegisteredClaimNames.Iss,
        JwtRegisteredClaimNames.Aud,
    };

    private static readonly AuthSessionHooks<TSession, TAccount> NoHooks = new();

    private readonly DbContext db;
    private readonly SigningKeyRing keys;
    private readonly AuthSessionOptions<TAccount> options;
    private readonly AuthRefreshTokens refreshTokens;

    /// <param name="db">The host's context, whose model has the session table and the account table.</param>
    /// <param name="keys">Signs the access tokens.</param>
    /// <param name="options">The host's session settings.</param>
    /// <exception cref="InvalidOperationException">An option is out of range, or the model lacks a table.</exception>
    public AuthSessions(DbContext db, SigningKeyRing keys, AuthSessionOptions<TAccount> options)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(options);

        options.Validate();

        if (db.Model.FindEntityType(typeof(TSession)) is not { } table)
            throw new InvalidOperationException($"The session type {typeof(TSession).Name} is not in the context's model: call ConfigureAuthSessions.");

        if (db.Model.FindEntityType(typeof(TAccount)) is null)
            throw new InvalidOperationException($"The account type {typeof(TAccount).Name} is not in the context's model.");

        this.db = db;
        this.keys = keys;
        this.options = options;

        refreshTokens = AuthRefreshTokens.ForSessions(options.RefreshTokenFormat, options.RefreshTokenKey!,
            table.GetSchemaQualifiedTableName() ?? table.Name);
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets its own.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// Starts a session for an account that has proved who it is. A live session of the same device ends
    /// (<see cref="SessionRevokeReason.SignedInAgain"/>), so a device has one session and its old tokens stop working.
    /// The account's sessions behind its security version end too (<see cref="SessionRevokeReason.SecurityVersionChanged"/>),
    /// so the session a device left by changing its own password does not wait for a refresh that never comes.
    /// </summary>
    /// <param name="account">The account, as the host loaded it.</param>
    /// <param name="deviceID">The device's own ID, or null when the client sends none; a blank ID counts as none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="describe">Sets the host's own fields of the new session (platform, app version, push token).</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public Task<AuthSignInResult<TSession>> SignInAsync(TAccount account, string? deviceID, CancellationToken cancellationToken,
        Action<TSession>? describe = null) =>
        SignInAsync(account, deviceID, new AuthSessionHooks<TSession, TAccount> { Describe = describe }, cancellationToken);

    /// <summary>
    /// Starts a session, as <see cref="SignInAsync(TAccount, string?, CancellationToken, Action{TSession}?)"/>, with the
    /// host's fields and the shape of its access token. The host may set <see cref="AuthSession{T}.ExpiresAt"/> in
    /// <see cref="AuthSessionHooks{TSession, TAccount}.Describe"/>: the session ends at the earlier of it and the
    /// absolute lifetime.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignInResult<TSession>> SignInAsync(TAccount account, string? deviceID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        if (!account.CanSignIn)
            return new(AuthSignInStatus.AccountUnavailable);

        // A blank ID would make every client that sends one the same device, each sign-in ending the others.
        if (string.IsNullOrWhiteSpace(deviceID))
            deviceID = null;

        return await ChangeAsync(account.ID, () => SignInLockedAsync(account, deviceID, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Issues new tokens for a refresh token. A session that has ended, or ends now (its token reused, its account unable
    /// to sign in, its security version raised, a lifetime passed), refuses with the reason, and the device signs in again.
    /// </summary>
    /// <remarks>
    /// With rotation, an answer the device never received does not sign it out. Until the new token is used, the one it
    /// replaced gives the same new token again: any number of times within
    /// <see cref="AuthSessionOptions{TAccount}.ReuseGraceWindow"/> (two tabs at once), and after it once more, unless the
    /// refresh before needed that too. Any other use of a replaced token ends the session
    /// (<see cref="SessionRevokeReason.RefreshTokenReused"/>).
    /// </remarks>
    /// <param name="refreshToken">The refresh token the client sent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="update">Updates the host's own fields of the session (app version, push token, language).</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public Task<AuthRefreshResult<TSession>> RefreshAsync(string refreshToken, CancellationToken cancellationToken,
        Action<TSession>? update = null) =>
        RefreshAsync(refreshToken, new AuthSessionHooks<TSession, TAccount> { Update = update }, cancellationToken);

    /// <summary>
    /// Issues new tokens for a refresh token, as <see cref="RefreshAsync(string, CancellationToken, Action{TSession}?)"/>,
    /// with the host's checks (<see cref="AuthSessionHooks{TSession, TAccount}.Check"/>, after the package's own), its
    /// fields and the shape of its access token.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthRefreshResult<TSession>> RefreshAsync(string refreshToken, AuthSessionHooks<TSession, TAccount> hooks,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        var found = await FindByTokenAsync(refreshToken, cancellationToken);

        if (found is null)
            return new(AuthRefreshStatus.UnknownToken);

        return await ChangeAsync(
            found.AccountID,
            () => RefreshLockedAsync(found, hooks, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Issues new tokens for a refresh token the host has read itself, as
    /// <see cref="RefreshAsync(string, AuthSessionHooks{TSession, TAccount}, CancellationToken)"/>. The host has read it with
    /// <see cref="AuthRefreshTokens"/>, checked that it has not expired and any value of its own, and passes what it names.
    /// </summary>
    /// <param name="accountID">The account the token names.</param>
    /// <param name="sessionID">The session the token names.</param>
    /// <param name="refreshTokenID">The token's own ID.</param>
    /// <param name="hooks">The host's checks, its fields and the shape of its access token.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthRefreshResult<TSession>> RefreshAsync(long accountID, long sessionID, string refreshTokenID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshTokenID);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        var found = new Found(sessionID, accountID, refreshTokenID, TokenKind.Signed);

        return await ChangeAsync(accountID, () => RefreshLockedAsync(found, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Brings a sign-in made before the host used the package into a session, so the tokens its devices hold keep working.
    /// The host checks the old token and names the session to make by <paramref name="key"/> (one key for every old token
    /// of one sign-in, or one per old token); the first call makes the session, and every call for the key answers with that session's token, the same
    /// for all of them. Once the session's token has been replaced by a refresh, an old token of the sign-in no longer
    /// reaches it (<see cref="AuthRefreshStatus.UnknownToken"/>), and the session goes on.
    /// </summary>
    /// <param name="account">The account the old token names.</param>
    /// <param name="key">The host's key of the sign-in, such as the account, the client and the sign-in time.</param>
    /// <param name="hooks">The new session's fields, the host's checks of a session already made, the access token.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthRefreshResult<TSession>> AdoptAsync(TAccount account, string key, AuthSessionHooks<TSession, TAccount> hooks,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        if (!account.CanSignIn)
            return new(AuthRefreshStatus.Ended, Reason: SessionRevokeReason.AccountUnavailable);

        return await ChangeAsync(account.ID, () => AdoptLockedAsync(account, key, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Signs out the device a refresh token belongs to (<see cref="SessionRevokeReason.SignedOut"/>). It needs no access
    /// token, so it works after the access token has expired. The token is the session's current one or the one it replaced;
    /// an older one, or a session that has already ended, changes nothing.
    /// </summary>
    /// <returns>True when a live session was ended.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> SignOutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);

        EnsureReady();

        var found = await FindByTokenAsync(refreshToken, cancellationToken);

        return found is not null && await SignOutFoundAsync(found, cancellationToken);
    }

    /// <summary>
    /// Signs out the device that holds a refresh token the host has read itself (<see cref="AuthRefreshTokens"/>), as
    /// <see cref="SignOutAsync(string, CancellationToken)"/>.
    /// </summary>
    /// <returns>True when a live session was ended.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> SignOutAsync(long accountID, long sessionID, string refreshTokenID, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshTokenID);

        EnsureReady();

        return await SignOutFoundAsync(new(sessionID, accountID, refreshTokenID, TokenKind.Signed), cancellationToken);
    }

    /// <summary>Ends one session of an account. A session of another account is not found.</summary>
    /// <returns>True when a live session was ended.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> RevokeAsync(long accountID, long sessionID, SessionRevokeReason reason, CancellationToken cancellationToken)
    {
        CheckReason(reason);

        EnsureReady();

        return await ChangeAsync(accountID, () => RevokeLockedAsync(accountID, sessionID, reason, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Ends every live session of an account, or every one but <paramref name="exceptSessionID"/> (the device asking).
    /// </summary>
    /// <returns>How many sessions were ended.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<int> RevokeAllAsync(long accountID, SessionRevokeReason reason, CancellationToken cancellationToken,
        long? exceptSessionID = null)
    {
        CheckReason(reason);

        EnsureReady();

        return await ChangeAsync(
            accountID,
            () => RevokeAllLockedAsync(accountID, reason, exceptSessionID, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Changes the account's security on behalf of one of its sessions (an authenticator added or removed, a new password)
    /// and saves it in one transaction with what that does to the sessions. When <paramref name="change"/> raises the
    /// security version, every session of the account ends (<see cref="SessionRevokeReason.SecurityVersionChanged"/>), and
    /// the device asking gets a new one: its tokens from before the change, which someone may have copied, stop working too.
    /// </summary>
    /// <remarks>The new session keeps the device's ID and the host's own columns of the old one.</remarks>
    /// <param name="accountID">The account.</param>
    /// <param name="sessionID">The session asking.</param>
    /// <param name="change">
    /// Locks the account's security state, decides, and saves it. It runs under the lock of the account's sessions, and
    /// again from the start when another change got there first, so it only changes the database. What it saved is kept
    /// also when it leaves the version as it was (a wrong code it counted).
    /// </param>
    /// <param name="hooks">The new session's fields and the shape of its tokens.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>
    /// The session that goes on, or why the one asking was no longer live; <paramref name="change"/> did not run then.
    /// </returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSecurityChangeResult<TSession>> ChangeSecurityAsync(long accountID, long sessionID,
        Func<CancellationToken, Task> change, AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(hooks);

        if (options.ReadSecurityVersion is null)
            throw new InvalidOperationException("A change of security needs the security state: call UseSecurityState on the session options.");

        EnsureReady();

        return await ChangeAsync(
            accountID,
            () => ChangeSecurityLockedAsync(accountID, sessionID, change, hooks, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Signs out every other device of the account (<see cref="SessionRevokeReason.SignedOutOthers"/>) and refreshes this
    /// one, as <see cref="RefreshAsync(string, CancellationToken, Action{TSession}?)"/> does and by the same rules. It
    /// needs the device's refresh token: an access token alone, which a thief may hold, gets no new tokens.
    /// </summary>
    /// <remarks>
    /// This device always gets a new refresh token, so a copy of it (an app restored from a backup) holding the old one is
    /// signed out too. With rotation the old one follows the rules of any refresh. Without it, the old one gives the same
    /// new token again for <see cref="AuthSessionOptions{TAccount}.ReissueGraceWindow"/>, for an answer that is lost, and
    /// ends the session after it.
    /// </remarks>
    /// <param name="refreshToken">This device's refresh token. It names the account and the session.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(string refreshToken, CancellationToken cancellationToken) =>
        SignOutOthersAsync(refreshToken, NoHooks, cancellationToken);

    /// <summary>
    /// Signs out every other device of the account, as <see cref="SignOutOthersAsync(string, CancellationToken)"/>, with the
    /// host's checks, its fields and the shape of its access token. A check that holds or ends this session leaves the
    /// other devices signed in.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(string refreshToken,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        var found = await FindByTokenAsync(refreshToken, cancellationToken);

        if (found is null)
            return new(AuthSignOutOthersStatus.UnknownToken);

        return await ChangeAsync(found.AccountID, () => SignOutOthersLockedAsync(found, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Signs out every other device of the account for a refresh token the host has read itself, as
    /// <see cref="SignOutOthersAsync(string, AuthSessionHooks{TSession, TAccount}, CancellationToken)"/>. The host has read it
    /// with <see cref="AuthRefreshTokens"/>, checked that it has not expired and any value of its own, and passes what it names.
    /// </summary>
    /// <param name="accountID">The account the refresh token names.</param>
    /// <param name="sessionID">The session the refresh token names.</param>
    /// <param name="refreshTokenID">The refresh token's own ID.</param>
    /// <param name="hooks">The host's checks, its fields and the shape of its access token.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(long accountID, long sessionID, string refreshTokenID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshTokenID);
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        var found = new Found(sessionID, accountID, refreshTokenID, TokenKind.Signed);

        return await ChangeAsync(accountID, () => SignOutOthersLockedAsync(found, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>One session of an account, live or ended, not tracked; null when the account has no session of that ID.</summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<TSession?> FindAsync(long accountID, long sessionID, CancellationToken cancellationToken)
    {
        try
        {
            return await db.Set<TSession>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.ID == sessionID && x.AccountID == accountID, cancellationToken);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }
    }

    /// <summary>
    /// The session a refresh token names (its current token, an earlier one, or a token of the old format the host's hook
    /// reads), live or ended, not tracked; null when none. It changes nothing and does not say that the token still works:
    /// a host reads the account to lock before it refreshes.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<TSession?> FindByRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);

        var found = await FindByTokenAsync(refreshToken, cancellationToken);

        return found is null
            ? null
            : await FindAsync(found.AccountID, found.SessionID, cancellationToken);
    }

    /// <summary>
    /// Whether a session of the account is live now (see <see cref="IsLive"/>), and not behind the account's security
    /// version: the check for a call that acts on the account's sessions, with the account and session from the access
    /// token, which outlives a sign-out by its lifetime.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<bool> IsLiveAsync(long accountID, long sessionID, CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(accountID, sessionID, cancellationToken);

        return state.Live;
    }

    /// <summary>Whether a session of the account is live now, as <see cref="IsLiveAsync"/>, and why not.</summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<AuthSessionState> ReadStateAsync(long accountID, long sessionID, CancellationToken cancellationToken)
    {
        if (await FindAsync(accountID, sessionID, cancellationToken) is not { } session)
            return new(Live: false);

        return StateOf(session, await ReadVersionForListAsync(accountID, cancellationToken));
    }

    /// <summary>
    /// What a refresh token says, its signature checked; null when it is not one of these sessions' tokens. It does not say
    /// that the token still works.
    /// </summary>
    public AuthRefreshToken? ReadRefreshToken(string? refreshToken) => refreshTokens.Read(refreshToken, Clock.GetUtcNow());

    /// <summary>
    /// The account's live sessions, the most recently used first, then, when <paramref name="endedSince"/> is given, the
    /// sessions ended since then, the most recently ended first, each with its reason. A session past a lifetime, or behind
    /// the account's security version, is neither, until its next refresh (or, behind the version, the account's next
    /// sign-in) marks it ended.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<IReadOnlyList<TSession>> ListAsync(long accountID, CancellationToken cancellationToken, DateTimeOffset? endedSince = null)
    {
        List<TSession> rows;

        try
        {
            var query = db.Set<TSession>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(x => x.AccountID == accountID);

            query = endedSince is { } since
                ? query.Where(x => x.RevokedAt == null || x.RevokedAt >= since)
                : query.Where(x => x.RevokedAt == null);

            rows = await query.ToListAsync(cancellationToken);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }

        var now = Clock.GetUtcNow();
        var version = await ReadVersionForListAsync(accountID, cancellationToken);

        var live = rows
            .Where(x => x.RevokedAt is null && EndOf(x, now) is null && !BehindVersion(x, version))
            .OrderByDescending(x => x.LastSeenAt);

        var ended = rows
            .Where(x => x.RevokedAt is not null)
            .OrderByDescending(x => x.RevokedAt);

        return live
            .Concat(ended)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Whether a session is live now: not ended, and within every lifetime the host sets. A session past a lifetime is
    /// marked ended at its next refresh; until then it is not live either. It does not read the account's security
    /// version: <see cref="IsLiveAsync"/> does.
    /// </summary>
    public bool IsLive(TSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return session.RevokedAt is null && EndOf(session, Clock.GetUtcNow()) is null;
    }

    private async Task<AuthSignInResult<TSession>> SignInLockedAsync(TAccount account, string? deviceID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();

        if (deviceID is not null)
        {
            var previous = await db.Set<TSession>()
                .IgnoreQueryFilters()
                .Where(x => x.AccountID == account.ID && x.DeviceID == deviceID && x.RevokedAt == null)
                .ToListAsync(cancellationToken);

            foreach (var old in previous)
                Revoke(old, now, SessionRevokeReason.SignedInAgain);
        }

        await EndBehindVersionAsync(account.ID, now, cancellationToken);

        var tokenID = NewTokenID();

        var session = await NewSessionAsync(account, deviceID, tokenID, now, hooks, cancellationToken);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account, session, new(tokenID), now, hooks, cancellationToken);

        return new(AuthSignInStatus.SignedIn, session, tokens);
    }

    private async Task<AuthRefreshResult<TSession>> AdoptLockedAsync(TAccount account, string key,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();
        var adoptionKey = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var adopted = Derive("adopt:" + key);

        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.AccountID == account.ID && x.AdoptionKey == adoptionKey, cancellationToken);

        if (session is null)
        {
            await EndBehindVersionAsync(account.ID, now, cancellationToken);

            session = await NewSessionAsync(account, null, adopted, now, hooks, cancellationToken);
            session.AdoptionKey = adoptionKey;

            await SaveAsync(cancellationToken);

            var first = await IssueAsync(account, session, new(adopted), now, hooks, cancellationToken);

            return new(AuthRefreshStatus.Refreshed, session, first);
        }

        if (session.RevokedAt is not null)
            return new(AuthRefreshStatus.Ended, session, Reason: session.RevokeReason, EndedBefore: true);

        var answer = AdoptedAnswer(session, adopted, now);

        if (answer is null)
            return new(AuthRefreshStatus.UnknownToken);

        return await ContinueRefreshAsync(session, () => new(answer), now, hooks, cancellationToken);
    }

    // Every old token of an adopted sign-in answers with the token the session was adopted with, rotation or not, so tabs
    // of one browser that held different old tokens all end with the same one. A rotation of it repeated inside its
    // window lands on that rotation's result; after that the old tokens no longer reach the session.
    private string? AdoptedAnswer(TSession session, string adopted, DateTimeOffset now)
    {
        if (HashMatches(session.RefreshTokenHash, adopted))
            return adopted;

        var rotated = Derive(adopted);

        var repeated = HashMatches(session.PreviousRefreshTokenHash, adopted)
            && InsideGraceWindow(session, now)
            && HashMatches(session.RefreshTokenHash, rotated);

        return repeated ? rotated : null;
    }

    private async Task<bool> RevokeLockedAsync(long accountID, long sessionID, SessionRevokeReason reason, CancellationToken cancellationToken)
    {
        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == sessionID && x.AccountID == accountID, cancellationToken);

        if (session is null || session.RevokedAt is not null)
            return false;

        Revoke(session, Clock.GetUtcNow(), reason);

        await SaveAsync(cancellationToken);

        return true;
    }

    private async Task<int> RevokeAllLockedAsync(long accountID, SessionRevokeReason reason, long? exceptSessionID,
        CancellationToken cancellationToken)
    {
        var live = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == accountID && x.RevokedAt == null && x.ID != exceptSessionID)
            .ToListAsync(cancellationToken);

        if (live.Count == 0)
            return 0;

        var now = Clock.GetUtcNow();

        foreach (var session in live)
            Revoke(session, now, reason);

        await SaveAsync(cancellationToken);

        return live.Count;
    }

    private async Task<bool> SignOutFoundAsync(Found found, CancellationToken cancellationToken)
    {
        var session = await FindAsync(found.AccountID, found.SessionID, cancellationToken);

        if (session is null || Match(session, found) == TokenMatch.None)
            return false;

        return await RevokeAsync(found.AccountID, found.SessionID, SessionRevokeReason.SignedOut, cancellationToken);
    }

    // With signOutOthers, a refresh that goes through also ends these sessions and always gives a new token.
    private async Task<AuthRefreshResult<TSession>> RefreshLockedAsync(Found found,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken, List<TSession>? signOutOthers = null)
    {
        var now = Clock.GetUtcNow();

        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == found.SessionID && x.AccountID == found.AccountID, cancellationToken);

        if (session is null)
            return new(AuthRefreshStatus.UnknownToken);

        if (session.RevokedAt is not null)
            return new(AuthRefreshStatus.Ended, session, Reason: session.RevokeReason, EndedBefore: true);

        var token = Match(session, found);

        // A token past its own lifetime is refused and ends nothing. The session's own is the exception, as the row decides on
        // that one, and so is the other of two tabs that sent it at once.
        var expiredElsewhere = found.Kind == TokenKind.SignedExpired
            && token != TokenMatch.Current
            && !(token == TokenMatch.Unanswered && InsideGraceWindow(session, now));

        if (expiredElsewhere)
            return new(AuthRefreshStatus.UnknownToken);

        if (!Accepted(session, token, now))
        {
            await EndAsync(session, now, SessionRevokeReason.RefreshTokenReused, cancellationToken);

            return new(AuthRefreshStatus.Ended, session, Reason: SessionRevokeReason.RefreshTokenReused);
        }

        var next = Next(session, token, found, now, alwaysNew: signOutOthers is not null);

        NextToken RefreshToken()
        {
            foreach (var other in signOutOthers ?? [])
                Revoke(other, now, SessionRevokeReason.SignedOutOthers);

            return next();
        }

        return await ContinueRefreshAsync(session, RefreshToken, now, hooks, cancellationToken);
    }

    // Whether a token still refreshes. A replaced one whose new token was never used does so once after the window: the
    // answer that carried the new token was most likely lost.
    private bool Accepted(TSession session, TokenMatch token, DateTimeOffset now) => token switch
    {
        TokenMatch.Current => true,
        TokenMatch.Unanswered => InsideGraceWindow(session, now) || CanRetryOnce(session),
        TokenMatch.Replaced => InsideGraceWindow(session, now),
        _ => false,
    };

    // The rest of a refresh, once the token reached the session: the package's checks, the host's, then the new tokens.
    // The next refresh token is worked out before the checks and written only if they pass, as the row is saved only then.
    private async Task<AuthRefreshResult<TSession>> ContinueRefreshAsync(TSession session, Func<NextToken> next, DateTimeOffset now,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var (account, end) = await CheckLiveAsync(session, now, cancellationToken);

        if (end is not null)
        {
            await EndAsync(session, now, end.Value, cancellationToken);

            return new(AuthRefreshStatus.Ended, session, Reason: end);
        }

        if (hooks.Check is { } check)
        {
            var decision = await check(session, account!);

            if (decision.Result == AuthRefreshCheckResult.Hold)
                return new(AuthRefreshStatus.Held, session);

            if (decision.Result == AuthRefreshCheckResult.End)
            {
                var reason = decision.Reason ?? throw new InvalidOperationException("A check that ends the session names the reason.");

                CheckReason(reason);

                await EndAsync(session, now, reason, cancellationToken);

                return new(AuthRefreshStatus.Ended, session, Reason: reason);
            }
        }

        var refreshToken = next();

        session.LastSeenAt = now;

        hooks.Update?.Invoke(session);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account!, session, refreshToken, now, hooks, cancellationToken);

        return new(AuthRefreshStatus.Refreshed, session, tokens);
    }

    // The refresh token a refresh answers with, set on the session when it is called. With alwaysNew the token is replaced
    // without rotation too.
    private Func<NextToken> Next(TSession session, TokenMatch token, Found found, DateTimeOffset now, bool alwaysNew)
    {
        // The same new token again: for two refreshes at once, or for an answer the device never received. After the
        // window this was the one retry, and a new window starts, for two tabs that retry at once.
        if (token == TokenMatch.Unanswered)
        {
            return () =>
            {
                if (!InsideGraceWindow(session, now))
                    session.PreviousRefreshTokenValidUntil = now + options.ReuseGraceWindow;

                return new(Derive(found.TokenID));
            };
        }

        // Another old-format token replaced this one, or a sign-out of the other devices did when it still gave a random
        // token: a new token whatever the setting, since the token the device should hold is stored only as a hash and
        // cannot be given back. It gets the window and no retry after it.
        if (token == TokenMatch.Replaced)
            return () => new(Replace(session, now, Derive(found.TokenID), validUntil: now + options.ReuseGraceWindow));

        // Two lost answers in a row are not allowed: a token the device had to ask for twice is replaced with the window only.
        if (options.RotateRefreshTokens)
        {
            return () => new(Replace(session, now, Derive(found.TokenID),
                validUntil: CurrentTokenWasRetried(session) ? now + options.ReuseGraceWindow : null));
        }

        if (alwaysNew)
            return () => new(Replace(session, now, Derive(found.TokenID), validUntil: now + options.ReissueGraceWindow));

        // Without rotation the token stays. One of the host's old format goes back as it came.
        return () => new(found.TokenID, AsItCame: found.Kind == TokenKind.OldFormat);
    }

    private async Task<AuthSignOutOthersResult<TSession>> SignOutOthersLockedAsync(Found found,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var others = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == found.AccountID && x.RevokedAt == null && x.ID != found.SessionID)
            .ToListAsync(cancellationToken);

        var refreshed = await RefreshLockedAsync(found, hooks, cancellationToken, signOutOthers: others);

        return refreshed.Status switch
        {
            AuthRefreshStatus.Refreshed =>
                new(AuthSignOutOthersStatus.SignedOutOthers, refreshed.Session, refreshed.Tokens, others.Count),
            AuthRefreshStatus.Ended => new(AuthSignOutOthersStatus.Ended, refreshed.Session, Reason: refreshed.Reason),
            AuthRefreshStatus.Held => new(AuthSignOutOthersStatus.Held, refreshed.Session),
            _ => new(AuthSignOutOthersStatus.UnknownToken),
        };
    }

    // The lock of the sessions comes before the one of the security state. Nothing takes them the other way round.
    private async Task<AuthSecurityChangeResult<TSession>> ChangeSecurityLockedAsync(long accountID, long sessionID,
        Func<CancellationToken, Task> change, AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var sessions = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == accountID && (x.RevokedAt == null || x.ID == sessionID))
            .ToListAsync(cancellationToken);

        if (sessions.SingleOrDefault(x => x.ID == sessionID) is not { } asking)
            return new(Live: false);

        var before = await ReadSecurityVersionAsync(accountID, cancellationToken);
        var state = StateOf(asking, before);

        if (!state.Live)
            return new(Live: false, state.Reason);

        await change(cancellationToken);

        if (await ReadSecurityVersionAsync(accountID, cancellationToken) == before)
            return new(Live: true, Session: asking);

        var account = await db.Set<TAccount>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .SingleAsync(x => x.ID == accountID, cancellationToken);

        var now = Clock.GetUtcNow();
        var tokenID = NewTokenID();

        var following = new AuthSessionHooks<TSession, TAccount>
        {
            Describe = session =>
            {
                CopyHostColumns(asking, session);

                hooks.Describe?.Invoke(session);
            },
            AccessToken = hooks.AccessToken,
            RefreshTokenClaims = hooks.RefreshTokenClaims,
        };

        var next = await NewSessionAsync(account, asking.DeviceID, tokenID, now, following, cancellationToken);

        foreach (var session in sessions)
            Revoke(session, now, SessionRevokeReason.SecurityVersionChanged);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account, next, new(tokenID), now, following, cancellationToken);

        return new(Live: true, Session: next, Tokens: tokens);
    }

    // What the host's own session type adds: the columns of the package's and of its base are the new session's own.
    private void CopyHostColumns(TSession from, TSession to)
    {
        var columns = db.Entry(from).Metadata
            .GetProperties()
            .Select(x => x.PropertyInfo)
            .OfType<PropertyInfo>()
            .Where(x => x.CanWrite && x.DeclaringType!.IsSubclassOf(typeof(AuthSession<TSession>)));

        foreach (var column in columns)
            column.SetValue(to, column.GetValue(from));
    }

    private AuthSessionState StateOf(TSession session, long? version)
    {
        if (session.RevokedAt is not null)
            return new(Live: false, session.RevokeReason);

        if (BehindVersion(session, version))
            return new(Live: false, SessionRevokeReason.SecurityVersionChanged);

        return EndOf(session, Clock.GetUtcNow()) is { } end
            ? new(Live: false, end)
            : new(Live: true);
    }

    // A new session row, added to the context and not yet saved.
    private async Task<TSession> NewSessionAsync(TAccount account, string? deviceID, string tokenID, DateTimeOffset now,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var absoluteEnd = now + options.AbsoluteLifetime;

        var session = new TSession
        {
            AccountID = account.ID,
            DeviceID = deviceID,
            RefreshTokenHash = Hash(tokenID),
            SignedInAt = now,
            LastSeenAt = now,
            ExpiresAt = absoluteEnd,
            SecurityVersion = await ReadSecurityVersionAsync(account.ID, cancellationToken),
        };

        hooks.Describe?.Invoke(session);

        // The host may end the session sooner (a deadline its old token carried), never later than the absolute lifetime.
        session.ExpiresAt = Earliest(session.ExpiresAt, absoluteEnd);

        db.Set<TSession>().Add(session);

        return session;
    }

    // Whether a session not yet marked ended may go on: its account, or the reason it ends now.
    private async Task<(TAccount? Account, SessionRevokeReason? End)> CheckLiveAsync(TSession session, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var account = await db.Set<TAccount>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == session.AccountID, cancellationToken);

        if (account is null || !account.CanSignIn)
            return (null, SessionRevokeReason.AccountUnavailable);

        if (session.SecurityVersion is { } signedInWith
            && options.ReadSecurityVersion is not null
            && await ReadSecurityVersionAsync(session.AccountID, cancellationToken) != signedInWith)
        {
            return (null, SessionRevokeReason.SecurityVersionChanged);
        }

        if (EndOf(session, now) is { } end)
            return (null, end);

        return (account, null);
    }

    // Gives the session a new refresh token. The one it replaces still refreshes until the time given, or, without one, for
    // the reuse window and then once more.
    private static string Replace(TSession session, DateTimeOffset now, string next, DateTimeOffset? validUntil = null)
    {
        session.PreviousRefreshTokenHash = session.RefreshTokenHash;
        session.PreviousRefreshTokenValidUntil = validUntil;
        session.RefreshTokenHash = Hash(next);
        session.RotatedAt = now;

        return next;
    }

    // Which of the session's tokens the client sent. Read again under the lock: a refresh that ran meanwhile may have
    // rotated the token found before it.
    private TokenMatch Match(TSession session, Found found)
    {
        // An old-format token keeps working until the session holds a token of the package's: from its first rotation, or
        // from signing out the other devices with rotation off. From then on it counts as replaced, like any other.
        if (found.Kind == TokenKind.OldFormat && session.RefreshTokenHash is null)
            return TokenMatch.Current;

        if (HashMatches(session.RefreshTokenHash, found.TokenID))
            return TokenMatch.Current;

        // The session's token was made from this one.
        if (HashMatches(session.RefreshTokenHash, Derive(found.TokenID)))
            return TokenMatch.Unanswered;

        // An old-format token's hash is stored nowhere: it was the one replaced while the session has had one token only.
        var replaced = found.Kind == TokenKind.OldFormat
            ? session.PreviousRefreshTokenHash is null
            : HashMatches(session.PreviousRefreshTokenHash, found.TokenID);

        if (replaced)
            return TokenMatch.Replaced;

        return TokenMatch.None;
    }

    private static bool HashMatches(byte[]? stored, string tokenID) =>
        stored is not null && CryptographicOperations.FixedTimeEquals(stored, Hash(tokenID));

    private bool InsideGraceWindow(TSession session, DateTimeOffset now) =>
        (session.PreviousRefreshTokenValidUntil ?? session.RotatedAt + options.ReuseGraceWindow) is { } until && now <= until;

    // A rotation leaves the time empty. The retry after the window sets it, and so does signing out the other devices with
    // rotation off: neither gets a retry. A session seen after the window has used its new token: with rotation off since,
    // that token is still the current one.
    private bool CanRetryOnce(TSession session) =>
        session.PreviousRefreshTokenValidUntil is null && session.LastSeenAt <= session.RotatedAt + options.ReuseGraceWindow;

    // Whether the device got the session's current token through the one retry. Without this, every rotation would bring a
    // new retry, and a stolen token always one behind the device's would refresh for ever. The retry opens a window after the
    // rotation's own and is the last the session was seen, apart from tabs inside that window. A
    // token used after the window (rotation was off meanwhile) arrived normally. Signing out the other devices with rotation
    // off opens a longer window, at whose start the session was seen: only a session seen again in the last seconds of it
    // counts as retried, though its token may have arrived normally.
    private bool CurrentTokenWasRetried(TSession session) =>
        session.PreviousRefreshTokenValidUntil is { } until
        && until > session.RotatedAt + options.ReuseGraceWindow
        && session.LastSeenAt >= until - options.ReuseGraceWindow
        && session.LastSeenAt <= until;

    // The lifetime a session has passed, if any. A clock that moved back passes none.
    private SessionRevokeReason? EndOf(TSession session, DateTimeOffset now)
    {
        if (session.ExpiresAt is { } expires && now >= expires)
            return SessionRevokeReason.Expired;

        if (options.IdleTimeout is { } idle && now >= session.LastSeenAt + idle)
            return SessionRevokeReason.Idle;

        if (options.RefreshTokenLifetime is { } lifetime && now >= (session.RotatedAt ?? session.SignedInAt) + lifetime)
            return SessionRevokeReason.Expired;

        return null;
    }

    // The last moment the session's refresh token works if it is not used before then.
    private DateTimeOffset? RefreshTokenEnd(TSession session)
    {
        var idleEnd = session.LastSeenAt + options.IdleTimeout;
        var tokenEnd = (session.RotatedAt ?? session.SignedInAt) + options.RefreshTokenLifetime;

        return Earliest(Earliest(session.ExpiresAt, idleEnd), tokenEnd);
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? first, DateTimeOffset? second) =>
        first is { } a && second is { } b
            ? (a <= b ? a : b)
            : first ?? second;

    private bool BehindVersion(TSession session, long? version) =>
        options.ReadSecurityVersion is not null && session.SecurityVersion is { } signedInWith && version != signedInWith;

    private async Task<long?> ReadVersionForListAsync(long accountID, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadSecurityVersionAsync(accountID, cancellationToken);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }
    }

    // A sign-in ends the account's sessions that saw a lower security version, so a session the account's own change left
    // behind (the device that changed its password goes on with a new session) does not wait for a refresh that never
    // comes. Saved with the new session.
    private async Task EndBehindVersionAsync(long accountID, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (options.ReadSecurityVersion is null)
            return;

        var version = await ReadSecurityVersionAsync(accountID, cancellationToken);

        var behind = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == accountID
                && x.RevokedAt == null
                && x.SecurityVersion != null
                && x.SecurityVersion != version)
            .ToListAsync(cancellationToken);

        // A session this sign-in has already ended (the same device signing in again) keeps its reason.
        foreach (var session in behind.Where(x => x.RevokedAt is null && db.Entry(x).State != EntityState.Deleted))
            Revoke(session, now, SessionRevokeReason.SecurityVersionChanged);
    }

    private async Task EndAsync(TSession session, DateTimeOffset now, SessionRevokeReason reason, CancellationToken cancellationToken)
    {
        Revoke(session, now, reason);

        await SaveAsync(cancellationToken);
    }

    private void Revoke(TSession session, DateTimeOffset now, SessionRevokeReason reason)
    {
        if (options.DeleteEndedSessions)
        {
            db.Set<TSession>().Remove(session);

            return;
        }

        session.RevokedAt = now;
        session.RevokeReason = reason;
    }

    // Finds the session a token belongs to, without a lock: the change that follows reads the row again under one.
    private async Task<Found?> FindByTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            var now = Clock.GetUtcNow();

            // A signed token that names no session is the host's to accept: here it can only be one of its old format.
            if (refreshTokens.Read(refreshToken, now) is { SessionID: { } signedSessionID } signed)
            {
                var owner = await ReadAccountIDAsync(signedSessionID, cancellationToken);

                return owner == signed.AccountID
                    ? new(signedSessionID, signed.AccountID, signed.TokenID!, signed.IsExpired(now) ? TokenKind.SignedExpired : TokenKind.Signed)
                    : null;
            }

            if (options.LegacyRefreshTokens is null)
                return null;

            var sessionID = await options.LegacyRefreshTokens.FindSessionAsync(refreshToken, cancellationToken);

            if (sessionID is null)
                return null;

            var accountID = await ReadAccountIDAsync(sessionID.Value, cancellationToken);

            return accountID is null ? null : new(sessionID.Value, accountID.Value, refreshToken, TokenKind.OldFormat);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }
    }

    private async Task<long?> ReadAccountIDAsync(long sessionID, CancellationToken cancellationToken) =>
        await db.Set<TSession>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(x => x.ID == sessionID)
            .Select(x => (long?)x.AccountID)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<long?> ReadSecurityVersionAsync(long accountID, CancellationToken cancellationToken) =>
        options.ReadSecurityVersion is { } read
            ? await read(db, accountID, cancellationToken)
            : null;

    private async Task<AuthTokens> IssueAsync(TAccount account, TSession session, NextToken next, DateTimeOffset now,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var shape = hooks.AccessToken?.Invoke(session, account);

        if (shape is not null && string.IsNullOrWhiteSpace(shape.Subject))
            throw new InvalidOperationException("The host's access token names its subject.");

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, shape?.Subject ?? account.ID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Sid, session.ID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now.UtcDateTime).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
        };

        var hostClaims = shape is not null
            ? shape.Claims
            : options.Claims is not null
                ? await options.Claims.GetClaimsAsync(account, session.ID, cancellationToken)
                : [];

        foreach (var claim in hostClaims)
        {
            if (PackageClaims.Contains(claim.Type))
                throw new InvalidOperationException($"The claim '{claim.Type}' is the package's own: the host's claims cannot set it.");

            claims.Add(claim);
        }

        // An access token never outlives its session.
        var expires = Earliest(now + options.AccessTokenLifetime, session.ExpiresAt)!.Value;
        var audience = shape?.Audience ?? options.Audience;
        // Valid from its issue (nbf), as the tokens ShiftIdentity wrote before sessions: its validators require it.
        var accessToken = keys.WriteToken(options.Issuer, audience, claims, now.UtcDateTime, expires.UtcDateTime);

        var refreshExpires = RefreshTokenEnd(session);

        if (next.AsItCame)
            return new(accessToken, expires, next.Value, refreshExpires);

        var refreshToken = new AuthRefreshToken(session.AccountID, session.ID, next.Value, refreshExpires)
        {
            Claims = hooks.RefreshTokenClaims?.Invoke(session, account).ToList() ?? [],
        };

        return new(accessToken, expires, refreshTokens.Write(refreshToken, now), refreshExpires)
        {
            RefreshTokenID = next.Value,
        };
    }

    /// <summary>
    /// Runs <paramref name="change"/> under the account's lock on SQL Server: in a transaction of its own, again when a
    /// row version shows another change got there first, with database failures as
    /// <see cref="AuthSessionUnavailableException"/>; or, with <see cref="AuthSessionOptions{TAccount}.HostTransactions"/>,
    /// once inside the host's transaction, whose failures are the host's to handle.
    /// </summary>
    private async Task<T> ChangeAsync<T>(long accountID, Func<Task<T>> change, CancellationToken cancellationToken)
    {
        var resource = LockPrefix + accountID.ToString(CultureInfo.InvariantCulture);

        if (options.HostTransactions)
        {
            // The host's pending changes go first, so what is read here (the security version) is what it has decided.
            if (db.ChangeTracker.HasChanges())
                await SaveAsync(cancellationToken);

            await AuthDatabase.LockAsync(db, resource, cancellationToken);

            return await change();
        }

        for (var attempt = 1; ; attempt++)
        {
            var before = AuthDatabase.Tracked(db);

            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                await AuthDatabase.LockAsync(db, resource, cancellationToken);

                var result = await change();

                await transaction.CommitAsync(cancellationToken);

                return result;
            }
            catch (DbUpdateConcurrencyException) when (attempt < ConflictRetries)
            {
                // Another instance changed a row first (the row version off SQL Server): read it again and decide again.
            }
            catch (Exception e) when (e is DbException or DbUpdateException)
            {
                throw new AuthSessionUnavailableException("Sessions unavailable.", e);
            }
            finally
            {
                AuthDatabase.DetachNew(db, before);
            }
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in db.ChangeTracker.Entries<TSession>())
            AuthDatabase.SetRowVersion(db, entry.Entity, nameof(AuthSession<TSession>.RowVersion));

        await db.SaveChangesAsync(cancellationToken);
    }

    private void EnsureReady()
    {
        if (options.HostTransactions)
        {
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("Sessions run in the host's transaction (HostTransactions): open one first.");

            return;
        }

        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Sessions save on their own: call them on a context with no pending changes.");

        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Sessions save in transactions of their own: call them outside a transaction.");
    }

    private static void CheckReason(SessionRevokeReason reason)
    {
        var known = Enum.IsDefined(reason) && reason != SessionRevokeReason.HostReasons;

        if (!known && reason < SessionRevokeReason.HostReasons)
            throw new ArgumentOutOfRangeException(nameof(reason), "A reason is one of the package's, or a host's own from HostReasons up.");
    }

    // The token ID that follows another, the same every time for the same one, so two refreshes of one token agree.
    private string Derive(string tokenID) =>
        Base64Url.EncodeToString(HMACSHA256.HashData(options.RefreshTokenKey!, Encoding.UTF8.GetBytes(tokenID)));

    // 256 random bits. The database holds only the hash.
    private static string NewTokenID() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static byte[] Hash(string tokenID) => SHA256.HashData(Encoding.UTF8.GetBytes(tokenID));

    // A refresh token as the client sent it: the session and account it belongs to, and its ID.
    private sealed record Found(long SessionID, long AccountID, string TokenID, TokenKind Kind);

    // The refresh token to answer with: a token ID to sign, or one of the host's old format, returned as it came.
    private readonly record struct NextToken(string Value, bool AsItCame = false);

    private enum TokenKind
    {
        /// <summary>Signed, and within its lifetime.</summary>
        Signed,

        /// <summary>Signed, its lifetime passed. The session's row decides whether the session goes on.</summary>
        SignedExpired,

        /// <summary>From before the host used the package, read by <see cref="ILegacyRefreshTokens"/>.</summary>
        OldFormat,
    }

    private enum TokenMatch
    {
        /// <summary>Not the session's current token, nor the one before it.</summary>
        None,

        /// <summary>The session's token.</summary>
        Current,

        /// <summary>The token the current one was made from: the answer that carried the current one may be lost.</summary>
        Unanswered,

        /// <summary>A token replaced by one that was not made from it (by another old-format token, or by a random one of before).</summary>
        Replaced,
    }
}
