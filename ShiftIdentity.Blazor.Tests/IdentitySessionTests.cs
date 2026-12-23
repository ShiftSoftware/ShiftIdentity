using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Components;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

public sealed class IdentitySessionTests
{
    [Fact]
    public async Task The_script_loads_once_with_the_app_s_options_and_listens_for_user_changes()
    {
        var page = new Page();

        await page.Session.GetTokenAsync();
        await page.Session.GetTokenAsync();

        Assert.Equal("./_content/ShiftSoftware.ShiftIdentity.Blazor/login-js/dist/global.js", Assert.Single(page.Js.Imports));
        var options = Assert.IsType<Dictionary<string, object>>(Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.configure").Args[0]);
        Assert.Equal("https://identity.invalid", options["identityUrl"]);
        Assert.Equal("https://client.invalid", options["pageUrl"]);
        Assert.Equal("synthetic-app", options["appId"]);
        Assert.False(options.ContainsKey("cookieDomain"));
        Assert.False(options.ContainsKey("refresh"));
    }

    [Fact]
    public async Task A_cookie_domain_reaches_Login_JS()
    {
        var page = new Page(options =>
        {
            options.RefreshTokenStorage = RefreshTokenStorage.Cookie;
            options.CookieDomain = ".example.invalid";
        });

        await page.Session.GetTokenAsync();

        var options = (Dictionary<string, object>)page.Js.Calls.Single(call => call.Name == "shiftAuth.configure").Args[0]!;
        Assert.Equal(".example.invalid", options["cookieDomain"]);
    }

    [Fact]
    public void Login_JS_starts_with_the_app_without_a_call_from_it()
    {
        var page = new Page();

        _ = page.Session;

        Assert.Single(page.Js.Imports);
    }

    [Fact]
    public async Task A_read_asks_Login_JS_and_returns_the_saved_session()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("saved"));

        var token = await page.Session.GetTokenAsync();

