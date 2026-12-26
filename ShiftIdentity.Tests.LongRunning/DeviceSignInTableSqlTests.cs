using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The package's table of device sign-ins on SQL Server, in a database of its own: its indexes and its check, and the lock that
/// serialises two changes of one row on separate connections. ShiftIdentity's own table is in
/// <see cref="DeviceAuthorizationSqlTests"/>.
/// </summary>
[Trait("Category", "Sql")]
public sealed class DeviceSignInTableSqlTests : IAsyncLifetime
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

    [Fact]
    public async Task A_code_is_unique_while_a_row_has_it_and_rows_without_one_are_many()
    {
        await using var db = NewDb();

        var rows = new AuthDeviceSignIns(db);
        var first = New(1);

        Assert.True(await rows.AddAsync(first, Ct));
        Assert.False(await rows.AddAsync(New(1), Ct));
        Assert.True(await rows.AddAsync(New(2), Ct));

        // Two that ended have no code left, and theirs are free again.
        foreach (var row in await db.Set<AuthDeviceSignIn>().AsNoTracking().ToListAsync(Ct))
        {
            await rows.ChangeAsync(
                row.ID,
                x => (x!.State, x.DeviceCodeDigest, x.UserCodeDigest) = (AuthDeviceSignInState.Expired, null, null),
                Ct);
        }

        Assert.True(await rows.AddAsync(New(1), Ct));
        Assert.Equal(8, (await rows.ReadAsync(first.ID, Ct))!.RowVersion.Length);
        Assert.Equal(3, await AuthDeviceSignIns.DeleteExpiredAsync(db, DateTimeOffset.UtcNow.AddHours(1), Ct));
    }

    [Fact]
    public async Task Two_changes_of_one_row_at_once_come_one_after_the_other()
    {
        var row = New(1);

        await using (var db = NewDb())
            await new AuthDeviceSignIns(db).AddAsync(row, Ct);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var db = NewDb();

            await new AuthDeviceSignIns(db).ChangeAsync(row.ID, x => x!.Interval++, Ct);
        }));

        await using var after = NewDb();

        Assert.Equal(5 + 8, (await new AuthDeviceSignIns(after).ReadAsync(row.ID, Ct))!.Interval);
    }

    [Fact]
    public async Task An_approved_row_has_its_account_and_goes_with_it()
    {
        await using var db = NewDb();

        var rows = new AuthDeviceSignIns(db);
        var row = New(1);

        await rows.AddAsync(row, Ct);

        db.Add(new Account { ID = 7 });

        await db.SaveChangesAsync(Ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => rows.ChangeAsync(row.ID, x => x!.State = AuthDeviceSignInState.Approved, Ct));
        await Assert.ThrowsAsync<DbUpdateException>(() => rows.ChangeAsync(row.ID, x => x!.State = AuthDeviceSignInState.Consumed, Ct));

        await rows.ChangeAsync(
            row.ID,
            x => (x!.State, x.AccountID, x.SecurityVersion, x.FactorGeneration, x.AuthenticatedAt) =
                (AuthDeviceSignInState.Approved, 7, 0, 0, DateTimeOffset.UtcNow),
            Ct);

        await db.Accounts.ExecuteDeleteAsync(Ct);

        Assert.Null(await rows.ReadAsync(row.ID, Ct));
    }

    private AccountDb NewDb() => new(new DbContextOptionsBuilder<AccountDb>().UseSqlServer(connectionString).Options);

    private static AuthDeviceSignIn New(byte code) => new()
    {
        ID = Guid.NewGuid(),
        DeviceCodeDigest = new byte[32],
        UserCodeDigest = [.. Enumerable.Repeat(code, 32)],
        ClientID = "screen",
        State = AuthDeviceSignInState.Pending,
        CreatedAt = DateTimeOffset.UtcNow,
        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
        Interval = 5,
    };

    private sealed class Account : IAuthAccount
    {
        public long ID { get; set; }

        public bool CanSignIn => true;
    }

    private sealed class AccountDb(DbContextOptions<AccountDb> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();

            modelBuilder.ConfigureAuthDeviceSignIns<Account>();
        }
    }
}
