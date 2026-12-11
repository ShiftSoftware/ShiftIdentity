using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The package's password parts on SQL Server, as a host other than ShiftIdentity uses them, in a database of its own:
/// the account found through the package's identifier table, attempts limited through the throttle table, the password
/// checked outside the host's row lock and decided inside it, and a new password set under the same lock. The counts
/// and versions are read back from the database, and the races run on real connections.
/// </summary>
[Trait("Category", "Sql")]
public sealed class PasswordSqlTests : IAsyncLifetime
{
    private const string Password = "a long and correct password";
    private const string NewPassword = "a brand new long password";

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

        var hashed = AuthPasswordHash.Create(Password);

        db.Accounts.Add(new Account
        {
            ID = 1,
            PasswordHash = hashed.Hash,
            Salt = hashed.Salt,
            SecurityVersion = 1,
        });

        await db.SaveChangesAsync(Ct);

        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var identifiers = new AuthIdentifiers(db);

        await identifiers.SetAsync(1, AuthIdentifierKind.Username, "alice", true, Ct);
        await identifiers.SetAsync(1, AuthIdentifierKind.Email, "alice@example.com", true, Ct);

        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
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

    private PasswordDb NewDb() => new(new DbContextOptionsBuilder<PasswordDb>().UseSqlServer(connectionString).Options);

    private static AuthPasswordSignIn SignIn(PasswordDb db, AuthPasswordSignInOptions? options = null) => new(
        new AuthIdentifiers(db),
        new AuthProofBudget(),
        options,
        new AuthThrottle(db));

    // The host's row lock: held until its transaction ends, so a second writer waits and then reads the first one's row.
    private static Task<Account> LockAsync(PasswordDb db, long id) =>
        db.Accounts
            .FromSql($"SELECT * FROM [Accounts] WITH (UPDLOCK, HOLDLOCK) WHERE [ID] = {id}")
            .SingleAsync(Ct);

    private async Task<Account> ReadAsync()
    {
        await using var db = NewDb();

        return await db.Accounts.AsNoTracking().SingleAsync(Ct);
    }

