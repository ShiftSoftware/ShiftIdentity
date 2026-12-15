using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using System.Text.Json;
using Xunit;

namespace ShiftIdentity.Auth.Sample.Tests;

/// <summary>The sample as a host runs it: it starts, serves its API description, and keeps accounts. SQLite stands in for SQL Server Express.</summary>
public sealed class SampleHostTests : IAsyncLifetime
{
    private readonly string database = Path.Combine(Path.GetTempPath(), $"auth-sample-{Guid.NewGuid():N}.db");

    private WebApplicationFactory<Program> factory = default!;

    public ValueTask InitializeAsync()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(x => x.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<SampleDb>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SampleDb>>();

            services.AddDbContext<SampleDb>(o => o.UseSqlite($"Data Source={database};Pooling=False"));
        }));

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();

        File.Delete(database);
    }

    [Fact]
    public async Task The_sample_starts_and_describes_its_API()
    {
        using var client = factory.CreateClient();

        var document = JsonDocument.Parse(await client.GetStringAsync("openapi/v1.json", TestContext.Current.CancellationToken));

        Assert.StartsWith("3.", document.RootElement.GetProperty("openapi").GetString());
    }

    [Fact]
    public async Task The_sample_keeps_its_accounts_through_a_ShiftRepository_with_its_own_columns()
    {
        await using var scope = factory.Services.CreateAsyncScope();

        var store = scope.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>();
        var customer = store.New();

        customer.Phone = "+15550100";
        customer.City = "Erbil";

        await store.AddAsync(customer, TestContext.Current.CancellationToken);

        Assert.StartsWith("ShiftRepositoryAccountStore", store.GetType().Name);

        await using var other = factory.Services.CreateAsyncScope();

        var found = await other.ServiceProvider.GetRequiredService<IAuthAccountStore<Customer>>().FindAsync(customer.ID, TestContext.Current.CancellationToken);

        Assert.Equal(("+15550100", "Erbil"), (found!.Phone, found.City));
        Assert.NotEqual(default, found.CreateDate);
    }
}
