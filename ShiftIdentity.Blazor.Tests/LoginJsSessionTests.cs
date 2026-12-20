using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// With <see cref="ShiftIdentityBlazorOptions.UseLoginJs"/> the session is Login JS's: it renews, exchanges the code and
/// signs out, while <see cref="IdentitySession"/> reads the session from the same storage and keeps its API.
/// </summary>
public sealed class LoginJsSessionTests
{
    [Fact]
    public async Task A_read_asks_Login_JS_for_the_token_and_returns_the_saved_session()
    {
        using var host = new LoginJsHost();
        await host.Storage.WriteAsync(IdentitySessionTests.Token("saved"));

        var token = await host.Get<IdentitySession>().GetTokenAsync();

        Assert.Equal("saved", token?.RefreshToken);
        Assert.Equal([false], host.Js.Module.Calls.Where(call => call.Name == "getToken").Select(call => (bool)call.Args[0]!));
    }

    [Fact]
    public async Task Login_JS_starts_with_the_identity_root_the_page_address_and_the_app()
    {
        using var host = new LoginJsHost(noNeedAuthCode: true);
        await host.Storage.WriteAsync(IdentitySessionTests.Token("saved"));

        await host.Get<IdentitySession>().GetTokenAsync();

        Assert.Equal("./_content/ShiftSoftware.ShiftIdentity.Blazor/login-js-blazor.js", Assert.Single(host.Js.Imports));
        var start = JsonSerializer.SerializeToElement(host.Js.Module.Calls.First(call => call.Name == "start").Args[0]);
        Assert.Equal("https://identity.invalid", start.GetProperty("identityUrl").GetString());
        Assert.Equal("https://client.invalid", start.GetProperty("pageUrl").GetString());
        Assert.Equal("synthetic-app", start.GetProperty("appId").GetString());
        Assert.Equal(JsonValueKind.Null, start.GetProperty("cookieDomain").ValueKind);
        Assert.True(start.GetProperty("noNeedAuthCode").GetBoolean());
    }

    [Fact]
    public async Task With_the_shared_cookie_Login_JS_gets_the_cookie_domain()
    {
        using var host = new LoginJsHost(cookie: true);

        await host.Get<LoginJsSession>().StartAsync();

        var start = JsonSerializer.SerializeToElement(host.Js.Module.Calls.First(call => call.Name == "start").Args[0]);
        Assert.Equal(".example.invalid", start.GetProperty("cookieDomain").GetString());
    }

    [Fact]
    public async Task When_Login_JS_cannot_renew_now_the_session_stays_and_the_request_fails_before_it_is_sent()
    {
        using var host = new LoginJsHost();
        await host.Storage.WriteAsync(IdentitySessionTests.Token("saved"));
        host.Js.Module.TokenKind = "temporarilyUnavailable";

        var read = await host.Get<IdentitySession>().ReadAsync();

        Assert.Null(read.Token);
        Assert.True(read.Unavailable);
        Assert.Equal("saved", host.Storage.Read()?.RefreshToken);
    }

