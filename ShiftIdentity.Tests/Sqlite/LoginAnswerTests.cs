using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact answers of a sign-in with a password, of its authenticator code, and of giving a step up. What a sign-in does is in
/// <see cref="LoginTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed class LoginAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string UnknownHandle = """401 {"kind":"refused","code":2,"passwordFailure":null}""";
    private const string OtherPurpose = """403 {"kind":"refused","code":2,"passwordFailure":null}""";

    private static readonly (string Verifier, string Challenge) Proof = IdentityHttpHost.Pkce();

    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_password_answers_a_session(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host);

        AssertSession(user, await LoginAsync(host));

        // The spaces around a username do not count, for its length either. Who has a token already does not matter.
        AssertSession(user, await LoginAsync(host, new string(' ', 200) + fixture.Username + new string(' ', 200)));
        AssertSession(user, await SendAsync(host, "login", "nonsense", Request()));

        // What the request does not have is passed over.
        AssertSession(user, await SendAsync(host, "login", null, new
        {
            username = fixture.Username,
            password = fixture.Password,
            codeChallenge = Proof.Challenge,
            deviceID = new string('x', 500),
            other = 1,
        }));
    }

    [Theory]
    [InlineData("password", 1, 4, true)]
    [InlineData("code", 0, 1, true)]
    [InlineData("mandatory", 3, 3, true)]
    [InlineData("recovery", 2, 1, false)]
    [InlineData("email", 4, 1, false)]
    public async Task A_step_the_user_owes_is_the_answer(string owed, int step, int purpose, bool handle)
    {
        using var host = new IdentityHttpHost(fixture);

        await OweAsync(owed);

        Assert.Equal(
            Step(step, owed == "mandatory" ? "09:10:00" : "09:05:00", purpose, handle, newAuthenticator: owed == "mandatory"),
            Hidden(await LoginAsync(host)));
    }

    [Fact]
    public async Task What_is_no_sign_in_is_refused()
    {
        using var host = new IdentityHttpHost(fixture);

        object[] wrong =
        [
            new { },
            Request() with { Username = "" },
            Request() with { Username = "   " },
            Request() with { Username = null! },
            Request() with { Username = new string('x', 256) },
            Request() with { Password = "" },
            Request() with { Password = "   " },
            Request() with { Password = null! },
            Request() with { Password = new string('x', 1025) },
            Request() with { CodeChallenge = "" },
            Request() with { CodeChallenge = null! },
            Request() with { CodeChallenge = Proof.Challenge + "A" },
            Request() with { CodeChallenge = Proof.Challenge[..42] },
            Request() with { CodeChallenge = Proof.Challenge[..42] + "\n" },
            Request() with { CodeChallenge = Proof.Challenge[..42] + "B" },
            Request() with { CodeChallenge = "+" + Proof.Challenge[1..] },
            Request() with { CodeChallenge = new string('=', 43) },
        ];

        foreach (var request in wrong)
            Assert.Equal(InvalidRequest, await SendAsync(host, "login", null, request));

        // The longest of each is only wrong.
        Assert.Equal(InvalidProof, await LoginAsync(host, new string('x', 255)));
        Assert.Equal(InvalidProof, await LoginAsync(host, password: new string('x', 1024)));
        Assert.Equal(InvalidProof, await LoginAsync(host, password: "not the password"));

        Assert.Equal(await RawAsync(host, "login", null, "null"), await RawAsync(host, "login", null, ""));
        Assert.Equal("400 [no-store]  ", await RawAsync(host, "login", null, "null"));
        Assert.Equal("400 []  ", await RawAsync(host, "login", null, "{"));
        Assert.Equal("400 []  ", await RawAsync(host, "login", null, """{"username":1}"""));
        Assert.Equal("415 []  ", await RawAsync(host, "login", null, "{}", "text/plain"));
    }

    [Fact]
    public async Task A_user_who_may_not_sign_in_is_told_so()
    {
        using var host = new IdentityHttpHost(fixture);

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await LoginAsync(host));

        await UpdateUserAsync(x => (x.IsActive, x.LockDownUntil) = (true, Clock.GetUtcNow().UtcDateTime.AddMinutes(1)));

        Assert.Equal(AttemptsExhausted, await LoginAsync(host));

        await UpdateUserAsync(x => x.LockDownUntil = null);
        await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (10, Clock.GetUtcNow()));

        Assert.Equal(AttemptsExhausted, await LoginAsync(host));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_code_answers_a_session_once(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host);

        await OweAsync("code");

        var handle = await HandleAsync(host);

        Assert.Equal(InvalidRequest, await CodeAsync(host, handle, "abcdef"));
        Assert.Equal(InvalidRequest, await CodeAsync(host, handle, "12345"));
        Assert.Equal(InvalidRequest, await CodeAsync(host, handle, "123456789"));
        Assert.Equal(InvalidRequest, await CodeAsync(host, handle, Code(), "short"));
        Assert.Equal(InvalidRequest, await CodeAsync(host, handle, Code(), new string('x', 129)));
        Assert.Equal(InvalidRequest, await SendAsync(host, "login/mfa", handle, new { }, "Operation"));
        Assert.Equal(InvalidGrant, await CodeAsync(host, handle, Code(), IdentityHttpHost.Pkce().Verifier));
        Assert.Equal(InvalidProof, await CodeAsync(host, handle, "000000"));

        AssertSession(user, await CodeAsync(host, handle, Code()));

        Assert.Equal(UnknownHandle, await CodeAsync(host, handle, Code()));

        // The code signed in once.
        Assert.Equal(InvalidProof, await CodeAsync(host, await HandleAsync(host), Code()));
    }

    [Fact]
    public async Task What_changed_since_the_password_is_told_after_the_code()
    {
        using var host = new IdentityHttpHost(fixture);

        await OweAsync("code");

        var handle = await HandleAsync(host);

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await CodeAsync(host, handle, Code()));

        await UpdateUserAsync(x => (x.IsActive, x.RequireChangePassword) = (true, true));

        Assert.Equal(Stale, await CodeAsync(host, handle, Code()));

        await UpdateUserAsync(x => x.RequireChangePassword = false);
        await OweAsync("email");

        Assert.Equal(Step(4, "09:05:00"), await CodeAsync(host, handle, Code()));

        handle = await HandleAsync(host);

        await UpdateStateAsync(x => x.SecurityVersion++);

        Assert.Equal(Stale, await CodeAsync(host, handle, Code()));
    }

    [Fact]
    public async Task A_user_held_to_a_tenant_since_the_password_is_told_so()
    {
        await OweAsync("code");

        using var host = new IdentityHttpHost(fixture);

        var handle = await HandleAsync(host);

        await UpdateUserAsync(x => x.Email = "person@held.example.invalid");

        fixture.TrustedTenants = IdentityAuthorityRegistration.CreateTrustedTenants(
            new MicrosoftSignInSettings
            {
                Enabled = true,
                ClientId = "66666666-7777-8888-9999-000000000000",
                ClientSecret = "test",
                TrustedTenants = [new() { TenantId = "11111111-2222-3333-4444-555555555555", Domains = ["held.example.invalid"] }],
            },
            (name, rule) => new InvalidOperationException(name + rule));

        try
        {
            Assert.Equal(
                $$"""400 {"kind":"refused","code":{{(int)AuthenticationFailure.PasswordSignInDisabled}},"passwordFailure":null}""",
                await CodeAsync(host, handle, Code()));
        }
        finally
        {
            fixture.TrustedTenants = TrustedMicrosoftTenants.None;
        }
    }

    [Fact]
    public async Task A_step_ends_with_its_time_and_its_fifth_wrong_code()
    {
        using var host = new IdentityHttpHost(fixture);

        await OweAsync("code");

        var handle = await HandleAsync(host);

        for (var i = 0; i < 5; i++)
            Assert.Equal(InvalidProof, await CodeAsync(host, handle, "000000"));

        Assert.Equal(AttemptsExhausted, await CodeAsync(host, handle, Code()));
        Assert.Equal(AttemptsExhausted, await CancelAsync(host, handle));

        var (first, second) = (await HandleAsync(host), await HandleAsync(host));

        Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(Expired, await CodeAsync(host, first, Code()));
        Assert.Equal(UnknownHandle, await CodeAsync(host, first, Code()));
        Assert.Equal(Expired, await CancelAsync(host, second));
        Assert.Equal(UnknownHandle, await CancelAsync(host, second));
    }

    [Fact]
    public async Task A_step_goes_on_only_with_its_own_handle()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        await OweAsync("password");

        var password = await HandleAsync(host);

        foreach (var route in new[] { "login/mfa", "operations/cancel" })
        {
            Assert.Equal(UnknownHandle, await SendAsync(host, route, null, new { }));
            Assert.Equal(UnknownHandle, await SendAsync(host, route, session.Token, new { }));
            Assert.Equal(UnknownHandle, await SendAsync(host, route, password, new { }));
            Assert.Equal(UnknownHandle, await SendAsync(host, route, "nonsense", new { }, "Operation"));
        }

        Assert.Equal(OtherPurpose, await CodeAsync(host, password, "123456"));
        Assert.Equal("""200 {"kind":"cancelled"}""", await CancelAsync(host, password));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("code")]
    [InlineData("mandatory")]
    [InlineData("confirmation")]
    [InlineData("change")]
    public async Task A_step_can_be_given_up_once(string owed)
    {
        using var host = new IdentityHttpHost(fixture);

        string handle;

        if (owed is "confirmation" or "change")
        {
            var session = await SignInAsync(host);
            var route = owed == "change" ? "password-change" : "admin-confirmation";

            handle = HandleOf(await SendAsync(host, route, session.Token, new StartPasswordChangeRequest(Proof.Challenge)));
        }
        else
        {
            await OweAsync(owed);

            handle = await HandleAsync(host);
        }

        Assert.Equal(InvalidRequest, await CancelAsync(host, handle, "short"));
        Assert.Equal(InvalidRequest, await CancelAsync(host, handle, new string('x', 129)));
        Assert.Equal(InvalidRequest, await SendAsync(host, "operations/cancel", handle, new { }, "Operation"));
        Assert.Equal(InvalidGrant, await CancelAsync(host, handle, IdentityHttpHost.Pkce().Verifier));
        Assert.Equal("""200 {"kind":"cancelled"}""", await CancelAsync(host, handle));
        Assert.Equal(UnknownHandle, await CancelAsync(host, handle));

        await using var db = fixture.CreateContext();

        Assert.Equal(1, await db.Set<AuthenticationAuditEvent>().CountAsync(x => x.UserID == fixture.UserID && x.Outcome == "OperationCancelled", Ct));
    }

    [Fact]
    public async Task A_step_of_a_user_who_changed_is_not_given_up()
    {
        using var host = new IdentityHttpHost(fixture);

        await OweAsync("code");

        var handle = await HandleAsync(host);

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await CancelAsync(host, handle));

        await UpdateUserAsync(x => x.IsActive = true);
        await UpdateStateAsync(x => x.FactorGeneration++);

        Assert.Equal(Stale, await CancelAsync(host, handle));
    }

    [Theory]
    [InlineData("login/mfa")]
    [InlineData("operations/cancel")]
    public async Task A_next_step_that_is_no_request_is_refused(string route)
    {
        using var host = new IdentityHttpHost(fixture);

        await OweAsync("code");

        var handle = await HandleAsync(host);

        Assert.Equal("400 [no-store]  ", await RawAsync(host, route, handle, "null"));
        Assert.Equal("400 [no-store]  ", await RawAsync(host, route, handle, ""));
        Assert.Equal("400 []  ", await RawAsync(host, route, handle, "{"));
        Assert.Equal("400 []  ", await RawAsync(host, route, handle, """{"codeVerifier":1}"""));
        Assert.Equal("415 []  ", await RawAsync(host, route, handle, "{}", "text/plain"));
    }

    [Theory]
    [InlineData(false, Unavailable)]
    [InlineData(true, Stale)]
    public async Task A_database_that_fails_is_unavailable_and_a_change_at_the_same_time_is_stale(bool conflict, string expected)
    {
        var fault = new CommitFault(conflict);

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        var user = await SignInAsync(host);

        fault.On = true;

        Assert.Equal(expected, await LoginAsync(host));
        Assert.Equal(expected, await LoginAsync(host, password: "not the password"));

        fault.On = false;

        await OweAsync("code");

        var handle = await HandleAsync(host);

        fault.On = true;

        Assert.Equal(expected, await CodeAsync(host, handle, Code()));
        Assert.Equal(expected, await CodeAsync(host, handle, "000000"));
        Assert.Equal(expected, await CancelAsync(host, handle));

        fault.On = false;

        AssertSession(user, await CodeAsync(host, handle, Code()));
    }

    [Fact]
    public async Task A_rule_of_the_endpoint_refuses_after_the_right_password_and_after_the_right_code()
    {
        var registrations = new ServiceCollection();

        IdentityHttpHost.AddAdmissionServices(registrations, fixture, new("test-client", "test-api"), null, runStartupMigration: false);

        await using var provider = registrations.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var services = scope.ServiceProvider.GetRequiredService<IdentityAdmissionServices>();
        var asked = new List<long>();

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await PasswordAsync("not the password")));
        Assert.Empty(asked);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, Refused(await PasswordAsync(fixture.Password)));

        await OweAsync("code");

        using var host = new IdentityHttpHost(fixture);

        var handle = await HandleAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await CodeAsync("000000")));
        Assert.Equal([fixture.UserID], asked);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, Refused(await CodeAsync(Code())));
        Assert.Equal([fixture.UserID, fixture.UserID], asked);

        Task<AuthOutcome> PasswordAsync(string password) =>
            AuthService.BeginLoginAsync(services, fixture.Username, password, Proof.Challenge, RefuseAsync, Ct);

        Task<AuthOutcome> CodeAsync(string code) =>
            AuthService.CompleteLoginMfaAsync(services, handle, code, Proof.Verifier, RefuseAsync, Ct);

        Task<bool> RefuseAsync(User user)
        {
            asked.Add(user.ID);

            return Task.FromResult(false);
        }

        static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;
    }

    private async Task OweAsync(string owed)
    {
        await UpdateUserAsync(x =>
        {
            x.RequireChangePassword = owed == "password";
            x.Email = owed == "email" ? "synthetic@example.invalid" : null;
        });

        await UpdateStateAsync(x =>
        {
            x.LocalMfaRecoveryRequired = owed == "recovery";

            if (owed == "code")
                fixture.SetSyntheticFactor(x, fixture.FactorSecret);
        });

        await UpdatePolicyAsync(x => (x.MfaMandatory, x.RequireVerifiedEmail) = (owed == "mandatory", owed == "email"));
    }

    private PasswordLoginRequest Request() => new(fixture.Username, fixture.Password, Proof.Challenge);

    private Task<string> LoginAsync(IdentityHttpHost host, string? username = null, string? password = null) =>
        SendAsync(host, "login", null, new PasswordLoginRequest(username ?? fixture.Username, password ?? fixture.Password, Proof.Challenge));

    private async Task<string> HandleAsync(IdentityHttpHost host) => HandleOf(await LoginAsync(host));

    private static string HandleOf(string answer) => answer.Split("\"handle\":\"")[1].Split('"')[0];

    private static Task<string> CodeAsync(IdentityHttpHost host, string handle, string code, string? verifier = null) =>
        SendAsync(host, "login/mfa", handle, new CompleteMfaRequest(code, verifier ?? Proof.Verifier), "Operation");

    private static Task<string> CancelAsync(IdentityHttpHost host, string handle, string? verifier = null) =>
        SendAsync(host, "operations/cancel", handle, new CancelOperationRequest(verifier ?? Proof.Verifier), "Operation");

    private string Code() => new Totp(fixture.FactorSecret).ComputeTotp(Clock.GetUtcNow().UtcDateTime);

    private static async Task<string> RawAsync(IdentityHttpHost host, string route, string? handle, string body, string type = "application/json")
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/identity/v2/" + route)
        {
            Content = new StringContent(body, Encoding.UTF8, type),
        };

        if (handle is not null)
            message.Headers.Authorization = new AuthenticationHeaderValue("Operation", handle);

        using var response = await host.Client.SendAsync(message, Ct);

        return $"{(int)response.StatusCode} [{response.Headers.CacheControl}] {response.Content.Headers.ContentType} {await response.Content.ReadAsStringAsync(Ct)}";
    }
}