    [Fact]
    public async Task A_sign_in_by_email_counts_a_wrong_password_in_the_database_and_the_identifier_runs_out_of_attempts()
    {
        var options = new AuthPasswordSignInOptions
        {
            Throttle = new()
            {
                Secret = RandomNumberGenerator.GetBytes(32),
                PerIdentifier = 3,
            },
        };

        await using (var db = NewDb())
        {
            var signIn = SignIn(db, options);

            var start = await signIn.FindAsync(AuthIdentifierKind.Email, " ALICE@example.com ", "10.0.0.1", Ct);

            Assert.Equal(AuthPasswordSignInStatus.Found, start.Status);
            Assert.Equal(1, start.AccountID);

            var check = signIn.Check(await ReadAsync(), "a wrong but long password");

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var account = await LockAsync(db, 1);

            Assert.Equal(AuthPasswordAdmission.WrongPassword, signIn.Admit(check, account, account));

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var counted = await ReadAsync();

        Assert.Equal(1, counted.FailedProofs);
        Assert.NotNull(counted.FailureWindowStart);

        // Each attempt is counted in the throttle table, from any connection, whatever the spelling.
        await using (var db = NewDb())
        {
            var signIn = SignIn(db, options);

            Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Email, "alice@example.com", null, Ct)).Status);
            Assert.Equal(AuthPasswordSignInStatus.Found, (await signIn.FindAsync(AuthIdentifierKind.Email, "Alice@Example.com", null, Ct)).Status);
            Assert.Equal(AuthPasswordSignInStatus.Throttled, (await signIn.FindAsync(AuthIdentifierKind.Email, "alice@example.com", null, Ct)).Status);
        }
    }

    [Fact]
    public async Task A_right_password_is_proven_under_the_lock_and_an_old_hash_is_replaced()
    {
        var legacy = LegacyHash(Password);

        await using (var db = NewDb())
        {
            var stored = await db.Accounts.SingleAsync(Ct);

            stored.PasswordHash = legacy.Hash;
            stored.Salt = legacy.Salt;

            await db.SaveChangesAsync(Ct);
        }

        await using (var db = NewDb())
        {
            var signIn = SignIn(db);

            var start = await signIn.FindAsync(AuthIdentifierKind.Username, "alice", null, Ct);
            var check = signIn.Check(await ReadAsync(), Password);

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var account = await LockAsync(db, start.AccountID!.Value);

            Assert.Equal(AuthPasswordAdmission.Proven, signIn.Admit(check, account, account));
            Assert.True(signIn.Upgrade(check, account));

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var upgraded = await ReadAsync();

        Assert.False(AuthPasswordHash.NeedsUpgrade(upgraded.PasswordHash));
        Assert.True(AuthPasswordHash.Verify(Password, upgraded.Salt, upgraded.PasswordHash));
    }

    [Fact]
    public async Task A_password_set_while_a_sign_in_was_checked_leaves_the_sign_in_stale_and_counts_nothing()
    {
        await using var signingIn = NewDb();

        var signIn = SignIn(signingIn);
        var check = signIn.Check(await ReadAsync(), Password);

        await using (var db = NewDb())
        {
            var passwords = new AuthPasswords();
            var read = await ReadAsync();
            var prepared = passwords.Prepare(read, read, "alice", NewPassword);

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var account = await LockAsync(db, 1);

            Assert.True(passwords.Set(prepared, account, account));

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using (var transaction = await signingIn.Database.BeginTransactionAsync(Ct))
        {
            var account = await LockAsync(signingIn, 1);

            Assert.Equal(AuthPasswordAdmission.Stale, signIn.Admit(check, account, account));

            await signingIn.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var after = await ReadAsync();

        Assert.Equal(0, after.FailedProofs);
        Assert.Equal(2, after.SecurityVersion);
        Assert.True(AuthPasswordHash.Verify(NewPassword, after.Salt, after.PasswordHash));
    }

    [Fact]
    public async Task Two_passwords_set_at_once_from_one_read_leave_the_first_and_refuse_the_second()
    {
        var passwords = new AuthPasswords();
        var read = await ReadAsync();

        var firstPassword = passwords.Prepare(read, read, "alice", NewPassword);
        var secondPassword = passwords.Prepare(read, read, "alice", "another brand new long password");

        await using var first = NewDb();
        await using var firstTransaction = await first.Database.BeginTransactionAsync(Ct);

        var locked = await LockAsync(first, 1);

        Assert.True(passwords.Set(firstPassword, locked, locked));

        await using var second = NewDb();

        async Task<bool> SetSecondAsync()
        {
            await using var transaction = await second.Database.BeginTransactionAsync(Ct);

            var account = await LockAsync(second, 1);
            var set = passwords.Set(secondPassword, account, account);

            await second.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);

            return set;
        }

        var racing = SetSecondAsync();

        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);

        Assert.False(racing.IsCompleted);

        await first.SaveChangesAsync(Ct);
        await firstTransaction.CommitAsync(Ct);

        Assert.False(await racing);

        var after = await ReadAsync();

        Assert.Equal(2, after.SecurityVersion);
        Assert.True(AuthPasswordHash.Verify(NewPassword, after.Salt, after.PasswordHash));
    }

    // The legacy form the package still accepts: HMAC-SHA512 keyed with a 128-byte salt over the UTF-8 password.
    private static AuthHashedPassword LegacyHash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(128);

        return new(HMACSHA512.HashData(salt, System.Text.Encoding.UTF8.GetBytes(password)), salt);
    }

    public sealed class Account : IPasswordAuthAccount, IAuthSecurityState
    {
        public long ID { get; set; }

        public bool CanSignIn => true;

        public byte[] PasswordHash { get; set; } = [];

        public byte[] Salt { get; set; } = [];

        public bool RequireChangePassword { get; set; }

        public long SecurityVersion { get; set; }

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }
    }

    private sealed class PasswordDb(DbContextOptions<PasswordDb> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();

            modelBuilder.ConfigureAuthIdentifiers<Account>();
            modelBuilder.ConfigureAuthThrottle();
        }
    }
}
