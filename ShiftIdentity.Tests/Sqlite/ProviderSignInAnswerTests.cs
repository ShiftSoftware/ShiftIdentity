using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact answers of a sign-in through Google or Microsoft by redirect: the start, the address the provider's return sends the
/// browser to, and the completion; and the return to the popup that confirms an administrator. The provider's token endpoint is
/// replaced. The rules of the accounts, the links and the sessions are in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class ProviderSignInAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string Email = "provider.person@example.invalid";
    private const string FrontEnd = "https://identity.example.invalid";
    private const string UsersWrite = """{"ShiftIdentityActions":{"Users":["r","w"]}}""";

    private readonly SqliteIdentityFixture fixture = fixture;
    private readonly TokenEndpoint tokens = new();

    [Theory]
    [InlineData("google", "https://accounts.google.com/o/oauth2/v2/auth")]
    [InlineData("microsoft", "https://login.microsoftonline.com/common/oauth2/v2.0/authorize")]
    public async Task A_sign_in_goes_to_the_provider_and_comes_back_to_a_session(string provider, string address)
    {
        using var host = await StartHostAsync();

        if (provider == "microsoft")
            tokens.Identity = new("7d3f6a52-0000-4000-8000-000000000000", "2c5e8b14-0000-4000-8000-000000000000", Email, true, false);

        var url = await StartAsync(host, provider);
        var query = QueryOf(url);

        Assert.StartsWith(address + "?", url);
        Assert.Equal(
            ["client_id", "code_challenge", "code_challenge_method", "nonce", "prompt", "redirect_uri", .. ResponseMode(provider), "response_type", "scope", "state"],
            query.Keys.Order());
        Assert.Equal(CallbackOf(provider), query["redirect_uri"]);

        var location = await ReturnAsync(host, provider, query["state"]!);
        var marker = $"{FrontEnd}/Identity/login#{provider}=";

        Assert.StartsWith(marker, location);

        // What was sent when it started is what redeems the code.
        var sent = Assert.Single(tokens.Calls);

        Assert.Equal(("a-code", CallbackOf(provider), query["nonce"].ToString()), (sent.Code, sent.RedirectUri, sent.Nonce));
        Assert.Equal(query["code_challenge"], WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(sent.Verifier))));

        var handle = Uri.UnescapeDataString(location[marker.Length..]);

        Assert.Equal(InvalidGrant, await CompleteAsync(host, provider, handle, IdentityHttpHost.Pkce().Verifier));
        Assert.StartsWith("""200 {"kind":"session","session":{"token":""", await CompleteAsync(host, provider, handle));
        Assert.Equal(InvalidGrant, await CompleteAsync(host, provider, handle));
    }

    [Fact]
    public async Task What_the_start_refuses()
    {
        using var host = await StartHostAsync();

        Assert.Equal(InvalidRequest, await SendAsync(host, "providers/google/start", null, new StartProviderSignInRequest("short")));
        Assert.Equal(InvalidRequest, await SendAsync(host, "providers/google/start", null, new StartProviderSignInRequest(new string('!', 43))));

        // A language that is none is left out and refuses nothing.
        Assert.StartsWith("""200 {"kind":"providerRedirect","url":""", await SendAsync(host, "providers/google/start", null, new StartProviderSignInRequest(Proof.Challenge, "not a language")));

        fixture.Google = null;

        using var off = new IdentityHttpHost(fixture);

        Assert.Equal(ClientDenied, await SendAsync(off, "providers/google/start", null, new StartProviderSignInRequest(Proof.Challenge)));
        Assert.Equal(ClientDenied, await SendAsync(off, "providers/google/start", null, new StartProviderSignInRequest("short")));

        using var callback = await off.Client.GetAsync("api/identity/v2/providers/google/callback?code=a-code&state=x", Ct);

        Assert.Equal(HttpStatusCode.NotFound, callback.StatusCode);
    }

    [Fact]
    public async Task What_a_body_that_is_none_is_answered()
    {
        const string Json = " application/json; charset=utf-8 ";

        using var host = await StartHostAsync();

        foreach (var route in new[] { "providers/google/start", "providers/google/complete" })
        {
            Assert.Equal("400 [no-store]  ", await RawAsync(host, route, null, ""));
            Assert.Equal("400 [no-store]  ", await RawAsync(host, route, null, "null"));
            Assert.Equal("400 [no-store]" + Json + InvalidRequest[4..], await RawAsync(host, route, null, "{}"));
            Assert.Equal("400 []  ", await RawAsync(host, route, null, "[]"));
            Assert.Equal("400 []  ", await RawAsync(host, route, null, "{"));
            Assert.Equal("400 []  ", await RawAsync(host, route, null, """{"codeChallenge":1,"handle":1}"""));
            Assert.Equal("415 []  ", await RawAsync(host, route, null, "{}", "text/plain"));
        }

        // The case of a name and a field nobody knows do not matter.
        Assert.StartsWith(
            "200 [no-store]" + Json + """{"kind":"providerRedirect","url":""",
            await RawAsync(host, "providers/google/start", null, $$"""{"CODECHALLENGE":"{{Proof.Challenge}}","more":1}"""));

        Assert.Equal(InvalidRequest, await CompleteAsync(host, "google", "x", "short"));
        Assert.Equal(InvalidRequest, await CompleteAsync(host, "google", "x", new string('v', 129)));
        Assert.Equal(InvalidRequest, await CompleteAsync(host, "google", new string('h', 2049)));
        Assert.Equal(InvalidGrant, await CompleteAsync(host, "google", new string('h', 2048)));

        fixture.Google = null;

        using var off = new IdentityHttpHost(fixture);

        // The start says first that the provider is off. To the completion it does not matter: a handle names its provider.
        Assert.Equal("400 [no-store]" + Json + ClientDenied[4..], await RawAsync(off, "providers/google/start", null, "{}"));
        Assert.Equal("400 [no-store]  ", await RawAsync(off, "providers/google/start", null, "null"));
        Assert.Equal("400 [no-store]  ", await RawAsync(off, "providers/google/start", null, ""));
        Assert.Equal("400 []  ", await RawAsync(off, "providers/google/start", null, "{"));
        Assert.Equal("400 [no-store]" + Json + InvalidRequest[4..], await RawAsync(off, "providers/google/complete", null, "{}"));
        Assert.Equal(InvalidGrant, await CompleteAsync(off, "google", "x"));
        Assert.Equal("404 []  ", await RawAsync(off, "providers/facebook/start", null, "{}"));
        Assert.Equal("404 []  ", await RawAsync(off, "providers/facebook/complete", null, "{}"));
    }

    [Theory]
    [InlineData("in time")]
    [InlineData("at the other provider's address")]
    [InlineData("too late")]
    [InlineData("blocked")]
    [InlineData("version")]
    [InlineData("policy")]
    [InlineData("the provider is off")]
    [InlineData("another client")]
    [InlineData("a code owed")]
    public async Task What_changed_since_the_return_can_refuse_the_completion(string scenario)
    {
        using var host = await StartHostAsync();
        using var other = new IdentityHttpHost(fixture, new("another-client", "test-api"));

        var location = await ReturnAsync(host, "google", QueryOf(await StartAsync(host, "google"))["state"]!);
        var handle = Uri.UnescapeDataString(location.Split("#google=")[1]);

        Clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(scenario == "too late" ? 0 : 1));

        switch (scenario)
        {
            case "blocked": await UpdateUserAsync(x => x.IsActive = false); break;
            case "version": await UpdateStateAsync(x => x.SecurityVersion++); break;
            case "policy": await UpdatePolicyAsync(x => x.Revision++); break;
            case "the provider is off": fixture.Google = null; break;
            case "a code owed":
                fixture.Google = new GoogleSignIn(
                    new GoogleSignInSettings { Enabled = true, ClientId = "test.apps.googleusercontent.com", ClientSecret = "test", RequireShiftMfa = true },
                    FrontEnd,
                    tokens);
                await UpdateStateAsync(x => fixture.SetSyntheticFactor(x, fixture.FactorSecret));
                break;
        }

        using var now = new IdentityHttpHost(fixture);

        var answer = await CompleteAsync(scenario == "another client" ? other : now, scenario.StartsWith("at the other") ? "microsoft" : "google", handle);

        if (scenario is "in time" or "at the other provider's address")
        {
            // The same answer as a sign-in with the password.
            var password = await SendAsync(now, "login", null, new PasswordLoginRequest(fixture.Username, fixture.Password, Proof.Challenge));

            Assert.StartsWith("""200 {"kind":"session","session":{"token":"…",""", WithoutTokens(answer));
            Assert.Equal(WithoutTokens(password), WithoutTokens(answer));

            return;
        }

        // A code is owed in five minutes from the provider's return, not from the completion.
        Assert.Equal(
            scenario switch
            {
                "too late" => Expired,
                "blocked" => AccountUnavailable,
                "the provider is off" => ClientDenied,
                "a code owed" => Step(0, "09:05:00", handle: true),
                _ => Stale,
            },
            Hidden(answer));
    }

    [Theory]
    [InlineData("cancelled", "InvalidGrant")]
    [InlineData("an empty error", "InvalidGrant")]
    [InlineData("no code", "InvalidGrant")]
    [InlineData("an empty code", "InvalidGrant")]
    [InlineData("a code too long", "InvalidGrant")]
    [InlineData("no state", "InvalidGrant")]
    [InlineData("a state too long", "InvalidGrant")]
    [InlineData("a changed state", "InvalidGrant")]
    [InlineData("no state of ours", "InvalidGrant")]
    [InlineData("the other provider", "InvalidGrant")]
    [InlineData("another client", "InvalidGrant")]
    [InlineData("too late", "Expired")]
    [InlineData("too late and cancelled", "Expired")]
    public async Task A_return_that_says_nothing_good_asks_the_provider_nothing(string scenario, string failure)
    {
        using var host = await StartHostAsync();
        using var other = new IdentityHttpHost(fixture, new("another-client", "test-api"));

        var state = QueryOf(await StartAsync(host, "google"))["state"].ToString();

        if (scenario.StartsWith("too late"))
            Clock.Advance(TimeSpan.FromMinutes(10));

        var location = scenario switch
        {
            "cancelled" or "too late and cancelled" => await ReturnAsync(host, "google", state, "a-code", "access_denied"),
            "an empty error" => await ReturnAsync(host, "google", state, "a-code", ""),
            "no code" => await ReturnAsync(host, "google", state, null),
            "an empty code" => await ReturnAsync(host, "google", state, ""),
            "a code too long" => await ReturnAsync(host, "google", state, new string('c', 4097)),
            "no state" => await ReturnAsync(host, "google", null),
            "a state too long" => await ReturnAsync(host, "google", state + new string('A', 2049 - state.Length)),
            "a changed state" => await ReturnAsync(host, "google", state[..^3] + (state[^3] == 'A' ? 'B' : 'A') + state[^2..]),
            "no state of ours" => await ReturnAsync(host, "google", "~~~"),
            "the other provider" => await ReturnAsync(host, "microsoft", state),
            "another client" => await ReturnAsync(other, "google", state),
            _ => await ReturnAsync(host, "google", state),
        };

        Assert.Equal($"{FrontEnd}/Identity/login#{(scenario == "the other provider" ? "microsoft" : "google")}-error={failure}", location);
        Assert.Empty(tokens.Calls);
    }

    [Theory]
    [InlineData("nobody", "InvalidGrant")]
    [InlineData("http", "Unavailable")]
    [InlineData("json", "Unavailable")]
    [InlineData("timeout", "Unavailable")]
    [InlineData("keys", "Unavailable")]
    [InlineData("an email that is not verified", "ProviderEmailUnverified")]
    [InlineData("no email", "ProviderEmailUnverified")]
    [InlineData("an email of no account", "ProviderAccountNotFound")]
    [InlineData("a blocked account", "AccountUnavailable")]
    [InlineData("another policy", "Unavailable")]
    public async Task What_the_provider_says_can_refuse_the_return(string scenario, string failure)
    {
        using var host = await StartHostAsync();

        var state = QueryOf(await StartAsync(host, "google"))["state"].ToString();

        await SetAsync(scenario);

        // Just in time, and the longest code there is.
        Clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));

        Assert.Equal($"{FrontEnd}/Identity/login#google-error={failure}", await ReturnAsync(host, "google", state, new string('c', 4096)));
        Assert.Single(tokens.Calls);

        await using var db = fixture.CreateContext();

        Assert.Empty(await db.Set<AuthProviderLink>().ToListAsync(Ct));
        Assert.Empty(await db.Set<AuthenticationOperation>().ToListAsync(Ct));
    }

    [Fact]
    public async Task A_rule_of_the_endpoint_refuses_a_completion_that_was_right()
    {
        using var host = await StartHostAsync();

        var location = await ReturnAsync(host, "google", QueryOf(await StartAsync(host, "google"))["state"]!);
        var handle = Uri.UnescapeDataString(location.Split("#google=")[1]);
        var asked = new List<long>();

        using var scope = host.Services.CreateScope();

        var services = scope.ServiceProvider.GetRequiredService<IdentityAdmissionServices>();

        Assert.Equal(AuthenticationFailure.InvalidGrant, await CodeOfAsync(IdentityHttpHost.Pkce().Verifier));
        Assert.Empty(asked);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, await CodeOfAsync(Proof.Verifier));
        Assert.Equal([fixture.UserID], asked);

        async Task<AuthenticationFailure> CodeOfAsync(string verifier)
        {
            var answer = await AuthService.CompleteProviderSignInAsync(
                services,
                handle,
                verifier,
                user =>
                {
                    asked.Add(user.ID);

                    return Task.FromResult(false);
                },
                Ct);

            return Assert.IsType<AuthenticationRefused>(answer).Code;
        }
    }

    [Fact]
    public async Task A_sign_in_that_started_before_an_update_of_the_host_comes_back_to_it()
    {
        using var host = await StartHostAsync();

        // As the versions so far write it: its names and numbers are kept, and a new one may add to them.
        var state = $$"""{"Challenge":"{{Proof.Challenge}}","Nonce":"a-nonce","Verifier":"a-verifier","ExpiresAt":{{Clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds()}},"Client":"test-client","Provider":2,"Confirmation":null,"Language":"ku"}""";
        var location = await ReturnAsync(host, "google", ProtectorOf(host).Protect(state));

        Assert.StartsWith($"{FrontEnd}/Identity/login#google=", location);
        Assert.Equal(("a-verifier", "a-nonce"), (tokens.Calls.Single().Verifier, tokens.Calls.Single().Nonce));
        Assert.Equal("ku", Assert.Single(((LocalSecurityInbox)fixture.EmailSink!).Messages).Language);
        Assert.StartsWith("""200 {"kind":"session",""", await CompleteAsync(host, "google", Uri.UnescapeDataString(location.Split("#google=")[1])));
    }

    [Fact]
    public async Task What_the_state_holds_is_what_the_versions_so_far_read()
    {
        using var host = await StartHostAsync();

        var url = await StartAsync(host, "microsoft", "ar-IQ");
        var state = JsonDocument.Parse(ProtectorOf(host).Unprotect(QueryOf(url)["state"]!)).RootElement;

        Assert.Equal(
            ["Challenge", "Client", "Confirmation", "ExpiresAt", "Language", "Nonce", "Provider", "Verifier"],
            state.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(
            (Proof.Challenge, "test-client", JsonValueKind.Null, Clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds(), "ar-IQ", 1),
            (state.GetProperty("Challenge").GetString(), state.GetProperty("Client").GetString(), state.GetProperty("Confirmation").ValueKind,
                state.GetProperty("ExpiresAt").GetInt64(), state.GetProperty("Language").GetString(), state.GetProperty("Provider").GetInt32()));
        Assert.Equal(QueryOf(url)["nonce"], state.GetProperty("Nonce").GetString());
    }

    [Theory]
    [InlineData("good", "result=ok")]
    [InlineData("cancelled", "error=InvalidGrant")]
    [InlineData("no code", "error=InvalidGrant")]
    [InlineData("too late", "error=Expired")]
    [InlineData("too late and cancelled", "error=Expired")]
    [InlineData("nobody", "error=InvalidGrant")]
    [InlineData("http", "error=Unavailable")]
    [InlineData("json", "error=Unavailable")]
    [InlineData("timeout", "error=Unavailable")]
    [InlineData("keys", "error=Unavailable")]
    [InlineData("an email that is not verified", "error=ProviderEmailUnverified")]
    [InlineData("no email", "error=ProviderEmailUnverified")]
    [InlineData("no time", "error=InvalidGrant")]
    [InlineData("an old time", "error=Expired")]
    [InlineData("an email of no account", "error=ProviderAccountNotFound")]
    public async Task A_popup_that_confirms_an_administrator_hears_how_it_went(string scenario, string result)
    {
        using var host = await StartHostAsync();

        await UpdateUserAsync(x => x.AccessTree = UsersWrite);

        var signedIn = await ReturnAsync(host, "google", QueryOf(await StartAsync(host, "google"))["state"]!);
        var answer = await CompleteAsync(host, "google", Uri.UnescapeDataString(signedIn.Split("#google=")[1]));
        var access = answer.Split("\"token\":\"")[1].Split('"')[0];
        var begun = await SendAsync(host, "admin-confirmation", access, new StartPasswordChangeRequest(Proof.Challenge));
        var request = new AdministratorProviderConfirmationRequest(HandleOf(begun), Proof.Verifier);
        var redirect = await SendAsync(host, "admin-confirmation/provider/start", access, request);
        var url = UrlOf(redirect);
        var query = QueryOf(url);

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url);
        Assert.Equal(("0", Email, CallbackOf("google")), (query["max_age"].ToString(), query["login_hint"].ToString(), query["redirect_uri"].ToString()));

        tokens.Calls.Clear();

        if (scenario == "an email of no account")
            tokens.Identity = tokens.Identity! with { Subject = "somebody-else" };

        await SetAsync(scenario);

        if (scenario.StartsWith("too late"))
            Clock.Advance(TimeSpan.FromMinutes(5));

        var location = scenario switch
        {
            "cancelled" or "too late and cancelled" => await ReturnAsync(host, "google", query["state"]!, "a-code", "access_denied"),
            "no code" => await ReturnAsync(host, "google", query["state"]!, null),
            _ => await ReturnAsync(host, "google", query["state"]!),
        };

        Assert.Equal($"{FrontEnd}/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/provider-confirmation.html#{result}&provider=google", location);

        if (scenario is "cancelled" or "no code" or "too late" or "too late and cancelled")
        {
            Assert.Empty(tokens.Calls);
        }
        else
        {
            var sent = Assert.Single(tokens.Calls);

            Assert.Equal(("a-code", CallbackOf("google"), query["nonce"].ToString()), (sent.Code, sent.RedirectUri, sent.Nonce));
            Assert.Equal(query["code_challenge"], WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(sent.Verifier))));
        }

        if (scenario == "good")
            Assert.StartsWith("""200 {"kind":"session",""", await SendAsync(host, "admin-confirmation/provider/complete", access, request));
    }

    private async Task<IdentityHttpHost> StartHostAsync()
    {
        fixture.Google = new GoogleSignIn(
            new GoogleSignInSettings { Enabled = true, ClientId = "test.apps.googleusercontent.com", ClientSecret = "test" },
            FrontEnd,
            tokens);

        fixture.Microsoft = new MicrosoftSignIn(
            new MicrosoftSignInSettings { Enabled = true, ClientId = "8f1b3c1e-0000-4000-8000-000000000000", ClientSecret = "test" },
            FrontEnd,
            tokens);

        tokens.Identity = new(GoogleLogin.Issuer, "a-person", Email, true, true) { AuthenticatedAt = Clock.GetUtcNow() };

        await UpdateUserAsync(x => x.Email = Email);
        await UpdateStateAsync(x => x.EmailLookupKey = RecoveryContact.Key(Email));

        return new IdentityHttpHost(fixture);
    }

    private async Task SetAsync(string scenario)
    {
        switch (scenario)
        {
            case "nobody": tokens.Identity = null; break;
            case "http": tokens.Fault = new HttpRequestException(); break;
            case "json": tokens.Fault = new JsonException(); break;
            case "timeout": tokens.Fault = new TaskCanceledException(); break;
            case "keys": tokens.Fault = new InvalidOperationException(); break;
            case "an email that is not verified": tokens.Identity = tokens.Identity! with { EmailVerified = false }; break;
            case "no email": tokens.Identity = tokens.Identity! with { Email = null }; break;
            case "no time": tokens.Identity = tokens.Identity! with { AuthenticatedAt = null }; break;
            case "an old time": tokens.Identity = tokens.Identity! with { AuthenticatedAt = Clock.GetUtcNow().AddHours(-1) }; break;
            case "an email of no account": tokens.Identity = tokens.Identity! with { Email = "nobody@example.invalid" }; break;
            case "a blocked account": await UpdateUserAsync(x => x.IsActive = false); break;
            case "another policy": await UpdatePolicyAsync(x => x.Revision++); break;
        }
    }

    private static string WithoutTokens(string answer) => Regex.Replace(answer, "oken\":\"[^\"]+\"", "oken\":\"…\"");

    private static string CallbackOf(string provider) => $"http://localhost/api/identity/v2/providers/{provider}/callback";

    private static string[] ResponseMode(string provider) => provider == "microsoft" ? ["response_mode"] : [];

    private static Dictionary<string, StringValues> QueryOf(string url) => QueryHelpers.ParseQuery(new Uri(url).Query);

    private static string UrlOf(string answer)
    {
        var url = JsonDocument.Parse(answer[4..]).RootElement.GetProperty("url").GetString()!;

        Assert.Equal($$"""200 {"kind":"providerRedirect","url":"{{url}}"}""", answer);

        return url;
    }

    private static async Task<string> StartAsync(IdentityHttpHost host, string provider, string? language = null) =>
        UrlOf(await SendAsync(host, $"providers/{provider}/start", null, new StartProviderSignInRequest(Proof.Challenge, language)));

    private static Task<string> CompleteAsync(IdentityHttpHost host, string provider, string handle, string? verifier = null) =>
        SendAsync(host, $"providers/{provider}/complete", null, new CompleteProviderSignInRequest(handle, verifier ?? Proof.Verifier));

    /// <summary>Where the provider's return sends the browser.</summary>
    private static async Task<string> ReturnAsync(IdentityHttpHost host, string provider, string? state, string? code = "a-code", string? error = null)
    {
        var query = new Dictionary<string, string?> { ["state"] = state, ["code"] = code, ["error"] = error };

        using var response = await host.Client.GetAsync(QueryHelpers.AddQueryString($"api/identity/v2/providers/{provider}/callback", query), Ct);

        Assert.Equal(
            (HttpStatusCode.Redirect, "no-store", "no-referrer", 0L),
            (response.StatusCode, response.Headers.CacheControl?.ToString(), response.Headers.GetValues("Referrer-Policy").Single(), response.Content.Headers.ContentLength ?? 0));

        return response.Headers.Location!.ToString();
    }

    private static IdentityMaterialProtector ProtectorOf(IdentityHttpHost host) =>
        host.Services.GetRequiredService<IdentityMaterialProtector>().CreateProtector("ProviderSignIn.v1");

    /// <summary>In the place of the provider's token endpoint.</summary>
    private sealed class TokenEndpoint : IProviderTokenClient
    {
        public ProviderIdentity? Identity { get; set; }

        public Exception? Fault { get; set; }

        public List<(string Code, string Verifier, string RedirectUri, string Nonce)> Calls { get; } = [];

        public Task<ProviderIdentity?> RedeemAsync(string code, string codeVerifier, string redirectUri, string nonce, CancellationToken cancellationToken)
        {
            Calls.Add((code, codeVerifier, redirectUri, nonce));

            return Fault is null ? Task.FromResult(Identity) : Task.FromException<ProviderIdentity?>(Fault);
        }
    }
}
