using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Handlers;
using ShiftSoftware.ShiftIdentity.Blazor.Providers;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using Xunit;
using static ShiftSoftware.ShiftIdentity.Blazor.IdentitySession;

namespace ShiftIdentity.Blazor.Tests;

public sealed class EndedSessionTests
{
    private const string Jane = "jane", Omar = "omar";

    [Fact]
    public async Task An_ended_session_keeps_the_user_of_the_page_and_sends_nothing()
    {
        var page = await Page.OpenAsync(Jane);

        await page.EndAsync();

        Assert.True(page.Session.Ended);
        Assert.Equal(0, page.UserChanges);
        Assert.True(await page.ShowsUserAsync());
        Assert.Null(await page.Session.GetTokenAsync());
        var error = await Assert.ThrowsAsync<SessionEndedException>(() => page.Http.GetAsync("orders"));
        Assert.Contains("Sign in", error.Message);
        Assert.Equal(1, page.Sent); // The one from before the end.
    }

    [Fact]
    public async Task After_the_same_user_signs_in_again_requests_go_out_with_the_new_token()
    {
        var page = await Page.OpenAsync(Jane);
        await page.EndAsync();

        await page.SignInAsync(Jane, "second");
        await page.Http.GetAsync("orders");

        Assert.False(page.Session.Ended);
        Assert.Equal(new[] { true, false }, page.EndedChanges);
        Assert.Equal((await page.Session.GetTokenAsync())!.Token, page.LastBearer);
        Assert.Equal(0, page.Js.Reloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_user_gets_a_new_page_and_nothing_is_sent_for_them_from_this_one(bool told)
    {
        var page = await Page.OpenAsync(Jane);
        var shown = page.Session.GetToken();

        await page.SignInAsync(Omar, "second", told);
        await Assert.ThrowsAsync<HttpRequestException>(() => page.Http.PostAsync("orders", new StringContent("typed by jane")));
        await Assert.ThrowsAsync<HttpRequestException>(() => page.Http.PostAsync("orders", new StringContent("typed by jane")));

        Assert.Equal(1, page.Js.Reloads);
        Assert.Equal(1, page.Sent);
        Assert.Null(await page.Session.GetTokenAsync());
        Assert.Equal(shown, page.Session.GetToken());
        Assert.Equal(0, page.UserChanges);
    }

    [Fact]
    public async Task Another_user_who_signs_in_after_the_end_also_gets_a_new_page()
    {
        var page = await Page.OpenAsync(Jane);
        await page.EndAsync();

        await page.SignInAsync(Omar, "second");

        Assert.Equal(1, page.Js.Reloads);
        await Assert.ThrowsAsync<SessionEndedException>(() => page.Http.GetAsync("orders"));
    }

    [Fact]
    public async Task A_sign_out_also_ends_the_wait_of_a_page_that_keeps_its_user()
    {
        var page = await Page.OpenAsync(Jane);
        await page.EndAsync();

        page.Session.SessionChanged(new("signedOut"));

        Assert.False(page.Session.Ended);
        Assert.Equal(1, page.UserChanges);
        Assert.False(await page.ShowsUserAsync());
    }

    // The access token of this app is still saved when the user signs out in another app that shares the cookie.
    [Fact]
    public async Task A_sign_out_in_another_app_signs_the_page_out_at_once()
    {
        var page = await Page.OpenAsync(Jane);

        page.Session.SessionChanged(new("signedOut"));

        Assert.Equal(1, page.UserChanges);
        Assert.NotNull(page.Storage.Read());
        Assert.False(await page.ShowsUserAsync());

        // The same user is back, and Login JS reports no change of the user.
        page.Session.SessionChanged(new("signedIn", Jane));

        Assert.True(page.UserChanges > 1);
        Assert.True(await page.ShowsUserAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_page_still_belongs_to_its_user_after_a_sign_out(bool told)
    {
        var page = await Page.OpenAsync(Jane);
        page.Session.SessionChanged(new("signedOut"));

        await page.SignInAsync(Omar, "second", told);

        await Assert.ThrowsAsync<HttpRequestException>(() => page.Http.PostAsync("orders", new StringContent("typed by jane")));
        Assert.Equal(1, page.Js.Reloads);
        Assert.Equal(1, page.Sent);
    }

    [Fact]
    public async Task An_app_can_sign_in_another_user_on_its_own_page()
    {
        var page = await Page.OpenAsync(Jane);
        await page.Session.LogOutAsync();

        await page.Session.StoreTokenAsync(Page.TokenOf(Omar, "second"));
        page.Session.SessionChanged(new("signedIn", Omar));
        await page.Http.GetAsync("orders");

        Assert.Equal(0, page.Js.Reloads);
        Assert.Equal(2, page.Sent);
        Assert.True(await page.ShowsUserAsync());
    }

    [Theory]
    [InlineData("temporarilyUnavailable")]
    [InlineData(null)] // Login JS did not load.
    public async Task A_page_that_opened_while_Identity_was_away_belongs_to_the_user_it_shows(string? answer)
    {
        var page = await Page.OpenAsync(Jane, tokenKind: answer);

        await page.SignInAsync(Omar, "second", told: false);

        await Assert.ThrowsAsync<HttpRequestException>(() => page.Http.PostAsync("orders", new StringContent("typed by jane")));
        Assert.Equal(1, page.Js.Reloads);
        Assert.Equal(0, page.Sent);
    }

    // Another tab removed the session, and the browser has not told this one yet.
    [Fact]
    public async Task A_request_that_finds_the_session_gone_first_asks_why()
    {
        var page = await Page.OpenAsync(Jane);
        await page.Storage.RemoveAsync();
        page.Js.TokenKind = "signInRequired";
        page.Js.OnCall = call => { if (call == "shiftAuth.getToken") page.Session.SessionChanged(new("ended", Jane, "endedElsewhere")); };

        await Assert.ThrowsAsync<SessionEndedException>(() => page.Http.GetAsync("orders"));

        Assert.True(page.Session.Ended);
        Assert.Equal(1, page.Sent);
    }

    [Fact]
    public async Task An_older_Login_JS_from_the_cache_still_gives_tokens()
    {
        var page = await Page.OpenAsync(Jane, olderLoginJs: true);

        Assert.Equal(1, page.Sent);
        Assert.NotEmpty(page.LastBearer!);
        Assert.Contains(page.Js.Calls, call => call.Name == "shiftAuth.onUserChange");
    }

    [Fact]
    public async Task Without_anybody_to_ask_for_a_sign_in_an_ended_session_is_a_sign_out()
    {
        var page = await Page.OpenAsync(Jane, asksForSignIn: false);

        await page.EndAsync();

        Assert.False(page.Session.Ended);
        Assert.True(page.UserChanges > 0);
        Assert.False(await page.ShowsUserAsync());
        await page.Http.GetAsync("public");
        Assert.Equal("", page.LastBearer ?? "");
    }

    [Fact]
    public async Task A_public_page_without_a_session_sends_its_requests()
    {
        var page = await Page.OpenAsync(null);

        await page.Http.GetAsync("public");

        Assert.Equal(1, page.Sent);
    }

    // Login JS keeps the session when the account must do a step first, for example MFA.
    [Fact]
    public async Task A_page_that_starts_with_a_session_nobody_accepts_does_not_take_the_user_as_signed_in()
    {
        var page = await Page.OpenAsync(Jane);
        page.Js.TokenKind = "signInRequired";

        await page.Session.GetTokenAsync();

        Assert.Null(page.Storage.Read());
        Assert.False(await page.ShowsUserAsync());
    }

    [Fact]
    public async Task An_ended_session_that_is_still_saved_stays_saved()
    {
        var page = await Page.OpenAsync(Jane);
        page.Js.TokenKind = "signInRequired";
        page.Session.SessionChanged(new("ended", Jane, "challenge"));

        await Assert.ThrowsAsync<SessionEndedException>(() => page.Http.GetAsync("orders"));

        Assert.NotNull(page.Storage.Read());
        Assert.True(page.Session.Ended);
    }

    [Theory]
    [InlineData("signedIn", null, null)]
    [InlineData("cancelled", null, null)]
    [InlineData("blocked", null, "Your browser blocked the sign-in window. Allow pop-ups for this site, then try again.")]
    [InlineData("refused", "invalidCode", "Sign-in could not be completed. Try again.")]
    [InlineData("temporarilyUnavailable", null, "We couldn't reach the sign-in service. Try again.")]
    public async Task The_window_says_why_there_is_no_session(string kind, string? reason, string? message)
    {
        var page = await Page.OpenAsync(Jane);
        page.Js.Window = new { kind, reason };

        Assert.Equal(message, await page.Service.LoginInWindowAsync(ownSignInPage: false));

        Assert.Null(Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.signInWithWindow").Args[0]);
    }

    [Fact]
    public async Task Identity_s_own_app_opens_its_sign_in_page_in_the_window()
    {
        var page = await Page.OpenAsync(Jane);

        await page.Service.LoginInWindowAsync(ownSignInPage: true);

        var call = Assert.Single(page.Js.Calls, call => call.Name == "shiftAuth.signInWithWindow");
        Assert.Contains("https://client.invalid/Identity/login", JsonSerializer.Serialize(call.Args[0]));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "This sign-in window is no longer needed. You can close it.")]
    public async Task The_page_in_the_window_never_opens_the_app(bool received, string? message)
    {
        var page = await Page.OpenAsync(null);
        page.Js.Redirect = new { kind = "window", received };

        Assert.Equal(message, await page.Service.GetTokenAsync());

        Assert.Empty(page.Navigation.Visits);
    }

    // The page that Identity returns to. The session from before can still be there.
    [Fact]
    public async Task The_return_from_a_sign_in_page_takes_the_new_user()
    {
        var page = await Page.OpenAsync(Jane);
        page.Js.Redirect = new { kind = "signedIn", returnUrl = "/orders" };
        page.Js.OnCall = call => { if (call == "shiftAuth.handleRedirect") page.Session.SessionChanged(new("signedIn", Omar)); };

        Assert.Null(await page.Service.GetTokenAsync());

        Assert.Equal(0, page.Js.Reloads);
        Assert.Equal("/orders", Assert.Single(page.Navigation.Visits));
        page.Session.SessionChanged(new("signedIn", Jane));
        Assert.Equal(1, page.Js.Reloads);
    }

    private sealed class Page
    {
        private readonly Transport transport = new();

        private Page(bool olderLoginJs)
        {
            Js.Older = olderLoginJs;
            var options = new ShiftIdentityBlazorOptions("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/", false);
            Session = new IdentitySession(Storage, Js, options);
            Service = new ShiftIdentityService(Navigation, Session, options);
            Http = new HttpClient(new TokenMessageHandlerWithAutoRefresh(Session) { InnerHandler = transport }) { BaseAddress = new("https://api.invalid/") };
            Session.Changed += () => UserChanges++;
        }

        public FakeBrowser Js { get; } = new();
        public MemoryTokenStorage Storage { get; } = new();
        public RecordingNavigation Navigation { get; } = new();
        public IdentitySession Session { get; }
        public ShiftIdentityService Service { get; }
        public HttpClient Http { get; }
        public int UserChanges { get; private set; }
        public List<bool> EndedChanges { get; } = [];
        public int Sent => transport.Sent;
        public string? LastBearer => transport.LastBearer;

        public static async Task<Page> OpenAsync(string? user, bool asksForSignIn = true, string? tokenKind = "tokenAvailable", bool olderLoginJs = false)
        {
            var page = new Page(olderLoginJs);
            if (asksForSignIn) page.Session.EndedChanged += () => page.EndedChanges.Add(page.Session.Ended);
            if (user is null) return page;
            await page.Storage.WriteAsync(TokenOf(user, "first"));
            Assert.True(await page.ShowsUserAsync());
            page.Js.TokenKind = tokenKind;
            if (tokenKind == "tokenAvailable") await page.Http.GetAsync("orders");
            else await Assert.ThrowsAnyAsync<Exception>(() => page.Http.GetAsync("orders"));
            return page;
        }

        public async Task<bool> ShowsUserAsync() =>
            (await new ShiftIdentityAuthStateProvider(Session).GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated;

        // What Login JS does when Identity refuses the session: it removes it, and tells the state before the user.
        public async Task EndAsync()
        {
            await Storage.RemoveAsync();
            Js.TokenKind = "signInRequired";
            Session.SessionChanged(new("ended", Jane, "invalidGrant"));
            Session.UserChanged(null);
        }

        public async Task SignInAsync(string user, string id, bool told = true)
        {
            await Storage.WriteAsync(TokenOf(user, id));
            Js.TokenKind = "tokenAvailable";
            if (!told) return;
            Session.SessionChanged(new("signedIn", user));
            Session.UserChanged(new { });
        }

        public static TokenDTO TokenOf(string user, string id)
        {
            var token = TestSessions.Token(id);
            token.UserData = new TokenUserDataDTO { ID = user };
            return token;
        }
    }

    private sealed class Transport : HttpMessageHandler
    {
        public int Sent { get; private set; }
        public string? LastBearer { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            LastBearer = request.Headers.Authorization?.Parameter;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class FakeBrowser : IJSRuntime, IJSObjectReference
    {
        public List<(string Name, object?[] Args)> Calls { get; } = [];
        public bool Older { get; set; }
        /// <summary>Null when the call fails.</summary>
        public string? TokenKind { get; set; } = "tokenAvailable";
        public Action<string>? OnCall { get; set; }
        public object Window { get; set; } = new { kind = "signedIn" };
        public object Redirect { get; set; } = new { kind = "refused" };
        public int Reloads => Calls.Count(call => call.Name == "location.reload");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "import") return ValueTask.FromResult((TValue)(object)this);
            Calls.Add((identifier, args ?? []));
            if (Older && identifier == "shiftAuth.onSessionChange") throw new JSException("Could not find 'shiftAuth.onSessionChange'.");
            OnCall?.Invoke(identifier);
            if (identifier == "shiftAuth.getToken" && TokenKind is null) throw new JSException("Failed to fetch dynamically imported module.");
            object? answer = identifier switch
            {
                "shiftAuth.getToken" => new { kind = TokenKind },
                "shiftAuth.signInWithWindow" => Window,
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

        public List<string> Visits { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options) => Visits.Add(uri);
    }
}
