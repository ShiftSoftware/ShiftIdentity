using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>
/// Request budgets in fixed windows, kept in the host's database (<see cref="AuthThrottleModel.ConfigureAuthThrottle"/>)
/// so every instance of the host counts against the same budget.
/// </summary>
public sealed class AuthThrottle
{
    /// <summary>The longest key a bucket takes: the length of an <see cref="AuthThrottleKeys"/> digest.</summary>
    public const int MaxKeyLength = 64;

    // The lock name stays the one ShiftIdentity used before the throttle moved here, so instances of an older and a
    // newer version running side by side during a deployment still take the same lock for a bucket.
    private const string LockPrefix = "IdentityIngress:";

    private readonly DbContext db;

    /// <param name="db">The host's context, whose model has the throttle table.</param>
    public AuthThrottle(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        this.db = db;
    }

    /// <summary>
    /// Where the time comes from: the system clock, unless a test sets its own or ShiftIdentity's store passes on its clock.
    /// </summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// Counts one request, now, against the budget of <paramref name="key"/>: <paramref name="limit"/> requests in each
    /// <paramref name="window"/>, the window starting at the first request after the previous one ended.
    /// </summary>
    /// <remarks>
    /// The context must have no pending changes and no open transaction: the count is saved in a transaction of its own,
    /// so it holds whatever the request does next. Nothing the call tracks stays tracked.
    /// </remarks>
    /// <param name="key">The bucket's key, from <see cref="AuthThrottleKeys"/>.</param>
    /// <param name="limit">The requests the budget allows in one window.</param>
    /// <param name="window">How long a window lasts.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="onFirstRefusal">Called once per window, at the first refusal, to add a row of the host's (an audit
    /// event) to the context; it is saved in the same transaction. The count then goes one past the limit, so later
    /// refusals in that window write nothing and a flood adds one row per window, not one per request.</param>
    /// <returns>True when the request is within the budget and was counted.</returns>
    /// <exception cref="AuthThrottleUnavailableException">The database could not be read or written.</exception>
    public async Task<bool> ConsumeAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken,
        Action<DbContext>? onFirstRefusal = null)
    {
        Check(key, limit, window);

        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("The throttle saves its count on its own: call it on a context with no pending changes.");

        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("The throttle saves its count in a transaction of its own: call it outside a transaction.");

        var tracked = AuthDatabase.Tracked(db);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Serialise creation as well as increments, across instances.
            await AuthDatabase.LockAsync(db, LockPrefix + key, cancellationToken);

            // Read after the lock. A request that waited for it would otherwise have a time before the window that another one
            // started meanwhile, and be refused as if the clock had moved back.
            var now = Clock.GetUtcNow();

            var buckets = db.Set<AuthThrottleBucket>();
            var bucket = await buckets.SingleOrDefaultAsync(x => x.Key == key, cancellationToken);

            if (bucket is null)
            {
                bucket = new()
                {
                    Key = key,
                    WindowStart = now,
                };

                buckets.Add(bucket);
            }

            if (now >= bucket.WindowStart + window)
            {
                bucket.WindowStart = now;
                bucket.Count = 0;
            }

            // A clock that moved back (now before the window's start) refuses until it catches up, rather than
            // starting a second window inside the first.
            var allowed = now >= bucket.WindowStart && bucket.Count < limit;

            if (allowed)
            {
                bucket.Count++;
            }
            else if (onFirstRefusal is not null && bucket.Count == limit)
            {
                bucket.Count++;
                onFirstRefusal(db);
            }

            AuthDatabase.SetRowVersion(db, bucket, nameof(AuthThrottleBucket.RowVersion));

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return allowed;
        }
        catch (Exception e) when (e is DbException or DbUpdateException)
        {
            throw new AuthThrottleUnavailableException("Throttle unavailable.", e);
        }
        finally
        {
            AuthDatabase.DetachNew(db, tracked);
        }
    }

    /// <summary>
    /// Whether the budget of <paramref name="key"/> is used up in the current window. It counts nothing, so a caller
    /// can check a failure budget before it tries and count only a failure.
    /// </summary>
    /// <exception cref="AuthThrottleUnavailableException">The database could not be read.</exception>
    public async Task<bool> ExhaustedAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        Check(key, limit, window);

        var now = Clock.GetUtcNow();

        try
        {
            var bucket = await db.Set<AuthThrottleBucket>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Key == key, cancellationToken);

            return bucket is not null
                && now >= bucket.WindowStart
                && now < bucket.WindowStart + window
                && bucket.Count >= limit;
        }
        catch (DbException e)
        {
            throw new AuthThrottleUnavailableException("Throttle unavailable.", e);
        }
    }

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> buckets whose window started before <paramref name="cutoff"/>, oldest
    /// first, and returns how many it deleted. A bucket whose window a request restarted meanwhile is kept. Pass a
    /// cutoff older than the longest window in use.
    /// </summary>
    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken, int batchSize = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var buckets = db.Set<AuthThrottleBucket>();

        var old = await buckets
            .Where(x => x.WindowStart < cutoff)
            .OrderBy(x => x.WindowStart)
            .Select(x => x.Key)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (old.Count == 0)
            return 0;

        return await buckets
            .Where(x => old.Contains(x.Key) && x.WindowStart < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static void Check(string key, int limit, TimeSpan window)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        if (key.Length > MaxKeyLength)
            throw new ArgumentException($"A throttle key has at most {MaxKeyLength} characters; make it with {nameof(AuthThrottleKeys)}.", nameof(key));

        if (window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), "The window must be longer than zero.");
    }
}
