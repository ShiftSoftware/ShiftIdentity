using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// The authenticator over HTTP: set up, activate, a sign-in that needs the code, turn off, and what each of them refuses.
/// </summary>
public sealed class MfaEndpointTests
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Clock clock = new();

    [Fact]
    public async Task An_account_sets_up_an_authenticator_signs_in_with_it_and_turns_it_off()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);

        Assert.False(await EnabledAsync(host, token));

        var setup = await PostAsync(host, "mfa/setup", new { Password }, token);

        Assert.Equal(200, setup.Status);
        Assert.StartsWith("otpauth://totp/Example", setup.Entity.Get("Uri").GetString());
        Assert.Contains("<svg", setup.Entity.Get("QrCodeSvg").GetString());

        // Nothing has changed yet: the password alone still signs in.
        Assert.False(await EnabledAsync(host, token));
        Assert.Equal((int)SignInStep.SignedIn, (await SignInAsync(host)).Entity.Get("Step").GetInt32());

        var secret = SecretOf(setup);
        var activated = await PostAsync(host, "mfa/activate", new { Pending = PendingOf(setup), Code = Code(secret) }, token);

        Assert.Equal(200, activated.Status);
        Assert.True(activated.Entity.Get("Enabled").GetBoolean());
        Assert.True(await EnabledAsync(host, token));

        // The password now gives a step, not a session.
        var step = await SignInAsync(host);

        Assert.Equal((200, (int)SignInStep.Mfa), (step.Status, step.Entity.Get("Step").GetInt32()));
        Assert.Equal(JsonValueKind.Null, step.Entity.Get("Session").ValueKind);

        clock.Advance(30);

        var signedIn = await PostAsync(host, "login/mfa", new { Pending = PendingOf(step), Code = Code(secret) });

        Assert.Equal((200, (int)SignInStep.SignedIn), (signedIn.Status, signedIn.Entity.Get("Step").GetInt32()));

        var second = signedIn.Entity.Get("Session").Get("AccessToken").GetString()!;

        Assert.True(await EnabledAsync(host, second));

        clock.Advance(30);

        var turnedOff = await PostAsync(host, "mfa/turn-off", new { Code = Code(secret) }, second);

        Assert.Equal(200, turnedOff.Status);
        Assert.False(turnedOff.Entity.Get("Enabled").GetBoolean());
        Assert.False(await EnabledAsync(host, second));
        Assert.Equal((int)SignInStep.SignedIn, (await SignInAsync(host)).Entity.Get("Step").GetInt32());

        // Again, with any code: it is off, and stays so.
        Assert.Equal(200, (await PostAsync(host, "mfa/turn-off", new { Code = "000000" }, second)).Status);
    }

    [Fact]
    public async Task A_setup_needs_the_password_and_a_replacement_needs_a_code_of_the_authenticator_it_replaces()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);

        Assert.Equal((400, "InvalidRequest"), (await PostAsync(host, "mfa/setup", new { }, token)).Refusal);
        Assert.Equal((400, "PasswordWrong"), (await PostAsync(host, "mfa/setup", new { Password = "another long password" }, token)).Refusal);
        Assert.Equal(1, (await StateAsync(host)).FailedProofs);

        var old = await EnableAsync(host, token);

        Assert.Equal(0, (await StateAsync(host)).FailedProofs);

        // The password no longer does it.
        Assert.Equal((400, "InvalidRequest"), (await PostAsync(host, "mfa/setup", new { Password }, token)).Refusal);
        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "mfa/setup", new { Code = WrongCode(old) }, token)).Refusal);

        clock.Advance(30);

        var replacement = await PostAsync(host, "mfa/setup", new { Code = Code(old) }, token);
        var secret = SecretOf(replacement);

        Assert.Equal(200, (await PostAsync(host, "mfa/activate", new { Pending = PendingOf(replacement), Code = Code(secret) }, token)).Status);

        clock.Advance(30);

        var pending = PendingOf(await SignInAsync(host));

        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "login/mfa", new { Pending = pending, Code = Code(old) })).Refusal);
        Assert.Equal(200, (await PostAsync(host, "login/mfa", new { Pending = pending, Code = Code(secret) })).Status);
    }

    [Fact]
    public async Task Turning_it_on_or_off_signs_out_the_other_devices_and_keeps_this_one()
    {
        await using var host = await StartAsync();

        await RegisterAsync(host);

        var other = (await SignInAsync(host)).Entity.Get("Session");
        var mine = (await SignInAsync(host)).Entity.Get("Session");
        var token = mine.Get("AccessToken").GetString()!;

        var secret = await EnableAsync(host, token);

        Assert.Equal((401, "SessionEnded"), (await RefreshAsync(host, other)).Refusal);
        Assert.Equal((401, "SessionEnded"), (await GetAsync(host, "me", other.Get("AccessToken").GetString()!)).Refusal);

        var refreshed = await RefreshAsync(host, mine);

        Assert.Equal(200, refreshed.Status);

        token = refreshed.Entity.Get("AccessToken").GetString()!;

        clock.Advance(30);

        var third = await SignInWithCodeAsync(host, secret);

        clock.Advance(30);

        Assert.Equal(200, (await PostAsync(host, "mfa/turn-off", new { Code = Code(secret) }, token)).Status);
        Assert.Equal((401, "SessionEnded"), (await GetAsync(host, "me", third)).Refusal);
        Assert.Equal(200, (await GetAsync(host, "me", token)).Status);
    }

    [Fact]
    public async Task A_code_signs_in_once()
    {
        await using var host = await StartAsync();

        var secret = await EnableAsync(host, await RegisterAsync(host));
        var pending = PendingOf(await SignInAsync(host));

        // The code that activated it.
        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "login/mfa", new { Pending = pending, Code = Code(secret) })).Refusal);

        clock.Advance(30);

        var code = Code(secret);

        Assert.Equal(200, (await PostAsync(host, "login/mfa", new { Pending = pending, Code = code })).Status);
        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "login/mfa", new { Pending = pending, Code = code })).Refusal);
        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "mfa/turn-off", new { Code = code }, await TokenAfterAsync(host, secret))).Refusal);
    }

    [Fact]
    public async Task Wrong_codes_use_up_the_account_and_a_right_password_between_them_gives_nothing_back()
    {
        await using var host = await StartAsync(options: o => o.Throttle.SignInsPerIdentifier = null);

        var token = await RegisterAsync(host);
        var secret = await EnableAsync(host, token);

        clock.Advance(30);

        for (var i = 0; i < 10; i++)
        {
            var pending = PendingOf(await SignInAsync(host));

            Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "login/mfa", new { Pending = pending, Code = WrongCode(secret) })).Refusal);
        }

        // A right code does not help now, and neither does the password.
        Assert.Equal((429, "TooManyAttempts"), (await PostAsync(host, "mfa/turn-off", new { Code = Code(secret) }, token)).Refusal);
        Assert.Equal((429, "TooManyAttempts"), (await PostAsync(host, "mfa/setup", new { Code = Code(secret) }, token)).Refusal);
        Assert.Equal((429, "TooManyAttempts"), (await SignInAsync(host)).Refusal);
        Assert.Equal(10, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_sign_in_with_the_code_clears_the_count()
    {
        await using var host = await StartAsync();

        var secret = await EnableAsync(host, await RegisterAsync(host));
        var pending = PendingOf(await SignInAsync(host));

        await PostAsync(host, "login/mfa", new { Pending = pending, Code = WrongCode(secret) });

        Assert.Equal(1, (await StateAsync(host)).FailedProofs);

        clock.Advance(30);

        await PostAsync(host, "login/mfa", new { Pending = pending, Code = Code(secret) });

        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_pending_sign_in_ends_with_its_time_and_with_a_change_of_the_account()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);
        var setup = await PostAsync(host, "mfa/setup", new { Password }, token);
        var secret = await EnableAsync(host, token);

        var expired = PendingOf(await SignInAsync(host));

        clock.Advance(600);

        Assert.Equal((400, "StepExpired"), (await TrySignInAsync(host, expired, secret)).Refusal);

        var pending = PendingOf(await SignInAsync(host));

        Assert.Equal((400, "StepExpired"), (await TrySignInAsync(host, pending[..^2] + (pending[^2] == 'A' ? "BA" : "AA"), secret)).Refusal);
        Assert.Equal((400, "StepExpired"), (await TrySignInAsync(host, "not one of ours", secret)).Refusal);

        // The other kind of pending value.
        Assert.Equal((400, "StepExpired"), (await TrySignInAsync(host, PendingOf(setup), secret)).Refusal);

        // As a new password does.
        await host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1), Ct));

        Assert.Equal((400, "StepExpired"), (await TrySignInAsync(host, pending, secret)).Refusal);
        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task A_pending_setup_is_for_the_session_that_asked_and_for_once()
    {
        await using var host = await StartAsync();

        var token = await RegisterAsync(host);
        var other = (await SignInAsync(host)).Entity.Get("Session").Get("AccessToken").GetString()!;
        var stranger = await RegisterAsync(host, "+964 750 123 4568");

        var setup = await PostAsync(host, "mfa/setup", new { Password }, token);
        var secret = SecretOf(setup);

        object Activation() => new { Pending = PendingOf(setup), Code = Code(secret) };

        Assert.Equal((400, "StepExpired"), (await PostAsync(host, "mfa/activate", Activation(), other)).Refusal);
        Assert.Equal((400, "StepExpired"), (await PostAsync(host, "mfa/activate", Activation(), stranger)).Refusal);
        Assert.Equal((400, "CodeWrong"), (await PostAsync(host, "mfa/activate", new { Pending = PendingOf(setup), Code = WrongCode(secret) }, token)).Refusal);

        // A wrong code costs an attempt, not the setup.
        Assert.Equal(200, (await PostAsync(host, "mfa/activate", Activation(), token)).Status);

        clock.Advance(30);

        Assert.Equal((400, "StepExpired"), (await PostAsync(host, "mfa/activate", Activation(), token)).Refusal);

        var late = await PostAsync(host, "mfa/setup", new { Code = Code(secret) }, token);

        clock.Advance(600);

        Assert.Equal((400, "StepExpired"), (await PostAsync(host, "mfa/activate", new { Pending = PendingOf(late), Code = Code(SecretOf(late)) }, token)).Refusal);
    }

    [Fact]
    public async Task An_account_that_owes_a_new_password_gives_the_code_first_and_gets_no_session()
    {
        await using var host = await StartAsync();

        var secret = await EnableAsync(host, await RegisterAsync(host));

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.RequireChangePassword, true), Ct));

        clock.Advance(30);

        var step = await SignInAsync(host);

        Assert.Equal((int)SignInStep.Mfa, step.Entity.Get("Step").GetInt32());

        var result = await TrySignInAsync(host, PendingOf(step), secret);

        Assert.Equal((200, (int)SignInStep.ChangePassword), (result.Status, result.Entity.Get("Step").GetInt32()));
        Assert.Equal(JsonValueKind.Null, result.Entity.Get("Session").ValueKind);
    }

    [Fact]
    public async Task An_account_blocked_between_the_two_steps_does_not_sign_in()
    {
        await using var host = await StartAsync();

        var secret = await EnableAsync(host, await RegisterAsync(host));
        var pending = PendingOf(await SignInAsync(host));

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.Blocked, true), Ct));

        clock.Advance(30);

        // Before the code is looked at, so a wrong one is not counted and a right one is not used.
        Assert.Equal((403, "SignInNotAllowed"), (await PostAsync(host, "login/mfa", new { Pending = pending, Code = WrongCode(secret) })).Refusal);
        Assert.Equal((403, "SignInNotAllowed"), (await TrySignInAsync(host, pending, secret)).Refusal);
        Assert.Equal(0, (await StateAsync(host)).FailedProofs);
    }

    [Fact]
    public async Task The_endpoints_of_a_signed_in_account_refuse_a_caller_who_is_not()
    {
        await using var host = await StartAsync();

        Assert.Equal(401, (await host.Client.GetJsonAsync("api/auth/mfa")).Status);
        Assert.Equal(401, (await host.Client.PostJsonAsync("api/auth/mfa/setup", new { Password })).Status);
        Assert.Equal(401, (await host.Client.PostJsonAsync("api/auth/mfa/activate", new { Pending = "x", Code = "1" })).Status);
        Assert.Equal(401, (await host.Client.PostJsonAsync("api/auth/mfa/turn-off", new { Code = "1" })).Status);

        // And a step without its values.
        Assert.Equal(400, (await host.Client.PostJsonAsync("api/auth/login/mfa", new { })).Status);
    }

    [Fact]
    public async Task Every_step_runs_in_its_place()
    {
        await using var host = await StartAsync(
            auth => auth
                .Replace<LoggedStatus>()
                .Replace<LoggedSetup>()
                .Replace<LoggedActivate>()
                .Replace<LoggedTurnOff>()
                .Replace<LoggedMfaSignIn>(),
            services: x => x.AddSingleton<StepLog>());

        var log = host.App.Services.GetRequiredService<StepLog>();
        var token = await RegisterAsync(host);

        await EnabledAsync(host, token);

        Assert.Equal(["check"], log.Take());

        var setup = await PostAsync(host, "mfa/setup", new { Password }, token);

        Assert.Equal(["check", "name"], log.Take());
        Assert.Contains("the%20owner", setup.Entity.Get("Uri").GetString());

        var secret = SecretOf(setup);

        await PostAsync(host, "mfa/activate", new { Pending = PendingOf(setup), Code = WrongCode(secret) }, token);

        Assert.Equal(["check"], log.Take());

        await PostAsync(host, "mfa/activate", new { Pending = PendingOf(setup), Code = Code(secret) }, token);

        Assert.Equal(["check", "activated"], log.Take());

        clock.Advance(30);

        var step = await SignInAsync(host);

        await PostAsync(host, "login/mfa", new { Pending = PendingOf(step), Code = Code(secret), AppVersion = "2.1" });

        Assert.Equal(["check 2.1", "may sign in", "signed in 2.1"], log.Take());

        clock.Advance(30);

        await PostAsync(host, "mfa/turn-off", new { Code = Code(secret) }, token);
        await PostAsync(host, "mfa/turn-off", new { Code = Code(secret) }, token);

        // The second one turned nothing off.
        Assert.Equal(["check", "turned off", "check"], log.Take());
    }

    [Fact]
    public async Task A_host_rule_refuses_the_sign_in_before_a_code_is_asked_for()
    {
        await using var host = await StartAsync(auth => auth.Replace<ClosedAtNight>());

        await EnableAsync(host, await RegisterAsync(host));

        Assert.Equal((403, "SignInNotAllowed"), (await SignInAsync(host)).Refusal);
    }

    [Fact]
    public async Task With_the_group_off_an_account_with_an_authenticator_still_signs_in()
    {
        await using var host = await StartAsync(map: o => o.Groups[AuthEndpointGroups.Mfa] = false);

        var token = await RegisterAsync(host);

        Assert.Equal(404, (await host.Client.GetJsonAsync("api/auth/mfa", token)).Status);
        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/mfa/setup", new { Password })).Status);
        Assert.Equal((400, "StepExpired"), (await PostAsync(host, "login/mfa", new { Pending = "x", Code = "1" })).Refusal);
    }

    [Fact]
    public async Task It_is_off_unless_the_host_turns_it_on()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(404, (await host.Client.GetJsonAsync("api/auth/mfa")).Status);
        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/login/mfa", new { Pending = "x", Code = "1" })).Status);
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
        var mfa = host.App.Services.GetRequiredService<MfaServices>();

        mfa.Authenticator.Clock = clock;
        mfa.Steps.Clock = clock;

        return host;
    }

    private static async Task<string> RegisterAsync(TestHost host, string phone = Phone)
    {
        var answer = await PostAsync(host, "register", new { Phone = phone, Password });

        return answer.Entity.Get("Session").Get("AccessToken").GetString()!;
    }

    private static Task<Answer> SignInAsync(TestHost host) => PostAsync(host, "login", new { Identifier = Phone, Password });

    private Task<Answer> TrySignInAsync(TestHost host, string pending, byte[] secret) =>
        PostAsync(host, "login/mfa", new { Pending = pending, Code = Code(secret) });

    private async Task<string> SignInWithCodeAsync(TestHost host, byte[] secret)
    {
        var answer = await TrySignInAsync(host, PendingOf(await SignInAsync(host)), secret);

        return answer.Entity.Get("Session").Get("AccessToken").GetString()!;
    }

    // A session of its own, with the next code, for a test that needs the one before it to be used.
    private async Task<string> TokenAfterAsync(TestHost host, byte[] secret)
    {
        clock.Advance(30);

        var token = await SignInWithCodeAsync(host, secret);

        clock.Advance(-30);

        return token;
    }

    /// <summary>Sets up and activates an authenticator, and returns its secret.</summary>
    private async Task<byte[]> EnableAsync(TestHost host, string token)
    {
        var setup = await PostAsync(host, "mfa/setup", new { Password }, token);
        var secret = SecretOf(setup);
        var activated = await PostAsync(host, "mfa/activate", new { Pending = PendingOf(setup), Code = Code(secret) }, token);

        Assert.Equal(200, activated.Status);

        return secret;
    }

    private static Task<Answer> RefreshAsync(TestHost host, JsonElement session) =>
        PostAsync(host, "refresh", new { RefreshToken = session.Get("RefreshToken").GetString() });

    private static async Task<bool> EnabledAsync(TestHost host, string token) =>
        (await GetAsync(host, "mfa", token)).Entity.Get("Enabled").GetBoolean();

    private static Task<AuthSecurityState> StateAsync(TestHost host) =>
        host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().OrderBy(x => x.AccountID).FirstAsync(Ct));

    private static async Task<Answer> GetAsync(TestHost host, string route, string token)
    {
        var (status, body) = await host.Client.GetJsonAsync("api/auth/" + route, token);

        return new(status, body);
    }

    private static async Task<Answer> PostAsync(TestHost host, string route, object body, string? token = null)
    {
        var (status, answer) = await host.Client.SendJsonAsync(HttpMethod.Post, "api/auth/" + route, body, token);

        return new(status, answer);
    }

    private static string PendingOf(Answer answer) => answer.Entity.Get("Pending").GetString()!;

    private static byte[] SecretOf(Answer setup) => Base32Encoding.ToBytes(setup.Entity.Get("ManualKey").GetString());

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

    private sealed record Answer(int Status, JsonElement Body)
    {
        public JsonElement Entity => Body.Get("Entity");

        public (int, string?) Refusal => (Status, Body.Code());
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

    public sealed class LoggedSetup(StepLog log) : MfaSetupEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(MfaSetupRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override string AccountNameOf(Customer account)
        {
            log.Add("name");

            return "the owner";
        }
    }

    public sealed class LoggedActivate(StepLog log) : MfaActivateEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(MfaActivateRequest request, AuthEndpointContext context)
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
        protected override Task CheckAsync(MfaTurnOffRequest request, AuthEndpointContext context)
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

    public sealed record CustomerMfaSignInRequest : MfaSignInRequest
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
