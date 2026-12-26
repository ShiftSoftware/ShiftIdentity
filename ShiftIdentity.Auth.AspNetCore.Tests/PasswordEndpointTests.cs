using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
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

        Assert.Equal(202, (await host.PostAsync("password/forgot", new { Phone })).Status);
        Assert.Equal(("reset-password", Phone), (outbox.Sent[^1].Purpose, outbox.Sent[^1].To));

        var code = outbox.LastCode;

        Assert.Equal(
            (400, "CodeWrong", "Code"),
            (await host.PostAsync("password/reset", new { Phone, Code = outbox.WrongCode, NewPassword })).FieldRefusal);

        var reset = await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword });

        Assert.Equal((200, "returnToLogin"), (reset.Status, reset.Kind));

        Assert.Equal(409, (await host.GetAsync("me", device.AccessToken)).Status);
        Assert.Equal((400, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);

        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("password/reset", new { Phone, Code = code, NewPassword })).Refusal);
    }

    [Fact]
    public async Task Forgot_answers_alike_and_sends_nothing_for_a_phone_no_account_has()
    {
        await using var host = await Flow.StartAsync(outbox);

        Assert.Equal(202, (await host.PostAsync("password/forgot", new { Phone })).Status);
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

        Assert.Equal(400, (await host.CodeSignInAsync(outbox.LastCode == signInCode ? "000000" : outbox.LastCode)).Status);
    }

    [Fact]
    public async Task An_account_that_never_proved_its_phone_proves_it_by_the_reset()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterUnprovenAsync();

        Assert.Equal(400, (await host.SignInAsync()).Status);

        await ResetAsync(host, NewPassword);

        Assert.Equal([(Phone, true)], await host.IdentifiersAsync());
        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);
    }

    [Fact]
    public async Task An_account_that_registered_with_a_code_alone_gets_its_first_password_by_a_reset()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => (x.PasswordHash, x.Salt) = ([], []));

        Assert.Equal(400, (await host.SignInAsync()).Status);

        await ResetAsync(host, NewPassword);

        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);
    }

    [Fact]
    public async Task The_forgotten_password_itself_is_taken_unless_the_account_owes_another()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await ResetAsync(host, Password);

        Assert.Equal("session", (await host.SignInAsync()).Kind);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);
        await host.PostAsync("password/forgot", new { Phone });

        Assert.Equal(
            (400, "PasswordSameAsCurrent", "NewPassword"),
            (await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword = Password })).FieldRefusal);

        await ResetAsync(host, NewPassword);

        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);
    }

    [Fact]
    public async Task An_authenticator_stays_on_and_its_wrong_codes_stay_counted()
    {
        await using var host = await StartWithMfaAsync();

        var device = await host.RegisterAsync(outbox);

        await host.EnableMfaAsync(device.AccessToken);

        var step = await host.SignInAsync();

        // Seven digits are the shape of a code and never one of this authenticator.
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("login/mfa", step, new { Code = "0000000" })).Refusal);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        await ResetAsync(host, NewPassword);

        Assert.Equal(AuthOperationStep.ExistingMfa, (await host.SignInAsync(NewPassword)).Step);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        // Nor does a code to the phone stand in for it.
        Assert.Equal(AuthOperationStep.ExistingMfa, (await host.CodeSignInAsync(await host.SendCodeAsync(outbox))).Step);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);
    }

    [Fact]
    public async Task A_stranger_s_authenticator_does_not_keep_the_phone_s_holder_out()
    {
        await using var host = await StartWithMfaAsync(o => o.Password.VerifiedOnly = false);

        var stranger = (await host.PostAsync("register", new { Phone, Password })).Session;

        await host.EnableMfaAsync(stranger.AccessToken);
        await ResetAsync(host, NewPassword);

        Assert.False((await host.StateAsync()).HasAuthenticator);
        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);
        Assert.Equal(409, (await host.GetAsync("me", stranger.AccessToken)).Status);
    }

    // ── Change ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_change_gives_this_device_a_new_session_and_signs_every_other_one_out()
    {
        await using var host = await Flow.StartAsync(outbox);

        var other = await host.RegisterAsync(outbox);
        var device = (await host.PostAsync("login", new { Username = Phone, Password, CodeChallenge = Proof.Challenge, DeviceID = "tablet" })).Session;

        var start = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, device.AccessToken);

        Assert.Equal((200, AuthOperationStep.Password), (start.Status, start.Step));

        var proven = await host.ContinueAsync("password-change/password", start, new { CurrentPassword = Password });

        Assert.Equal((200, AuthOperationStep.PasswordChange), (proven.Status, proven.Step));

        var changed = await host.ContinueAsync("password-change/complete", proven, new { NewPassword });

        Assert.Equal((200, "passwordChanged"), (changed.Status, changed.Kind));

        // The device is the one it was, and the session it had is over with the others.
        var devices = (await host.GetAsync("sessions", changed.Session.AccessToken)).Body.Get("Devices");

        Assert.Equal((1, "tablet"), (devices.GetArrayLength(), devices[0].Get("DeviceID").GetString()));
        Assert.Equal(200, (await host.PostAsync("refresh", new { changed.Session.RefreshToken })).Status);

        foreach (var old in new[] { device, other })
        {
            Assert.Equal((409, AuthFailureCode.StaleOperation), (await host.GetAsync("me", old.AccessToken)).Failure);
            Assert.Equal((400, AuthFailureCode.InvalidGrant), (await host.PostAsync("refresh", new { old.RefreshToken })).Failure);
        }

        Assert.Equal((400, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);
    }

    [Fact]
    public async Task A_change_needs_the_current_password_and_counts_a_wrong_one()
    {
        await using var host = await Flow.StartAsync(outbox);

        var token = (await host.RegisterAsync(outbox)).AccessToken;

        Assert.Equal((400, "PasswordWrong", "CurrentPassword"), (await host.ChangePasswordAsync(token, "not my password", NewPassword)).FieldRefusal);
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        // That the new password is the current one is not told to someone who does not know it.
        Assert.Equal((400, "PasswordWrong"), (await host.ChangePasswordAsync(token, "not my password", Password)).Refusal);
        Assert.Equal((400, "PasswordSameAsCurrent", "NewPassword"), (await host.ChangePasswordAsync(token, Password, Password)).FieldRefusal);
        Assert.Equal((400, "PasswordBlocked", "NewPassword"), (await host.ChangePasswordAsync(token, Password, Phone)).FieldRefusal);

        for (var i = 1; i <= 8; i++)
            await host.ChangePasswordAsync(token, "not my password", NewPassword);

        Assert.Equal((400, "TooManyAttempts"), (await host.ChangePasswordAsync(token, Password, NewPassword)).Refusal);
        Assert.Equal(200, (await host.GetAsync("me", token)).Status);
    }

    [Fact]
    public async Task The_step_for_the_new_password_opens_with_the_current_one_only()
    {
        await using var host = await Flow.StartAsync(outbox);

        var token = (await host.RegisterAsync(outbox)).AccessToken;
        var start = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, token);

        // The handle that waits for the current password sets no new one.
        Assert.Equal((400, "StepUnknown"), (await host.ContinueAsync("password-change/complete", start, new { NewPassword })).Refusal);

        // Nor does it continue without the verifier of the app that started.
        var another = await host.ContinueAsync(
            "password-change/password",
            start.Handle!,
            new { CurrentPassword = Password },
            "another-verifier-that-is-43-characters-long-");

        Assert.Equal((400, AuthFailureCode.InvalidGrant), another.Failure);

        // A caller who is not signed in starts none.
        Assert.Equal(400, (await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge })).Status);
    }

    [Fact]
    public async Task With_an_authenticator_its_code_comes_between_the_two_passwords()
    {
        await using var host = await StartWithMfaAsync();

        var (secret, session) = await host.EnableMfaAsync((await host.RegisterAsync(outbox)).AccessToken);

        var start = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, session.AccessToken);
        var code = await host.ContinueAsync("password-change/password", start, new { CurrentPassword = Password });

        Assert.Equal(AuthOperationStep.ExistingMfa, code.Step);

        // The handle that waits for the code sets no password.
        Assert.Equal((400, "StepUnknown"), (await host.ContinueAsync("password-change/complete", code, new { NewPassword })).Refusal);

        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("password-change/mfa", code, new { Code = "0000000" })).Refusal);

        var next = await host.ContinueAsync("password-change/mfa", code, new { Code = NextCode(secret) });

        Assert.Equal(AuthOperationStep.PasswordChange, next.Step);

        // The new password clears the count, not a step on the way to it.
        Assert.Equal(1, (await host.StateAsync()).FailedProofs);

        var changed = await host.ContinueAsync("password-change/complete", next, new { NewPassword });

        Assert.Equal(0, (await host.StateAsync()).FailedProofs);

        Assert.Equal((200, "passwordChanged"), (changed.Status, changed.Kind));
        Assert.Equal(200, (await host.GetAsync("me", changed.Session.AccessToken)).Status);
        Assert.True((await host.StateAsync()).HasAuthenticator);
    }

    [Fact]
    public async Task A_new_password_may_be_neither_the_phone_nor_the_email()
    {
        const string Email = "person.with.a.long.name@example.invalid";

        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => x.Email = Email);

        Assert.Equal((400, "PasswordBlocked", "NewPassword"), (await host.ChangePasswordAsync(device.AccessToken, Password, Email)).FieldRefusal);
    }

    [Fact]
    public async Task An_account_without_a_password_cannot_change_one()
    {
        await using var host = await Flow.StartAsync(outbox);

        var device = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => (x.PasswordHash, x.Salt) = ([], []));

        Assert.Equal((400, "PasswordWrong"), (await host.ChangePasswordAsync(device.AccessToken, Password, NewPassword)).Refusal);
    }

    [Fact]
    public async Task Forgot_and_reset_need_a_host_that_sends_codes_and_change_does_not()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(404, (await host.PostAsync("password/forgot", new { Phone })).Status);
        Assert.Equal(404, (await host.PostAsync("password/reset", new { Phone, Code = "123456", NewPassword })).Status);

        var device = (await host.PostAsync("register", new { Phone, Password })).Session;

        Assert.Equal(200, (await host.ChangePasswordAsync(device.AccessToken, Password, NewPassword)).Status);
    }

    [Fact]
    public async Task A_hosts_own_flow_takes_the_current_password_of_a_change_and_of_a_new_authenticator()
    {
        await using var host = await StartWithMfaAsync(services: x => x.AddScoped<AuthPasswordChangeFlow, HeldFlow>());

        var session = await host.RegisterAsync(outbox);
        var change = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, session.AccessToken);
        var enrollment = await host.StartMfaAsync(session.AccessToken);

        foreach (var (route, step) in new[] { ("password-change/password", change), ("mfa/password", enrollment) })
        {
            HeldFlow.Held = true;

            Assert.Equal((400, "TooManyAttempts"), (await host.ContinueAsync(route, step, new { CurrentPassword = Password })).Refusal);

            HeldFlow.Held = false;

            Assert.Equal(200, (await host.ContinueAsync(route, step, new { CurrentPassword = Password })).Status);
        }
    }

    private sealed class HeldFlow(AuthPasswordSignIn signIn, AuthPasswords passwords, AuthProofBudget budget)
        : AuthPasswordChangeFlow(signIn, passwords, budget)
    {
        public static bool Held { get; set; }

        protected override bool IsLocked(IPasswordAuthAccount account) => Held;
    }

    [Fact]
    public async Task The_new_password_is_saved_through_the_hosts_repository()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(outbox, services: x => x.AddSingleton(log).AddScoped<WatchedRepository>());

        var device = await host.RegisterAsync(outbox);

        log.Clear();

        await host.ChangePasswordAsync(device.AccessToken, Password, NewPassword);

        Assert.Equal(["saved"], log);

        log.Clear();

        await ResetAsync(host, Password);

        Assert.Equal(["saved"], log);
        Assert.Equal(("session", 3L), ((await host.SignInAsync()).Kind, (await host.StateAsync()).SecurityVersion));
    }

    // ── A password the account owes ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_owed_password_is_set_once_and_signs_in()
    {
        await using var host = await Flow.StartAsync(outbox);

        var old = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        Assert.Equal((200, AuthOperationStep.PasswordChange, false), (step.Status, step.Step, step.HasSession));

        // A password that breaks a rule leaves the step open.
        Assert.Equal(
            (400, "PasswordSameAsCurrent", "NewPassword"),
            (await host.ContinueAsync("password-change/complete", step, new { NewPassword = Password })).FieldRefusal);

        Assert.Equal(
            (400, "PasswordTooShort", "NewPassword"),
            (await host.ContinueAsync("password-change/complete", step, new { NewPassword = "short" })).FieldRefusal);

        var changed = await host.ContinueAsync("password-change/complete", step, new { NewPassword });

        Assert.Equal((200, "passwordChanged"), (changed.Status, changed.Kind));
        Assert.Equal(200, (await host.GetAsync("me", changed.Session.AccessToken)).Status);
        Assert.Equal(409, (await host.GetAsync("me", old.AccessToken)).Status);
        Assert.Equal("session", (await host.SignInAsync(NewPassword)).Kind);

        // The handle set one password.
        Assert.Equal(
            (409, "StepOutdated"),
            (await host.ContinueAsync("password-change/complete", step, new { NewPassword = "yet another long one" })).Refusal);

        Assert.Equal((401, "StepUnknown"), (await host.ContinueAsync("password-change/complete", "AAAA", new { NewPassword })).Refusal);
    }

    [Fact]
    public async Task With_an_authenticator_the_new_password_is_saved_with_the_code()
    {
        await using var host = await StartWithMfaAsync();

        var (secret, _) = await host.EnableMfaAsync((await host.RegisterAsync(outbox)).AccessToken);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        Assert.Equal(AuthOperationStep.PasswordChange, step.Step);

        var code = await host.ContinueAsync("password-change/complete", step, new { NewPassword });

        Assert.Equal((AuthOperationStep.ExistingMfa, false), (code.Step, code.HasSession));

        // Nothing is saved yet, so whoever knows the old password alone sets no new one.
        Assert.True((await host.CustomersAsync())[0].RequireChangePassword);
        Assert.Equal((400, "InvalidCredentials"), (await host.SignInAsync(NewPassword)).Refusal);
        Assert.Equal((400, "CodeWrong"), (await host.ContinueAsync("password-change/mfa", code, new { Code = "0000000" })).Refusal);

        var changed = await host.ContinueAsync("password-change/mfa", code, new { Code = NextCode(secret) });

        Assert.Equal((200, "passwordChanged"), (changed.Status, changed.Kind));
        Assert.Equal(200, (await host.GetAsync("me", changed.Session.AccessToken)).Status);
        Assert.False((await host.CustomersAsync())[0].RequireChangePassword);
        Assert.Equal(AuthOperationStep.ExistingMfa, (await host.SignInAsync(NewPassword)).Step);
    }

    [Fact]
    public async Task A_host_rule_refuses_the_code_of_a_sign_in_that_owed_the_password_and_not_of_a_change()
    {
        await using var host = await StartWithMfaAsync(endpoints: x => x.Replace<RefusedCode>());

        var (secret, session) = await host.EnableMfaAsync((await host.RegisterAsync(outbox)).AccessToken);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var code = await host.ContinueAsync("password-change/complete", await host.SignInAsync(), new { NewPassword });

        Assert.Equal((400, "SignInNotAllowed"), (await host.ContinueAsync("password-change/mfa", code, new { Code = NextCode(secret) })).Refusal);
        Assert.True((await host.CustomersAsync())[0].RequireChangePassword);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = false);

        var start = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, session.AccessToken);

        code = await host.ContinueAsync("password-change/password", start, new { CurrentPassword = Password });

        Assert.Equal(
            AuthOperationStep.PasswordChange,
            (await host.ContinueAsync("password-change/mfa", code, new { Code = NextCode(secret) })).Step);
    }

    [Fact]
    public async Task An_account_blocked_meanwhile_sets_no_password()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await host.SignInAsync();

        await host.ChangeAccountAsync(x => x.Blocked = true);

        Assert.Equal((400, "SignInNotAllowed"), (await host.ContinueAsync("password-change/complete", step, new { NewPassword })).Refusal);
        Assert.True((await host.CustomersAsync())[0].RequireChangePassword);
    }

    [Fact]
    public async Task A_session_whose_account_owes_a_new_password_is_told_so_and_goes_on_after_it()
    {
        await using var host = await StartWithMfaAsync();

        var device = await host.RegisterAsync(outbox);

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        foreach (var answer in new[]
        {
            await host.PostAsync("refresh", new { device.RefreshToken }),
            await host.StartMfaAsync(device.AccessToken),
            await host.PostAsync("mfa/turn-off", new { Code = "123456" }, device.AccessToken),
        })
        {
            Assert.Equal((200, AuthOperationStep.PasswordChange, null), (answer.Status, answer.Step, answer.Handle));
        }

        Assert.Equal(
            (403, AuthFailureCode.ReauthenticationRequired),
            (await host.PostAsync("sessions/sign-out-others", new { device.RefreshToken }, device.AccessToken)).Failure);

        // Its session was held, not ended.
        await host.ChangeAccountAsync(x => x.RequireChangePassword = false);

        Assert.Equal("session", (await host.PostAsync("refresh", new { device.RefreshToken })).Kind);
    }

    // ── The steps ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_steps_of_every_endpoint_run_in_order()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(
            outbox,
            endpoints: x => x.Replace<LoggedForgot>().Replace<LoggedReset>().Replace<LoggedChange>().Replace<LoggedProof>().Replace<LoggedComplete>(),
            services: x => x.AddSingleton(log));

        await host.RegisterAsync(outbox);
        await host.PostAsync("password/forgot", new { Phone });

        Assert.Equal(["check", "context", "sent"], Take(log));
        Assert.Equal("ku", outbox.Sent[^1].Context);

        await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword });

        Assert.Equal(["check", "reset"], Take(log));

        await host.ChangePasswordAsync((await host.SignInAsync(NewPassword)).Session.AccessToken, NewPassword, Password);

        // The session was there before, so nobody signs in.
        Assert.Equal(["check start", "check proof", "check", "changed"], Take(log));

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);
        await host.ContinueAsync("password-change/complete", await host.SignInAsync(), new { NewPassword });

        Assert.Equal(["check", "may sign in", "changed", "signed in"], Take(log));
    }

    private static string[] Take(List<string> log)
    {
        var taken = log.ToArray();

        log.Clear();

        return taken;
    }

    private async Task ResetAsync(TestHost host, string password)
    {
        await host.PostAsync("password/forgot", new { Phone });

        var answer = await host.PostAsync("password/reset", new { Phone, Code = outbox.LastCode, NewPassword = password });

        Assert.Equal(200, answer.Status);
    }

    private Task<TestHost> StartWithMfaAsync(
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<IServiceCollection>? services = null,
        Action<ShiftAuthEndpointsBuilder>? endpoints = null)
    {
        return Flow.StartAsync(
            outbox,
            o =>
            {
                o.Mfa.Enabled = true;
                o.Mfa.AppName = "Example";
                o.Mfa.ActiveKeyId = "test";
                o.Mfa.Keys["test"] = Convert.ToBase64String(new byte[32]);

                options?.Invoke(o);
            },
            endpoints: endpoints,
            services: services);
    }

    // The code that turned the authenticator on was used: the one of the next period is accepted already.
    private static string NextCode(byte[] secret) => new Totp(secret).ComputeTotp(DateTime.UtcNow.AddSeconds(30));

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
        protected override Task CheckAsync(StartPasswordChangeRequest request, AuthEndpointContext context) => Log(log, "check start");
    }

    public sealed class LoggedProof(List<string> log) : ChangePasswordProofEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(PasswordChangeProofRequest request, AuthEndpointContext context) => Log(log, "check proof");
    }

    public sealed class RefusedCode : ChangePasswordMfaEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }

    public sealed class LoggedComplete(List<string> log) : ChangePasswordCompleteEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(CompletePasswordChangeRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await Log(log, "may sign in");

            return true;
        }

        protected override Task OnChangedAsync(CompletePasswordChangeRequest request, Customer account, AuthEndpointContext context) => Log(log, "changed");

        protected override Task OnSignedInAsync(
            CompletePasswordChangeRequest request,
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