        Assert.Equal("saved", token?.RefreshToken);
        Assert.Contains(page.Js.Calls, call => call.Name == "shiftAuth.getToken");
    }

    [Fact]
    public async Task A_user_change_in_Login_JS_tells_the_app()
    {
        var page = new Page();
        await page.Session.GetTokenAsync();
        var changes = 0;
        page.Session.Changed += () => changes++;

        var listener = Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.onUserChange");
        Assert.Same(page.Session, Assert.IsType<DotNetObjectReference<IdentitySession>>(listener.Args[0]).Value);
        Assert.Equal(nameof(IdentitySession.UserChanged), listener.Args[1]);
        page.Session.UserChanged(null);

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_step_token_is_not_given_to_the_authentication_state()
    {
        var page = new Page();
        Assert.Null(page.Session.GetToken());

        var step = TestSessions.Token("step");
        step.Flow = AuthPurpose.ChangePassword;
        await page.Storage.WriteAsync(step);
        Assert.Null(page.Session.GetToken());

        await page.Storage.WriteAsync(TestSessions.Token("saved"));
        Assert.NotNull(page.Session.GetToken());
    }

    [Fact]
    public async Task A_session_left_behind_after_another_app_signed_out_is_removed()
    {
        var page = new Page();
        var left = TestSessions.Token("saved");
        left.RefreshToken = "";
        await page.Storage.WriteAsync(left);
        var changes = 0;
        page.Session.Changed += () => changes++;
        page.Js.TokenKind = "signInRequired";

        Assert.Null(await page.Session.GetTokenAsync());

        Assert.Null(page.Session.GetToken());
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task An_identity_host_that_cannot_be_reached_does_not_tell_the_app_that_the_user_signed_out()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("saved"));
        await page.Session.GetTokenAsync();
        var changes = 0;
        page.Session.Changed += () => changes++;
        page.Js.TokenKind = "temporarilyUnavailable";

        Assert.Null(await page.Session.GetTokenAsync());

        Assert.Equal(0, changes);
        Assert.NotNull(page.Storage.Read());
    }

    [Fact]
    public async Task A_session_that_Login_JS_renews_later_tells_the_app_once_and_sends_nothing()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("expired", seconds: -60));
        page.Js.TokenKind = "temporarilyUnavailable";
        var changes = 0;
        page.Session.Changed += () => changes++;
        Assert.Null(await page.Session.GetTokenAsync());
        Assert.Null(await page.Session.GetTokenAsync());
        await Task.Delay(1500);
        Assert.Equal(0, changes);
        var calls = page.Js.Calls.Count;

        page.Js.TokenKind = "tokenAvailable";
        var told = new TaskCompletionSource();
        page.Session.Changed += () => told.TrySetResult();
        await page.Storage.WriteAsync(TestSessions.Token("renewed"));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1500);

        Assert.Equal(1, changes);
        Assert.Equal(calls, page.Js.Calls.Count);
        Assert.Equal("renewed", (await page.Session.GetTokenAsync())?.RefreshToken);
    }

    [Fact]
    public async Task A_sign_out_ends_the_wait_for_a_renewal()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("expired", seconds: -60));
        page.Js.TokenKind = "temporarilyUnavailable";
        await page.Session.GetTokenAsync();
        var changes = 0;
        page.Session.Changed += () => changes++;

        await page.Storage.RemoveAsync();
        await Task.Delay(1500);
        await page.Storage.WriteAsync(TestSessions.Token("next user"));
        await Task.Delay(1500);

        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task A_password_change_or_MFA_step_in_progress_is_returned_without_asking_Login_JS()
    {
        var page = new Page();
        var step = TestSessions.Token("step");
        step.Flow = AuthPurpose.ChangePassword;
        await page.Storage.WriteAsync(step);
        page.Js.Calls.Clear();

        var token = await page.Session.GetTokenAsync();

        Assert.Equal("step", token?.RefreshToken);
        Assert.DoesNotContain(page.Js.Calls, call => call.Name == "shiftAuth.getToken");
    }

    [Fact]
    public async Task Logging_out_goes_through_Login_JS_and_tells_the_app()
    {
        var page = new Page();
        var changes = 0;
        page.Session.Changed += () => changes++;

        await page.Session.LogOutAsync();

        Assert.Contains(page.Js.Calls, call => call.Name == "shiftAuth.signOut");
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Logging_out_removes_the_session_when_Login_JS_cannot_run()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("saved"));
        await page.Session.GetTokenAsync();
        page.Js.FailingCalls.Add("shiftAuth.signOut");

        await page.Session.LogOutAsync();

        Assert.Null(page.Storage.Read());
    }

    [Fact]
    public async Task A_load_that_failed_is_tried_again_at_the_next_use()
    {
        var page = new Page();
        page.Js.FailingImports = 1;
        await page.Storage.WriteAsync(TestSessions.Token("saved"));

        var token = await page.Session.GetTokenAsync();

        Assert.Equal("saved", token?.RefreshToken);
        Assert.Equal(2, page.Js.Imports.Count);
    }

    [Fact]
    public async Task The_app_asks_Login_JS_before_it_sends_the_user_to_sign_in()
    {
        var page = new Page();
        await page.Storage.WriteAsync(TestSessions.Token("saved"));
        page.Js.Loading = new TaskCompletionSource();

        var signedIn = page.Service.SignedInAsync();
        Assert.False(signedIn.IsCompleted);

        page.Js.Loading.SetResult();

        Assert.True(await signedIn);
    }

    [Fact]
    public async Task A_load_that_failed_does_not_keep_the_app_waiting()
    {
        var page = new Page();
        page.Js.FailingImports = int.MaxValue;

        Assert.False(await page.Service.SignedInAsync());
    }

    [Fact]
    public async Task Signing_in_sends_the_user_to_Identity_s_page_through_Login_JS()
    {
        var page = new Page();

        await page.Service.LoginAsync("orders");

        var call = Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.signInWithPage");
        Assert.Contains("\"/orders\"", JsonSerializer.Serialize(call.Args[0]));
        Assert.Empty(page.Navigation.Visits);
    }

    [Fact]
    public async Task An_app_that_needs_no_code_goes_to_Identity_s_page_directly()
    {
        var page = new Page(noNeedAuthCode: true);

        await page.Service.LoginAsync("orders");

        var (uri, forceLoad) = Assert.Single(page.Navigation.Visits);
        Assert.StartsWith("https://client.invalid/Identity/Auth/AuthCode?", uri);
        Assert.Contains("AppId=synthetic-app", uri);
        Assert.Contains("NoNeedAuthCode=True", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ReturnUrl=orders", uri);
        Assert.True(forceLoad);
        Assert.DoesNotContain(page.Js.Calls, call => call.Name == "shiftAuth.signInWithPage");
    }

    [Theory]
    [InlineData("signedIn", "/orders", "/orders", true)]
    [InlineData("refused", null, "/", false, "noCode")]
    [InlineData("refused", null, "/", false, "noPendingSignIn")]
    public async Task The_return_from_Identity_s_page_ends_at_the_return_address_or_the_start_page(string kind, string? returnUrl, string expected, bool forceLoad, string? reason = null)
    {
        var page = new Page();
        page.Js.Redirect = new { kind, returnUrl, reason };

        Assert.Null(await page.Service.GetTokenAsync());

        Assert.Equal((expected, forceLoad), Assert.Single(page.Navigation.Visits));
    }

    [Theory]
    [InlineData("refused", "invalidCode", "Sign-in could not be completed. Try again.")]
    [InlineData("temporarilyUnavailable", null, "We couldn't reach the sign-in service. Try again.")]
    [InlineData("exception", null, "Sign-in could not be completed. Try again.")]
    public async Task A_code_that_gave_no_session_shows_a_message_and_goes_to_Identity_s_page_only_when_asked(string kind, string? reason, string message)
    {
        var page = new Page();
        page.Js.Redirect = new { kind, reason };
        if (kind == "exception") page.Js.FailingCalls.Add("shiftAuth.handleRedirect");
        await using var context = new BunitContext();
        context.Services.AddSingleton(page.Service);
        context.Services.AddLocalization();
        context.Services.AddTransient(services => new ShiftIdentityLocalizer(services, typeof(ShiftSoftwareLocalization.Identity.Resource)));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("http://localhost/Auth/Token?AuthCode=abc&ReturnUrl=orders");

        var shown = context.Render<Token>();

        Assert.Equal(message, shown.Find("[role=alert] p").TextContent);
        Assert.Empty(page.Navigation.Visits);
        Assert.DoesNotContain(page.Js.Calls, call => call.Name == "shiftAuth.signInWithPage");

        await shown.Find("button").ClickAsync(new());

        var signIn = Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.signInWithPage");
        Assert.Contains("\"/orders\"", JsonSerializer.Serialize(signIn.Args[0]));
    }

    private sealed class Page
    {
        public Page(Action<ShiftIdentityBlazorOptions>? configure = null, bool noNeedAuthCode = false)
        {
            var options = new ShiftIdentityBlazorOptions("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/", noNeedAuthCode);
            configure?.Invoke(options);
            session = new(() => new IdentitySession(Storage, Js, options));
            service = new(() => new ShiftIdentityService(Navigation, Session, options));
        }

        private readonly Lazy<IdentitySession> session;
        private readonly Lazy<ShiftIdentityService> service;
        public FakeBrowser Js { get; } = new();
        public MemoryTokenStorage Storage { get; } = new();
        public RecordingNavigation Navigation { get; } = new();
        public IdentitySession Session => session.Value;
        public ShiftIdentityService Service => service.Value;
    }

    private sealed class FakeBrowser : IJSRuntime, IJSObjectReference
    {
        public List<string> Imports { get; } = [];
        public List<(string Name, object?[] Args)> Calls { get; } = [];
        public string TokenKind { get; set; } = "tokenAvailable";
        public object Redirect { get; set; } = new { kind = "refused" };
        public int FailingImports { get; set; }
        public TaskCompletionSource? Loading { get; set; }
        public HashSet<string> FailingCalls { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "import")
            {
                Imports.Add((string)args![0]!);
                if (Loading is not null) return new ValueTask<TValue>(Loading.Task.ContinueWith(_ => (TValue)(object)this));
                if (FailingImports-- > 0) return ValueTask.FromException<TValue>(new JSException("load failed"));
                return ValueTask.FromResult((TValue)(object)this);
            }
            Calls.Add((identifier, args ?? []));
            if (FailingCalls.Contains(identifier)) return ValueTask.FromException<TValue>(new JSException("call failed"));
            object? answer = identifier switch
            {
                "shiftAuth.getToken" => new { kind = TokenKind },
                "shiftAuth.handleRedirect" => Redirect,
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
