using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The package's identifier table on SQL Server, in a database of its own: the lock that holds a key until the transaction
/// that checked or set it ends, so a second account asking at the same time waits and then sees it taken, and the
/// database row version.
/// </summary>
[Trait("Category", "Sql")]
public sealed class IdentifierSqlTests : IAsyncLifetime
{
    private readonly string name = "ShiftIdentityAuthTests_" + Guid.NewGuid().ToString("N");
    private string serverConnectionString = "";
    private string connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // The same rule as the identity's SQL fixture: a local disposable server only, never an existing database.
        var configured = Environment.GetEnvironmentVariable("SHIFT_IDENTITY_TEST_SQL");
        var builder = new SqlConnectionStringBuilder(configured ??
            @"Server=.\SQLEXPRESS;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5");

        if (!Regex.IsMatch(builder.DataSource, @"^(?:\.\\SQLEXPRESS|localhost(?:,\d+)?|127\.0\.0\.1(?:,\d+)?)$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Identity SQL tests require a local disposable SQL Server.");

        builder.InitialCatalog = "master";
        serverConnectionString = builder.ConnectionString;

        builder.InitialCatalog = name;
        connectionString = builder.ConnectionString;

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Accounts.AddRange(
            new Account { ID = 1 },
            new Account { ID = 2 });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();

        await using var server = new SqlConnection(serverConnectionString);
        await server.OpenAsync();

        await using var drop = server.CreateCommand();
        drop.CommandText = $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
        await drop.ExecuteNonQueryAsync();
    }

    private IdentifierDb NewDb() => new(new DbContextOptionsBuilder<IdentifierDb>().UseSqlServer(connectionString).Options);

    [Fact]
    public async Task A_check_waits_for_the_transaction_setting_the_key_and_then_sees_it_taken()
    {
        await using var setting = NewDb();
        await using var settingTransaction = await setting.Database.BeginTransactionAsync(Ct);

        Assert.Equal(
            AuthIdentifierSetResult.Set,
            await new AuthIdentifiers(setting).SetAsync(1, AuthIdentifierKind.Email, "alice@example.com", false, Ct));

        await using var checking = NewDb();
        await using var checkingTransaction = await checking.Database.BeginTransactionAsync(Ct);

        var check = new AuthIdentifiers(checking).InUseAsync(AuthIdentifierKind.Username, " ALICE@example.com", 2, Ct);

        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        Assert.False(check.IsCompleted);

        await setting.SaveChangesAsync(Ct);
        await settingTransaction.CommitAsync(Ct);

        Assert.True(await check);
    }

    [Fact]
    public async Task Two_accounts_setting_one_key_at_once_leave_it_with_the_first()
    {
        await using var first = NewDb();
        await using var firstTransaction = await first.Database.BeginTransactionAsync(Ct);

        Assert.Equal(
            AuthIdentifierSetResult.Set,
            await new AuthIdentifiers(first).SetAsync(1, AuthIdentifierKind.Username, "alice", true, Ct));

        await using var second = NewDb();
        await using var secondTransaction = await second.Database.BeginTransactionAsync(Ct);

        var racing = new AuthIdentifiers(second).SetAsync(2, AuthIdentifierKind.Username, "Alice", true, Ct);

        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        Assert.False(racing.IsCompleted);

        await first.SaveChangesAsync(Ct);
        await firstTransaction.CommitAsync(Ct);

        Assert.Equal(AuthIdentifierSetResult.InUse, await racing);

        await using var check = NewDb();

        var row = await check.Set<AuthIdentifier>().SingleAsync(Ct);

        Assert.Equal(1, row.AccountID);
        Assert.Equal(8, row.RowVersion.Length);
    }

    public sealed class Account : IAuthAccount
    {
        public long ID { get; set; }

        public bool CanSignIn => true;
    }

    private sealed class IdentifierDb(DbContextOptions<IdentifierDb> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();

            modelBuilder.ConfigureAuthIdentifiers<Account>();
        }
    }
}
