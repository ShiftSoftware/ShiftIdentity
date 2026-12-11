using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ShiftSoftware.ShiftEntity.Core.Phones;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class IdentifierTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AuthIdentifierKeys Keys = new(new PhoneNumberService(Options.Create(new PhoneNumberOptions
    {
        DefaultRegion = "IQ",
    })));

    private readonly SqliteConnection connection = new("DataSource=:memory:");

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Accounts.AddRange(
            new Account { ID = 1 },
            new Account { ID = 2 });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private IdentifierDb NewDb() => new(new DbContextOptionsBuilder<IdentifierDb>().UseSqlite(connection).Options);

    // Sets identifiers in one transaction of their own and saves them.
    private async Task<AuthIdentifierSetResult[]> Set(params (long Account, AuthIdentifierKind Kind, string Value, bool Verified)[] items)
    {
        await using var db = NewDb();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var identifiers = new AuthIdentifiers(db, Keys);
        var results = new List<AuthIdentifierSetResult>();

        foreach (var item in items)
            results.Add(await identifiers.SetAsync(item.Account, item.Kind, item.Value, item.Verified, Ct));

        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        return [.. results];
    }

    [Fact]
    public void A_username_or_an_email_is_trimmed_and_upper_cased_and_a_phone_goes_through_the_phone_service()
    {
        Assert.Equal("ALICE", Keys.Normalize(AuthIdentifierKind.Username, "  alice "));
        Assert.Equal("ALICE@EXAMPLE.COM", Keys.Normalize(AuthIdentifierKind.Email, "Alice@Example.com"));

        var international = Keys.Normalize(AuthIdentifierKind.Phone, "+964 750 123 4567");

        Assert.NotNull(international);
        Assert.Equal(international, Keys.Normalize(AuthIdentifierKind.Phone, "07501234567"));
        Assert.Equal(international, Keys.Normalize(AuthIdentifierKind.Phone, "+9647501234567"));

        Assert.Null(Keys.Normalize(AuthIdentifierKind.Username, "   "));
        Assert.Null(Keys.Normalize(AuthIdentifierKind.Email, null));
        Assert.Null(Keys.Normalize(AuthIdentifierKind.Email, new string('a', 256)));
        Assert.Null(Keys.Normalize(AuthIdentifierKind.Phone, "not a number"));
    }

    [Fact]
    public void A_phone_without_the_phone_service_is_refused()
    {
        var keys = new AuthIdentifierKeys();

        Assert.Equal("ALICE", keys.Normalize(AuthIdentifierKind.Username, "alice"));
        Assert.Throws<InvalidOperationException>(() => keys.Normalize(AuthIdentifierKind.Phone, "+964 750 123 4567"));
    }

    [Fact]
    public async Task An_identifier_is_found_by_its_kind_and_any_spelling_of_its_key()
    {
        var results = await Set(
            (1, AuthIdentifierKind.Username, "alice", true),
            (1, AuthIdentifierKind.Email, "alice@example.com", false),
            (1, AuthIdentifierKind.Phone, "07501234567", true));

        Assert.All(results, x => Assert.Equal(AuthIdentifierSetResult.Set, x));

        await using var db = NewDb();

        var identifiers = new AuthIdentifiers(db, Keys);

        Assert.Equal(new AuthIdentifierMatch(1, AuthIdentifierKind.Username, true), await identifiers.FindAsync(AuthIdentifierKind.Username, " ALICE", Ct));
        Assert.Equal(new AuthIdentifierMatch(1, AuthIdentifierKind.Email, false), await identifiers.FindAsync(AuthIdentifierKind.Email, "Alice@Example.com", Ct));
        Assert.Equal(new AuthIdentifierMatch(1, AuthIdentifierKind.Phone, true), await identifiers.FindAsync(AuthIdentifierKind.Phone, "+964 750 123 4567", Ct));

        // The kind is part of the question: a username is not found as an email.
        Assert.Null(await identifiers.FindAsync(AuthIdentifierKind.Email, "alice", Ct));
        Assert.Null(await identifiers.FindAsync(AuthIdentifierKind.Username, "bob", Ct));
        Assert.Null(await identifiers.FindAsync(AuthIdentifierKind.Phone, "not a number", Ct));
    }

    [Fact]
    public async Task A_key_belongs_to_one_account_across_every_kind_and_an_account_may_have_several_phones()
    {
        await Set(
            (1, AuthIdentifierKind.Email, "shared@example.com", true),
            (1, AuthIdentifierKind.Phone, "07501234567", true),
            (1, AuthIdentifierKind.Phone, "07701234567", false));

        var results = await Set(
            (2, AuthIdentifierKind.Email, "SHARED@example.com", false),
            (2, AuthIdentifierKind.Username, "shared@example.com", true),
            (1, AuthIdentifierKind.Username, "shared@example.com", true),
            (2, AuthIdentifierKind.Phone, "+9647501234567", false),
            (2, AuthIdentifierKind.Phone, "123", false));

        Assert.Equal(
            [
                AuthIdentifierSetResult.InUse,
                AuthIdentifierSetResult.InUse,
                AuthIdentifierSetResult.InUse,
                AuthIdentifierSetResult.InUse,
                AuthIdentifierSetResult.Invalid,
            ],
            results);

        await using var db = NewDb();

        var identifiers = new AuthIdentifiers(db, Keys);
        var listed = await identifiers.ListAsync(1, Ct);

        Assert.Equal(3, listed.Count);
        Assert.Equal(2, listed.Count(x => x.Kind == AuthIdentifierKind.Phone));
        Assert.Empty(await identifiers.ListAsync(2, Ct));
    }

    [Fact]
    public async Task The_in_use_check_sees_other_accounts_under_any_kind_and_refuses_a_value_that_is_no_identifier()
    {
        await Set((1, AuthIdentifierKind.Email, "alice@example.com", true));

        await using var db = NewDb();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var identifiers = new AuthIdentifiers(db, Keys);

        Assert.True(await identifiers.InUseAsync(AuthIdentifierKind.Email, " ALICE@example.com", 2, Ct));
        Assert.True(await identifiers.InUseAsync(AuthIdentifierKind.Username, "alice@example.com", 2, Ct));
        Assert.False(await identifiers.InUseAsync(AuthIdentifierKind.Email, "alice@example.com", 1, Ct));
        Assert.False(await identifiers.InUseAsync(AuthIdentifierKind.Email, "bob@example.com", 2, Ct));
        Assert.True(await identifiers.InUseAsync(AuthIdentifierKind.Phone, "123", 2, Ct));
    }

    [Fact]
    public async Task Checking_and_setting_need_the_hosts_transaction()
    {
        await using var db = NewDb();

        var identifiers = new AuthIdentifiers(db, Keys);

        await Assert.ThrowsAsync<InvalidOperationException>(() => identifiers.InUseAsync(AuthIdentifierKind.Username, "alice", 1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => identifiers.SetAsync(1, AuthIdentifierKind.Username, "alice", true, Ct));
    }

    [Fact]
    public async Task Verifying_and_removing_change_only_the_accounts_own_identifier()
    {
        await Set(
            (1, AuthIdentifierKind.Email, "alice@example.com", false),
            (2, AuthIdentifierKind.Email, "bob@example.com", false));

        await using (var db = NewDb())
        {
            var identifiers = new AuthIdentifiers(db, Keys);

            Assert.False(await identifiers.VerifyAsync(2, AuthIdentifierKind.Email, "alice@example.com", Ct));
            Assert.False(await identifiers.VerifyAsync(1, AuthIdentifierKind.Username, "alice@example.com", Ct));
            Assert.True(await identifiers.VerifyAsync(1, AuthIdentifierKind.Email, "ALICE@example.com", Ct));

            Assert.False(await identifiers.RemoveAsync(1, AuthIdentifierKind.Email, "bob@example.com", Ct));
            Assert.True(await identifiers.RemoveAsync(2, AuthIdentifierKind.Email, "bob@example.com", Ct));

            await db.SaveChangesAsync(Ct);
        }

        await using (var db = NewDb())
        {
            var identifiers = new AuthIdentifiers(db, Keys);

            Assert.True((await identifiers.FindAsync(AuthIdentifierKind.Email, "alice@example.com", Ct))!.Verified);
            Assert.Null(await identifiers.FindAsync(AuthIdentifierKind.Email, "bob@example.com", Ct));
        }

        // A removed key is free for another account.
        Assert.Equal([AuthIdentifierSetResult.Set], await Set((1, AuthIdentifierKind.Email, "bob@example.com", false)));
    }

    [Fact]
    public async Task Setting_an_identifier_again_sets_whether_it_is_verified()
    {
        await Set((1, AuthIdentifierKind.Phone, "07501234567", false));
        await Set((1, AuthIdentifierKind.Phone, "+964 750 123 4567", true));

        await using var db = NewDb();

        var row = await db.Set<AuthIdentifier>().SingleAsync(Ct);

        Assert.True(row.Verified);
        Assert.NotEmpty(row.RowVersion);
    }

    [Fact]
    public async Task The_unique_key_refuses_a_second_account_that_did_not_ask_first()
    {
        await Set((1, AuthIdentifierKind.Username, "alice", true));

        await using var db = NewDb();

        // A writer that skipped the check, or lost a race the lock did not cover.
        db.Add(new AuthIdentifier
        {
            AccountID = 2,
            Kind = AuthIdentifierKind.Email,
            Key = "ALICE",
            Verified = true,
            RowVersion = [1],
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public void On_SQL_Server_the_table_has_a_database_row_version_the_check_and_one_key_across_kinds()
    {
        using var db = new SqlServerIdentifierDb();

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [Auth].[AuthIdentifiers]", script);
        Assert.Contains("[Key] nvarchar(255) NOT NULL", script);
        Assert.Contains("[Kind] int NOT NULL", script);
        Assert.Contains("[RowVersion] rowversion NOT NULL", script);
        Assert.Contains("CONSTRAINT [CK_AuthIdentifiers_Identifier] CHECK ([Kind] IN (1, 2, 3) AND LEN([Key]) > 0)", script);
        Assert.Contains("ON DELETE CASCADE", script);
        Assert.Contains("CREATE UNIQUE INDEX [IX_AuthIdentifiers_Key] ON [Auth].[AuthIdentifiers] ([Key])", script);
        Assert.Contains("CREATE INDEX [IX_AuthIdentifiers_AccountID] ON [Auth].[AuthIdentifiers] ([AccountID])", script);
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

            var table = new AuthIdentifierTable
            {
                ForSqlServer = false,
            };

            modelBuilder.ConfigureAuthIdentifiers<Account>(table);
            modelBuilder.ConfigureAuthIdentifiers<Account>(table); // a second call changes nothing
        }
    }

    private sealed class SqlServerIdentifierDb : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>();

            modelBuilder.ConfigureAuthIdentifiers<Account>(new AuthIdentifierTable
            {
                Schema = "Auth",
            });
        }
    }
}
