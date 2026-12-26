using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// The authenticator over HTTP: added, replaced, a sign-in that needs its code, turned off, and what each of them refuses.
/// </summary>
public sealed class MfaEndpointTests
{
    private const string Phone = Flow.Phone;
    private const string Password = Flow.Password;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Clock clock = new();

    [Fact]
    public async Task An_account_adds_an_authenticator_signs_in_with_it_and_turns_it_off()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);

        Assert.False(await EnrolledAsync(host, token));

        var start = await host.StartMfaAsync(token);

        Assert.Equal((200, AuthOperationStep.Password), (start.Status, start.Step));

        var step = await host.ContinueAsync("mfa/password", start, new { CurrentPassword = Password });
        var shown = step.Body.Get("Challenge").Get("NewAuthenticator");

        Assert.Equal((200, AuthOperationStep.NewMfa), (step.Status, step.Step));
        Assert.StartsWith("otpauth://totp/Example", shown.Get("Uri").GetString());
        Assert.Contains("<svg", shown.Get("Svg").GetString());

        // Nothing has changed yet: the password alone still signs in.
        Assert.False(await EnrolledAsync(host, token));
        Assert.Equal("session", (await host.SignInAsync()).Kind);

        var confirmed = await host.ContinueAsync("mfa/confirm", step, new { Code = Code(step.Secret) });

        Assert.Equal((200, "mfaChanged"), (confirmed.Status, confirmed.Kind));
        Assert.True(await EnrolledAsync(host, confirmed.Session.AccessToken));

        // The password now gives a step, not a session.
        var signIn = await host.SignInAsync();

        Assert.Equal((200, AuthOperationStep.ExistingMfa, false), (signIn.Status, signIn.Step, signIn.HasSession));

        clock.Advance(30);

        var signedIn = await host.ContinueAsync("login/mfa", signIn, new { Code = Code(step.Secret) });

        Assert.Equal((200, "session"), (signedIn.Status, signedIn.Kind));

        clock.Advance(30);

        var turnedOff = await host.PostAsync("mfa/turn-off", new { Code = Code(step.Secret) }, signedIn.Session.AccessToken);

        Assert.Equal((200, "mfaChanged"), (turnedOff.Status, turnedOff.Kind));
        Assert.False(await EnrolledAsync(host, turnedOff.Session.AccessToken));
        Assert.Equal("session", (await host.SignInAsync()).Kind);

        // Again: there is none to turn off.
        Assert.Equal(
            (409, AuthFailureCode.StaleOperation),
            (await host.PostAsync("mfa/turn-off", new { Code = "000000" }, turnedOff.Session.AccessToken)).Failure);
    }

    [Fact]
    public async Task A_first_one_needs_the_password_and_a_replacement_a_code_of_the_one_it_replaces()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);

        // There is none to replace.
        Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.StartMfaAsync(token, replace: true)).Failure);

        var start = await host.StartMfaAsync(token);

        Assert.Equal(
            (400, "PasswordWrong", "CurrentPassword"),
            (await host.ContinueAsync("mfa/password", start, new { CurrentPassword = "another long password" })).FieldRefusal);

        Assert.Equal(1, (await StateAsync(host)).FailedProofs);

        var (old, session) = await host.EnableMfaAsync(token, clock.Now);

        Assert.Equal(0, (await StateAsync(host)).FailedProofs);

        // Now there is one, so the password no longer does it.
        Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.StartMfaAsync(session.AccessToken)).Failure);

        var replace = await host.StartMfaAsync(session.AccessToken, replace: true);

        Assert.Equal((200, AuthOperationStep.ExistingMfa), (replace.Status, replace.Step));

        // Each kind of handle is for its own endpoint.
        Assert.Equal((403, AuthFailureCode.InvalidGrant), (await host.ContinueAsync("mfa/password", replace, new { CurrentPassword = Password })).Failure);
        Assert.Equal((403, AuthFailureCode.InvalidGrant), (await host.ContinueAsync("login/mfa", replace, new { Code = Code(old) })).Failure);
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("mfa/existing", replace, new { Code = WrongCode(old) })).Refusal);

        clock.Advance(30);

        var step = await host.ContinueAsync("mfa/existing", replace, new { Code = Code(old) });

        Assert.Equal((200, AuthOperationStep.NewMfa), (step.Status, step.Step));

        // The first code of the new one clears the count, not the code of the old one.
        Assert.Equal(1, (await StateAsync(host)).FailedProofs);

        // Until its first code, the old one is the account's.
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("mfa/confirm", step, new { Code = WrongCode(step.Secret) })).Refusal);

        Assert.Equal(200, (await host.ContinueAsync("mfa/confirm", step, new { Code = Code(step.Secret) })).Status);

        clock.Advance(30);

        var signIn = await host.SignInAsync();

        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("login/mfa", signIn, new { Code = Code(old) })).Refusal);
        Assert.Equal(200, (await host.ContinueAsync("login/mfa", signIn, new { Code = Code(step.Secret) })).Status);
    }

    [Fact]
    public async Task Turning_it_on_or_off_gives_this_device_a_new_session_and_signs_the_others_out()
    {
        await using var host = await StartAsync();

        await RegisterAsync(host);

        var other = (await host.SignInAsync()).Session;
        var asking = (await host.SignInAsync()).Session;

        var (secret, mine) = await host.EnableMfaAsync(asking.AccessToken, clock.Now);

        foreach (var old in new[] { other, asking })
        {
            Assert.Equal((400, "SessionEnded"), (await host.PostAsync("refresh", new { old.RefreshToken })).Refusal);
            Assert.Equal((409, "SessionOutdated"), (await host.GetAsync("me", old.AccessToken)).Refusal);
        }

        var refreshed = await host.PostAsync("refresh", new { mine.RefreshToken });

        Assert.Equal(200, refreshed.Status);

        clock.Advance(30);

        var third = (await host.ContinueAsync("login/mfa", await host.SignInAsync(), new { Code = Code(secret) })).Session;

        clock.Advance(30);

        var turnedOff = await host.PostAsync("mfa/turn-off", new { Code = Code(secret) }, refreshed.Session.AccessToken);

        Assert.Equal(200, turnedOff.Status);
        Assert.Equal((409, "SessionOutdated"), (await host.GetAsync("me", third.AccessToken)).Refusal);
        Assert.Equal(200, (await host.GetAsync("me", turnedOff.Session.AccessToken)).Status);
    }

    [Fact]
    public async Task A_hosts_own_flow_takes_the_code_of_a_sign_in_and_of_the_turn_off()
    {
        await using var host = await StartAsync(services: x => x.AddScoped<AuthAuthenticatorFlow, HeldFlow>());

        var (secret, session) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);

        var step = await host.SignInAsync();

        clock.Advance(30);

        HeldFlow.Held = true;

        Assert.Equal((400, "TooManyAttempts"), (await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) })).Refusal);
        Assert.Equal((400, "TooManyAttempts"), (await host.PostAsync("mfa/turn-off", new { Code = Code(secret) }, session.AccessToken)).Refusal);

        HeldFlow.Held = false;

        Assert.Equal(200, (await host.PostAsync("mfa/turn-off", new { Code = Code(secret) }, session.AccessToken)).Status);
    }

    private sealed class HeldFlow(AuthAuthenticator authenticator, AuthProofBudget budget) : AuthAuthenticatorFlow(authenticator, budget)
    {
        public static bool Held { get; set; }

        protected override bool HasUsedAttempts(IAuthenticatorState state) => Held || base.HasUsedAttempts(state);
    }

    [Fact]
    public async Task A_code_signs_in_once()
    {
        await using var host = await StartAsync();

        var (secret, session) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);
        var step = await host.SignInAsync();

        // The code that activated it.
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) })).Refusal);

        clock.Advance(30);

        var code = Code(secret);

        Assert.Equal(200, (await host.ContinueAsync("login/mfa", step, new { Code = code })).Status);
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("login/mfa", step, new { Code = code })).Refusal);
        Assert.Equal((400, "CodeWrong"), (await host.PostAsync("mfa/turn-off", new { Code = code }, session.AccessToken)).Refusal);
    }

    [Fact]
    public async Task Wrong_codes_use_up_the_account_and_a_right_password_between_them_gives_nothing_back()
    {
        await using var host = await StartAsync(options: o => o.Throttle.SignInsPerIdentifier = null);

        var (secret, session) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);
        var replace = await host.StartMfaAsync(session.AccessToken, replace: true);

        clock.Advance(30);

        for (var i = 0; i < 10; i++)
        {
            var step = await host.SignInAsync();

            Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("login/mfa", step, new { Code = WrongCode(secret) })).Refusal);
        }

        // A right code does not help now, and neither does the password.
        Assert.Equal((400, "TooManyAttempts"), (await host.PostAsync("mfa/turn-off", new { Code = Code(secret) }, session.AccessToken)).Refusal);
        Assert.Equal((400, "TooManyAttempts"), (await host.ContinueAsync("mfa/existing", replace, new { Code = Code(secret) })).Refusal);
        Assert.Equal((400, "TooManyAttempts"), (await host.SignInAsync()).Refusal);
        Assert.Equal(10, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_sign_in_with_the_code_clears_the_count()
    {
        await using var host = await StartAsync();

        var (secret, _) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);
        var step = await host.SignInAsync();

        await host.ContinueAsync("login/mfa", step, new { Code = WrongCode(secret) });

        Assert.Equal(1, (await StateAsync(host)).FailedProofs);

        clock.Advance(30);

        await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) });

        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_step_ends_with_its_time_and_with_a_change_of_the_account()
    {
        await using var host = await StartAsync();

        var (secret, _) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);

        var expired = await host.SignInAsync();

        clock.Advance(300);

        Assert.Equal((400, "StepExpired"), (await host.ContinueAsync("login/mfa", expired, new { Code = Code(secret) })).Refusal);

        var step = await host.SignInAsync();
        var handle = step.Handle!;

        // A handle that is not one of ours says so before the body is read.
        foreach (var unknown in new[] { handle[..^2] + (handle[^2] == 'A' ? "BA" : "AA"), "not one of ours" })
            Assert.Equal((401, AuthFailureCode.InvalidGrant), (await host.ContinueAsync("login/mfa", unknown)).Failure);

        Assert.Equal((401, AuthFailureCode.InvalidGrant), (await host.PostAsync("login/mfa", new { })).Failure);

        // As a new password does.
        await host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1), Ct));

        Assert.Equal((409, "StepOutdated"), (await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) })).Refusal);
        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_new_authenticator_is_added_once_and_only_while_its_session_lives()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);
        var other = (await host.SignInAsync()).Session;

        // Two devices ask at once: the second to finish finds the account changed.
        var mine = await host.NewMfaAsync(token);
        var theirs = await host.NewMfaAsync(other.AccessToken);

        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("mfa/confirm", mine, new { Code = WrongCode(mine.Secret) })).Refusal);

        // A wrong code costs an attempt, not the step.
        Assert.Equal(200, (await host.ContinueAsync("mfa/confirm", mine, new { Code = Code(mine.Secret) })).Status);

        clock.Advance(30);

        Assert.Equal((409, "StepOutdated"), (await host.ContinueAsync("mfa/confirm", mine, new { Code = Code(mine.Secret) })).Refusal);
        Assert.Equal((409, "StepOutdated"), (await host.ContinueAsync("mfa/confirm", theirs, new { Code = Code(theirs.Secret) })).Refusal);
    }

    [Fact]
    public async Task A_signed_out_device_adds_no_authenticator()
    {
        await using var host = await StartAsync();

        await RegisterAsync(host);

        var session = (await host.SignInAsync()).Session;
        var step = await host.NewMfaAsync(session.AccessToken);

        await host.PostAsync("logout", new { session.RefreshToken });

        Assert.Equal((400, "SessionEnded"), (await host.ContinueAsync("mfa/confirm", step, new { Code = Code(step.Secret) })).Refusal);
        Assert.False((await StateAsync(host)).HasAuthenticator);
    }

    [Fact]
    public async Task A_step_can_be_given_up()
    {
        await using var host = await StartAsync();

        var start = await host.StartMfaAsync(await RegisterAsync(host));
        var cancelled = await host.ContinueAsync("operations/cancel", start);

        Assert.Equal((200, "cancelled"), (cancelled.Status, cancelled.Kind));
        Assert.Equal((401, AuthFailureCode.InvalidGrant), (await host.PostAsync("operations/cancel", new { CodeVerifier = Proof.Verifier })).Failure);
    }

    [Fact]
    public async Task A_step_of_an_account_that_changed_is_refused_also_to_give_it_up()
    {
        await using var host = await StartAsync();

        var start = await host.StartMfaAsync(await RegisterAsync(host));

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.Blocked, true), Ct));

        Assert.Equal((400, "SignInNotAllowed"), (await host.ContinueAsync("operations/cancel", start)).Refusal);

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.Blocked, false), Ct));
        await host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1), Ct));

        Assert.Equal((409, "StepOutdated"), (await host.ContinueAsync("operations/cancel", start)).Refusal);
    }

    [Fact]
    public async Task An_account_blocked_between_the_two_steps_does_not_sign_in()
    {
        await using var host = await StartAsync();

        var (secret, _) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);
        var step = await host.SignInAsync();

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.Blocked, true), Ct));

        clock.Advance(30);

        // Before the code is looked at, so a wrong one is not counted and a right one is not used.
        Assert.Equal((400, "SignInNotAllowed"), (await host.ContinueAsync("login/mfa", step, new { Code = WrongCode(secret) })).Refusal);
        Assert.Equal((400, "SignInNotAllowed"), (await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) })).Refusal);
        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_new_password_owed_since_the_first_step_is_asked_for_instead_of_a_session()
    {
        await using var host = await StartAsync();

        var (secret, _) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);
        var step = await host.SignInAsync();

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        clock.Advance(30);

        var answer = await host.ContinueAsync("login/mfa", step, new { Code = Code(secret) });

        Assert.Equal((200, AuthOperationStep.PasswordChange, null), (answer.Status, answer.Step, answer.Handle));
    }

    [Fact]
    public async Task A_new_password_that_is_owed_comes_before_turning_it_off()
    {
        await using var host = await StartAsync();

        var (secret, session) = await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        clock.Advance(30);

        foreach (var code in new[] { WrongCode(secret), Code(secret) })
        {
            var answer = await host.PostAsync("mfa/turn-off", new { Code = code }, session.AccessToken);

            Assert.Equal((200, AuthOperationStep.PasswordChange, null), (answer.Status, answer.Step, answer.Handle));
        }

        var state = await StateAsync(host);

        Assert.True(state.HasAuthenticator);
        Assert.Equal(0, state.FailedProofs);
    }

    [Fact]
    public async Task The_endpoints_of_a_signed_in_account_refuse_a_caller_who_is_not()
    {
        await using var host = await StartAsync();

        Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.GetAsync("mfa")).Failure);
        Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.PostAsync("mfa/start", new { CodeChallenge = Proof.Challenge })).Failure);
        Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.PostAsync("mfa/turn-off", new { Code = "123456" })).Failure);

        // A request that lacks a value says so first.
        Assert.Equal((400, AuthFailureCode.InvalidRequest), (await host.PostAsync("mfa/turn-off", new { Code = "1" })).Failure);
    }

    [Fact]
    public async Task Every_step_runs_in_its_place()
    {
        await using var host = await StartAsync(
            auth => auth
                .Replace<LoggedStatus>()
                .Replace<LoggedStart>()
                .Replace<LoggedPassword>()
                .Replace<LoggedExisting>()
                .Replace<LoggedConfirm>()
                .Replace<LoggedTurnOff>()
                .Replace<LoggedMfaSignIn>(),
            services: x => x.AddSingleton<StepLog>());

        var log = host.App.Services.GetRequiredService<StepLog>();
        var token = await RegisterAsync(host);

        await EnrolledAsync(host, token);

        Assert.Equal(["check"], log.Take());

        var step = await host.NewMfaAsync(token);

        Assert.Equal(["check start", "check password", "name"], log.Take());
        Assert.Contains("the%20owner", step.Body.Get("Challenge").Get("NewAuthenticator").Get("Uri").GetString());

        await host.ContinueAsync("mfa/confirm", step, new { Code = WrongCode(step.Secret) });

        Assert.Equal(["check"], log.Take());

        var confirmed = await host.ContinueAsync("mfa/confirm", step, new { Code = Code(step.Secret) });

        Assert.Equal(["check", "activated"], log.Take());

        clock.Advance(30);

        var signedIn = await host.ContinueAsync("login/mfa", await host.SignInAsync(), new { Code = Code(step.Secret), AppVersion = "2.1" });

        Assert.Equal(["check 2.1", "may sign in", "signed in 2.1"], log.Take());

        clock.Advance(30);

        var replace = await host.StartMfaAsync(confirmed.Session.AccessToken, replace: true);

        await host.ContinueAsync("mfa/existing", replace, new { Code = Code(step.Secret) });

        Assert.Equal(["check start", "check existing", "name"], log.Take());

        clock.Advance(30);

        var turnedOff = await host.PostAsync("mfa/turn-off", new { Code = Code(step.Secret) }, signedIn.Session.AccessToken);

        await host.PostAsync("mfa/turn-off", new { Code = Code(step.Secret) }, turnedOff.Session.AccessToken);

        // The second one turned nothing off.
        Assert.Equal(["check", "turned off", "check"], log.Take());
    }

    [Fact]
    public async Task A_host_rule_refuses_the_sign_in_before_a_code_is_asked_for()
    {
        await using var host = await StartAsync(auth => auth.Replace<ClosedAtNight>());

        await host.EnableMfaAsync(await RegisterAsync(host), clock.Now);

        Assert.Equal((400, "SignInNotAllowed"), (await host.SignInAsync()).Refusal);
    }

    [Fact]
    public async Task With_the_group_off_an_account_with_an_authenticator_still_signs_in()
    {
        await using var host = await StartAsync(map: o => o.Groups[AuthEndpointGroups.Mfa] = false);

        var token = await RegisterAsync(host);

        Assert.Equal(404, (await host.Client.GetJsonAsync("api/auth/mfa", token)).Status);
        Assert.Equal(404, (await host.StartMfaAsync(token)).Status);
        Assert.Equal(401, (await host.ContinueAsync("login/mfa", "x")).Status);
    }

    [Fact]
    public async Task It_is_off_unless_the_host_turns_it_on()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(404, (await host.Client.GetJsonAsync("api/auth/mfa")).Status);
        Assert.Equal(404, (await host.ContinueAsync("login/mfa", "x")).Status);
        Assert.Equal(404, (await host.ContinueAsync("password-change/mfa", "x")).Status);
    }

    [Theory]
    [InlineData("name", "AppName")]
    [InlineData("key", "ActiveKeyId")]
    [InlineData("active key", "ActiveKeyId")]
    [InlineData("empty key", "32 bytes")]
    [InlineData("password", "sign-in with a password is off")]
    public async Task A_missing_setting_stops_the_mapping(string missing, string message)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(options: o =>
        {
            switch (missing)
            {
                case "name":
                    o.Mfa.AppName = "";
                    break;

                case "key":
                    o.Mfa.Keys.Clear();
                    break;

                case "active key":
                    o.Mfa.ActiveKeyId = "";
                    break;

                case "empty key":
                    o.Mfa.Keys[o.Mfa.ActiveKeyId] = "";
                    break;

                case "password":
                    o.Password.Enabled = false;
                    break;
            }
        }));

        Assert.Contains(message, error.Message);
    }

    private async Task<TestHost> StartAsync(
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<ShiftAuthEndpointOptions>? map = null,
        Action<IServiceCollection>? services = null,
        Action<ShiftAuthOptions<Customer>>? options = null)
    {
        var host = await TestHost.StartAsync(
            endpoints,
            map,
            services,
            o =>
            {
                o.Mfa.Enabled = true;
                o.Mfa.AppName = "Example";
                o.Mfa.ActiveKeyId = "test";
                o.Mfa.Keys["test"] = Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(x => (byte)x)]);

                options?.Invoke(o);
            });

        // A code lasts 30 seconds and works once, so the tests move the time themselves.
        host.App.Services.GetRequiredService<MfaServices>().Authenticator.Clock = clock;
        host.App.Services.GetRequiredService<AuthOperations>().Clock = clock;

        return host;
    }

    private static async Task<string> RegisterAsync(TestHost host, string phone = Phone)
    {
        var answer = await host.PostAsync("register", new { Phone = phone, Password });

        return answer.Session.AccessToken;
    }

    private static async Task<bool> EnrolledAsync(TestHost host, string token) =>
        (await host.GetAsync("mfa", token)).Body.Get("Enrolled").GetBoolean();

    private static Task<AuthSecurityState> StateAsync(TestHost host) =>
        host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().OrderBy(x => x.AccountID).FirstAsync(Ct));

    private string Code(byte[] secret) => new Totp(secret).ComputeTotp(clock.Now.UtcDateTime);

    // Not the code of any period near now.
    private string WrongCode(byte[] secret)
    {
        var near = Enumerable.Range(-2, 5)
            .Select(x => new Totp(secret).ComputeTotp(clock.Now.AddSeconds(x * 30).UtcDateTime))
            .ToList();

        return Enumerable.Range(0, 10)
            .Select(x => new string((char)('0' + x), 6))
            .First(x => !near.Contains(x));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }

    public sealed class StepLog
    {
        private readonly List<string> steps = [];

        public void Add(string step) => steps.Add(step);

        public List<string> Take()
        {
            var taken = steps.ToList();

            steps.Clear();

            return taken;
        }
    }

    public sealed class LoggedStatus(StepLog log) : MfaStatusEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedStart(StepLog log) : MfaStartEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(StartMfaRequest request, AuthEndpointContext context)
        {
            log.Add("check start");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedPassword(StepLog log) : MfaPasswordEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(PasswordChangeProofRequest request, AuthEndpointContext context)
        {
            log.Add("check password");

            return Task.CompletedTask;
        }

        protected override string AccountNameOf(Customer account)
        {
            log.Add("name");

            return "the owner";
        }
    }

    public sealed class LoggedExisting(StepLog log) : MfaExistingEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(CompleteMfaRequest request, AuthEndpointContext context)
        {
            log.Add("check existing");

            return Task.CompletedTask;
        }

        protected override string AccountNameOf(Customer account)
        {
            log.Add("name");

            return "the owner";
        }
    }

    public sealed class LoggedConfirm(StepLog log) : MfaConfirmEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(CompleteMfaRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnActivatedAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("activated");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedTurnOff(StepLog log) : MfaTurnOffEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(TurnOffMfaRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnTurnedOffAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("turned off");

            return Task.CompletedTask;
        }
    }

    public sealed record CustomerMfaSignInRequest : CompleteMfaRequest
    {
        public string? AppVersion { get; init; }
    }

    public sealed class LoggedMfaSignIn(StepLog log) : MfaSignInEndpoint<Customer, CustomerSession, CustomerMfaSignInRequest>
    {
        protected override Task CheckAsync(CustomerMfaSignInRequest request, AuthEndpointContext context)
        {
            log.Add("check " + request.AppVersion);

            return Task.CompletedTask;
        }

        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("may sign in");

            return Task.FromResult(true);
        }

        protected override Task OnSignedInAsync(CustomerMfaSignInRequest request, Customer account, CustomerSession session, AuthEndpointContext context)
        {
            log.Add("signed in " + request.AppVersion);

            return Task.CompletedTask;
        }
    }

    public sealed class ClosedAtNight : SignInEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }
}
