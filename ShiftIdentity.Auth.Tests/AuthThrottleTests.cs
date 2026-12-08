using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class AuthThrottleTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestClock clock = new(Now);

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private ThrottleDb NewDb() => new(new DbContextOptionsBuilder<ThrottleDb>().UseSqlite(connection).Options);

    // Each call sets the clock to the time the test names, then counts a request at that time.
    private async Task<bool> Consume(string key, DateTimeOffset now, int limit = 2, Action<DbContext>? onFirstRefusal = null)
    {
        clock.Now = now;

        await using var db = NewDb();

        return await Throttle(db).ConsumeAsync(key, limit, Window, Ct, onFirstRefusal);
    }

    private async Task<bool> Exhausted(string key, DateTimeOffset now)
    {
        clock.Now = now;

        await using var db = NewDb();

        return await Throttle(db).ExhaustedAsync(key, 2, Window, Ct);
    }

    private AuthThrottle Throttle(DbContext db) => new(db)
    {
        Clock = clock,
    };

    private async Task<AuthThrottleBucket?> Bucket(string key)
    {
        await using var db = NewDb();
        return await db.Set<AuthThrottleBucket>().AsNoTracking().SingleOrDefaultAsync(x => x.Key == key, Ct);
    }

    private async Task<int> Audits()
    {
        await using var db = NewDb();
        return await db.Set<RefusalAudit>().CountAsync(Ct);
    }

    private static void Audit(DbContext db) => db.Add(new RefusalAudit());

    [Fact]
    public async Task It_counts_up_to_the_limit_and_then_refuses_each_key_on_its_own()
    {
        Assert.True(await Consume("a", Now));
        Assert.True(await Consume("a", Now.AddMinutes(1)));
        Assert.False(await Consume("a", Now.AddMinutes(2)));
        Assert.True(await Consume("b", Now.AddMinutes(2)));
        Assert.Equal(2, (await Bucket("a"))!.Count);
    }

    [Fact]
    public async Task The_window_starts_again_once_it_has_passed()
    {
        Assert.True(await Consume("a", Now));
        Assert.True(await Consume("a", Now));
        Assert.False(await Consume("a", Now + Window - TimeSpan.FromTicks(1)));
        Assert.True(await Consume("a", Now + Window));
        var bucket = await Bucket("a");
        Assert.Equal(Now + Window, bucket!.WindowStart);
        Assert.Equal(1, bucket.Count);
    }

    [Fact]
    public async Task A_clock_that_moved_back_is_refused_rather_than_opening_a_second_window()
    {
        Assert.True(await Consume("a", Now));
        Assert.False(await Consume("a", Now.AddSeconds(-1)));
        Assert.Equal(1, (await Bucket("a"))!.Count);
    }

    [Fact]
    public async Task The_first_refusal_of_a_window_is_recorded_once_and_later_ones_write_nothing()
    {
        Assert.True(await Consume("a", Now, onFirstRefusal: Audit));
        Assert.True(await Consume("a", Now, onFirstRefusal: Audit));
        Assert.False(await Consume("a", Now, onFirstRefusal: Audit));
        Assert.False(await Consume("a", Now, onFirstRefusal: Audit));
        Assert.False(await Consume("a", Now, onFirstRefusal: Audit));
        Assert.Equal(1, await Audits());
        Assert.Equal(3, (await Bucket("a"))!.Count);

        Assert.True(await Consume("a", Now + Window, onFirstRefusal: Audit));
        Assert.True(await Consume("a", Now + Window, onFirstRefusal: Audit));
        Assert.False(await Consume("a", Now + Window, onFirstRefusal: Audit));
        Assert.Equal(2, await Audits());
    }

    [Fact]
    public async Task A_refusal_without_a_callback_leaves_the_count_at_the_limit()
    {
        Assert.True(await Consume("a", Now));
        Assert.True(await Consume("a", Now));
        Assert.False(await Consume("a", Now));
        Assert.Equal(2, (await Bucket("a"))!.Count);
        Assert.Equal(0, await Audits());
    }

    [Fact]
    public async Task Exhausted_reads_the_budget_without_counting()
    {
        Assert.False(await Exhausted("a", Now));
        Assert.True(await Consume("a", Now));
        Assert.False(await Exhausted("a", Now));
        Assert.True(await Consume("a", Now));
        Assert.True(await Exhausted("a", Now));
        Assert.False(await Exhausted("a", Now + Window));
        Assert.Equal(2, (await Bucket("a"))!.Count);
    }

    [Fact]
    public async Task Cleanup_deletes_old_windows_in_batches_and_keeps_current_ones()
    {
        await using (var seed = NewDb())
        {
            for (var i = 0; i < 5; i++)
            {
                seed.Add(new AuthThrottleBucket
                {
                    Key = "old-" + i,
                    WindowStart = Now.AddHours(-25 - i),
                    RowVersion = [1],
                });
            }

            seed.Add(new AuthThrottleBucket
            {
                Key = "current",
                WindowStart = Now,
                RowVersion = [1],
            });

            await seed.SaveChangesAsync(Ct);
        }

        await using var db = NewDb();
        var throttle = new AuthThrottle(db);
        Assert.Equal(3, await throttle.DeleteOlderThanAsync(Now.AddHours(-24), Ct, batchSize: 3));
        Assert.Equal(new[] { "current", "old-0", "old-1" }, await db.Set<AuthThrottleBucket>().Select(x => x.Key).OrderBy(x => x).ToArrayAsync(Ct));
        Assert.Equal(2, await throttle.DeleteOlderThanAsync(Now.AddHours(-24), Ct));
        Assert.Equal(0, await throttle.DeleteOlderThanAsync(Now.AddHours(-24), Ct));
        Assert.Equal("current", (await db.Set<AuthThrottleBucket>().SingleAsync(Ct)).Key);
    }

    [Fact]
    public async Task Every_write_gives_the_row_a_new_version_off_SQL_Server()
    {
        Assert.True(await Consume("a", Now));
        var first = (await Bucket("a"))!.RowVersion;
        Assert.True(await Consume("a", Now));
        var second = (await Bucket("a"))!.RowVersion;
        Assert.NotEmpty(first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_stale_row_version_makes_the_throttle_unavailable_rather_than_losing_a_count()
    {
        Assert.True(await Consume("a", Now, limit: 5));
        // The row changes under a reader that has already loaded it: its save must fail.
        var interceptor = new ChangeRowOnSave(connection);
        await using var racing = new ThrottleDb(new DbContextOptionsBuilder<ThrottleDb>().UseSqlite(connection).AddInterceptors(interceptor).Options);
        var e = await Assert.ThrowsAsync<AuthThrottleUnavailableException>(() => Throttle(racing).ConsumeAsync("a", 5, Window, Ct));
        Assert.IsType<DbUpdateConcurrencyException>(e.InnerException);
        Assert.Empty(racing.ChangeTracker.Entries());
    }

    [Fact]
    public async Task It_refuses_a_key_too_long_a_context_with_pending_changes_and_an_open_transaction()
    {
        await using var db = NewDb();
        var throttle = Throttle(db);
        await Assert.ThrowsAsync<ArgumentException>(() => throttle.ConsumeAsync(new string('k', 65), 2, Window, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => throttle.ExhaustedAsync("", 2, Window, Ct));

        db.Add(new RefusalAudit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => throttle.ConsumeAsync("a", 2, Window, Ct));
        db.ChangeTracker.Clear();

        await using (await db.Database.BeginTransactionAsync(Ct))
            await Assert.ThrowsAsync<InvalidOperationException>(() => throttle.ConsumeAsync("a", 2, Window, Ct));
        Assert.Null(await Bucket("a"));
    }

    [Fact]
    public async Task It_leaves_nothing_tracked_and_the_hosts_own_tracked_rows_alone()
    {
        await using (var seed = NewDb()) { seed.Add(new RefusalAudit()); await seed.SaveChangesAsync(Ct); }
        await using var db = NewDb();
        var own = await db.Set<RefusalAudit>().SingleAsync(Ct);

        var throttle = Throttle(db);
        Assert.True(await throttle.ConsumeAsync("a", 1, Window, Ct, Audit));
        Assert.False(await throttle.ConsumeAsync("a", 1, Window, Ct, Audit));

        var entry = Assert.Single(db.ChangeTracker.Entries());
        Assert.Same(own, entry.Entity);
        Assert.Equal(EntityState.Unchanged, entry.State);
        Assert.Equal(2, await Audits());
    }

    [Fact]
    public void A_key_is_the_digest_ShiftIdentity_has_always_written()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var before = Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes("link:" + "203.0.113.7")));

        var key = AuthThrottleKeys.For(secret, "link", "203.0.113.7");

        Assert.Equal(before, key);
        Assert.Equal(AuthThrottle.MaxKeyLength, key.Length);
        Assert.NotEqual(key, AuthThrottleKeys.For(secret, "delivery", "203.0.113.7"));
        Assert.NotEqual(key, AuthThrottleKeys.For(RandomNumberGenerator.GetBytes(32), "link", "203.0.113.7"));
        Assert.Throws<ArgumentException>(() => AuthThrottleKeys.For([], "link", "x"));
    }

    [Fact]
    public void On_SQL_Server_the_table_is_the_one_ShiftIdentity_has_always_had()
    {
        using var db = new SqlServerThrottleDb();
        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [ShiftIdentity].[AuthThrottleBuckets]", script);
        Assert.Contains("[Key] nvarchar(64) NOT NULL", script);
        Assert.Contains("[WindowStart] datetimeoffset NOT NULL", script);
        Assert.Contains("[Count] int NOT NULL", script);
        Assert.Contains("[RowVersion] rowversion NOT NULL", script);
        Assert.Contains("CONSTRAINT [PK_AuthThrottleBuckets] PRIMARY KEY ([Key])", script);
        Assert.Contains("CONSTRAINT [CK_AuthThrottleBucket] CHECK ([Count] >= 0)", script);
        Assert.Contains("CREATE INDEX [IX_AuthThrottleBuckets_WindowStart] ON [ShiftIdentity].[AuthThrottleBuckets] ([WindowStart])", script);
    }

    public sealed class RefusalAudit
    {
        public int ID { get; set; }
    }

    private sealed class ThrottleDb(DbContextOptions<ThrottleDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
            modelBuilder.ConfigureAuthThrottle(forSqlServer: false); // a second call changes nothing
            modelBuilder.Entity<RefusalAudit>();
        }
    }

    private sealed class SqlServerThrottleDb : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ConfigureAuthThrottle("AuthThrottleBuckets", "ShiftIdentity");
    }

    // Writes the bucket's row from another connection just before the throttle's own save, as a second instance would.
    private sealed class ChangeRowOnSave(SqliteConnection connection) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(eventData.Context!.Database.CurrentTransaction!);
            command.CommandText = "UPDATE AuthThrottleBuckets SET RowVersion = X'0102030405060708'";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }
}
