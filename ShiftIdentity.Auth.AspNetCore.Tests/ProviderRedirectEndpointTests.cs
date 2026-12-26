using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Net;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Signing in with Google and Microsoft by redirect: the way there, the return to the app's page, and the completion. Whose account
/// a person reaches is in <see cref="ProviderEndpointTests"/>, as an ID token takes the same steps.
/// </summary>
public sealed class ProviderRedirectEndpointTests
{
    private const string Page = "https://shop.example/sign-in";
    private const string Email = Flow.Email;

    private readonly Outbox outbox = new();
    private readonly FakeProviders providers = new();
    private readonly TestClock clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_person_gets_an_account_when_the_app_completes_and_comes_back_to_it()
    {
        await using var host = await StartAsync();

        var start = await StartAsync(host);
        var url = start.Body.Get("Url").GetString()!;
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);

        Assert.Equal((200, "providerRedirect"), (start.Status, start.Kind));
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url);
        Assert.Equal(
            (FakeProviders.Server, "http://localhost/api/auth/providers/google/callback", "select_account"),
            (query["client_id"].ToString(), query["redirect_uri"].ToString(), query["prompt"].ToString()));

        // Neither the app's challenge nor the host's own secrets are to be read on the way.
        Assert.DoesNotContain(Proof.Challenge, url);

        var location = await ReturnAsync(host, providers.SignIn(url, nonce => providers.Google("person-1", Email, nonce: nonce)));

        Assert.StartsWith(Page + "#google=", location);
        Assert.Empty(await host.CustomersAsync());

        var answer = await CompleteAsync(host, HandleOf(location), deviceID: "laptop");

        Assert.Equal((200, "session"), (answer.Status, answer.Kind));

        var customer = Assert.Single(await host.CustomersAsync());

        Assert.Equal((Email, (string?)null, 0), (customer.Email, customer.Phone, customer.PasswordHash.Length));
        Assert.Equal([(Email.ToUpperInvariant(), true)], await host.IdentifiersAsync());
        Assert.Equal("laptop", await host.WithAsync((TestDb db) => db.Set<CustomerSession>().Select(x => x.DeviceID).SingleAsync(Ct)));

        // By who the person is at Google, not by the email, which may change there. The same at both doors.
        Assert.Equal("session", (await SignInAsync(host, email: "moved@example.com")).Kind);
        Assert.Equal("session", (await host.PostAsync("providers/google", new
        {
            IdToken = providers.Google("person-1", Email),
            FakeProviders.Nonce,
            CodeChallenge = Proof.Challenge,
        })).Kind);
        Assert.Single(await host.CustomersAsync());
    }

    [Fact]
    public async Task Microsoft_signs_in_to_the_same_account_by_the_verified_email()
    {
        await using var host = await StartAsync();

        await SignInAsync(host);

        var url = (await StartAsync(host, "microsoft")).Body.Get("Url").GetString()!;

        Assert.StartsWith("https://login.microsoftonline.com/common/oauth2/v2.0/authorize?", url);

        var location = await ReturnAsync(host, providers.SignIn(url, nonce => providers.Microsoft(MicrosoftLogin.ConsumerTenant, Email, nonce)));

        Assert.StartsWith(Page + "#microsoft=", location);
        Assert.Equal("session", (await CompleteAsync(host, HandleOf(location), provider: "microsoft")).Kind);
        Assert.Single(await host.CustomersAsync());
    }

    [Fact]
    public async Task An_email_the_provider_does_not_vouch_for_reaches_nobody()
    {
        await using var host = await StartAsync();

        await SignInAsync(host);

        // The handle keeps that the email was not verified.
        Assert.Equal("session", (await SignInAsync(host, person: "person-2", verified: false)).Kind);
        Assert.Equal([Email, null], (await host.CustomersAsync()).Select(x => x.Email));
    }

    [Theory]
    [InlineData("cancelled", "InvalidGrant")]
    [InlineData("no code", "InvalidGrant")]
    [InlineData("a code of nobody", "InvalidGrant")]
    [InlineData("a used code", "InvalidGrant")]
    [InlineData("no state", "InvalidGrant")]
    [InlineData("a changed state", "InvalidGrant")]
    [InlineData("a handle as the state", "InvalidGrant")]
    [InlineData("the other provider", "InvalidGrant")]
    [InlineData("another host", "InvalidGrant")]
    [InlineData("another nonce", "InvalidGrant")]
    [InlineData("a wrong secret", "InvalidGrant")]
    [InlineData("too late", "Expired")]
    [InlineData("out of reach", "Unavailable")]
    public async Task A_return_that_is_no_good_goes_to_the_app_s_page_too(string scenario, string failure)
    {
        await using var host = await StartAsync(o =>
        {
            if (scenario == "a wrong secret")
                o.Providers.Google.ClientSecret = "another-secret";
        });

        await using var other = await StartAsync(o => o.Sessions.Issuer = "https://another.test");

        var url = (await StartAsync(scenario == "another host" ? other : host)).Body.Get("Url").GetString()!;
        var back = providers.SignIn(url, nonce => providers.Google("person-1", Email, nonce: scenario == "another nonce" ? "x" : nonce));
        var query = QueryHelpers.ParseQuery(new Uri(back).Query);
        var (code, state) = (query["code"].ToString(), query["state"].ToString());

        switch (scenario)
        {
            case "too late": clock.Advance(TimeSpan.FromMinutes(10)); break;
            case "out of reach": providers.Down = true; break;
            case "a used code": await ReturnAsync(host, back); break;
        }

        const string Callback = "api/auth/providers/google/callback";

        var address = scenario switch
        {
            "cancelled" => $"{Callback}?error=access_denied&state={state}",
            "no code" => $"{Callback}?state={state}",
            "a code of nobody" => $"{Callback}?code=x&state={state}",
            "no state" => $"{Callback}?code={code}",
            "a changed state" => $"{Callback}?code={code}&state={state[..^3]}{(state[^3] == 'A' ? 'B' : 'A')}{state[^2..]}",
            "a handle as the state" => $"{Callback}?code={code}&state={HandleOf(await ReturnAsync(host, back))}",
            "the other provider" => $"api/auth/providers/microsoft/callback?code={code}&state={state}",
            _ => back,
        };

        Assert.Equal($"{Page}#{(scenario == "the other provider" ? "microsoft" : "google")}-error={failure}", await ReturnAsync(host, address));
        Assert.Empty(await host.CustomersAsync());
    }

    [Fact]
    public async Task Only_the_app_that_started_can_complete_and_only_in_time()
    {
        await using var host = await StartAsync();

        var url = (await StartAsync(host)).Body.Get("Url").GetString()!;
        var state = QueryHelpers.ParseQuery(new Uri(url).Query)["state"].ToString();
        var handle = HandleOf(await ReturnAsync(host, providers.SignIn(url, nonce => providers.Google("person-1", Email, nonce: nonce))));

        Assert.Equal((400, "StepUnknown"), (await CompleteAsync(host, handle, verifier: "another-verifier-that-is-43-characters-long")).Refusal);
        Assert.Equal((400, "StepUnknown"), (await CompleteAsync(host, handle[..^3] + (handle[^3] == 'A' ? 'B' : 'A') + handle[^2..])).Refusal);
        Assert.Equal((400, "StepUnknown"), (await CompleteAsync(host, state)).Refusal);
        Assert.Equal((400, "InvalidRequest"), (await CompleteAsync(host, "")).Refusal);
        Assert.Equal((400, "InvalidRequest"), (await CompleteAsync(host, handle, verifier: "short")).Refusal);
        Assert.Equal((400, "InvalidRequest"), (await host.PostAsync("providers/google/start", new { CodeChallenge = "short" })).Refusal);
        Assert.Empty(await host.CustomersAsync());

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        // Whichever provider is in the address: the handle says which one it was.
        Assert.Equal("session", (await CompleteAsync(host, handle, provider: "microsoft")).Kind);
        Assert.Equal(AuthProvider.Google, (await LinkAsync(host)).Provider);

        clock.Advance(TimeSpan.FromSeconds(1));

        var late = await CompleteAsync(host, handle);

        Assert.Equal((400, "StepExpired"), late.Refusal);
        Assert.Equal(4, late.Body.Get("Code").GetInt32());
    }

    [Fact]
    public async Task The_steps_a_sign_in_owes_go_on_with_the_same_verifier()
    {
        await using var host = await StartAsync(o =>
        {
            o.Mfa.Enabled = true;
            o.Mfa.AppName = "Example";
            o.Mfa.ActiveKeyId = "test";
            o.Mfa.Keys["test"] = Convert.ToBase64String(new byte[32]);
        });

        await host.PostAsync("codes/send", new { Purpose = 2, Email });

        var session = (await host.PostAsync("register", new { Email, Flow.Password, Code = outbox.LastCode })).Session;
        var (secret, _) = await host.EnableMfaAsync(session.AccessToken);

        var step = await SignInAsync(host);

        Assert.Equal((200, "challenge", AuthOperationStep.ExistingMfa), (step.Status, step.Kind, step.Step));

        // The code of the setup was used.
        var code = new Totp(secret).ComputeTotp(DateTime.UtcNow.AddSeconds(30));

        Assert.Equal("session", (await host.ContinueAsync("login/mfa", step, new { Code = code })).Kind);
    }

    [Fact]
    public async Task The_steps_of_every_endpoint_run_in_order()
    {
        var log = new List<string>();

        await using var host = await StartAsync(
            endpoints: x => x.Replace<LoggedStart>().Replace<LoggedComplete>(),
            services: x => x.AddSingleton(log));

        await SignInAsync(host);

        Assert.Equal(["check start", "check", "fill person-1", "registered 1", "may sign in", "signed in"], log);
        Assert.Equal("Erbil", (await host.CustomersAsync())[0].City);

        log.Clear();

        await SignInAsync(host);

        Assert.Equal(["check start", "check", "may sign in", "signed in"], log);
    }

    [Fact]
    public async Task A_rule_of_the_host_refuses_the_session()
    {
        await using var host = await StartAsync(endpoints: x => x.Replace<Closed>());

        Assert.Equal((400, "SignInNotAllowed"), (await SignInAsync(host)).Refusal);
        Assert.Equal(0, await host.WithAsync((TestDb db) => db.Set<CustomerSession>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_host_that_makes_no_accounts_this_way_says_so_when_the_app_completes()
    {
        await using var host = await StartAsync(o => o.Providers.CreateAccounts = false);

        Assert.Equal((400, "NotFound"), (await SignInAsync(host)).Refusal);
        Assert.Empty(await host.CustomersAsync());
    }

    [Fact]
    public async Task Returns_of_one_address_are_limited_and_only_those_that_ask_the_provider()
    {
        await using var host = await StartAsync(o => o.Throttle.ProviderReturnsPerAddress = 1);

        Assert.EndsWith("#google-error=InvalidGrant", await ReturnAsync(host, "api/auth/providers/google/callback?code=x&state=x"));
        Assert.Equal("session", (await SignInAsync(host)).Kind);

        var asked = providers.Requests.Count;
        var url = (await StartAsync(host)).Body.Get("Url").GetString()!;
        var back = providers.SignIn(url, nonce => providers.Google("person-1", Email, nonce: nonce));

        Assert.Equal(Page + "#google-error=AttemptsExhausted", await ReturnAsync(host, back));
        Assert.Equal(asked, providers.Requests.Count);

        // The counts cannot be read: the browser still gets to the app's page.
        await host.WithAsync((TestDb db) => db.Database.ExecuteSqlRawAsync("DROP TABLE " + db.Model.FindEntityType(typeof(AuthThrottleBucket))!.GetTableName(), Ct));

        Assert.Equal(Page + "#google-error=Unavailable", await ReturnAsync(host, back));
    }

    [Fact]
    public async Task The_address_the_provider_returns_to_follows_the_host_s_routes_and_is_https()
    {
        await using var host = await TestHost.StartAsync(
            options: Configure,
            services: Services,
            map: o =>
            {
                o.Prefix = "shops/{shop}/account";
                o.Routes[AuthEndpoints.ProviderCallback] = "back-from/{provider}";
            });

        var (_, start) = await host.Client.PostJsonAsync("shops/erbil/account/providers/google/start", new { CodeChallenge = Proof.Challenge });

        Assert.Equal("http://localhost/shops/erbil/account/back-from/google", RedirectUriOf(start.Get("Url").GetString()!));

        // The same address redeems the code.
        var back = providers.SignIn(start.Get("Url").GetString()!, nonce => providers.Google("person-1", Email, nonce: nonce));

        Assert.StartsWith(Page + "#google=", await ReturnAsync(host, back));

        // Behind a proxy that ends HTTPS the request itself is not.
        (_, start) = await host.Client.PostJsonAsync("http://shop.example/shops/erbil/account/providers/google/start", new { CodeChallenge = Proof.Challenge });

        Assert.Equal("https://shop.example/shops/erbil/account/back-from/google", RedirectUriOf(start.Get("Url").GetString()!));

        await using var configured = await StartAsync(o => o.Providers.Google.RedirectUri = "https://proxy.example/return");

        Assert.Equal("https://proxy.example/return", RedirectUriOf((await StartAsync(configured)).Body.Get("Url").GetString()!));

        static string RedirectUriOf(string url) => QueryHelpers.ParseQuery(new Uri(url).Query)["redirect_uri"].ToString();
    }

    [Fact]
    public async Task It_is_there_only_for_a_provider_whose_host_turned_it_on()
    {
        await using var off = await StartAsync(o => (o.Providers.Google.Redirect, o.Providers.Microsoft.Redirect) = (false, false));

        Assert.Equal(404, (await StartAsync(off)).Status);
        Assert.Equal(404, (int)(await off.Client.GetAsync("api/auth/providers/google/callback", Ct)).StatusCode);

        await using var google = await StartAsync(o => o.Providers.Microsoft.Redirect = false);

        Assert.Equal(200, (await StartAsync(google)).Status);
        Assert.Equal(404, (await StartAsync(google, "microsoft")).Status);
        Assert.Equal(404, (await StartAsync(google, "facebook")).Status);

        // A route of the host's own lets every name through.
        await using var routed = await TestHost.StartAsync(
            options: o =>
            {
                Configure(o);

                o.Providers.Microsoft.Redirect = false;
            },
            services: Services,
            map: o => o.Routes[AuthEndpoints.StartProviderSignIn] = "go/{provider}");

        Assert.Equal(200, (await routed.PostAsync("go/google", new { CodeChallenge = Proof.Challenge })).Status);
        Assert.Equal((400, "NotFound"), (await routed.PostAsync("go/microsoft", new { CodeChallenge = Proof.Challenge })).Refusal);
        Assert.Equal((400, "NotFound"), (await routed.PostAsync("go/facebook", new { CodeChallenge = Proof.Challenge })).Refusal);
    }

    [Theory]
    [InlineData("no secret", "Sign-in with Google has Redirect on but no ClientSecret")]
    [InlineData("no page", "needs Providers.ReturnUri")]
    [InlineData("a relative page", "needs Providers.ReturnUri")]
    [InlineData("a page with a fragment", "needs Providers.ReturnUri")]
    [InlineData("a redirect address with a query", "The RedirectUri of Providers.Google")]
    [InlineData("a relative redirect address", "The RedirectUri of Providers.Google")]
    public async Task A_wrong_setting_stops_the_mapping(string wrong, string message)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(o =>
        {
            switch (wrong)
            {
                case "no secret": o.Providers.Google.ClientSecret = " "; break;
                case "no page": o.Providers.ReturnUri = ""; break;
                case "a relative page": o.Providers.ReturnUri = "/sign-in"; break;
                case "a page with a fragment": o.Providers.ReturnUri = Page + "#x"; break;
                case "a redirect address with a query": o.Providers.Google.RedirectUri = "https://shop.example/back?x=1"; break;
                case "a relative redirect address": o.Providers.Google.RedirectUri = "/back"; break;
            }
        }));

        Assert.Contains(message, error.Message);
    }

    private async Task<TestHost> StartAsync(
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<IServiceCollection>? services = null)
    {
        var host = await Flow.StartAsync(
            outbox,
            o =>
            {
                Configure(o);

                options?.Invoke(o);
            },
            endpoints,
            x =>
            {
                Services(x);

                services?.Invoke(x);
            });

        host.App.Services.GetRequiredService<AuthOperations>().Clock = clock;

        return host;
    }

    private static void Configure(ShiftAuthOptions<Customer> options)
    {
        foreach (var provider in new[] { options.Providers.Google, options.Providers.Microsoft })
        {
            provider.Enabled = true;
            provider.ClientId = FakeProviders.Server;
            provider.ClientSecret = FakeProviders.Secret;
            provider.Redirect = true;
        }

        options.Providers.ReturnUri = Page;
    }

    private void Services(IServiceCollection services)
    {
        services.AddHttpClient(ShiftAuthProviderOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => providers);
    }

    private static Task<Answer> StartAsync(TestHost host, string provider = "google") =>
        host.PostAsync($"providers/{provider}/start", new { CodeChallenge = Proof.Challenge });

    /// <summary>Where the browser is sent on to.</summary>
    private static async Task<string> ReturnAsync(TestHost host, string address)
    {
        using var response = await host.Client.GetAsync(address, Ct);

        Assert.Equal(
            (HttpStatusCode.Redirect, "no-store", "no-referrer"),
            (response.StatusCode, response.Headers.CacheControl?.ToString(), response.Headers.GetValues("Referrer-Policy").Single()));

        return response.Headers.Location!.ToString();
    }

    private static string HandleOf(string location) => Uri.UnescapeDataString(location.Split('#')[1].Split('=', 2)[1]);

    private static Task<Answer> CompleteAsync(TestHost host, string handle, string verifier = Proof.Verifier, string provider = "google", string? deviceID = null) =>
        host.PostAsync($"providers/{provider}/complete", new { Handle = handle, CodeVerifier = verifier, DeviceID = deviceID });

    private async Task<Answer> SignInAsync(TestHost host, string person = "person-1", string email = Email, bool verified = true)
    {
        var url = (await StartAsync(host)).Body.Get("Url").GetString()!;
        var location = await ReturnAsync(host, providers.SignIn(url, nonce => providers.Google(person, email, verified, nonce: nonce)));

        return await CompleteAsync(host, HandleOf(location));
    }

    private static Task<AuthProviderLink> LinkAsync(TestHost host) =>
        host.WithAsync((TestDb db) => db.Set<AuthProviderLink>().AsNoTracking().SingleAsync(Ct));

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan time) => now += time;
    }

    public sealed class LoggedStart(List<string> log) : StartProviderSignInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(StartProviderSignInRequest request, AuthEndpointContext context)
        {
            log.Add("check start");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedComplete(List<string> log) : CompleteProviderSignInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(CompleteProviderSignInRequest request, AuthEndpointContext context) => Log("check");

        protected override Task FillAccountAsync(
            CompleteProviderSignInRequest request,
            ProviderIdentity identity,
            Customer account,
            AuthEndpointContext context)
        {
            account.City = "Erbil";

            return Log("fill " + identity.Subject);
        }

        protected override Task OnRegisteredAsync(CompleteProviderSignInRequest request, Customer account, AuthEndpointContext context) =>
            Log("registered " + account.ID);

        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await Log("may sign in");

            return true;
        }

        protected override Task OnSignedInAsync(
            CompleteProviderSignInRequest request,
            Customer account,
            CustomerSession session,
            AuthEndpointContext context) => Log("signed in");

        private Task Log(string step)
        {
            log.Add(step);

            return Task.CompletedTask;
        }
    }

    public sealed class Closed : CompleteProviderSignInEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }
}
