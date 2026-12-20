using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// <c>PUT me</c>: there only once the host says which fields an account may change, writing those and no others, and
/// through the host's own repository when it has one.
/// </summary>
public sealed class UpdateMeTests
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> TokenAsync(TestHost host)
    {
        var (_, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone, Password });

        return body.Get("Entity").Get("Session").Get("AccessToken").GetString()!;
    }

    [Fact]
    public async Task It_is_not_there_until_the_host_says_what_may_change()
    {
        await using var host = await TestHost.StartAsync();

        var (status, _) = await host.Client.SendJsonAsync(HttpMethod.Put, "api/auth/me", new { City = "Erbil" }, await TokenAsync(host));

        Assert.Equal(405, status);
    }

    [Fact]
    public async Task It_writes_the_host_fields_and_never_the_package_members()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Replace<CustomerUpdateMe>());

        var token = await TokenAsync(host);
        var before = await host.WithAsync((TestDb db) => db.Customers.AsNoTracking().SingleAsync(Ct));

        var (status, body) = await host.Client.SendJsonAsync(
            HttpMethod.Put,
            "api/auth/me",
            new { City = "Erbil", Phone = "+9647501234568", Email = "x@example.com", PasswordHash = new byte[] { 1 }, RequireChangePassword = true },
            token);

        Assert.Equal((200, "Erbil", Phone), (status, body.Get("Entity").Get("City").GetString(), body.Get("Entity").Get("Phone").GetString()));

        var after = await host.WithAsync((TestDb db) => db.Customers.AsNoTracking().SingleAsync(Ct));

        Assert.Equal(("Erbil", before.Phone, before.Email, false), (after.City, after.Phone, after.Email, after.RequireChangePassword));
        Assert.Equal(before.PasswordHash, after.PasswordHash);
    }

    [Fact]
    public async Task It_goes_through_the_host_repository_and_leaves_the_staff_columns()
    {
        await using var host = await StartShopAsync(auth => auth.Replace<ShopperUpdateMe>());

        var token = await TokenAsync(host);

        await host.WithAsync((ShopDb db) => db.Shoppers.ExecuteUpdateAsync(x => x.SetProperty(s => s.CreditLimit, 500), Ct));

        var (status, _) = await host.Client.SendJsonAsync(
            HttpMethod.Put,
            "api/auth/me",
            new { City = "Erbil", Phone = "+9647501234568", CreditLimit = 9000 },
            token);

        Assert.Equal(200, status);

        var after = await host.WithAsync((ShopDb db) => db.Shoppers.AsNoTracking().SingleAsync(Ct));

        // Upper-cased by the repository's own UpsertAsync.
        Assert.Equal(("ERBIL", 500, Phone), (after.City, after.CreditLimit, after.Phone));
        Assert.Equal(after.ID, after.LastSavedByUserID);
    }

    [Fact]
    public async Task Writing_past_the_host_repository_stops_the_mapping()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartShopAsync(auth => auth.Replace<ShopperUpdateMePastTheRepository>()));

        Assert.Contains("must write the account through the view DTO", error.Message);
        Assert.Contains(nameof(ShopperDTO), error.Message);
    }

    [Fact]
    public async Task Writing_through_a_repository_the_host_does_not_have_stops_the_mapping()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<ShopDb, Shopper, ShopperSession>(auth => auth.Replace<ShopperUpdateMe>()));

        Assert.Contains("has no repository for Shopper", error.Message);
    }

    [Fact]
    public async Task An_endpoint_is_replaced_once_whichever_way_it_is_named()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(auth => auth
            .Replace<UpdateMeEndpoint<Customer, CustomerSession>, CustomerUpdateMe>()
            .Replace<CustomerUpdateMe>()));

        Assert.Contains("already replaced", error.Message);
    }

    private static Task<TestHost> StartShopAsync(Action<ShiftAuthEndpointsBuilder> endpoints)
    {
        return TestHost.StartAsync<ShopDb, Shopper, ShopperSession>(
            endpoints,
            services: x => x.RegisterShiftRepositories(typeof(ShopperRepository).Assembly));
    }
}
