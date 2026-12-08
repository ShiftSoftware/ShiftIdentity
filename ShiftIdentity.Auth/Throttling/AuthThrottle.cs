using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>
/// Request budgets in fixed windows, kept in the host's database (<see cref="AuthThrottleModel.ConfigureAuthThrottle"/>)
/// so every instance of the host counts against the same budget.
/// </summary>
public static class AuthThrottle
{
    /// <summary>The longest key a bucket takes: the length of an <see cref="AuthThrottleKeys"/> digest.</summary>
    public const int MaxKeyLength = 64;

    // The lock name stays the one ShiftIdentity used before the throttle moved here, so instances of an older and a
    // newer version running side by side during a deployment still take the same lock for a bucket.
    private const string LockPrefix = "IdentityIngress:";

    /// <summary>
    /// Counts one request against the budget of <paramref name="key"/>: <paramref name="limit"/> requests in each
    /// <paramref name="window"/>, the window starting at the first request after the previous one ended.
    /// </summary>
    /// <param name="db">The host's context. It must have no pending changes and no open transaction: the count is saved in
    /// a transaction of its own, so it holds whatever the request does next. Nothing the call tracks stays tracked.</param>
    /// <param name="key">The bucket's key, from <see cref="AuthThrottleKeys"/>.</param>
    /// <param name="now">The time of the request.</param>
    /// <param name="limit">The requests the budget allows in one window.</param>
    /// <param name="window">How long a window lasts.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="onFirstRefusal">Called once per window, at the first refusal, to add a row of the host's (an audit
    /// event) to <paramref name="db"/>; it is saved in the same transaction. The count then goes one past the limit, so
    /// later refusals in that window write nothing and a flood adds one row per window, not one per request.</param>
    /// <returns>True when the request is within the budget and was counted.</returns>
    /// <exception cref="AuthThrottleUnavailableException">The database could not be read or written.</exception>
    public static async Task<bool> ConsumeAsync(DbContext db, string key, DateTimeOffset now, int limit, TimeSpan window,
        CancellationToken cancellationToken, Action<DbContext>? onFirstRefusal = null)
    {
        Check(db, key, limit, window);

        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("The throttle saves its count on its own: call it on a context with no pending changes.");

        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("The throttle saves its count in a transaction of its own: call it outside a transaction.");

        var tracked = db.ChangeTracker.Entries().Select(x => x.Entity).ToHashSet(ReferenceEqualityComparer.Instance);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Serialise creation as well as increments, across instances. sp_getapplock is SQL Server's; elsewhere the
            // row version refuses a lost update and the primary key a second create.
            if (AuthDatabase.IsSqlServer(db))
                await db.Database.ExecuteSqlAsync(
                    $"DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource={LockPrefix + key}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; IF @r < 0 THROW 51000, 'Throttle lock unavailable.', 1;",
                    cancellationToken);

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

            SetRowVersion(db, bucket);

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
            foreach (var entry in db.ChangeTracker.Entries().Where(x => !tracked.Contains(x.Entity)).ToArray())
                entry.State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Whether the budget of <paramref name="key"/> is used up in the current window. It counts nothing, so a caller
    /// can check a failure budget before it tries and count only a failure.
    /// </summary>
    /// <exception cref="AuthThrottleUnavailableException">The database could not be read.</exception>
    public static async Task<bool> ExhaustedAsync(DbContext db, string key, DateTimeOffset now, int limit, TimeSpan window,
        CancellationToken cancellationToken)
    {
        Check(db, key, limit, window);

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
    public static async Task<int> DeleteOlderThanAsync(DbContext db, DateTimeOffset cutoff, CancellationToken cancellationToken, int batchSize = 100)
    {
        ArgumentNullException.ThrowIfNull(db);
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

    private static void Check(DbContext db, string key, int limit, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        if (key.Length > MaxKeyLength)
            throw new ArgumentException($"A throttle key has at most {MaxKeyLength} characters; make it with {nameof(AuthThrottleKeys)}.", nameof(key));

        if (window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), "The window must be longer than zero.");
    }

    // Off SQL Server the row version is not generated by the database (ConfigureAuthThrottle, or the host's own
    // adaptation of the model): a new value on every write is what lets a concurrent writer's save fail.
    private static void SetRowVersion(DbContext db, AuthThrottleBucket bucket)
    {
        var entry = db.Entry(bucket);
        var property = entry.Metadata.FindProperty(nameof(AuthThrottleBucket.RowVersion));

        if (property is { ValueGenerated: ValueGenerated.Never } && entry.State is EntityState.Added or EntityState.Modified)
            bucket.RowVersion = RandomNumberGenerator.GetBytes(8);
    }
}
