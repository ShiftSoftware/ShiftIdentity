using System.Net.Http.Headers;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// The renewal timer that an app starts with <c>host.RefreshTokenAsync(50)</c>. Every renewal goes to the Identity
/// host's v2 refresh address. The first run renews at once. A tick renews only in a visible tab, and only when no
/// other tab has changed the session since this tab last saw it.
/// </summary>
public sealed class RenewalTimerTests
{
    [Fact]
    public async Task The_first_run_renews_even_in_a_hidden_tab_and_sets_the_bearer_header()
    {
        using var renewals = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(IdentitySessionTests.Token("renewed"))));
        using var host = new TimerHost(renewals);
        await host.Storage.WriteAsync(IdentitySessionTests.Token("original"));
        host.Tab.Visibility = "hidden";

        await WebAssemblyHostExtensions.RefreshAsync(host.Services, true);

        Assert.Equal(1, renewals.Calls);
        Assert.Equal("renewed", host.Storage.Read()?.RefreshToken);
        Assert.Equal("Bearer", host.Http.DefaultRequestHeaders.Authorization?.Scheme);
        Assert.Equal(host.Storage.Read()?.Token, host.Http.DefaultRequestHeaders.Authorization?.Parameter);
    }

    [Fact]
    public async Task A_tick_in_a_hidden_tab_renews_nothing()
    {
        using var renewals = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new TimerHost(renewals);
        var original = IdentitySessionTests.Token("original");
        await host.Storage.WriteAsync(original);
        host.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.Token);
        host.Tab.Visibility = "hidden";

        await WebAssemblyHostExtensions.RefreshAsync(host.Services, false);

        Assert.Equal(0, renewals.Calls);
        Assert.Same(original, host.Storage.Read());
    }

    [Fact]
    public async Task A_tick_takes_the_session_that_another_tab_renewed_and_does_not_renew_it_again()
    {
        using var renewals = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new TimerHost(renewals);
        var newer = IdentitySessionTests.Token("newer");
        await host.Storage.WriteAsync(newer);
        host.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "the-access-this-tab-saw-last");
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        await WebAssemblyHostExtensions.RefreshAsync(host.Services, false);

        Assert.Equal(0, renewals.Calls);
        Assert.Equal(newer.Token, host.Http.DefaultRequestHeaders.Authorization?.Parameter);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task A_tick_after_another_tab_signed_out_tells_the_app()
    {
        using var renewals = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new TimerHost(renewals);
        host.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "the-access-this-tab-saw-last");
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        await WebAssemblyHostExtensions.RefreshAsync(host.Services, false);

        Assert.Equal(0, renewals.Calls);
        Assert.Null(host.Http.DefaultRequestHeaders.Authorization?.Parameter);
        Assert.Equal(1, notifications);
        Assert.False((await host.Auth.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);
    }

    [Fact]
    public async Task A_refused_renewal_on_a_tick_ends_the_session()
    {
        using var renewals = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        using var host = new TimerHost(renewals);
        var original = IdentitySessionTests.Token("original");
        await host.Storage.WriteAsync(original);
        host.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.Token);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        await WebAssemblyHostExtensions.RefreshAsync(host.Services, false);

        Assert.Equal(1, renewals.Calls);
        Assert.Equal(1, renewals.ReleaseChecks);
        Assert.Null(host.Storage.Read());
        Assert.Equal(1, notifications);
    }

    // An app on this release, and an Identity host on an older release with its authority on. That host has v2/refresh,
    // but it refuses every app's session there. The app must not end the session that the other apps share: it stops at
    // start with the upgrade error, as it does when v2/refresh answers 404.
    [Fact]
    public async Task The_first_run_against_an_older_host_with_its_authority_on_stops_the_app_and_keeps_the_session()
    {
        using var renewals = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        renewals.ReleaseCheck = RenewalHttp.Missing;
        using var host = new TimerHost(renewals);
        var original = IdentitySessionTests.Token("original");
        await host.Storage.WriteAsync(original);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        var error = await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(
            () => WebAssemblyHostExtensions.RefreshAsync(host.Services, true));

        Assert.Equal(new Uri("https://identity.invalid/api/identity/v2/app-code/token"), error.Address);
        Assert.Same(original, host.Storage.Read());
        Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task The_first_run_against_a_host_without_v2_stops_the_app_with_the_upgrade_error()
    {
        using var renewals = new RenewalHttp(() => Task.FromResult(RenewalHttp.Missing()));
        using var host = new TimerHost(renewals);
        var original = IdentitySessionTests.Token("original");
        await host.Storage.WriteAsync(original);

        var error = await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(
            () => WebAssemblyHostExtensions.RefreshAsync(host.Services, true));

        Assert.Equal(new Uri("https://identity.invalid/api/identity/v2/refresh"), error.Address);
        Assert.Same(original, host.Storage.Read());
    }

    [Fact]
    public async Task A_tick_against_a_host_without_v2_stops_the_timer_and_logs_the_error()
    {
        using var renewals = new RenewalHttp(() => Task.FromResult(RenewalHttp.Missing()));
        using var host = new TimerHost(renewals);
        var original = IdentitySessionTests.Token("original");
        await host.Storage.WriteAsync(original);
        host.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.Token);
        using var timer = new System.Timers.Timer(TimeSpan.FromHours(1)) { Enabled = true };

        await WebAssemblyHostExtensions.RefreshOnTimerAsync(host.Services, timer);

        Assert.False(timer.Enabled);
        Assert.Contains(host.Logs.Entries, x => x.Level == LogLevel.Error && x.Error is IdentityHostUpgradeRequiredException);
        Assert.Same(original, host.Storage.Read());
    }

    [Fact]
    public async Task Any_other_failure_on_a_tick_keeps_the_timer()
    {
        using var renewals = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new TimerHost(renewals);
        host.Tab.Failure = new JSException("The page is closing.");
        using var timer = new System.Timers.Timer(TimeSpan.FromHours(1)) { Enabled = true };

        await WebAssemblyHostExtensions.RefreshOnTimerAsync(host.Services, timer);

        Assert.True(timer.Enabled);
        Assert.Contains(host.Logs.Entries, x => x.Level == LogLevel.Warning && x.Error is JSException);
        Assert.Equal(0, renewals.Calls);
    }

    /// <summary>The services that an app registers: AddShiftIdentity, the app's own HTTP client and a browser tab.</summary>
    private sealed class TimerHost : IDisposable
    {
        private readonly ServiceProvider services;

        public TimerHost(HttpMessageHandler renewals)
        {
            var registrations = new ServiceCollection();

            registrations.AddLogging(logging => logging.AddProvider(Logs));
            registrations.AddSingleton<IJSRuntime>(Tab);
            registrations.AddSingleton<IIdentityTokenStorage>(new InMemoryIdentityTokenStorage());
            registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/");
            registrations.AddScoped(_ => new ShiftIdentityHttpClient(renewals) { BaseAddress = new("https://identity.invalid/") });
            registrations.AddSingleton(Http);

            services = registrations.BuildServiceProvider();
        }

        public IServiceProvider Services => services;

        public TabRuntime Tab { get; } = new();

        public LogCapture Logs { get; } = new();

        public HttpClient Http { get; } = new() { BaseAddress = new("https://client.invalid/") };

        public IIdentityTokenStorage Storage => services.GetRequiredService<IIdentityTokenStorage>();

        public AuthenticationStateProvider Auth => services.GetRequiredService<AuthenticationStateProvider>();

        public void Dispose()
        {
            Http.Dispose();
            services.Dispose();
        }
    }

    /// <summary>A browser tab: it answers whether the tab is visible, and accepts the calls of the message banner.</summary>
    private sealed class TabRuntime : IJSRuntime
    {
        public string Visibility { get; set; } = "visible";

        public Exception? Failure { get; set; }

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier)
        {
            return GetValueAsync<TValue>(identifier, CancellationToken.None);
        }

        public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Assert.Equal("document.visibilityState", identifier);

            return new((TValue)(object)Visibility);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Assert.Equal("eval", identifier);

            return new(default(TValue)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            return InvokeAsync<TValue>(identifier, args);
        }
    }

    private sealed class LogCapture : ILoggerProvider
    {
        public List<(LogLevel Level, Exception? Error)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName)
        {
            return new Logger(this);
        }

        public void Dispose()
        {
        }

        private sealed class Logger(LogCapture capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (capture.Entries)
                {
                    capture.Entries.Add((logLevel, exception));
                }
            }
        }
    }
}
