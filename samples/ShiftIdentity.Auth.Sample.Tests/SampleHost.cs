using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ShiftIdentity.Auth.Sample.Codes;
using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;
using System.Collections.Concurrent;
using Xunit;

namespace ShiftIdentity.Auth.Sample.Tests;

/// <summary>The sample, running in this process on a SQLite database of its own.</summary>
internal sealed class SampleHost : IAsyncDisposable
{
    private readonly string database = Path.Combine(Path.GetTempPath(), $"auth-sample-{Guid.NewGuid():N}.db");

    private readonly WebApplicationFactory<Program> factory;

    public SampleHost()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(x => x.ConfigureTestServices(services =>
        {
            services.AddHttpClient(ShiftAuthProviderOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Providers);

            services.RemoveAll<DbContextOptions<SampleDb>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SampleDb>>();

            services.AddDbContext<SampleDb>(o => o.UseSqlite($"Data Source={database};Pooling=False"));
            services.AddSingleton<ILoggerProvider>(Codes);
        })
        .UseSetting("Auth:GoogleClientId", FakeProviders.Server)
        .UseSetting("Auth:GoogleClientSecret", FakeProviders.Secret));
    }

    public CodeLog Codes { get; } = new();

    /// <summary>Google and Microsoft, which the host calls.</summary>
    public FakeProviders Providers { get; } = new();

    public IServiceProvider Services => factory.Services;

    /// <summary>A client of the sample, through <paramref name="handler"/> when one is given.</summary>
    public HttpClient CreateClient(DelegatingHandler? handler = null)
    {
        return handler is null ? factory.CreateClient() : factory.CreateDefaultClient(handler);
    }

    /// <summary>The one customer there is.</summary>
    public async Task<Customer> CustomerAsync()
    {
        await using var scope = Services.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<SampleDb>().Customers.SingleAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>An authenticator's code works once. This forgets the last one, so a test need not wait for the next.</summary>
    public async Task ForgetLastMfaCodeAsync()
    {
        await using var scope = Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<SampleDb>()
            .Set<AuthSecurityState>()
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.LastAcceptedTotpStep, (long?)null), TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();

        File.Delete(database);
    }
}

/// <summary>The sample's log. A developer reads the codes there, and so do the tests.</summary>
internal sealed class CodeLog : ILoggerProvider, ILogger
{
    public string Last { get; private set; } = "";

    public ConcurrentQueue<string> Lines { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Lines.Enqueue(formatter(state, exception));

        if (id == LogCodeSender.CodeSent && state is IEnumerable<KeyValuePair<string, object?>> values)
            Last = (string)values.Single(x => x.Key == "Code").Value!;
    }

    public void Dispose()
    {
    }
}
