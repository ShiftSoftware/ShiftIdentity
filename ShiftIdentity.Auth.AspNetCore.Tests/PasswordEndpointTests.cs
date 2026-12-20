using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// A forgotten password, a changed one, and one the account owes: what each proves, which devices stay signed in, and what
/// the refusals give away.
/// </summary>
public sealed class PasswordEndpointTests
{
    private const string Phone = Flow.Phone;
    private const string Password = Flow.Password;
    private const string NewPassword = Flow.NewPassword;

    private readonly Outbox outbox = new();

    // ── Forgot and reset ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_reset_sets_the_password_and_signs_every_device_out()
    {
        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);

        Assert.Equal(200, (await host.PostAsync("password/forgot", new { Phone })).Status);
        Assert.Equal(("reset-password", Phone), (outbox.Sent[^1].Purpose, outbox.Sent[^1].To));

        var code = outbox.LastCode;

        Assert.Equal(
            (400, "CodeWrong", "Code"),
            (await host.PostAsync("password/reset", new { Phone, Code = outbox.WrongCode, NewPassword })).FieldRefusal);

        Assert.Equal(200, (await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword })).Status);

        Assert.Equal(401, (await host.GetAsync("me", device.AccessToken)).Status);
        Assert.Equal((401, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);

        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword })).Refusal);
    }

    [Fact]
    public async Task Forgot_answers_alike_and_sends_nothing_for_a_phone_no_account_has()
    {
        await using var host = await Flow.StartAsync(outbox);

        Assert.Equal(200, (await host.PostAsync("password/forgot", new { Phone })).Status);
        Assert.Empty(outbox.Sent);
        Assert.Equal((400, "CodeWrong"), (await host.PostAsync("password/reset", new { Phone, Code = "123456", NewPassword })).Refusal);
    }

    [Fact]
    public async Task A_password_that_breaks_a_rule_does_not_use_the_code()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.PostAsync("password/forgot", new { Phone });

        var code = outbox.LastCode;

        Assert.Equal(
            (400, "PasswordTooShort", "NewPassword"),
            (await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword = "short" })).FieldRefusal);

        Assert.Equal(200, (await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword })).Status);
    }

    [Fact]
    public async Task Only_a_code_that_was_sent_for_it_resets()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);

        var signInCode = await host.SendCodeAsync(outbox);

        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("password/reset", new { Phone, Code = signInCode, NewPassword })).Refusal);

        await host.PostAsync("password/forgot", new { Phone });

        Assert.NotEqual((200, 1), await TryCodeSignInAsync(host, outbox.LastCode == signInCode ? "000000" : outbox.LastCode));
    }

    [Fact]
    public async Task An_account_that_never_proved_its_phone_proves_it_by_the_reset()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterUnprovenAsync();

        Assert.Equal(401, (await host.SignInAsync()).Status);

        await ResetAsync(host, NewPassword);

        Assert.Equal([(Phone, true)], await host.IdentifiersAsync());
        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);
    }

    [Fact]
    public async Task An_account_that_registered_with_a_code_alone_gets_its_first_password_by_a_reset()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => (x.PasswordHash, x.Salt) = ([], []));

        Assert.Equal(401, (await host.SignInAsync()).Status);

        await ResetAsync(host, NewPassword);

        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);
    }

    [Fact]
    public async Task The_forgotten_password_itself_is_taken_unless_the_account_owes_another()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await ResetAsync(host, Password);

        Assert.Equal(1, (await host.SignInAsync()).Step);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);
        await host.PostAsync("password/forgot", new { Phone });

        Assert.Equal(
            (400, "PasswordSameAsCurrent", "NewPassword"),
            (await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword = Password })).FieldRefusal);

        await ResetAsync(host, NewPassword);

        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);
    }

    [Fact]
    public async Task An_authenticator_stays_on_and_its_wrong_codes_stay_counted()
    {
        await using var host = await StartWithMfaAsync();

        var device = await host.RegisterAsync(outbox);

        await EnableMfaAsync(host, device.AccessToken);

        var step = await host.SignInAsync();

        Assert.Equal((400, "CodeWrong"), (await host.PostAsync("login/mfa", new { step.Pending, Code = "abcdef" })).Refusal);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        await ResetAsync(host, NewPassword);

        Assert.Equal((2, false), ((await host.SignInAsync(NewPassword)).Step, (await host.SignInAsync(NewPassword)).HasSession));
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        // Nor does a code to the phone stand in for it.
        Assert.Equal((200, 2), await TryCodeSignInAsync(host, await host.SendCodeAsync(outbox)));
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);
    }

    [Fact]
    public async Task A_stranger_s_authenticator_does_not_keep_the_phone_s_holder_out()
    {
        await using var host = await StartWithMfaAsync(o => o.Password.VerifiedOnly = false);

        var stranger = (await host.PostAsync("register", new { Phone, Password })).Session;

        await EnableMfaAsync(host, stranger.AccessToken);
        await ResetAsync(host, NewPassword);

        Assert.False((await host.StateAsync()).HasAuthenticator);
        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);
        Assert.Equal(401, (await host.GetAsync("me", stranger.AccessToken)).Status);
    }

    // ── Change ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_change_keeps_this_device_and_signs_the_others_out()
    {
        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);
        var other = (await host.SignInAsync()).Session;

        Assert.Equal(200, (await ChangeAsync(host, device, Password, NewPassword)).Status);

        Assert.Equal(200, (await host.GetAsync("me", device.AccessToken)).Status);
        Assert.Equal(200, (await host.PostAsync("refresh", new { device.RefreshToken })).Status);
        Assert.Equal(401, (await host.GetAsync("me", other.AccessToken)).Status);
        Assert.Equal(401, (await host.PostAsync("refresh", new { other.RefreshToken })).Status);

        Assert.Equal((401, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);
    }

    [Fact]
    public async Task A_change_needs_the_current_password_and_counts_a_wrong_one()
    {
        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);

        Assert.Equal((400, "PasswordWrong", "CurrentPassword"), (await ChangeAsync(host, device, "not my password", NewPassword)).FieldRefusal);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        // That the new password is the current one is not told to someone who does not know it.
        Assert.Equal((400, "PasswordWrong"), (await ChangeAsync(host, device, "not my password", Password)).Refusal);
        Assert.Equal((400, "PasswordSameAsCurrent", "NewPassword"), (await ChangeAsync(host, device, Password, Password)).FieldRefusal);
        Assert.Equal((400, "PasswordBlocked", "NewPassword"), (await ChangeAsync(host, device, Password, Phone)).FieldRefusal);

        for (var i = 1; i <= 10; i++)
            await ChangeAsync(host, device, "not my password", NewPassword);

        Assert.Equal((429, "TooManyAttempts"), (await ChangeAsync(host, device, Password, NewPassword)).Refusal);
        Assert.Equal(200, (await host.GetAsync("me", device.AccessToken)).Status);

        Assert.Equal(401, (await host.PostAsync("password/change", new { CurrentPassword = Password, NewPassword })).Status);
    }

    [Fact]
    public async Task An_account_without_a_password_cannot_change_one()
    {
        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => (x.PasswordHash, x.Salt) = ([], []));

        Assert.Equal((400, "PasswordWrong"), (await ChangeAsync(host, device, Password, NewPassword)).Refusal);
    }

    [Fact]
    public async Task Forgot_and_reset_need_a_host_that_sends_codes_and_change_does_not()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(404, (await host.PostAsync("password/forgot", new { Phone })).Status);
        Assert.Equal(404, (await host.PostAsync("password/reset", new { Phone, Code = "123456", NewPassword })).Status);

        var device = (await host.PostAsync("register", new { Phone, Password })).Session;

        Assert.Equal(200, (await ChangeAsync(host, device, Password, NewPassword)).Status);
    }

    [Fact]
    public async Task The_new_password_is_saved_through_the_hosts_repository()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(outbox, services: x => x.AddSingleton(log).AddScoped<WatchedRepository>());

        var device = await host.RegisterAsync(outbox);

        log.Clear();

        await ChangeAsync(host, device, Password, NewPassword);

        Assert.Equal(["saved"], log);

        log.Clear();

        await ResetAsync(host, Password);

        Assert.Equal(["saved"], log);
        Assert.Equal((1, 3L), ((await host.SignInAsync()).Step, (await host.StateAsync()).SecurityVersion));
    }

    // ── A password the account owes ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_owed_password_is_set_once_and_signs_in()
    {
        await using var host = await Flow.StartAsync(outbox);

        var old = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        Assert.Equal((200, 3, false), (step.Status, step.Step, step.HasSession));

        Assert.Equal(
            (400, "PasswordSameAsCurrent", "NewPassword"),
            (await host.PostAsync("login/password", new { step.Pending, NewPassword = Password })).FieldRefusal);

        Assert.Equal(
            (400, "PasswordTooShort", "NewPassword"),
            (await host.PostAsync("login/password", new { step.Pending, NewPassword = "short" })).FieldRefusal);

        var signedIn = await host.PostAsync("login/password", new { step.Pending, NewPassword });

        Assert.Equal((200, 1), (signedIn.Status, signedIn.Step));
        Assert.Equal(200, (await host.GetAsync("me", signedIn.Session.AccessToken)).Status);
        Assert.Equal(401, (await host.GetAsync("me", old.AccessToken)).Status);
        Assert.Equal(1, (await host.SignInAsync(NewPassword)).Step);

        // The value set one password.
        Assert.Equal(
            (400, "StepExpired"),
            (await host.PostAsync("login/password", new { step.Pending, NewPassword = "yet another long one" })).Refusal);

        Assert.Equal((400, "StepExpired"), (await host.PostAsync("login/password", new { Pending = "AAAA", NewPassword })).Refusal);
    }

    [Fact]
    public async Task With_an_authenticator_the_code_comes_before_the_new_password()
    {
        await using var host = await StartWithMfaAsync();

        var device = await host.RegisterAsync(outbox);
        var secret = await EnableMfaAsync(host, device.AccessToken);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var code = await host.SignInAsync();

        Assert.Equal(2, code.Step);

        // The value that waits for the code does not set a password.
        Assert.Equal((400, "StepExpired"), (await host.PostAsync("login/password", new { code.Pending, NewPassword })).Refusal);

        // The code that turned it on was used: the one of the next period is accepted already.
        var next = new Totp(secret).ComputeTotp(DateTime.UtcNow.AddSeconds(30));
        var password = await host.PostAsync("login/mfa", new { code.Pending, Code = next });

        Assert.Equal((200, 3), (password.Status, password.Step));
        Assert.Equal(1, (await host.PostAsync("login/password", new { password.Pending, NewPassword })).Step);
    }

    [Fact]
    public async Task An_account_blocked_meanwhile_sets_no_password()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        await host.ChangeAccountAsync(x => x.Blocked = true);

        Assert.Equal((403, "SignInNotAllowed"), (await host.PostAsync("login/password", new { step.Pending, NewPassword })).Refusal);
        Assert.True((await host.CustomersAsync())[0].RequireChangePassword);
    }

    // ── The steps ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_steps_of_every_endpoint_run_in_order()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(
            outbox,
            endpoints: x => x.Replace<LoggedForgot>().Replace<LoggedReset>().Replace<LoggedChange>().Replace<LoggedNewPassword>(),
            services: x => x.AddSingleton(log));

        await host.RegisterAsync(outbox);
        await host.PostAsync("password/forgot", new { Phone });

        Assert.Equal(["check", "context", "sent"], Take(log));
        Assert.Equal("ku", outbox.Sent[^1].Context);

        await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword });

        Assert.Equal(["check", "reset"], Take(log));

        await ChangeAsync(host, (await host.SignInAsync(NewPassword)).Session, NewPassword, Password);

        Assert.Equal(["check", "changed"], Take(log));

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        await host.PostAsync("login/password", new { step.Pending, NewPassword });

        Assert.Equal(["check", "may sign in", "signed in"], Take(log));
    }

    private static string[] Take(List<string> log)
    {
        var taken = log.ToArray();

        log.Clear();

        return taken;
    }

    private static Task<Answer> ChangeAsync(TestHost host, Tokens device, string current, string next)
    {
        return host.PostAsync("password/change", new { CurrentPassword = current, NewPassword = next }, device.AccessToken);
    }

    private async Task ResetAsync(TestHost host, string password)
    {
        await host.PostAsync("password/forgot", new { Phone });

        var answer = await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword = password });

        Assert.Equal(200, answer.Status);
    }

    private static async Task<(int Status, int? Step)> TryCodeSignInAsync(TestHost host, string code)
    {
        var answer = await host.PostAsync("login/code", new { Phone, Code = code });

        return (answer.Status, answer.Status == 200 ? answer.Step : null);
    }

    private Task<TestHost> StartWithMfaAsync(Action<ShiftAuthOptions<Customer>>? options = null)
    {
        return Flow.StartAsync(outbox, o =>
        {
            o.Mfa.Enabled = true;
            o.Mfa.AppName = "Example";
            o.Mfa.ActiveKeyId = "test";
            o.Mfa.Keys["test"] = Convert.ToBase64String(new byte[32]);

            options?.Invoke(o);
        });
    }

    private static async Task<byte[]> EnableMfaAsync(TestHost host, string token)
    {
        var setup = await host.PostAsync("mfa/setup", new { Password }, token);
        var secret = Base32Encoding.ToBytes(setup.Entity.Get("ManualKey").GetString());
        var code = new Totp(secret).ComputeTotp(DateTime.UtcNow);

        Assert.Equal(200, (await host.PostAsync("mfa/activate", new { setup.Pending, Code = code }, token)).Status);

        return secret;
    }

    public sealed class WatchedRepository(TestDb db, List<string> log)
        : ShiftRepository<TestDb, Customer, AccountStoreSelectionTests.CustomerRow, AccountStoreSelectionTests.CustomerRow>(db)
    {
        public override Task<int> SaveChangesAsync()
        {
            log.Add("saved");

            return base.SaveChangesAsync();
        }
    }

    public sealed class LoggedForgot(List<string> log) : ForgotPasswordEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(ForgotPasswordRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override object? MessageContextOf(ForgotPasswordRequest request, AuthEndpointContext context)
        {
            log.Add("context");

            return "ku";
        }

        protected override Task OnSentAsync(ForgotPasswordRequest request, AuthEndpointContext context) => Log(log, "sent");
    }

    public sealed class LoggedReset(List<string> log) : ResetPasswordEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(ResetPasswordRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override Task OnResetAsync(ResetPasswordRequest request, Customer account, AuthEndpointContext context) => Log(log, "reset");
    }

    public sealed class LoggedChange(List<string> log) : ChangePasswordEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(ChangePasswordRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override Task OnChangedAsync(ChangePasswordRequest request, Customer account, AuthEndpointContext context) => Log(log, "changed");
    }

    public sealed class LoggedNewPassword(List<string> log) : NewPasswordSignInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(NewPasswordSignInRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await Log(log, "may sign in");

            return true;
        }

        protected override Task OnSignedInAsync(
            NewPasswordSignInRequest request,
            Customer account,
            CustomerSession session,
            AuthEndpointContext context) => Log(log, "signed in");
    }

    private static Task Log(List<string> log, string step)
    {
        log.Add(step);

        return Task.CompletedTask;
    }
}
