using Bunit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using MudBlazor;
using OtpNet;
using ShiftIdentity.Auth.Sample.Data;
using ShiftIdentity.Auth.Sample.Web.Api;
using ShiftIdentity.Auth.Sample.Web.Components;
using ShiftIdentity.Auth.Sample.Web.Pages;
using ShiftSoftware.ShiftBlazor.Extensions;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Xunit;

namespace ShiftIdentity.Auth.Sample.Tests;

/// <summary>
/// The pages of the sample's UI against the sample's own API, so a page that reads an answer wrongly fails here. Only the
/// browser's storage is replaced.
/// </summary>
public sealed class PageTests : BunitContext, IAsyncLifetime
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    private readonly SampleHost host = new();
    private readonly Wire wire = new();
    private readonly MemoryStorage storage = new();

    private AccountClient Account => Services.GetRequiredService<AccountClient>();

    private string Address => Services.GetRequiredService<NavigationManager>().Uri;

    // A first render takes longer than bUnit's one second on a busy machine. A wait ends as soon as it holds.
    [ModuleInitializer]
    internal static void WaitLonger() => DefaultWaitTimeout = TimeSpan.FromSeconds(30);

    public ValueTask InitializeAsync()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddShiftBlazor(x => x.ShiftConfiguration = o => o.BaseAddress = "http://localhost/");

        // bUnit's own stand-ins only throw. The app registers the real ones.
        Services.RemoveAll<IAuthorizationService>();
        Services.RemoveAll<IAuthorizationPolicyProvider>();
        Services.AddAccountClient();

        Services.AddScoped<ISessionStorage>(_ => storage);
        Services.AddScoped(_ => host.CreateClient(wire));

        return ValueTask.CompletedTask;
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await DisposeAsync();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task Sign_in_shows_what_is_wrong_and_then_opens_the_page_that_was_asked_for()
    {
        await RegisterAsync();
        await Account.SignOutAsync();

        Services.GetRequiredService<NavigationManager>().NavigateTo("sign-in?returnTo=devices");

        var page = Render<SignIn>();

        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("Password is required.", page.Markup));

        await TypeAsync(page, "Username", Phone);
        await TypeAsync(page, "Password", "another long password");

        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The phone, the email or the password is wrong.", page.Markup));
        Assert.Null(storage.Tokens);

        await TypeAsync(page, "Password", Password);

        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Equal("http://localhost/devices", Address));
        Assert.NotNull(storage.Tokens);
    }

    [Fact]
    public async Task Sign_in_asks_for_the_authenticator_before_it_has_any_tokens()
    {
        await RegisterAsync();

        var app = await SetUpAuthenticatorAsync();

        await Account.SignOutAsync();
        await host.ForgetLastMfaCodeAsync();

        var page = Render<SignIn>();

        await TypeAsync(page, "Username", Phone);
        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.Equal("Your authenticator", page.Find("h1").TextContent));
        Assert.Null(storage.Tokens);

        await TypeAsync(page, "Code", "000000");
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The code is wrong.", page.Markup));

        await TypeAsync(page, "Code", app.ComputeTotp());
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.NotNull(storage.Tokens));
    }

    [Fact]
    public async Task Sign_in_asks_for_a_new_password_when_the_account_must_set_one()
    {
        await RegisterAsync();
        await Account.SignOutAsync();
        await RequireNewPasswordAsync();

        var page = Render<SignIn>();

        await TypeAsync(page, "Username", Phone);
        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.Equal("A new password", page.Find("h1").TextContent));

        await TypeAsync(page, "NewPassword", Password);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The new password is the current one.", page.Markup));

        await TypeAsync(page, "NewPassword", "a short walk by the sea");
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.NotNull(storage.Tokens));
    }

    [Fact]
    public async Task Sign_in_starts_again_when_the_account_changed_during_a_step()
    {
        const string newPassword = "a short walk by the sea";

        await RegisterAsync();
        await Account.SignOutAsync();
        await RequireNewPasswordAsync();

        var page = Render<SignIn>();

        await TypeAsync(page, "Username", Phone);
        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.Equal("A new password", page.Find("h1").TextContent));

        // Meanwhile the customer sets one on another device.
        Assert.True((await Account.ForgotPasswordAsync(PhoneOrEmail.Of(Phone))).Succeeded);
        Assert.True((await Account.ResetPasswordAsync(PhoneOrEmail.Of(Phone), host.Codes.Last, newPassword)).Succeeded);

        await TypeAsync(page, "NewPassword", "a third walk in the hills");
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.Contains("Start again.", page.Markup));
        Assert.Equal("Sign in", page.Find("h1").TextContent);

        await TypeAsync(page, "Password", newPassword);
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.NotNull(storage.Tokens));
    }

    [Fact]
    public async Task Sign_in_takes_a_code_for_the_phone_it_was_sent_to()
    {
        await RegisterAsync();
        await Account.SignOutAsync();

        var page = Render<SignIn>();

        await page.InvokeAsync(() => page.Find(".use-code").Click());
        await TypeAsync(page, "Identifier", Phone);
        await SubmitAsync(page);
        page.WaitForElement("#Code");

        // Another phone is another code.
        await TypeAsync(page, "Identifier", "+964 750 123 4568");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("#Code")));

        await TypeAsync(page, "Identifier", Phone);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("A code was sent a moment ago.", page.Markup));
    }

    [Fact]
    public async Task The_profile_is_shown_and_saved_and_a_refusal_keeps_what_was_typed()
    {
        await RegisterAsync();

        var page = RenderWithPopovers<Profile>();

        page.WaitForAssertion(() => Assert.Equal("Erbil", page.Find("#City").GetAttribute("value")));
        Assert.Contains(Phone, page.Markup);
        Assert.Contains("Kurdish", page.Markup);

        var tooLong = new string('x', 101);

        await TypeAsync(page, "City", tooLong);
        await SaveAsync(page);
        page.WaitForAssertion(() => Assert.Contains("City can be at most 100 characters long.", page.Find(".mud-input-helper-text.mud-input-error").TextContent));
        Assert.Equal(tooLong, page.Find("#City").GetAttribute("value"));

        await TypeAsync(page, "City", "Duhok");
        await SaveAsync(page);
        page.WaitForAssertion(() => Assert.DoesNotContain("at most 100 characters", page.Markup));

        var customer = await host.CustomerAsync();

        Assert.Equal(("Duhok", "ku"), (customer.City, customer.PreferredLanguage));
    }

    [Fact]
    public async Task The_password_is_changed_with_a_code_of_the_authenticator_and_this_device_stays_signed_in()
    {
        const string newPassword = "a short walk by the sea";

        await RegisterAsync();

        var app = await SetUpAuthenticatorAsync();
        var before = storage.Tokens;

        await host.ForgetLastMfaCodeAsync();

        var page = Render<ChangePassword>();

        await TypeAsync(page, "CurrentPassword", "another long password");
        await TypeAsync(page, "NewPassword", Password);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The password is wrong.", page.Markup));

        await TypeAsync(page, "CurrentPassword", Password);
        await SubmitAsync(page);
        page.WaitForElement("#PasswordCode");

        // The code is right, and the new password is not: the next press goes on from there.
        await TypeAsync(page, "PasswordCode", app.ComputeTotp());
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The new password is the current one.", page.Markup));

        await TypeAsync(page, "NewPassword", newPassword);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Equal("", page.Find("#NewPassword").GetAttribute("value") ?? ""));

        Assert.NotEqual(before, storage.Tokens);
        Assert.True((await Account.MeAsync()).Succeeded);
        Assert.Equal(StepKind.Authenticator, (await Account.SignInAsync(Phone, newPassword)).Body?.Challenge?.Step);
    }

    [Fact]
    public async Task The_authenticator_is_set_up_replaced_and_turned_off()
    {
        await RegisterAsync();

        var page = Render<Authenticator>();

        page.WaitForElement("#Password");
        await TypeAsync(page, "Password", "another long password");
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The password is wrong.", page.Markup));

        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);

        var app = Shown(page);

        await TypeAsync(page, "Code", app.ComputeTotp());
        await SubmitAsync(page);
        page.WaitForElement(".turn-off");

        // Another one in its place, with a code of the first.
        await host.ForgetLastMfaCodeAsync();
        await TypeAsync(page, "Code", app.ComputeTotp());
        await SubmitAsync(page);

        app = Shown(page);

        await TypeAsync(page, "Code", app.ComputeTotp());
        await SubmitAsync(page);
        page.WaitForElement(".turn-off");

        await host.ForgetLastMfaCodeAsync();
        await TypeAsync(page, "Code", app.ComputeTotp());
        await page.InvokeAsync(() => page.Find(".turn-off").Click());
        page.WaitForElement("#Password");

        Assert.False((await Account.MfaStatusAsync()).Body!.Enrolled);
    }

    // The authenticator app, with the key that the page shows.
    private static Totp Shown(IRenderedComponent<IComponent> page)
    {
        return new(Base32Encoding.ToBytes(page.WaitForElement(".manual-key").TextContent));
    }

    [Fact]
    public async Task The_devices_are_listed_and_the_others_signed_out()
    {
        await RegisterAsync();

        var other = storage.Tokens!;

        storage.DeviceID = "another-device";

        await Account.SignInAsync(Phone, Password);

        var page = Render<Devices>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".device").Count));

        await page.InvokeAsync(() => page.Find(".sign-out-others").Click());
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".device")));
        Assert.True((await Account.MeAsync()).Succeeded);

        storage.Tokens = other;

        Assert.False((await Account.MeAsync()).Succeeded);
        Assert.Null(storage.Tokens);
    }

    [Fact]
    public async Task A_customer_goes_to_Google_and_comes_back_signed_in_to_the_page_they_asked_for()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();

        navigation.NavigateTo("sign-in?returnTo=devices");

        var page = Render<SignIn>();

        await page.InvokeAsync(() => page.Find(".google").Click());
        page.WaitForAssertion(() => Assert.StartsWith("https://accounts.google.com/", Address));

        // The browser at Google, then at the API, which sends it on to the sign-in page.
        var back = await BackFromGoogleAsync(Address);

        Assert.StartsWith("http://localhost:5181/sign-in#google=", back);
        Assert.Null(storage.Tokens);

        navigation.NavigateTo("http://localhost/" + new Uri(back).PathAndQuery.TrimStart('/') + new Uri(back).Fragment);
        page = Render<SignIn>();

        page.WaitForAssertion(() => Assert.Equal("http://localhost/devices", Address));
        Assert.NotNull(storage.Tokens);
        Assert.Null(storage.Started);
        Assert.Equal("person@example.com", (await host.CustomerAsync()).Email);
    }

    [Theory]
    [InlineData("google-error=InvalidGrant", "was cancelled, or did not work")]
    [InlineData("google-error=Expired", "took too long")]
    [InlineData("google-error=Unavailable", "cannot be reached now")]
    [InlineData("google=a-handle", "was not started here")]
    [InlineData("microsoft=a-handle", "was not started here")]
    [InlineData("anything=else", null)]
    public async Task What_the_browser_came_back_with_is_said_and_leaves_the_address(string fragment, string? says)
    {
        // Another provider's sign-in is waiting in this tab, or none.
        if (fragment.StartsWith("microsoft"))
            Assert.True((await Account.StartProviderAsync("google", null)).Succeeded);

        Services.GetRequiredService<NavigationManager>().NavigateTo("sign-in#" + fragment);

        var page = Render<SignIn>();

        if (says is null)
        {
            Assert.Empty(page.FindAll(".mud-alert"));

            return;
        }

        page.WaitForAssertion(() => Assert.Contains(says, page.Markup));
        Assert.Equal("http://localhost/sign-in", Address);
        Assert.DoesNotContain(wire.Sent, x => x.EndsWith("/complete"));
        Assert.Null(storage.Tokens);
    }

    [Fact]
    public async Task A_customer_with_an_authenticator_gives_its_code_after_Google()
    {
        await RegisterAsync("person@example.com");

        var app = await SetUpAuthenticatorAsync();

        await Account.SignOutAsync();
        await host.ForgetLastMfaCodeAsync();

        var start = (await Account.StartProviderAsync("google", null)).Body!;
        var back = await BackFromGoogleAsync(start.Url);

        Services.GetRequiredService<NavigationManager>().NavigateTo("sign-in" + new Uri(back).Fragment);

        var page = Render<SignIn>();

        page.WaitForAssertion(() => Assert.Equal("Your authenticator", page.Find("h1").TextContent));
        Assert.Null(storage.Tokens);

        await TypeAsync(page, "Code", app.ComputeTotp());
        await SubmitAsync(page);

        page.WaitForAssertion(() => Assert.NotNull(storage.Tokens));
    }

    [Fact]
    public async Task A_screen_shows_a_code_and_is_signed_in_once_a_phone_approves_it()
    {
        await RegisterAsync();
        await Account.SignOutAsync();

        var page = Render<ScreenSignIn>();
        var code = page.WaitForElement(".screen-code").TextContent;

        Assert.Contains("http://localhost:5181/device", page.Markup);
        Assert.NotEmpty(page.FindAll(".qr-code svg"));

        using var phone = host.CreateClient();

        var approved = await phone.PostAsJsonAsync("api/account/device/approve", new { UserCode = code, Username = Phone, Password }, Ct);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Null(storage.Tokens);

        page.WaitForAssertion(() => Assert.NotNull(storage.Tokens));
        page.WaitForAssertion(() => Assert.Equal("http://localhost/", Address));
        Assert.True((await Account.MeAsync()).Succeeded);
    }

    [Fact]
    public async Task A_screen_that_was_refused_says_so_and_can_show_a_new_code()
    {
        var page = Render<ScreenSignIn>();
        var code = page.WaitForElement(".screen-code").TextContent;

        Assert.True((await Account.DenyScreenAsync(code)).Succeeded);

        page.WaitForElement(".screen-denied");
        await page.InvokeAsync(() => page.Find(".new-code").Click());
        page.WaitForAssertion(() => Assert.NotEqual(code, page.Find(".screen-code").TextContent));
        Assert.Null(storage.Tokens);
    }

    [Fact]
    public async Task A_phone_that_is_signed_in_approves_a_screen_with_its_account()
    {
        await RegisterAsync();

        var codes = (await Account.StartScreenAsync()).Body!;

        Services.GetRequiredService<NavigationManager>().NavigateTo($"device?code={codes.UserCode}");

        var page = Render<ApproveScreen>();

        page.WaitForAssertion(() => Assert.Equal(codes.UserCode, page.Find(".screen-code").TextContent));
        Assert.Contains("Lobby screen", page.Markup);

        page.WaitForElement(".use-mine");
        await page.InvokeAsync(() => page.Find(".use-mine").Click());
        page.WaitForAssertion(() => Assert.Contains($"Lobby screen is signed in as {Phone}.", page.Find(".screen-state").TextContent));

        var mine = storage.Tokens;

        Assert.NotNull((await Account.AskForScreenAsync(codes)).Body?.Tokens);
        Assert.NotEqual(mine, storage.Tokens);

        // The page said that the screen is signed out there.
        var devices = Render<Devices>();

        devices.WaitForAssertion(() => Assert.Contains(devices.FindAll(".device"), x => x.TextContent.Contains("lobby-screen-")));
    }

    [Fact]
    public async Task A_phone_that_is_not_signed_in_types_the_account_and_stays_signed_out()
    {
        await RegisterAsync();
        await SetUpAuthenticatorAsync();
        await Account.SignOutAsync();

        var codes = (await Account.StartScreenAsync()).Body!;
        var page = Render<ApproveScreen>();

        await TypeAsync(page, "UserCode", "BBBB-BBBB");
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("This code does not work.", page.Markup));

        await TypeAsync(page, "UserCode", codes.UserCode.ToLowerInvariant().Replace("-", " "));
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Equal(codes.UserCode, page.Find(".screen-code").TextContent));
        Assert.Empty(page.FindAll(".use-mine"));

        await TypeAsync(page, "Username", Phone);
        await TypeAsync(page, "Password", "another long password");
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("The phone, the email or the password is wrong.", page.Markup));

        // The password alone is not enough for an account with an authenticator.
        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("signs in with an authenticator", page.Markup));

        await TurnOffAuthenticatorAsync();

        await TypeAsync(page, "Password", Password);
        await SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Contains("is signed in as", page.Markup));
        Assert.Null(storage.Tokens);
    }

    [Fact]
    public async Task A_phone_refuses_a_screen_that_is_not_the_customer_s()
    {
        var codes = (await Account.StartScreenAsync()).Body!;

        Services.GetRequiredService<NavigationManager>().NavigateTo($"device?code={codes.UserCode}");

        var page = Render<ApproveScreen>();

        page.WaitForElement(".deny");
        await page.InvokeAsync(() => page.Find(".deny").Click());
        page.WaitForAssertion(() => Assert.Contains("Lobby screen was refused.", page.Markup));
        Assert.Equal("access_denied", (await Account.AskForScreenAsync(codes)).Error);
    }

    [Fact]
    public async Task Tokens_that_ran_out_are_renewed_once_for_calls_made_together()
    {
        await RegisterAsync();

        storage.Tokens = storage.Tokens! with { AccessTokenExpiresAt = DateTimeOffset.UtcNow };
        wire.Sent.Clear();

        var answers = await Task.WhenAll(Account.MeAsync(), Account.MeAsync(), Account.MeAsync());

        Assert.All(answers, x => Assert.True(x.Succeeded));
        Assert.Single(wire.Sent, x => x.EndsWith("token/refresh"));
    }

    [Fact]
    public async Task A_session_that_was_ended_elsewhere_signs_this_device_out()
    {
        await RegisterAsync();

        var other = storage.Tokens!;

        await Account.SignInAsync(Phone, Password);
        await Account.SignOutEverywhereAsync();

        // The access token has minutes left, and no session.
        storage.Tokens = other;

        var answer = await Account.MeAsync();

        Assert.Equal((HttpStatusCode.BadRequest, "SessionEnded"), (answer.Status, answer.Reason));
        Assert.Null(storage.Tokens);
        Assert.False(await SignedInAsync());
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_does_not_sign_this_device_out()
    {
        await RegisterAsync();

        storage.Tokens = storage.Tokens! with { AccessTokenExpiresAt = DateTimeOffset.UtcNow };
        wire.Cut = true;

        var page = RenderWithPopovers<Profile>();

        page.WaitForAssertion(() => Assert.Contains("The server cannot be reached.", page.Markup));
        Assert.NotNull(storage.Tokens);
        Assert.True(await SignedInAsync());

        wire.Cut = false;

        Assert.True((await Account.MeAsync()).Succeeded);

        // Signing out is different: the customer wants this device to forget them now.
        wire.Cut = true;

        await Account.SignOutAsync();

        Assert.Null(storage.Tokens);
    }

    [Theory]
    [InlineData(null, "http://localhost/")]
    [InlineData("devices", "http://localhost/devices")]
    [InlineData("https://example.com/", "http://localhost/")]
    [InlineData("//example.com/", "http://localhost/")]
    [InlineData("http://localhost.example.com/", "http://localhost/")]
    [InlineData("javascript:alert(1)", "http://localhost/")]
    public void Only_a_page_of_this_app_is_opened_after_the_sign_in(string? returnTo, string expected)
    {
        Assert.Equal(expected, SignInAddress.After(Services.GetRequiredService<NavigationManager>(), returnTo));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/devices")]
    public async Task The_sample_serves_the_pages(string address)
    {
        using var client = host.CreateClient();

        Assert.Contains("_framework/blazor.webassembly", await client.GetStringAsync(address, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/account/nothing", Ct)).StatusCode);
    }

    // The person signs in at the address of the start, and the browser follows Google's answer to the API and from there on.
    private async Task<string> BackFromGoogleAsync(string url)
    {
        var callback = host.Providers.SignIn(url, nonce => host.Providers.Google("person-1", "person@example.com", nonce: nonce));

        using var browser = host.CreateClient(new Browser());
        using var response = await browser.GetAsync(callback, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        return response.Headers.Location!.ToString();
    }

    // A customer with every field of the sample, signed in here: with the phone, or with an email.
    private async Task RegisterAsync(string? email = null)
    {
        Assert.True((await Account.SendCodeAsync(PhoneOrEmail.Of(email ?? Phone), CodePurpose.Register)).Succeeded);

        var answer = await Account.RegisterAsync(new(email is null ? Phone : null, email, Password, host.Codes.Last, "Erbil", "ku"));

        Assert.NotNull(answer.Body?.Session);
        Assert.Equal(answer.Body.Session.RefreshToken, storage.Tokens?.RefreshToken);
    }

    private async Task<Totp> SetUpAuthenticatorAsync()
    {
        var step = (await Account.SetUpMfaAsync(Password)).Body!.Challenge!;
        var app = new Totp(Base32Encoding.ToBytes(step.NewAuthenticator!.Secret));

        Assert.True((await Account.ConfirmMfaAsync(step, app.ComputeTotp())).Succeeded);
        Assert.True((await Account.MfaStatusAsync()).Body!.Enrolled);

        return app;
    }

    private async Task TurnOffAuthenticatorAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<SampleDb>().Set<AuthSecurityState>()
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.ProtectedTotpSecret, (byte[]?)null).SetProperty(s => s.TotpProtectionVersion, 0), Ct);
    }

    // As an administrator does after giving the customer a password of their own.
    private async Task RequireNewPasswordAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<SampleDb>().Customers
            .ExecuteUpdateAsync(x => x.SetProperty(c => c.RequireChangePassword, true), Ct);
    }

    private async Task<bool> SignedInAsync()
    {
        var state = await Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();

        return state.User.Identity!.IsAuthenticated;
    }

    // MudBlazor's select draws its list in a provider that the layout has.
    private IRenderedComponent<IComponent> RenderWithPopovers<TPage>()
        where TPage : IComponent
    {
        return Render(x =>
        {
            x.OpenComponent<MudPopoverProvider>(0);
            x.CloseComponent();
            x.OpenComponent<TPage>(1);
            x.CloseComponent();
        });
    }

    // An element is found and used in one turn of the renderer, so that no render of the page comes between the two.

    private static Task TypeAsync(IRenderedComponent<IComponent> page, string field, string text)
    {
        return page.InvokeAsync(() => page.Find($"#{field}").Change(text));
    }

    private static Task SubmitAsync(IRenderedComponent<IComponent> page)
    {
        return page.InvokeAsync(() => page.Find("form").Submit());
    }

    private static Task SaveAsync(IRenderedComponent<IComponent> page)
    {
        return page.InvokeAsync(() => page.FindAll("button").Single(x => x.TextContent.Trim() == "Save").Click());
    }

    /// <summary>One device's storage, without a browser.</summary>
    private sealed class MemoryStorage : ISessionStorage
    {
        private readonly SemaphoreSlim gate = new(1);

        public StoredTokens? Tokens { get; set; }

        public ValueTask<StoredTokens?> ReadAsync() => new(Tokens);

        public ValueTask WriteAsync(StoredTokens? tokens)
        {
            Tokens = tokens;

            return ValueTask.CompletedTask;
        }

        public string DeviceID { get; set; } = "test-device";

        public ValueTask<string> DeviceIDAsync() => new(DeviceID);

        public StartedSignIn? Started { get; set; }

        public ValueTask KeepStartedAsync(StartedSignIn started)
        {
            Started = started;

            return ValueTask.CompletedTask;
        }

        public ValueTask<StartedSignIn?> TakeStartedAsync()
        {
            var taken = Started;

            Started = null;

            return new(taken);
        }

        public async Task<T> LockedAsync<T>(Func<Task<T>> work)
        {
            await gate.WaitAsync();

            try
            {
                return await work();
            }
            finally
            {
                gate.Release();
            }
        }
    }

    /// <summary>Follows no redirect by itself.</summary>
    private sealed class Browser : DelegatingHandler;

    /// <summary>What the pages send, and a way to cut them off.</summary>
    private sealed class Wire : DelegatingHandler
    {
        public List<string> Sent { get; } = [];

        public bool Cut { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Cut)
                throw new HttpRequestException("No connection.");

            lock (Sent)
                Sent.Add(request.RequestUri!.AbsolutePath);

            return base.SendAsync(request, cancellationToken);
        }
    }
}