    [Fact]
    public async Task When_Login_JS_ends_the_session_the_app_is_told_once()
    {
        using var host = new LoginJsHost();
        await host.Storage.WriteAsync(IdentitySessionTests.Token("saved"));
        var session = host.Get<IdentitySession>();
        await session.GetTokenAsync();
        var changes = 0;
        session.Changed += () => changes++;
        host.Js.Module.TokenKind = "signInRequired";

        Assert.Null(await session.GetTokenAsync());
        Assert.Null(await session.GetTokenAsync());

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_restricted_journey_keeps_its_credential_without_Login_JS()
    {
        using var host = new LoginJsHost();
        var restricted = IdentitySessionTests.Token("restricted");
        restricted.Flow = AuthPurpose.ChangePassword;
        await host.Storage.WriteAsync(restricted);

        var token = await host.Get<IdentitySession>().GetTokenAsync();

        Assert.Equal(AuthPurpose.ChangePassword, token?.Flow);
        Assert.DoesNotContain(host.Js.Module.Calls, call => call.Name == "getToken");
    }

    [Fact]
    public async Task Logging_out_signs_out_through_Login_JS_and_tells_the_app()
    {
        using var host = new LoginJsHost();
        await host.Storage.WriteAsync(IdentitySessionTests.Token("saved"));
        var session = host.Get<IdentitySession>();
        var changes = 0;
        session.Changed += () => changes++;

        await session.LogOutAsync();

        Assert.Contains(host.Js.Module.Calls, call => call.Name == "signOut");
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_change_Login_JS_reports_tells_the_app()
    {
        using var host = new LoginJsHost();
        var session = host.Get<IdentitySession>();
        await host.Get<LoginJsSession>().StartAsync();
        var changes = 0;
        session.Changed += () => changes++;

        var listener = (DotNetObjectReference<LoginJsSession.Listener>)host.Js.Module.Calls.First(call => call.Name == "subscribe").Args[1]!;
        listener.Value.UserChanged(null);

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Sign_in_goes_to_Identity_page_through_Login_JS()
    {
        using var host = new LoginJsHost();

        await host.Get<ShiftIdentityService>().LoginAsync("orders?page=2");

        Assert.Equal("/orders?page=2", host.Js.Module.Calls.Single(call => call.Name == "signInWithPage").Args[0]);
        Assert.Empty(host.Navigation.Visits);
    }

    [Fact]
    public async Task The_callback_lets_Login_JS_exchange_the_code_and_goes_to_the_return_address()
    {
        using var host = new LoginJsHost();
        host.Js.Module.Redirect = new { kind = "signedIn", returnUrl = "/orders" };

        await host.Get<ShiftIdentityService>().GetTokenAsync(Guid.NewGuid(), "orders");

        Assert.Contains(host.Js.Module.Calls, call => call.Name == "handleRedirect");
        Assert.Equal(("/orders", true), Assert.Single(host.Navigation.Visits));
    }

    [Fact]
    public async Task A_code_Login_JS_cannot_exchange_sends_the_user_to_the_start_page()
    {
        using var host = new LoginJsHost();
        host.Js.Module.Redirect = new { kind = "refused", returnUrl = (string?)null };

        await host.Get<ShiftIdentityService>().GetTokenAsync(Guid.NewGuid(), "orders");

        Assert.Equal(("/", false), Assert.Single(host.Navigation.Visits));
    }

    [Fact]
    public async Task Without_the_option_Login_JS_is_never_loaded()
    {
        var js = new FakeLoginJs();
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddSingleton<IJSRuntime>(js);
        registrations.AddSingleton<IIdentityTokenStorage>(new InMemoryIdentityTokenStorage());
        registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/");
        await using var services = registrations.BuildServiceProvider();
        await services.GetRequiredService<IIdentityTokenStorage>().WriteAsync(IdentitySessionTests.Token("saved"));

        await services.GetRequiredService<IdentitySession>().GetTokenAsync();

        Assert.Empty(js.Imports);
    }

    private sealed class LoginJsHost : IDisposable
    {
        private readonly ServiceProvider services;

        public LoginJsHost(bool cookie = false, bool noNeedAuthCode = false)
        {
            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddSingleton<IJSRuntime>(Js);
            registrations.AddSingleton<IIdentityTokenStorage>(new InMemoryIdentityTokenStorage());
            registrations.AddSingleton<NavigationManager>(Navigation);
            registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/", noNeedAuthCode, configure: options =>
            {
                options.UseLoginJs = true;
                options.RefreshTokenStorage = cookie ? RefreshTokenStorage.Cookie : RefreshTokenStorage.LocalStorage;
                options.CookieDomain = ".example.invalid";
            });
            services = registrations.BuildServiceProvider();
        }

        public FakeLoginJs Js { get; } = new();

        public RecordingNavigation Navigation { get; } = new();

        public IIdentityTokenStorage Storage => services.GetRequiredService<IIdentityTokenStorage>();

        public T Get<T>() where T : notnull => services.GetRequiredService<T>();

        public void Dispose() => services.Dispose();
    }

    private sealed class FakeLoginJs : IJSRuntime
    {
        public List<string> Imports { get; } = [];

        public FakeModule Module { get; } = new();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Assert.Equal("import", identifier);
            Imports.Add((string)args![0]!);
            return ValueTask.FromResult((TValue)(object)Module);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);
    }

    private sealed class FakeModule : IJSObjectReference
    {
        public List<(string Name, object?[] Args)> Calls { get; } = [];

        public string TokenKind { get; set; } = "tokenAvailable";

        public object Redirect { get; set; } = new { kind = "refused" };

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args ?? []));
            object? answer = identifier switch
            {
                "getToken" => new { kind = TokenKind, reason = (string?)null },
                "handleRedirect" => Redirect,
                _ => null,
            };
            return ValueTask.FromResult(answer is null ? default! : JsonSerializer.Deserialize<TValue>(JsonSerializer.Serialize(answer), JsonSerializerOptions.Web)!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingNavigation : NavigationManager
    {
        public RecordingNavigation() => Initialize("https://client.invalid/", "https://client.invalid/Auth/Token");

        public List<(string Uri, bool ForceLoad)> Visits { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options) => Visits.Add((uri, options.ForceLoad));
    }
}
