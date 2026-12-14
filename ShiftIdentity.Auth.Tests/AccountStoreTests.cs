using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The default account store: it makes, finds, adds and saves the host's own account entity in the host's context, and
/// nothing more.
/// </summary>
public sealed class AccountStoreTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    [Fact]
    public async Task Adds_a_new_account_and_finds_it_by_its_id()
    {
        await using (var db = NewDb())
        {
            var store = new AuthAccountStore<Customer>(db);
            var customer = store.New();

            customer.Phone = "+15550100";
            customer.City = "Erbil";

            await store.AddAsync(customer, Ct);

            Assert.True(customer.ID > 0);
        }

        await using (var db = NewDb())
        {
            var found = await new AuthAccountStore<Customer>(db).FindAsync(1, Ct);

            Assert.NotNull(found);
            Assert.Equal(("+15550100", "Erbil"), (found.Phone, found.City));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(99)]
    public async Task Finds_nothing_for_an_id_that_is_not_there(long id)
    {
        await using var db = NewDb();

        Assert.Null(await new AuthAccountStore<Customer>(db).FindAsync(id, Ct));
    }

    [Fact]
    public async Task Saves_the_changes_of_a_found_account_and_of_one_from_another_context()
    {
        await AddAsync(new Customer { Phone = "+15550100", City = "Erbil" });

        await using (var db = NewDb())
        {
            var store = new AuthAccountStore<Customer>(db);
            var found = (await store.FindAsync(1, Ct))!;

            found.City = "Duhok";

            await store.UpdateAsync(found, Ct);
        }

        var detached = new Customer { ID = 1, Phone = "+15550100", City = "Zakho" };

        await using (var db = NewDb())
            await new AuthAccountStore<Customer>(db).UpdateAsync(detached, Ct);

        await using (var db = NewDb())
            Assert.Equal("Zakho", (await db.Customers.SingleAsync(Ct)).City);
    }

    [Fact]
    public void Refuses_a_context_without_the_account_table()
    {
        using var db = new EmptyDb(new DbContextOptionsBuilder<EmptyDb>().UseSqlite(connection).Options);

        var error = Assert.Throws<InvalidOperationException>(() => new AuthAccountStore<Customer>(db));

        Assert.Contains(nameof(Customer), error.Message);
    }

    [Fact]
    public async Task A_host_store_changes_one_step_and_keeps_the_rest()
    {
        await using var db = NewDb();
        var store = new CityStore(db);
        var customer = store.New();

        await store.AddAsync(customer, Ct);

        Assert.Equal("Baghdad", (await store.FindAsync(customer.ID, Ct))!.City);
    }

    private async Task AddAsync(Customer customer)
    {
        await using var db = NewDb();

        db.Customers.Add(customer);

        await db.SaveChangesAsync(Ct);
    }

    private CustomerDb NewDb() => new(new DbContextOptionsBuilder<CustomerDb>().UseSqlite(connection).Options);

    public sealed class Customer : IPhoneAuthAccount
    {
        public long ID { get; set; }

        public string? Phone { get; set; }

        public string? City { get; set; }

        public bool CanSignIn => true;
    }

    private sealed class CityStore(DbContext db) : AuthAccountStore<Customer>(db)
    {
        public override Customer New() => new() { City = "Baghdad" };
    }

    private sealed class CustomerDb(DbContextOptions<CustomerDb> options) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();
    }

    private sealed class EmptyDb(DbContextOptions<EmptyDb> options) : DbContext(options);
}
