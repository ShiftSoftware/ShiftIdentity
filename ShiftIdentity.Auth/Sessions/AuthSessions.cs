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
/// Every change runs in a transaction of its own, under a lock on the account on SQL Server (the row version guards it
/// elsewhere), so the context must have no pending changes and no open transaction. Nothing a call tracks stays tracked.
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
    /// </summary>
    /// <param name="account">The account, as the host loaded it.</param>
    /// <param name="deviceID">The device's own ID, or null when the client sends none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="describe">Sets the host's own fields of the new session (platform, app version, push token).</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthSignInResult<TSession>> SignInAsync(TAccount account, string? deviceID, CancellationToken cancellationToken,
        Action<TSession>? describe = null)
    {
        ArgumentNullException.ThrowIfNull(account);

        EnsureIdle();

        if (!account.CanSignIn)
            return new(AuthSignInStatus.AccountUnavailable);

        return await ChangeAsync(account.ID, () => SignInLockedAsync(account, deviceID, describe, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Issues new tokens for a refresh token. A session that has ended, or ends now (its token reused, its account unable
    /// to sign in, its security version raised, a lifetime passed), refuses with the reason, and the device signs in again.
    /// </summary>
    /// <param name="refreshToken">The refresh token the client sent.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="update">Updates the host's own fields of the session (app version, push token, language).</param>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read or written.</exception>
    public async Task<AuthRefreshResult<TSession>> RefreshAsync(string refreshToken, CancellationToken cancellationToken,
        Action<TSession>? update = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);

        EnsureIdle();

        var found = await FindAsync(refreshToken, cancellationToken);

        if (found is null)
            return new(AuthRefreshStatus.UnknownToken);

        return await ChangeAsync(
            found.AccountID,
            () => RefreshLockedAsync(found, refreshToken, update, cancellationToken),
            cancellationToken);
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

        EnsureIdle();

        var found = await FindAsync(refreshToken, cancellationToken);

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

        EnsureIdle();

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

        EnsureIdle();

        return await ChangeAsync(
            accountID,
            () => RevokeAllLockedAsync(accountID, reason, exceptSessionID, cancellationToken),
            cancellationToken);
    }

    /// <summary>The account's live sessions, the most recently used first.</summary>
    /// <exception cref="AuthSessionUnavailableException">The database could not be read.</exception>
    public async Task<IReadOnlyList<TSession>> ListAsync(long accountID, CancellationToken cancellationToken)
    {
        List<TSession> open;

        try
        {
            open = await db.Set<TSession>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(x => x.AccountID == accountID && x.RevokedAt == null)
                .ToListAsync(cancellationToken);
        }
        catch (DbException e)
        {
            throw new AuthSessionUnavailableException("Sessions unavailable.", e);
        }

        var now = Clock.GetUtcNow();

        return open
            .Where(x => EndOf(x, now) is null)
            .OrderByDescending(x => x.LastSeenAt)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>
    /// Whether a session is live now: not ended, and within every lifetime the host sets. A session past a lifetime is
    /// marked ended at its next refresh; until then it is not live either.
    /// </summary>
    public bool IsLive(TSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return session.RevokedAt is null && EndOf(session, Clock.GetUtcNow()) is null;
    }

    private async Task<AuthSignInResult<TSession>> SignInLockedAsync(TAccount account, string? deviceID, Action<TSession>? describe,
        CancellationToken cancellationToken)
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

        var refreshToken = NewRefreshToken();

        var session = new TSession
        {
            AccountID = account.ID,
            DeviceID = deviceID,
            RefreshTokenHash = Hash(refreshToken),
            SignedInAt = now,
            LastSeenAt = now,
            ExpiresAt = now + options.AbsoluteLifetime,
            SecurityVersion = await ReadSecurityVersionAsync(account.ID, cancellationToken),
        };

        describe?.Invoke(session);

        db.Set<TSession>().Add(session);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account, session, refreshToken, now, cancellationToken);

        return new(AuthSignInStatus.SignedIn, session, tokens);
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

    private async Task<AuthRefreshResult<TSession>> RefreshLockedAsync(Found found, string refreshToken, Action<TSession>? update,
        CancellationToken cancellationToken)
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
            return await EndAsync(session, now, SessionRevokeReason.RefreshTokenReused, cancellationToken);

        var account = await db.Set<TAccount>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.ID == session.AccountID, cancellationToken);

        if (account is null || !account.CanSignIn)
            return await EndAsync(session, now, SessionRevokeReason.AccountUnavailable, cancellationToken);

        if (session.SecurityVersion is { } signedInWith
            && options.ReadSecurityVersion is not null
            && await ReadSecurityVersionAsync(session.AccountID, cancellationToken) != signedInWith)
        {
            return await EndAsync(session, now, SessionRevokeReason.SecurityVersionChanged, cancellationToken);
        }

        if (EndOf(session, now) is { } end)
            return await EndAsync(session, now, end, cancellationToken);

        var next = refreshToken;

        if (options.RotateRefreshTokens)
        {
            next = NewRefreshToken();

            session.PreviousRefreshTokenHash = session.RefreshTokenHash;
            session.RefreshTokenHash = Hash(next);
            session.RotatedAt = now;
        }

        session.LastSeenAt = now;

        update?.Invoke(session);

        await SaveAsync(cancellationToken);

        var tokens = await IssueAsync(account, session, next, now, cancellationToken);

        return new(AuthRefreshStatus.Refreshed, session, tokens);
    }

    // Which of the session's tokens the client sent. Read again under the lock: a refresh that ran meanwhile may have
    // rotated the token found before it.
    private TokenMatch Match(TSession session, Found found, byte[] hash)
    {
        if (found.Legacy)
        {
            // Without rotation an old-format token keeps working. With it, the token is replaced at its first refresh
            // like any other, so once the session holds a token of the package's, the old one counts as replaced.
            return options.RotateRefreshTokens && session.RefreshTokenHash is not null
                ? TokenMatch.Replaced
                : TokenMatch.Current;
        }

        if (session.RefreshTokenHash is { } current && CryptographicOperations.FixedTimeEquals(current, hash))
            return TokenMatch.Current;

        if (session.PreviousRefreshTokenHash is { } previous && CryptographicOperations.FixedTimeEquals(previous, hash))
            return TokenMatch.Replaced;

        return TokenMatch.None;
    }

    private bool InsideGraceWindow(TSession session, DateTimeOffset now) =>
        session.RotatedAt is { } rotated && now - rotated <= options.ReuseGraceWindow;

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

    private async Task<AuthRefreshResult<TSession>> EndAsync(TSession session, DateTimeOffset now, SessionRevokeReason reason,
        CancellationToken cancellationToken)
    {
        Revoke(session, now, reason);

        await SaveAsync(cancellationToken);

        return new(AuthRefreshStatus.Ended, session, Reason: reason);
    }

    private static void Revoke(TSession session, DateTimeOffset now, SessionRevokeReason reason)
    {
        session.RevokedAt = now;
        session.RevokeReason = reason;
    }

    // Finds the session a token belongs to, without a lock: the change that follows reads the row again under one.
    private async Task<Found?> FindAsync(string refreshToken, CancellationToken cancellationToken)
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
        CancellationToken cancellationToken)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, account.ID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Sid, session.ID.ToString(CultureInfo.InvariantCulture)),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Iat, EpochTime.GetIntDate(now.UtcDateTime).ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
        };

        if (options.Claims is not null)
        {
            foreach (var claim in await options.Claims.GetClaimsAsync(account, session.ID, cancellationToken))
            {
                if (PackageClaims.Contains(claim.Type))
                    throw new InvalidOperationException($"The claim '{claim.Type}' is the package's own: the host's claims cannot set it.");

                claims.Add(claim);
            }
        }

        var expires = now + options.AccessTokenLifetime;
        var accessToken = keys.WriteToken(options.Issuer, options.Audience, claims, null, expires.UtcDateTime);

        return new(accessToken, expires, refreshToken);
    }

    /// <summary>
    /// Runs <paramref name="change"/> in a transaction of its own under the account's lock on SQL Server, and again when a
    /// row version shows another change got there first. Database failures become <see cref="AuthSessionUnavailableException"/>.
    /// </summary>
    private async Task<T> ChangeAsync<T>(long accountID, Func<Task<T>> change, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var before = AuthDatabase.Tracked(db);

            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                await AuthDatabase.LockAsync(db, LockPrefix + accountID.ToString(CultureInfo.InvariantCulture), cancellationToken);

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

    private void EnsureIdle()
    {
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
