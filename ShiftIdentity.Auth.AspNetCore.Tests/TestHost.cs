using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.TypeAuth.AspNetCore.Extensions;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// A ShiftEntity host on an in-process test server, over SQLite in memory: what a host that takes the auth endpoints
/// looks like, with each test choosing its registrations, its endpoints and its mapping options.
/// </summary>
internal sealed class TestHost : IAsyncDisposable
{
    private readonly SqliteConnection connection;

    private TestHost(WebApplication app, SqliteConnection connection)
    {
        App = app;
        this.connection = connection;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    public HttpClient Client { get; }

    public static async Task<TestHost> StartAsync(
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<ShiftAuthEndpointOptions>? map = null,
        Action<IServiceCollection>? services = null,
        Action<ShiftAuthOptions<Customer>>? options = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");

        connection.Open();

        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();

        builder.Services.AddDbContext<TestDb>(x => x.UseSqlite(connection));
        builder.Services.AddDbContext<OtherDb>(x => x.UseSqlite(connection));
        builder.Services.AddControllers().AddShiftEntityWeb();
        builder.Services.AddTypeAuth();

        var auth = builder.Services.AddShiftAuthEndpoints<TestDb, Customer, CustomerSession>(options);

        endpoints?.Invoke(auth);
        services?.Invoke(builder.Services);

        var app = builder.Build();

        using (var scope = app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<TestDb>().Database.EnsureCreated();

        app.MapShiftAuthEndpoints<Customer, CustomerSession>(map);

        await app.StartAsync(TestContext.Current.CancellationToken);

        return new TestHost(app, connection);
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await connection.DisposeAsync();
    }
}

internal static class Http
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<(int Status, JsonElement Body)> PostJsonAsync(this HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body, TestContext.Current.CancellationToken);

        return ((int)response.StatusCode, await ReadAsync(response));
    }

    public static async Task<(int Status, JsonElement Body)> GetJsonAsync(this HttpClient client, string url, bool json = true)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        return ((int)response.StatusCode, json ? await ReadAsync(response) : default);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return text.Length == 0
            ? default
            : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A member by name, whatever the host's naming policy.</summary>
    public static JsonElement Get(this JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        throw new KeyNotFoundException($"No member '{name}' in {element}.");
    }
}

/// <summary>The host's context: a ShiftEntity account and an account that is not one.</summary>
public sealed class TestDb(DbContextOptions<TestDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Member> Members => Set<Member>();
}

/// <summary>A second context on the same database, for a repository registered on the wrong one.</summary>
public sealed class OtherDb(DbContextOptions<OtherDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
}

public sealed class Customer : ShiftEntity<Customer>, IPhoneAuthAccount
{
    public string? Phone { get; set; }

    public string? City { get; set; }

    public bool CanSignIn => !IsDeleted;
}

public sealed class CustomerSession : AuthSession<CustomerSession>;

/// <summary>An account on an existing table that is not a ShiftEntity.</summary>
public sealed class Member : IPhoneAuthAccount
{
    public long ID { get; set; }

    public string? Phone { get; set; }

    public bool CanSignIn => true;
}
