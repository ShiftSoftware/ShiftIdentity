using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Handlers;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

[Trait("Category", "Ui")]
public sealed class IdentitySessionTests
{
    [Theory]
    [InlineData(false, -60)]
    [InlineData(true, -60)]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public async Task Read_renews_expired_near_expiry_or_missing_access_once(bool ownClient, int seconds)
    {
        var renewed = Token("renewed");
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(renewed)));
        using var host = new IdentitySessionTestHost(ownClient, http);
        var original = Token("original", seconds);
        if (seconds == 0) original.Token = "";
        await host.Storage.WriteAsync(original);
        Assert.Equal(renewed.Token, (await host.Session.GetTokenAsync())?.Token);
        Assert.Equal(renewed.Token, (await host.Session.GetTokenAsync())?.Token);
        Assert.Equal("renewed", host.Storage.Read()?.RefreshToken);
        Assert.Equal(1, http.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Current_access_and_empty_storage_do_not_renew(bool ownClient)
    {
        using var http = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new IdentitySessionTestHost(ownClient, http);
        Assert.Null(await host.Session.GetTokenAsync());
        var token = Token("current");
        await host.Session.StoreTokenAsync(token);
        Assert.Same(token, await host.Session.GetTokenAsync());
        Assert.Equal(0, http.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_reads_share_one_renewal_and_all_receive_new_access(bool ownClient)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RenewalHttp(() => pending.Task);
        using var host = new IdentitySessionTestHost(ownClient, http);
        await host.Storage.WriteAsync(Token("expired", -60));
        var reads = Enumerable.Range(0, 32).Select(_ => Task.Run(host.Session.GetTokenAsync)).ToArray();
        await http.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var renewed = Token("renewed");
        pending.SetResult(RenewalHttp.Success(renewed));
        var results = await Task.WhenAll(reads);
        Assert.All(results, token => Assert.Equal(renewed.Token, token?.Token));
        Assert.Equal(1, http.Calls);
    }

    [Theory]
    [InlineData(false, AuthPurpose.None, false)]
    [InlineData(true, AuthPurpose.None, false)]
    [InlineData(false, AuthPurpose.Mfa, true)]
    [InlineData(true, AuthPurpose.Mfa, true)]
    [InlineData(false, AuthPurpose.MfaEnrollment, false)]
    [InlineData(true, AuthPurpose.MfaEnrollment, false)]
    [InlineData(false, AuthPurpose.ChangePassword, true)]
    [InlineData(true, AuthPurpose.ChangePassword, true)]
    public async Task Restricted_or_nonrenewable_token_is_returned_as_is_without_refresh(bool ownClient, AuthPurpose purpose, bool refresh)
    {
        using var http = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new IdentitySessionTestHost(ownClient, http);
        var token = Token("temporary", -60); token.Flow = purpose;
        if (!refresh) token.RefreshToken = "";
        // v2 flows reject these on StoreTokenAsync; persisted restricted data must never be renewed either.
        await host.Storage.WriteAsync(token);
        Assert.Same(token, await host.Session.GetTokenAsync());
        Assert.False(await host.Session.RenewAsync());
        Assert.Equal(0, http.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refused_refresh_returns_null_and_removes_storage(bool ownClient)
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        using var host = new IdentitySessionTestHost(ownClient, http);
        var token = Token("expired", -60); await host.Storage.WriteAsync(token);
        Assert.Null(await host.Session.GetTokenAsync());
        Assert.Null(host.Storage.Read());
        Assert.Equal(1, http.Calls);
        // The host confirmed that it runs this release before the session ended.
        Assert.Equal(1, http.ReleaseChecks);
    }

    // An Identity host on an older release has v2/refresh when its authority is on, and it refuses every app's session
    // there (400). It has no v2/app-code/token, so the release check answers 404: the package stops with the upgrade
    // error and keeps the session, which the other apps that share it still use.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refusal_from_an_older_identity_host_stops_with_the_upgrade_error_and_keeps_the_session(bool ownClient)
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        http.ReleaseCheck = RenewalHttp.Missing;
        using var host = new IdentitySessionTestHost(ownClient, http);
        var token = Token("expired", -60);
        await host.Storage.WriteAsync(token);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        var error = await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(() => host.Session.GetTokenAsync());

        Assert.Equal("https://identity.invalid/api/identity/v2/app-code/token", error.Address.AbsoluteUri);
        Assert.Same(token, host.Storage.Read());
        Assert.Equal(0, notifications);
        Assert.Equal(1, http.ReleaseChecks);
    }

    // The release check gets no clear answer. The refusal may come from an older host, so the session stays until a
    // later renewal asks again.
    [Theory]
    [InlineData("network")]
    [InlineData("unavailable")]
    [InlineData("gateway")]
    public async Task A_refusal_without_a_clear_release_check_keeps_the_session(string check)
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        http.ReleaseCheck = check switch
        {
            "network" => () => throw new HttpRequestException("Synthetic failure"),
            "unavailable" => () => RenewalHttp.Refused(AuthenticationFailure.Unavailable),
            _ => () => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>gateway</html>") },
        };
        using var host = new IdentitySessionTestHost(false, http);
        var token = Token("expired", -60);
        await host.Storage.WriteAsync(token);

        var read = await host.Session.ReadAsync();

        Assert.Null(read.Token);
        Assert.True(read.Unavailable);
        Assert.Same(token, host.Storage.Read());
        Assert.Equal(1, http.ReleaseChecks);
    }

    // The Identity host gives no answer while the access token has run out (a tab that was hidden for a while). The app
    // must not be told that the user signed out: it would leave the page for its sign-in page, and unsaved work is lost.
    [Theory]
    [InlineData("network")]
    [InlineData("unavailable")]
    [InlineData("gateway")]
    public async Task An_unanswered_renewal_does_not_tell_the_app_that_the_user_signed_out(string failure)
    {
        using var http = new RenewalHttp(() => failure switch
        {
            "network" => throw new HttpRequestException("Synthetic failure"),
            "unavailable" => Task.FromResult(RenewalHttp.Refused(AuthenticationFailure.Unavailable)),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>gateway</html>") }),
        });
        using var host = new IdentitySessionTestHost(false, http);
        await host.Session.StoreTokenAsync(Token("current"));
        var expired = Token("expired", -60);
        await host.Storage.WriteAsync(expired);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        var read = await host.Session.ReadAsync();

        Assert.Null(read.Token);
        Assert.True(read.Unavailable);
        Assert.Equal(0, notifications);
        Assert.Same(expired, host.Storage.Read());
        Assert.Equal(0, http.ReleaseChecks);
    }

    // The same case seen from an app's API call. The request fails as a network failure does, before it is sent: with no
    // token the API would answer 401, and the handler would then remove a session that is still good.
    [Fact]
    public async Task An_unanswered_renewal_fails_the_request_before_it_is_sent_and_keeps_the_session()
    {
        using var http = new RenewalHttp(() => throw new HttpRequestException("Synthetic failure"));
        using var host = new IdentitySessionTestHost(false, http);
        await host.Session.StoreTokenAsync(Token("current"));
        var expired = Token("expired", -60);
        await host.Storage.WriteAsync(expired);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;
        using var context = new Bunit.BunitContext();
        context.JSInterop.Mode = Bunit.JSRuntimeMode.Loose;
        var messages = new MessageService(context.JSInterop.JSRuntime, host.Session);
        using var handler = new TokenMessageHandlerWithAutoRefresh(host.Session, messages) { InnerHandler = new NoResource() };
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("https://resource.invalid/data", TestContext.Current.CancellationToken));

        Assert.Same(expired, host.Storage.Read());
        Assert.Equal(0, notifications);
        Assert.Empty(context.JSInterop.Invocations);
    }

    // A renewal that asks for a step (the account now owes one) is an answer. When the access token has run out, the app
    // is told, so that the user can sign in again and take the step. Retrying the renewal would never help.
    [Fact]
    public async Task A_renewal_that_asks_for_a_step_tells_the_app_when_the_access_token_has_run_out()
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Challenge()));
        using var host = new IdentitySessionTestHost(false, http);
        await host.Session.StoreTokenAsync(Token("current"));
        var expired = Token("expired", -60);
        await host.Storage.WriteAsync(expired);
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        var read = await host.Session.ReadAsync();

        Assert.Null(read.Token);
        Assert.False(read.Unavailable);
        Assert.Equal(1, notifications);
        Assert.Same(expired, host.Storage.Read());
        Assert.Equal(0, http.ReleaseChecks);
    }

    // Two apps share the refresh cookie. This app's access token has run out, and while it renews, the other app renews
    // too and saves its own refresh token. This app must not report a sign-out: its next request would go out with no
    // token, and the 401 would delete the cookie that the other app has just saved. It renews once more from the cookie.
    [Fact]
    public async Task A_sibling_app_that_renews_at_the_same_moment_does_not_sign_the_user_out()
    {
        BrowserStorageRuntime? browser = null;
        using var http = new RenewalHttp(() =>
        {
            if (browser!.RefreshCookie == "expired")
            {
                browser.RefreshCookie = "sibling";

                return Task.FromResult(RenewalHttp.Success(Token("late")));
            }

            return Task.FromResult(RenewalHttp.Success(Token("again")));
        });
        using var host = new IdentitySessionTestHost(false, http, browser: true, cookie: true);
        browser = host.Browser;
        await host.Session.StoreTokenAsync(Token("current"));
        await host.Storage.WriteAsync(Token("expired", -60));

        var read = await host.Session.ReadAsync();

        Assert.Equal("again", read.Token?.RefreshToken);
        Assert.False(read.Unavailable);
        Assert.Equal("again", host.Browser.RefreshCookie);
        Assert.Equal(new[] { "expired", "sibling" }, http.RefreshTokens);
    }

    // The other app saves a new refresh token during both renewals. The session stays, and the app is not told that the
    // user signed out. The read reports a renewal without an answer, and the next read renews the session.
    [Fact]
    public async Task A_session_replaced_during_both_renewals_stays_and_the_next_read_renews_it()
    {
        BrowserStorageRuntime? browser = null;
        using var http = new RenewalHttp(() =>
        {
            if (browser!.RefreshCookie is "expired" or "sibling")
            {
                browser.RefreshCookie = browser.RefreshCookie == "expired" ? "sibling" : "sibling-again";

                return Task.FromResult(RenewalHttp.Success(Token("late")));
            }

            return Task.FromResult(RenewalHttp.Success(Token("again")));
        });
        using var host = new IdentitySessionTestHost(false, http, browser: true, cookie: true);
        browser = host.Browser;
        await host.Session.StoreTokenAsync(Token("current"));
        await host.Storage.WriteAsync(Token("expired", -60));
        var notifications = 0;
        host.Auth.AuthenticationStateChanged += _ => notifications++;

        var read = await host.Session.ReadAsync();

        Assert.Null(read.Token);
        Assert.True(read.Unavailable);
        Assert.Equal(0, notifications);
        Assert.Equal("sibling-again", host.Browser.RefreshCookie);

        var next = await host.Session.ReadAsync();

        Assert.Equal("again", next.Token?.RefreshToken);
        Assert.Equal(new[] { "expired", "sibling", "sibling-again" }, http.RefreshTokens);
    }

    [Theory]
    [InlineData("unavailable", false)]
    [InlineData("unavailable", true)]
    [InlineData("network", false)]
    [InlineData("network", true)]
    [InlineData("timeout", false)]
    [InlineData("timeout", true)]
    [InlineData("json", false)]
    [InlineData("json", true)]
    [InlineData("gateway", false)]
    [InlineData("gateway", true)]
    public async Task V2_unavailable_keeps_credentials_and_only_returns_current_access(string failure, bool expired)
    {
        using var http = new RenewalHttp(() => failure switch
        {
            "network" => throw new HttpRequestException("Synthetic failure"),
            "timeout" => throw new TaskCanceledException("Synthetic timeout"),
            "json" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("not JSON") }),
            // A gateway's own page while the host restarts: not the API's JSON at all.
            "gateway" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
                { Content = new StringContent("<html>gateway</html>", System.Text.Encoding.UTF8, "text/html") }),
            _ => Task.FromResult(RenewalHttp.Refused(AuthenticationFailure.Unavailable))
        });
        using var host = new IdentitySessionTestHost(false, http);
        var token = Token("original", expired ? -60 : 600); await host.Storage.WriteAsync(token);
        Assert.False(await host.Session.RenewAsync());
        Assert.Same(token, host.Storage.Read());
        Assert.Equal(expired ? null : token.Token, (await host.Session.GetTokenAsync())?.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_identity_host_without_v2_refresh_stops_with_an_upgrade_error_and_keeps_the_session(bool ownClient)
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Missing()));
        using var host = new IdentitySessionTestHost(ownClient, http);
        var token = Token("expired", -60); await host.Storage.WriteAsync(token);
        var error = await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(() => host.Session.GetTokenAsync());
        Assert.Equal("https://identity.invalid/api/identity/v2/refresh", error.Address.AbsoluteUri);
        Assert.Contains("https://identity.invalid/api/identity/v2/refresh", error.Message);
        Assert.Contains("ShiftIdentity " + error.RequiredRelease + " (the release of this app) or later", error.Message);
        Assert.Contains("authority", error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.RequiredRelease));
        Assert.DoesNotContain("+", error.RequiredRelease);
        // No quiet sign-out: the session stays, and the next read asks again and fails the same way.
        Assert.Same(token, host.Storage.Read());
        await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(() => host.Session.GetTokenAsync());
        Assert.Equal(2, http.Calls);
    }

    public static TheoryData<bool, bool, string> RenewalRaces => new(
        from ownClient in new[] { false, true }
        from refused in new[] { false, true }
        from action in new[] { "logout", "login", "same-credentials-login", "another-tab-refresh" }
        select (ownClient, refused, action));

    [Theory]
    [MemberData(nameof(RenewalRaces))]
    public async Task Logout_or_new_login_wins_over_inflight_renewal(bool ownClient, bool refused, string action)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RenewalHttp(() => pending.Task);
        using var host = new IdentitySessionTestHost(ownClient, http);
        var original = Token("original", 8);
        await host.Session.StoreTokenAsync(original);
        var reading = host.Session.GetTokenAsync();
        await http.Started.Task;
        TokenDTO? newer = null;
        if (action == "logout") await host.Session.RemoveTokenAsync();
        else
        {
            newer = action == "same-credentials-login" ? original : Token("new-login");
            if (action == "another-tab-refresh")
            {
                newer.Token = original.Token;
                await host.Storage.WriteAsync(newer);
            }
            else await host.Session.StoreTokenAsync(newer);
        }
        pending.SetResult(refused ? RenewalHttp.Refused() : RenewalHttp.Success(Token("late")));
        Assert.Equal(newer?.RefreshToken, (await reading)?.RefreshToken);
        Assert.Same(newer, host.Storage.Read());
        Assert.Equal(1, http.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Cookie_session_from_sibling_app_renews_with_missing_or_empty_local_access(bool ownClient, bool emptyLocal)
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(Token("renewed"))));
        using var host = new IdentitySessionTestHost(ownClient, http, browser: true, cookie: true);
        host.Browser.RefreshCookie = "sibling-refresh";
        if (emptyLocal) await host.Storage.WriteAsync(new TokenDTO { Token = "" });
        Assert.Equal("renewed", (await host.Session.GetTokenAsync())?.RefreshToken);
        Assert.Equal("renewed", host.Browser.RefreshCookie);
        Assert.Equal(1, http.Calls);
        Assert.Contains("domain=.example.invalid;", Assert.Single(host.Browser.CookieWrites));
        Assert.Contains("path=/;", host.Browser.CookieWrites[0]);
        Assert.Contains("max-age=3600;", host.Browser.CookieWrites[0]);
    }

    // The v2 flows continue a step by its handle and never store a step token, so the session refuses one and the
    // sibling app's cookie stays as it was.
    [Fact]
    public async Task Cookie_session_refuses_a_step_token_and_logout_removes_both_parts()
    {
        using var http = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new IdentitySessionTestHost(false, http, browser: true, cookie: true);
        host.Browser.RefreshCookie = "sibling-refresh";
        var token = Token("step", -60); token.Flow = AuthPurpose.Mfa; token.RefreshToken = "";
        await Assert.ThrowsAsync<ArgumentException>(() => host.Session.StoreTokenAsync(token));
        Assert.Equal("sibling-refresh", host.Browser.RefreshCookie);
        Assert.Empty(host.Browser.CookieWrites);
        Assert.Empty(host.Browser.Local);
        Assert.Equal(0, http.Calls);
        await host.Session.RemoveTokenAsync();
        Assert.Null(host.Browser.RefreshCookie); Assert.Empty(host.Browser.Local);
        Assert.Contains("domain=.example.invalid;", Assert.Single(host.Browser.CookieWrites));
    }

    [Fact]
    public async Task Expired_cookie_cannot_use_the_refresh_copy_in_local_storage()
    {
        using var http = new RenewalHttp(() => throw new InvalidOperationException("Unexpected renewal"));
        using var host = new IdentitySessionTestHost(false, http, browser: true, cookie: true);
        await host.Storage.WriteAsync(Token("original", -60));
        host.Browser.RefreshCookie = null;
        Assert.Null((await host.Session.GetTokenAsync())?.RefreshToken);
        Assert.Equal(0, http.Calls);
    }

    [Fact]
    public async Task Local_storage_registration_persists_reads_and_removes_the_token()
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(Token("renewed"))));
        using var host = new IdentitySessionTestHost(false, http, browser: true);
        await host.Storage.WriteAsync(Token("expired", -60));
        Assert.Equal("renewed", (await host.Session.GetTokenAsync())?.RefreshToken);
        Assert.Equal(host.Storage.Read()?.Token, host.Session.GetToken());
        Assert.Single(host.Browser.Local); Assert.Empty(host.Browser.CookieWrites);
        await host.Session.RemoveTokenAsync();
        Assert.Empty(host.Browser.Local);
    }

    [Theory]
    [InlineData("purpose")]
    [InlineData("schema")]
    [InlineData("lifetime")]
    [InlineData("expired")]
    [InlineData("refresh")]
    [InlineData("malformed")]
    public async Task V2_rejects_invalid_stores_and_renewal_payloads(string problem)
    {
        var invalid = Token("invalid", problem == "expired" ? -60 : 600,
            problem == "schema" ? "1" : "2", problem == "purpose" ? "operation" : "access");
        if (problem == "lifetime") invalid.TokenLifeTimeInSeconds = 901;
        if (problem == "refresh") invalid.RefreshToken = "";
        if (problem == "malformed") invalid.Token = "opaque-operation";
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(invalid)));
        using var host = new IdentitySessionTestHost(false, http);
        await Assert.ThrowsAsync<ArgumentException>(() => host.Session.StoreTokenAsync(invalid));
        var original = Token("original", -60); await host.Storage.WriteAsync(original);
        Assert.Null(await host.Session.GetTokenAsync());
        Assert.Same(original, host.Storage.Read());
    }

    [Fact]
    public async Task Dead_session_401_removes_the_token_and_tells_the_app()
    {
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Refused()));
        using var host = new IdentitySessionTestHost(false, http);
        await host.Storage.WriteAsync(Token("expired", -60));
        var notifications = 0; host.Auth.AuthenticationStateChanged += _ => notifications++;
        using var context = new Bunit.BunitContext(); context.JSInterop.Mode = Bunit.JSRuntimeMode.Loose;
        var messages = new MessageService(context.JSInterop.JSRuntime, host.Session);
        using var handler = new TokenMessageHandlerWithAutoRefresh(host.Session, messages) { InnerHandler = new UnauthorizedResource() };
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync("https://resource.invalid/data", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // The refused renewal ends the session and tells the app, so an app that guards its pages shows sign-in.
        Assert.Null(host.Storage.Read()); Assert.True(notifications > 0);
        Assert.False((await host.Auth.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated);
        Assert.NotEmpty(context.JSInterop.Invocations);
    }

    [Fact]
    public void The_default_registration_addresses_the_identity_api_root()
    {
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddSingleton<IJSRuntime>(new BrowserStorageRuntime());
        registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/");
        using var provider = registrations.BuildServiceProvider();
        // The configured base URL ends with api/; the v2 addresses start at the root above it.
        Assert.Equal(new Uri("https://identity.invalid/"), provider.GetRequiredService<ShiftIdentityHttpClient>().BaseAddress);
    }

    [Fact]
    public void Session_is_sealed_with_only_the_five_public_operations_and_no_public_constructor()
    {
        Assert.True(typeof(IdentitySession).IsSealed);
        Assert.Empty(typeof(IdentitySession).GetConstructors());
        Assert.Equal(new[] { "GetToken", "GetTokenAsync", "LogOutAsync", "RemoveTokenAsync", "StoreTokenAsync" },
            typeof(IdentitySession).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance)
                .Select(m => m.Name).Order().ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_refused_reads_share_the_same_failure(bool ownClient)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RenewalHttp(() => pending.Task);
        using var host = new IdentitySessionTestHost(ownClient, http);
        await host.Storage.WriteAsync(Token("expired", -60));
        var reads = Enumerable.Range(0, 16).Select(_ => host.Session.GetTokenAsync()).ToArray();
        Assert.Equal(1, http.Calls);
        pending.SetResult(RenewalHttp.Refused());
        Assert.All(await Task.WhenAll(reads), Assert.Null);
        Assert.Equal(1, http.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logout_wins_when_renewal_is_already_writing_to_slow_storage(bool ownClient)
    {
        var storage = new SlowStorage();
        using var http = new RenewalHttp(() => Task.FromResult(RenewalHttp.Success(Token("renewed"))));
        using var host = new IdentitySessionTestHost(ownClient, http, storage);
        var reading = host.Session.GetTokenAsync();
        await storage.Writing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var logout = host.Session.RemoveTokenAsync();
        storage.AllowWrite.SetResult();
        await Task.WhenAll(reading, logout);
        Assert.Null(storage.Read());
        Assert.Null(await host.Session.GetTokenAsync());
    }

    [Fact]
    public async Task Preview_registration_isolates_credentials_between_server_circuits()
    {
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddIdentityAdmissionSession(_ => new HttpClient());
        using var provider = registrations.BuildServiceProvider();
        using var first = provider.CreateScope(); using var second = provider.CreateScope();
        var session = first.ServiceProvider.GetRequiredService<IdentitySession>();
        await session.StoreTokenAsync(Token("first-circuit"));
        Assert.Equal("first-circuit", (await session.GetTokenAsync())?.RefreshToken);
        Assert.Null(await second.ServiceProvider.GetRequiredService<IdentitySession>().GetTokenAsync());
    }

    [Fact]
    public async Task Development_registration_uses_its_own_key_and_removes_malformed_storage()
    {
        var browser = new BrowserStorageRuntime();
        var registrations = new ServiceCollection();
        registrations.AddLogging(); registrations.AddSingleton<IJSRuntime>(browser);
        registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/", "https://client.invalid/");
        registrations.AddIdentityAdmissionSession(_ => new HttpClient(), "identity-development-run");
        using var provider = registrations.BuildServiceProvider();
        var session = provider.GetRequiredService<IdentitySession>();
        browser.Local["token"] = "production storage is separate";
        await session.StoreTokenAsync(Token("development"));
        Assert.Equal("development", (await session.GetTokenAsync())?.RefreshToken);
        browser.Local["identity-development-run"] = "broken JSON";
        Assert.Null(await session.GetTokenAsync());
        Assert.Equal("production storage is separate", Assert.Single(browser.Local).Value);
    }

    private sealed class SlowStorage : IIdentityTokenStorage
    {
        private TokenDTO? token = Token("expired", -60);
        public TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TokenDTO? Read() => token;
        public Task<TokenDTO?> ReadAsync() => Task.FromResult(token);
        public async Task WriteAsync(TokenDTO value)
        {
            Writing.TrySetResult();
            await AllowWrite.Task;
            token = value;
        }
        public Task RemoveAsync() { token = null; return Task.CompletedTask; }
    }

    private sealed class NoResource : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The request must not be sent: " + request.RequestUri);
    }

    private sealed class UnauthorizedResource : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.True(string.IsNullOrWhiteSpace(request.Headers.Authorization?.Parameter));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }

    internal static TokenDTO Token(string id, int seconds = 600, string schema = "2", string purpose = "access")
    {
        string Encode(object value) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new()
        {
            Token = Encode(new { alg = "none" }) + "." + Encode(new { shift_schema = schema, shift_purpose = purpose,
                exp = DateTimeOffset.UtcNow.AddSeconds(seconds).ToUnixTimeSeconds(), jti = id }) + ".",
            RefreshToken = id, TokenLifeTimeInSeconds = 600, RefreshTokenLifeTimeInSeconds = 3600
        };
    }
}
