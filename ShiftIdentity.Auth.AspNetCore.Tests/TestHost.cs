using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.TypeAuth.AspNetCore.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// A ShiftEntity host on an in-process test server, over SQLite in memory: what a host that takes the auth endpoints
/// looks like, with each test choosing its registrations, its endpoints and its mapping options.
/// </summary>
internal sealed class TestHost : IAsyncDisposable
{
    private static readonly string PrivateKey = NewPrivateKey();

    private readonly SqliteConnection connection;

    private TestHost(WebApplication app, SqliteConnection connection)
    {
        App = app;
        this.connection = connection;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    public HttpClient Client { get; }

    /// <summary>A host whose account is <see cref="Customer"/>.</summary>
    public static Task<TestHost> StartAsync(
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<ShiftAuthEndpointOptions>? map = null,
        Action<IServiceCollection>? services = null,
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<RouteGroupBuilder>? group = null)
    {
        return StartAsync<TestDb, Customer, CustomerSession>(endpoints, map, services, options, group);
    }

    public static async Task<TestHost> StartAsync<TDbContext, TAccount, TSession>(
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<ShiftAuthEndpointOptions>? map = null,
        Action<IServiceCollection>? services = null,
        Action<ShiftAuthOptions<TAccount>>? options = null,
        Action<RouteGroupBuilder>? group = null)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        var connection = new SqliteConnection("Data Source=:memory:");

        connection.Open();

        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();

        // EF keeps one model per context type for options that are alike, and here the registration shapes the model, so
        // each host builds its own.
        builder.Services.AddDbContext<TDbContext>(x => x.UseSqlite(connection).EnableServiceProviderCaching(false));
        builder.Services.AddDbContext<OtherDb>(x => x.UseSqlite(connection).EnableServiceProviderCaching(false));
        builder.Services.AddControllers().AddShiftEntityWeb();
        builder.Services.AddTypeAuth();

        var auth = builder.Services.AddShiftAuthEndpoints<TDbContext, TAccount, TSession>(o =>
        {
            Configure(o);

            options?.Invoke(o);
        });

        endpoints?.Invoke(auth);
        services?.Invoke(builder.Services);

        var app = builder.Build();

        // The test server has no address of its own to give the caller.
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");

            return next(context);
        });

        // English unless the request asks for one of the others, as a host's request localization does.
        app.UseRequestLocalization(x =>
        {
            x.SetDefaultCulture("en");
            x.AddSupportedCultures("en", "ar-IQ", "ku-IQ", "ru", "fr");
            x.AddSupportedUICultures("en", "ar-IQ", "ku-IQ", "ru", "fr");
            x.RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()];
        });

        using (var scope = app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<TDbContext>().Database.EnsureCreated();

        var mapped = app.MapShiftAuthEndpoints<TAccount, TSession>(map);

        group?.Invoke(mapped);

        await app.StartAsync(TestContext.Current.CancellationToken);

        return new TestHost(app, connection);
    }

    /// <summary>The settings every host needs. An account signs in right after registering, as no test sends a code yet.</summary>
    public static void Configure<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        options.Sessions.Issuer = "https://auth.test";
        options.Sessions.RefreshTokenKey = [.. Enumerable.Range(1, 32).Select(x => (byte)x)];
        options.SigningKeys.PrivateKeyBase64 = PrivateKey;
        options.Password.VerifiedOnly = false;
    }

    /// <summary>Runs against the database in a scope of its own, as another request would.</summary>
    public async Task<TResult> WithAsync<TDbContext, TResult>(Func<TDbContext, Task<TResult>> work)
        where TDbContext : DbContext
    {
        await using var scope = App.Services.CreateAsyncScope();

        return await work(scope.ServiceProvider.GetRequiredService<TDbContext>());
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        await connection.DisposeAsync();
    }

    private static string NewPrivateKey()
    {
        using var rsa = RSA.Create(2048);

        return Convert.ToBase64String(rsa.ExportRSAPrivateKey());
    }
}

internal static class Http
{
    public static Task<(int Status, JsonElement Body)> PostJsonAsync(this HttpClient client, string url, object body)
    {
        return client.SendJsonAsync(HttpMethod.Post, url, body);
    }

    public static Task<(int Status, JsonElement Body)> GetJsonAsync(this HttpClient client, string url, string? accessToken = null)
    {
        return client.SendJsonAsync(HttpMethod.Get, url, null, accessToken);
    }

    public static async Task<(int Status, JsonElement Body)> SendJsonAsync(
        this HttpClient client,
        HttpMethod method,
        string url,
        object? body,
        string? accessToken = null,
        string scheme = "Bearer")
    {
        using var request = new HttpRequestMessage(method, url);

        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());

        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, accessToken);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        var json = response.Content.Headers.ContentType?.MediaType == "application/json" && text.Length > 0
            ? JsonDocument.Parse(text).RootElement.Clone()
            : default;

        return ((int)response.StatusCode, json);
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

    /// <summary>Which refusal it is, in the package's own words.</summary>
    public static string? Code(this JsonElement body) => body.Get("Reason").GetString();
}
