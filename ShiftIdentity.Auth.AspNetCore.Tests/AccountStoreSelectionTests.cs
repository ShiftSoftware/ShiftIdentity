using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Which account store the endpoints use, with nothing written: the host's own repository for the account; else a plain
/// ShiftRepository for a ShiftEntity account; else the EF store; or the class the host named. And that the store works
/// on the request's one context, through the repository's own code.
/// </summary>
public sealed class AccountStoreSelectionTests
{
    private static void StoreProbe(ShiftAuthEndpointsBuilder auth)
    {
        auth.Add("Store", "Test", "GET", "store", typeof(StoreEndpoint));
    }

    [Fact]
    public async Task A_ShiftEntity_account_without_a_repository_gets_a_plain_repository()
    {
        await using var host = await TestHost.StartAsync(StoreProbe);

        var registration = host.App.Services.GetRequiredService<ShiftAuthRegistration>();

        Assert.Equal(AuthAccountStoreKind.PlainRepository, registration.AccountStore.Kind);
        Assert.StartsWith("ShiftRepositoryAccountStore", (await host.Client.GetJsonAsync("api/auth/store")).Body.Get("Entity").GetString());
    }

    [Fact]
    public async Task The_plain_repository_saves_with_the_audit_fields_and_leaves_a_deleted_account_to_CanSignIn()
    {
        await using var host = await TestHost.StartAsync();

        await using var scope = host.App.Services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>();
        var kept = store.New();
        var deleted = store.New();

        kept.Phone = "+15550100";
        deleted.Phone = "+15550101";

        await store.AddAsync(kept, TestContext.Current.CancellationToken);
        await store.AddAsync(deleted, TestContext.Current.CancellationToken);

        deleted.IsDeleted = true;

        await store.UpdateAsync(deleted, TestContext.Current.CancellationToken);

        Assert.NotEqual(default, kept.CreateDate);
        Assert.Same(kept, await store.FindAsync(kept.ID, TestContext.Current.CancellationToken));
        Assert.False((await store.FindAsync(deleted.ID, TestContext.Current.CancellationToken))!.CanSignIn);
        Assert.Null(await store.FindAsync(0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_store_works_on_the_request_one_context()
    {
        await using var host = await TestHost.StartAsync();

        await using var scope = host.App.Services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>();
        var account = store.New();

        await store.AddAsync(account, TestContext.Current.CancellationToken);

        Assert.Contains(scope.ServiceProvider.GetRequiredService<TestDb>().ChangeTracker.Entries<Customer>(), x => x.Entity == account);
    }

    [Fact]
    public async Task The_host_repository_is_used_with_data_level_access_skipped()
    {
        await using var host = await TestHost.StartAsync(StoreProbe, services: x => x.AddScoped<CustomerRepository>());

        var registration = host.App.Services.GetRequiredService<ShiftAuthRegistration>();

        Assert.Equal(AuthAccountStoreKind.HostRepository, registration.AccountStore.Kind);
        Assert.Equal(typeof(CustomerRepository), registration.AccountStore.RepositoryType);

        await using var scope = host.App.Services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>();
        var account = store.New();

        await store.AddAsync(account, TestContext.Current.CancellationToken);
        await store.FindAsync(account.ID, TestContext.Current.CancellationToken);

        var repository = scope.ServiceProvider.GetRequiredService<CustomerRepository>();

        Assert.Equal(1, repository.Saves);
        Assert.Equal((true, false), repository.LastFind);
    }

    [Fact]
    public async Task Two_repositories_for_the_account_stop_the_mapping()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(services: x => x
            .AddScoped<CustomerRepository>()
            .AddScoped<SecondCustomerRepository>()));

        Assert.Contains("more than one repository", error.Message);
        Assert.Contains("UseAccountStore", error.Message);
    }

    [Fact]
    public async Task A_repository_on_another_context_stops_the_mapping()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(services: x => x
            .AddScoped<OtherContextCustomerRepository>()));

        Assert.Contains("works on OtherDb", error.Message);
    }

    [Fact]
    public async Task A_named_store_wins()
    {
        await using var host = await TestHost.StartAsync(
            StoreProbe,
            services: x => x.AddScoped<CustomerRepository>(),
            options: o => o.UseAccountStore<CityStore>());

        Assert.Equal(AuthAccountStoreKind.Named, host.App.Services.GetRequiredService<ShiftAuthRegistration>().AccountStore.Kind);
        Assert.Equal(nameof(CityStore), (await host.Client.GetJsonAsync("api/auth/store")).Body.Get("Entity").GetString());

        await using var scope = host.App.Services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>();
        var account = store.New();

        await store.AddAsync(account, TestContext.Current.CancellationToken);

        Assert.Equal("Erbil", (await store.FindAsync(account.ID, TestContext.Current.CancellationToken))!.City);
    }

    [Fact]
    public void An_account_that_is_not_a_ShiftEntity_gets_the_EF_store()
    {
        var services = new ServiceCollection();

        services.AddDbContext<MemberDb>(x => x.UseSqlite("Data Source=:memory:"));
        services.AddShiftAuthEndpoints<MemberDb, Member, MemberSession>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<AuthAccountStore<Member>>(scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Member>>());
    }

    public sealed class CustomerRow : ShiftEntityDTOBase
    {
        public override string? ID { get; set; }
    }

    /// <summary>The host's repository for its account, with its own code on find and save.</summary>
    public class CustomerRepository(TestDb db) : ShiftRepository<TestDb, Customer, CustomerRow, CustomerRow>(db)
    {
        public int Saves { get; private set; }

        public (bool DataLevelAccess, bool GlobalFilters)? LastFind { get; private set; }

        public override Task<Customer?> FindAsync(long id, DateTimeOffset? asOf, bool disableDefaultDataLevelAccess, bool disableGlobalFilters)
        {
            LastFind = (disableDefaultDataLevelAccess, disableGlobalFilters);

            return base.FindAsync(id, asOf, disableDefaultDataLevelAccess, disableGlobalFilters);
        }

        public override Task<int> SaveChangesAsync()
        {
            Saves++;

            return base.SaveChangesAsync();
        }
    }

    public sealed class SecondCustomerRepository(TestDb db) : ShiftRepository<TestDb, Customer, CustomerRow, CustomerRow>(db);

    public sealed class OtherContextCustomerRepository(OtherDb db) : ShiftRepository<OtherDb, Customer, CustomerRow, CustomerRow>(db);

    /// <summary>A host's store: the repository store with one step changed.</summary>
    public sealed class CityStore(CustomerRepository repository) : ShiftRepositoryAccountStore<Customer, CustomerRow, CustomerRow>(repository)
    {
        public override Task AddAsync(Customer account, CancellationToken cancellationToken)
        {
            account.City ??= "Erbil";

            return base.AddAsync(account, cancellationToken);
        }
    }
}
