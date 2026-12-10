using System.Buffers.Text;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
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

        if (db.Model.FindEntityType(typeof(TSession)) is null)
            throw new InvalidOperationException($"The session type {typeof(TSession).Name} is not in the context's model: call ConfigureAuthSessions.");

        if (db.Model.FindEntityType(typeof(TAccount)) is null)
            throw new InvalidOperationException($"The account type {typeof(TAccount).Name} is not in the context's model.");

        this.db = db;
        this.keys = keys;
        this.options = options;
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
            () => RefreshLockedAsync(found, refreshToken, hooks, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Brings a sign-in made before the host used the package into a session, so the tokens its devices hold keep working.
    /// The host checks the old token and names the session to make by <paramref name="key"/> (one key for every old token
    /// of one sign-in, or one per old token); the first call makes the session, and every call for the key answers with that session's token, the same
    /// for all of them. Once the session's token has been replaced by a refresh, an old token of the sign-in no longer
    /// reaches it (<see cref="AuthRefreshStatus.UnknownToken"/>), and the session goes on. Needs
    /// <see cref="AuthSessionOptions{TAccount}.RefreshTokenKey"/>.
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

        if (options.RefreshTokenKey is null)
            throw new InvalidOperationException("Adopting old tokens needs a refresh token key.");

        EnsureReady();

        if (!account.CanSignIn)
            return new(AuthRefreshStatus.Ended, Reason: SessionRevokeReason.AccountUnavailable);

        return await ChangeAsync(account.ID, () => AdoptLockedAsync(account, key, hooks, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Signs out the device a refresh token belongs to (<see cref="SessionRevokeReason.SignedOut"/>). It needs no access
    /// token, so it works after the access token has expired. Signing out a session that has already ended changes nothing.
    /// </summary>
    /// <returns>True when a live session was ended.</returns>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> SignOutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);

        EnsureReady();

        var found = await FindByTokenAsync(refreshToken, cancellationToken);

        if (found is null)
            return false;

        return await RevokeAsync(found.AccountID, found.SessionID, SessionRevokeReason.SignedOut, cancellationToken);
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
    /// Signs out every other device of the account (<see cref="SessionRevokeReason.SignedOutOthers"/>) and gives this
    /// session new tokens, so a copy of this device (an app restored from a backup) holding the old refresh token is
    /// signed out too. The old token still refreshes for <see cref="AuthSessionOptions{TAccount}.ReissueGraceWindow"/>,
    /// with rotation on or off, so a device that lost the response keeps its session.
    /// </summary>
    /// <param name="accountID">The account, from the access token.</param>
    /// <param name="sessionID">This device's session, from the access token's <c>sid</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(long accountID, long sessionID, CancellationToken cancellationToken) =>
        SignOutOthersAsync(accountID, sessionID, NoHooks, cancellationToken);

    /// <summary>
    /// Signs out every other device of the account, as <see cref="SignOutOthersAsync(long, long, CancellationToken)"/>, with
    /// the shape of the host's access token.
    /// </summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignOutOthersResult<TSession>> SignOutOthersAsync(long accountID, long sessionID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hooks);

        EnsureReady();

        return await ChangeAsync(accountID, () => SignOutOthersLockedAsync(accountID, sessionID, hooks, cancellationToken), cancellationToken);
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
    /// The session a refresh token belongs to (its current token, the one it replaced, or a token of the old format the
    /// host's hook reads), live or ended, not tracked; null when none. It changes nothing: a host reads the account to lock
    /// before it refreshes.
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
        if (await FindAsync(accountID, sessionID, cancellationToken) is not { } session || !IsLive(session))
            return false;

        return !BehindVersion(session, await ReadVersionForListAsync(accountID, cancellationToken));
    }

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

        var refreshToken = NewRefreshToken();

        var session = await NewSessionAsync(account, deviceID, refreshToken, now, hooks, cancellationToken);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account, session, refreshToken, now, hooks, cancellationToken);

        return new(AuthSignInStatus.SignedIn, session, tokens);
    }

    private async Task<AuthRefreshResult<TSession>> AdoptLockedAsync(TAccount account, string key,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();
        var adoptionKey = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var adopted = Derive("adopt:" + key)!;

        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.AccountID == account.ID && x.AdoptionKey == adoptionKey, cancellationToken);

        if (session is null)
        {
            await EndBehindVersionAsync(account.ID, now, cancellationToken);

            session = await NewSessionAsync(account, null, adopted, now, hooks, cancellationToken);
            session.AdoptionKey = adoptionKey;

            await SaveAsync(cancellationToken);

            var first = await IssueAsync(account, session, adopted, now, hooks, cancellationToken);

            return new(AuthRefreshStatus.Refreshed, session, first);
        }

        if (session.RevokedAt is not null)
            return new(AuthRefreshStatus.Ended, session, Reason: session.RevokeReason);

        var answer = AdoptedAnswer(session, adopted, now);

        if (answer is null)
            return new(AuthRefreshStatus.UnknownToken);

        return await ContinueRefreshAsync(session, () => answer, now, hooks, cancellationToken);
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

    private async Task<AuthRefreshResult<TSession>> RefreshLockedAsync(Found found, string refreshToken,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();

        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == found.SessionID, cancellationToken);

        if (session is null)
            return new(AuthRefreshStatus.UnknownToken);

        if (session.RevokedAt is not null)
            return new(AuthRefreshStatus.Ended, session, Reason: session.RevokeReason);

        var token = Match(session, found, Hash(refreshToken));

        if (token == TokenMatch.None)
            return new(AuthRefreshStatus.UnknownToken);

        if (token == TokenMatch.Replaced && !InsideGraceWindow(session, now))
        {
            await EndAsync(session, now, SessionRevokeReason.RefreshTokenReused, cancellationToken);

            return new(AuthRefreshStatus.Ended, session, Reason: SessionRevokeReason.RefreshTokenReused);
        }

        return await ContinueRefreshAsync(session, Next(session, token, refreshToken, now), now, hooks, cancellationToken);
    }

    // The rest of a refresh, once the token reached the session: the package's checks, the host's, then the new tokens.
    // The next refresh token is worked out before the checks and written only if they pass, as the row is saved only then.
    private async Task<AuthRefreshResult<TSession>> ContinueRefreshAsync(TSession session, Func<string> next, DateTimeOffset now,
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

    // The refresh token a refresh answers with, set on the session when it is called.
    private Func<string> Next(TSession session, TokenMatch token, string presented, DateTimeOffset now)
    {
        if (token == TokenMatch.Replaced)
        {
            // Two refreshes of one token at once: the second lands on the token the first one issued.
            if (Derive(presented) is { } repeat && HashMatches(session.RefreshTokenHash, repeat))
                return () => repeat;

            // Otherwise a re-key or an old-format token was replaced: a new token whatever the setting, since the token
            // the device should hold is stored only as a hash and cannot be given back.
            return () => Replace(session, now, options.ReuseGraceWindow, Derive(presented) ?? NewRefreshToken());
        }

        if (!options.RotateRefreshTokens)
            return () => presented;

        return () => Replace(session, now, options.ReuseGraceWindow, Derive(presented)!);
    }

    private async Task<AuthSignOutOthersResult<TSession>> SignOutOthersLockedAsync(long accountID, long sessionID,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var now = Clock.GetUtcNow();

        var session = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == sessionID && x.AccountID == accountID, cancellationToken);

        if (session is null)
            return new(AuthSignOutOthersStatus.UnknownSession);

        if (session.RevokedAt is not null)
            return new(AuthSignOutOthersStatus.Ended, session, Reason: session.RevokeReason);

        var (account, end) = await CheckLiveAsync(session, now, cancellationToken);

        if (end is not null)
        {
            await EndAsync(session, now, end.Value, cancellationToken);

            return new(AuthSignOutOthersStatus.Ended, session, Reason: end);
        }

        var others = await db.Set<TSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == accountID && x.RevokedAt == null && x.ID != sessionID)
            .ToListAsync(cancellationToken);

        foreach (var other in others)
            Revoke(other, now, SessionRevokeReason.SignedOutOthers);

        // A random token, not a derived one: the server never holds the current token in the clear to derive from.
        var next = Replace(session, now, options.ReissueGraceWindow, NewRefreshToken());

        session.LastSeenAt = now;

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account!, session, next, now, hooks, cancellationToken);

        return new(AuthSignOutOthersStatus.SignedOutOthers, session, tokens, others.Count);
    }

    // A new session row, added to the context and not yet saved.
    private async Task<TSession> NewSessionAsync(TAccount account, string? deviceID, string refreshToken, DateTimeOffset now,
        AuthSessionHooks<TSession, TAccount> hooks, CancellationToken cancellationToken)
    {
        var absoluteEnd = now + options.AbsoluteLifetime;

        var session = new TSession
        {
            AccountID = account.ID,
            DeviceID = deviceID,
            RefreshTokenHash = Hash(refreshToken),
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

    // Gives the session a new refresh token; the one it replaces still refreshes for the window.
    private static string Replace(TSession session, DateTimeOffset now, TimeSpan window, string next)
    {
        session.PreviousRefreshTokenHash = session.RefreshTokenHash;
        session.PreviousRefreshTokenValidUntil = now + window;
        session.RefreshTokenHash = Hash(next);
        session.RotatedAt = now;

        return next;
    }

    // Which of the session's tokens the client sent. Read again under the lock: a refresh that ran meanwhile may have
    // rotated the token found before it.
    private static TokenMatch Match(TSession session, Found found, byte[] hash)
    {
        if (found.Legacy)
        {
            // An old-format token keeps working until the session holds a token of the package's: from its first
            // rotation, or a re-key with rotation off. From then on it counts as replaced, like any other.
            return session.RefreshTokenHash is not null
                ? TokenMatch.Replaced
                : TokenMatch.Current;
        }

        if (session.RefreshTokenHash is { } current && CryptographicOperations.FixedTimeEquals(current, hash))
            return TokenMatch.Current;

        if (session.PreviousRefreshTokenHash is { } previous && CryptographicOperations.FixedTimeEquals(previous, hash))
            return TokenMatch.Replaced;

        return TokenMatch.None;
    }

    private static bool HashMatches(byte[]? stored, string? token) =>
        stored is not null && token is not null && CryptographicOperations.FixedTimeEquals(stored, Hash(token));

    private static bool InsideGraceWindow(TSession session, DateTimeOffset now) =>
        session.PreviousRefreshTokenValidUntil is { } until && now <= until;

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
        var hash = Hash(refreshToken);

        try
        {
            var row = await db.Set<TSession>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(x => x.RefreshTokenHash == hash || x.PreviousRefreshTokenHash == hash)
                .Select(x => new
                {
                    x.ID,
                    x.AccountID,
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (row is not null)
                return new(row.ID, row.AccountID, Legacy: false);

            if (options.LegacyRefreshTokens is null)
                return null;

            var sessionID = await options.LegacyRefreshTokens.FindSessionAsync(refreshToken, cancellationToken);

            if (sessionID is null)
                return null;

            var accountID = await db.Set<TSession>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(x => x.ID == sessionID)
                .Select(x => (long?)x.AccountID)
                .SingleOrDefaultAsync(cancellationToken);

            return accountID is null ? null : new(sessionID.Value, accountID.Value, Legacy: true);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }
    }

    private async Task<long?> ReadSecurityVersionAsync(long accountID, CancellationToken cancellationToken) =>
        options.ReadSecurityVersion is { } read
            ? await read(db, accountID, cancellationToken)
            : null;

    private async Task<AuthTokens> IssueAsync(TAccount account, TSession session, string refreshToken, DateTimeOffset now,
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

        return new(accessToken, expires, refreshToken, RefreshTokenEnd(session));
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

    // The token that follows another, the same every time for the same one, so two refreshes of one token agree. Null
    // without a key.
    private string? Derive(string token) =>
        options.RefreshTokenKey is { } key
            ? Base64Url.EncodeToString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(token)))
            : null;

    // 256 random bits: nothing to sign or parse, and the database holds only the hash.
    private static string NewRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static byte[] Hash(string refreshToken) => SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));

    private sealed record Found(long SessionID, long AccountID, bool Legacy);

    private enum TokenMatch
    {
        None,
        Current,
        Replaced,
    }
}
