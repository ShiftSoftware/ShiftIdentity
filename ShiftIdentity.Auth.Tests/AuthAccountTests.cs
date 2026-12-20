using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using System.Diagnostics;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The account base class with its columns, the package's own security-state table, and the password check of an account
/// that has no password.
/// </summary>
public sealed class AuthAccountTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Buyers.Add(new() { Phone = "+15550100" });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private BuyerDb NewDb() => new(new DbContextOptionsBuilder<BuyerDb>().UseSqlite(connection).Options);

    [Fact]
    public void The_columns_have_lengths_and_whether_it_may_sign_in_is_not_one()
    {
        using var db = NewDb();

        var entity = db.Model.FindEntityType(typeof(Buyer))!;

        Assert.Equal(
            (32, 256, 64, 128),
            (entity.FindProperty("Phone")!.GetMaxLength(),
             entity.FindProperty("Email")!.GetMaxLength(),
             entity.FindProperty("PasswordHash")!.GetMaxLength(),
             entity.FindProperty("Salt")!.GetMaxLength()));

        Assert.Null(entity.FindProperty("CanSignIn"));
    }

    [Fact]
    public void A_deleted_account_may_not_sign_in()
    {
        Assert.True(new Buyer().CanSignIn);
        Assert.False(new Buyer { IsDeleted = true }.CanSignIn);
    }

    [Fact]
    public async Task An_account_without_a_state_reads_as_a_new_one_and_its_first_lock_makes_the_row()
    {
        await using (var db = NewDb())
        {
            var security = new AuthAccountSecurity(db);

            Assert.Equal((1L, 0L, 0), Values(await security.ReadAsync(1, Ct)));
            Assert.Empty(db.ChangeTracker.Entries());

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var state = await security.LockAsync(1, Ct);

            state.SecurityVersion = 3;
            state.FailedProofs = 2;

            await security.SaveAsync(state, Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var other = NewDb();

        Assert.Equal((1L, 3L, 2), Values(await new AuthAccountSecurity(other).ReadAsync(1, Ct)));
    }

    [Fact]
    public async Task A_lock_outside_a_transaction_is_refused()
    {
        await using var db = NewDb();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new AuthAccountSecurity(db).LockAsync(1, Ct));
    }

    [Fact]
    public async Task A_lock_returns_the_row_as_it_is_now_not_as_the_context_loaded_it()
    {
        await ChangeAsync(x => x.FailedProofs = 1);

        await using var db = NewDb();

        _ = await db.Set<AuthSecurityState>().SingleAsync(Ct);

        await ChangeAsync(x => x.FailedProofs = 2);

        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        Assert.Equal(2, (await new AuthAccountSecurity(db).LockAsync(1, Ct)).FailedProofs);
    }

    [Fact]
    public async Task The_later_of_two_saves_fails_where_the_database_has_no_lock()
    {
        await ChangeAsync(x => x.FailedProofs = 1);

        await using var late = NewDb();

        var stale = await late.Set<AuthSecurityState>().SingleAsync(Ct);

        await ChangeAsync(x => x.FailedProofs = 2);

        stale.FailedProofs = 0;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new AuthAccountSecurity(late).SaveAsync(stale, Ct));
    }

    [Fact]
    public async Task The_state_goes_with_its_account()
    {
        await ChangeAsync(x => x.FailedProofs = 1);

        await using var db = NewDb();

        await db.Buyers.ExecuteDeleteAsync(Ct);

        Assert.Equal(0, await db.Set<AuthSecurityState>().CountAsync(Ct));
    }

    [Fact]
    public void A_context_without_the_table_is_refused_with_the_call_it_needs()
    {
        using var db = new EmptyDb(new DbContextOptionsBuilder<EmptyDb>().UseSqlite(connection).Options);

        var error = Assert.Throws<InvalidOperationException>(() => new AuthAccountSecurity(db));

        Assert.Contains("ConfigureAuthSecurityStates", error.Message);
    }

    [Fact]
    public void An_account_without_a_password_is_a_wrong_password_with_the_work_of_one()
    {
        using var db = NewDb();

        var signIn = new AuthPasswordSignIn(new AuthIdentifiers(db, new()), new AuthProofBudget());
        var hashed = AuthPasswordHash.Create("a long and correct password");
        var withPassword = new Buyer { PasswordHash = hashed.Hash, Salt = hashed.Salt };

        Assert.False(signIn.Check(new Buyer(), "a long and wrong password").Valid);
        Assert.False(signIn.Check(new Buyer(), "").Valid);

        var wrong = Fastest(() => signIn.Check(withPassword, "a long and wrong password"));
        var without = Fastest(() => signIn.Check(new Buyer(), "a long and wrong password"));
        var noAccount = Fastest(() => AuthPasswordSignIn.CheckNoAccount("a long and wrong password"));

        // Skipping the hash would take a few microseconds against tens of milliseconds.
        Assert.True(without > wrong / 4, $"{without} against {wrong}");
        Assert.True(noAccount > wrong / 4, $"{noAccount} against {wrong}");
    }

    private static TimeSpan Fastest(Action work)
    {
        return Enumerable.Range(0, 3).Min(_ =>
        {
            var start = Stopwatch.GetTimestamp();

            work();

            return Stopwatch.GetElapsedTime(start);
        });
    }

    private static (long, long, int) Values(AuthSecurityState state) => (state.AccountID, state.SecurityVersion, state.FailedProofs);

    private async Task ChangeAsync(Action<AuthSecurityState> change)
    {
        await using var db = NewDb();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var security = new AuthAccountSecurity(db);
        var state = await security.LockAsync(1, Ct);

        change(state);

        await security.SaveAsync(state, Ct);
        await transaction.CommitAsync(Ct);
    }

    public sealed class Buyer : AuthAccount<Buyer>;

    public sealed class BuyerDb(DbContextOptions<BuyerDb> options) : DbContext(options)
    {
        public DbSet<Buyer> Buyers => Set<Buyer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthAccount<Buyer>();
            modelBuilder.ConfigureAuthSecurityStates<Buyer>(new() { ForSqlServer = false });
        }
    }

    public sealed class EmptyDb(DbContextOptions<EmptyDb> options) : DbContext(options);
}
