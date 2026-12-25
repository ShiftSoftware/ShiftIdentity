using Microsoft.EntityFrameworkCore;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What the steps of a password change and of adding or replacing an authenticator are answered and leave in the database:
/// each step, what a wrong proof counts, each refusal, and the new session. A recovery with an administrator's code and the
/// races are in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class AccountStepTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string NewPassword = "Another synthetic phrase 72!";
    private const string WrongPassword = "not the password";

    // A hash of the older form is 64 bytes.
    private const int NewHashLength = 41;

    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task A_password_change_takes_the_password_the_code_and_the_new_password(bool code, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        if (code)
            await EnrollAsync();

        var device = await SignInAsync(host, code);

        await fixture.SetPasswordAsync(fixture.Password);

        var (step, verifier) = await StartChangeAsync(host, device);

        Assert.Equal((AuthenticationStep.Password, clock.GetUtcNow().AddMinutes(5)), (step.Step, step.ExpiresAt));

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.ProvePasswordAsync(step.Handle!, WrongPassword, verifier)));
        Assert.Equal((1, 1, false), await CountsAsync());
        Assert.NotEqual(NewHashLength, (await UserAsync()).PasswordHash.Length);

        var first = step;

        step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), code ? AuthenticationStep.ExistingMfa : AuthenticationStep.PasswordChange);

        // The hash of the older form is replaced, and the count stays until the session.
        Assert.Equal((first.ExpiresAt, NewHashLength), (step.ExpiresAt, (await UserAsync()).PasswordHash.Length));
        Assert.Equal((1, 1, false), await CountsAsync());
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await host.ProvePasswordAsync(first.Handle!, fixture.Password, verifier)));

        if (code)
        {
            NextCode();

            Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.PasswordMfaAsync(step.Handle!, "000000", verifier)));
            Assert.Equal((2, 2, false), await CountsAsync());

            step = Next(await host.PasswordMfaAsync(step.Handle!, Code(), verifier), AuthenticationStep.PasswordChange);
        }

        var tooShort = Assert.IsType<AuthenticationRefused>(await host.ChangePasswordAsync(step.Handle!, "short", verifier));

        Assert.Equal((AuthenticationFailure.InvalidNewPassword, PasswordPolicyFailure.TooShort), (tooShort.Code, tooShort.PasswordFailure));

        var changed = Assert.IsType<PasswordChanged>(await host.ChangePasswordAsync(step.Handle!, NewPassword, verifier));
        var session = Assert.IsType<SessionIssued>(changed.Continuation).Session;

        await AssertDoneAsync(host, session, device, rotate);

        Assert.Equal((2L, 1L, code), await VersionsAsync());

        Assert.Equal(
            code
                ? ["InvalidMfa", "InvalidPassword", "MfaCompleted", "PasswordChangePasswordProven", "PasswordChangeStarted", "PasswordChanged", "SessionIssued"]
                : ["InvalidPassword", "PasswordChangePasswordProven", "PasswordChangeStarted", "PasswordChanged", "SessionIssued"],
            await AuditAsync());

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.LoginAsync(fixture, IdentityHttpHost.Pkce().Challenge)));
        Assert.IsNotType<AuthenticationRefused>(await host.LoginAsync(fixture, IdentityHttpHost.Pkce().Challenge, NewPassword));
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("code", true)]
    [InlineData("code", false)]
    [InlineData("mandatory", true)]
    [InlineData("mandatory", false)]
    public async Task A_sign_in_that_owes_a_new_password_saves_it_with_the_last_step(string owed, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        if (owed == "code")
            await EnrollAsync();

        await UpdatePolicyAsync(x => x.MfaMandatory = owed == "mandatory");
        await UpdateUserAsync(x => x.RequireChangePassword = true);

        var (step, verifier) = await LoginStepAsync(host, AuthenticationStep.PasswordChange);
        var outcome = await host.ChangePasswordAsync(step.Handle!, NewPassword, verifier);

        if (owed != "none")
        {
            step = Next(outcome, owed == "code" ? AuthenticationStep.ExistingMfa : AuthenticationStep.NewMfa);

            // The new password waits on the operation.
            var pending = await OperationAsync();

            Assert.NotNull(pending.PendingPasswordHash);
            Assert.NotNull(pending.PendingPasswordSalt);
            Assert.Equal(owed == "mandatory", pending.ProtectedPendingTotpSecret is not null);
            Assert.True((await UserAsync()).RequireChangePassword);

            Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await CodeStepAsync("000000")));
            Assert.Equal((1, 1, false), await CountsAsync());
            Assert.Equal((1L, 1L, owed == "code"), await VersionsAsync());

            outcome = await CodeStepAsync(owed == "code" ? Code() : Code(step));
        }

        if (owed == "mandatory")
        {
            var added = Assert.IsType<MfaChanged>(outcome);

            Assert.True(added.PasswordAlsoChanged);

            outcome = new PasswordChanged(added.Continuation);
        }

        var session = Assert.IsType<SessionIssued>(Assert.IsType<PasswordChanged>(outcome).Continuation).Session;

        await AssertDoneAsync(host, session, null, rotate);

        // The version goes up once, also when an authenticator came with the password.
        Assert.Equal((2L, owed == "mandatory" ? 2L : 1L, owed != "none"), await VersionsAsync());
        Assert.False((await UserAsync()).RequireChangePassword);

        Assert.Equal(
            owed switch
            {
                "code" => ["InvalidMfa", "MfaCompleted", "PasswordChangeStarted", "PasswordChanged", "SessionIssued"],
                "mandatory" => ["InvalidNewMfa", "MfaEnrolled", "PasswordChangeStarted", "PasswordChanged", "SessionIssued"],
                _ => ["PasswordChangeStarted", "PasswordChanged", "SessionIssued"],
            },
            await AuditAsync());

        Task<AuthOutcome> CodeStepAsync(string value) => owed == "code"
            ? host.PasswordMfaAsync(step.Handle!, value, verifier)
            : host.ConfirmFactorAsync(step.Handle!, value, verifier);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task An_authenticator_is_added_or_replaced_with_a_proof_and_its_first_code(bool replace, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        if (replace)
            await EnrollAsync();

        var device = await SignInAsync(host, replace);

        await fixture.SetPasswordAsync(fixture.Password);

        var old = (await UserAsync()).PasswordHash;
        var (first, verifier) = await StartFactorAsync(host, device, replace);

        Assert.Equal((replace ? AuthenticationStep.ExistingMfa : AuthenticationStep.Password, clock.GetUtcNow().AddMinutes(10)), (first.Step, first.ExpiresAt));

        NextCode();

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await ProveAsync(replace ? "000000" : WrongPassword)));
        Assert.Equal((1, 1, false), await CountsAsync());

        var step = Next(await ProveAsync(replace ? Code() : fixture.Password), AuthenticationStep.NewMfa);

        Assert.Equal(first.ExpiresAt, step.ExpiresAt);
        Assert.Equal((1L, 1L, replace), await VersionsAsync());

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.ConfirmFactorAsync(step.Handle!, "000000", verifier)));
        Assert.Equal((2, 2, false), await CountsAsync());

        if (replace)
            Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.ConfirmFactorAsync(step.Handle!, Code(), verifier)));

        var changed = Assert.IsType<MfaChanged>(await host.ConfirmFactorAsync(step.Handle!, Code(step), verifier));

        Assert.False(changed.PasswordAlsoChanged);

        await AssertDoneAsync(host, Assert.IsType<SessionIssued>(changed.Continuation).Session, device, rotate);

        var state = await StateAsync();

        Assert.Equal((2L, 2L, true), await VersionsAsync());
        Assert.Equal(step.NewAuthenticator!.Secret, Base32Encoding.ToString(fixture.ReadSyntheticFactor(state)));
        Assert.NotNull(state.LastAcceptedTotpStep);

        // The password is only looked at here: a hash of the older form stays.
        Assert.Equal(old, (await UserAsync()).PasswordHash);

        Assert.Equal(
            replace
                ? ["InvalidMfa", "InvalidNewMfa", "InvalidNewMfa", "MfaCompleted", "MfaOperationStarted", "MfaReplaced", "SessionIssued"]
                : ["InvalidNewMfa", "InvalidPassword", "MfaEnrolled", "MfaOperationStarted", "SessionIssued"],
            await AuditAsync());

        // The first code is used up.
        var (login, loginVerifier) = await LoginStepAsync(host, AuthenticationStep.ExistingMfa);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.CompleteAsync(login.Handle!, Code(step), loginVerifier)));

        Task<AuthOutcome> ProveAsync(string proof) => replace
            ? host.ExistingFactorAsync(first.Handle!, proof, verifier)
            : host.MfaPasswordAsync(first.Handle!, proof, verifier);
    }

    [Theory]
    [InlineData("none", true, AuthenticationFailure.InvalidGrant, null)]
    [InlineData("code", false, AuthenticationFailure.InvalidGrant, null)]
    [InlineData("code, recovery", false, null, AuthenticationStep.MfaRecovery)]
    [InlineData("password, recovery", true, null, AuthenticationStep.MfaRecovery)]
    [InlineData("password", true, null, AuthenticationStep.PasswordChange)]
    [InlineData("tenant, recovery", false, AuthenticationFailure.PasswordSignInDisabled, null)]
    [InlineData("inactive", false, AuthenticationFailure.AccountUnavailable, null)]
    public async Task An_authenticator_is_not_started_when(string scenario, bool replace, AuthenticationFailure? refusal, AuthenticationStep? owed)
    {
        fixture.TrustedTenants = Held();

        using var host = new IdentityHttpHost(fixture);

        var device = await SignInAsync(host, code: false);

        await ArrangeAsync(scenario);

        var outcome = await host.StartMfaAsync(device.Token, IdentityHttpHost.Pkce().Challenge, replace);

        if (owed is { } step)
        {
            var challenge = Assert.IsType<ChallengeRequired>(outcome).Challenge;

            Assert.Equal((step, null), (challenge.Step, challenge.Handle));
        }
        else
        {
            Assert.Equal(refusal, Refused(outcome));
        }

        Assert.Empty(await OperationsAsync());
        Assert.Empty(await AuditAsync());
    }

    [Theory]
    [InlineData("tenant", AuthenticationFailure.PasswordSignInDisabled)]
    [InlineData("inactive", AuthenticationFailure.AccountUnavailable)]
    [InlineData("recovery", null)]
    public async Task A_password_change_starts_unless(string scenario, AuthenticationFailure? refusal)
    {
        fixture.TrustedTenants = Held();

        using var host = new IdentityHttpHost(fixture);

        var device = await SignInAsync(host, code: false);

        await ArrangeAsync(scenario);

        if (refusal is not null)
        {
            Assert.Equal(refusal, Refused(await host.StartPasswordChangeAsync(device.Token, IdentityHttpHost.Pkce().Challenge)));
            Assert.Empty(await OperationsAsync());

            return;
        }

        // A required recovery stops it, after the password.
        var (step, verifier) = await StartChangeAsync(host, device);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.ProvePasswordAsync(step.Handle!, WrongPassword, verifier)));

        var stopped = Assert.IsType<ChallengeRequired>(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier)).Challenge;

        Assert.Equal((AuthenticationStep.MfaRecovery, null, step.ExpiresAt), (stopped.Step, stopped.Handle, stopped.ExpiresAt));
        Assert.Equal(AuthenticationOperationState.Cancelled, (await OperationAsync()).State);
        Assert.Equal(["InvalidPassword", "PasswordChangeStarted"], await AuditAsync());
    }

    [Theory]
    [InlineData("password", AuthenticationStep.PasswordChange)]
    [InlineData("mfa", AuthenticationStep.NewMfa)]
    [InlineData("replace", AuthenticationStep.NewMfa)]
    [InlineData("confirm", AuthenticationStep.NewMfa)]
    [InlineData("change code", AuthenticationStep.PasswordChange)]
    public async Task The_fifth_wrong_proof_ends_the_step_and_the_tenth_stops_the_user(string at, AuthenticationStep next)
    {
        using var host = new IdentityHttpHost(fixture);

        var code = at is "replace" or "change code";

        if (code)
            await EnrollAsync();

        var device = await SignInAsync(host, code);

        NextCode();

        AuthenticationChallenge step = null!;
        var verifier = "";

        for (var round = 1; round <= 2; round++)
        {
            await StartRoundAsync();

            for (var wrong = 1; wrong <= 5; wrong++)
                Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await SendAsync(right: false)));

            Assert.Equal((round * 5, 5, true), await CountsAsync());
            Assert.Equal(AuthenticationFailure.AttemptsExhausted, Refused(await SendAsync(right: true)));

            var locked = await OperationAsync();

            Assert.Equal(clock.GetUtcNow(), locked.CompletedAt);
            Assert.Equal((null, null, null), (locked.ProtectedPendingTotpSecret, locked.PendingPasswordHash, locked.PendingPasswordSalt));
        }

        // Ten wrong ones: the password, the authenticator and the code are not looked at any more.
        Assert.Equal((1L, 1L, code), await VersionsAsync());
        Assert.Equal(AuthenticationFailure.AttemptsExhausted, Refused(await host.LoginAsync(fixture, IdentityHttpHost.Pkce().Challenge)));

        clock.Advance(TimeSpan.FromMinutes(15));

        device = await SignInAsync(host, code);

        NextCode();

        await StartRoundAsync();

        var outcome = await SendAsync(right: true);

        if (at == "confirm")
            Assert.IsType<MfaChanged>(outcome);
        else
            Next(outcome, next);

        async Task StartRoundAsync()
        {
            (step, verifier) = at is "password" or "change code"
                ? await StartChangeAsync(host, device)
                : await StartFactorAsync(host, device, replace: at == "replace");

            if (at == "confirm")
                step = Next(await host.MfaPasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.NewMfa);

            if (at == "change code")
                step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.ExistingMfa);
        }

        Task<AuthOutcome> SendAsync(bool right) => at switch
        {
            "password" => host.ProvePasswordAsync(step.Handle!, right ? fixture.Password : WrongPassword, verifier),
            "mfa" => host.MfaPasswordAsync(step.Handle!, right ? fixture.Password : WrongPassword, verifier),
            "replace" => host.ExistingFactorAsync(step.Handle!, right ? Code() : "000000", verifier),
            "confirm" => host.ConfirmFactorAsync(step.Handle!, right ? Code(step) : "000000", verifier),
            _ => host.PasswordMfaAsync(step.Handle!, right ? Code() : "000000", verifier),
        };
    }

    [Theory]
    [InlineData("password", "hash", AuthenticationFailure.StaleOperation)]
    [InlineData("password", "version", AuthenticationFailure.StaleOperation)]
    [InlineData("password", "factor", AuthenticationFailure.StaleOperation)]
    [InlineData("password", "blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("password", "locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("password", "exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("password", "time", AuthenticationFailure.Expired)]
    [InlineData("mfa", "hash", AuthenticationFailure.StaleOperation)]
    [InlineData("mfa", "version", AuthenticationFailure.StaleOperation)]
    [InlineData("mfa", "recovery", AuthenticationFailure.StaleOperation)]
    [InlineData("mfa", "enrolled", AuthenticationFailure.StaleOperation)]
    [InlineData("mfa", "blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("mfa", "locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("mfa", "time", AuthenticationFailure.Expired)]
    [InlineData("new password", "hash", AuthenticationFailure.StaleOperation)]
    [InlineData("new password", "version", AuthenticationFailure.StaleOperation)]
    [InlineData("new password", "locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("new password", "time", AuthenticationFailure.Expired)]
    public async Task A_change_while_the_password_is_hashed_refuses_the_step(string at, string change, AuthenticationFailure expected)
    {
        var point = at switch
        {
            "password" => "PasswordChangeProof",
            "mfa" => "MfaPasswordProof",
            _ => "PasswordPrepared",
        };

        using var host = new IdentityHttpHost(fixture, observe: name =>
        {
            if (name == point)
                Change(change);
        });

        var device = await SignInAsync(host, code: false);

        var (step, verifier) = at == "mfa"
            ? await StartFactorAsync(host, device, replace: false)
            : await StartChangeAsync(host, device);

        if (at == "new password")
            step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.PasswordChange);

        var outcome = at switch
        {
            "password" => await host.ProvePasswordAsync(step.Handle!, WrongPassword, verifier),
            "mfa" => await host.MfaPasswordAsync(step.Handle!, WrongPassword, verifier),
            _ => await host.ChangePasswordAsync(step.Handle!, NewPassword, verifier),
        };

        Assert.Equal(expected, Refused(outcome));
        Assert.Equal(0, (await OperationAsync()).FailedAttempts);
        Assert.DoesNotContain("InvalidPassword", await AuditAsync());
        Assert.False(IsPasswordOf(NewPassword, await UserAsync()));
    }

    [Theory]
    [InlineData("version", AuthenticationFailure.StaleOperation)]
    [InlineData("factor", AuthenticationFailure.StaleOperation)]
    [InlineData("removed", AuthenticationFailure.StaleOperation)]
    [InlineData("recovery", AuthenticationFailure.StaleOperation)]
    [InlineData("blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("time", AuthenticationFailure.Expired)]
    [InlineData("verifier", AuthenticationFailure.InvalidGrant)]
    public async Task The_first_code_is_not_looked_at_when_its_step_no_longer_holds(string change, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var device = await SignInAsync(host, code: true);

        NextCode();

        var (step, verifier) = await StartFactorAsync(host, device, replace: true);

        step = Next(await host.ExistingFactorAsync(step.Handle!, Code(), verifier), AuthenticationStep.NewMfa);

        Change(change);

        if (change == "verifier")
            verifier = IdentityHttpHost.Pkce().Verifier;

        var before = await StateAsync();

        Assert.Equal(expected, Refused(await host.ConfirmFactorAsync(step.Handle!, "000000", verifier)));

        Assert.Equal(before.RowVersion, (await StateAsync()).RowVersion);
        Assert.DoesNotContain("InvalidNewMfa", await AuditAsync());
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("mfa", true)]
    [InlineData("password", false)]
    public async Task A_user_who_still_owes_a_verified_email_gets_that_step_and_keeps_the_count(string feature, bool hasEmail)
    {
        using var host = new IdentityHttpHost(fixture);

        var device = await SignInAsync(host, code: false);

        await UpdatePolicyAsync(x => x.RequireVerifiedEmail = true);
        await UpdateUserAsync(x => x.Email = hasEmail ? "synthetic@example.invalid" : null);

        AuthOutcome continuation;
        DateTimeOffset? end = null;

        if (feature == "password")
        {
            var (step, verifier) = await StartChangeAsync(host, device);

            end = step.ExpiresAt;

            Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.ProvePasswordAsync(step.Handle!, WrongPassword, verifier)));

            step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.PasswordChange);
            continuation = Assert.IsType<PasswordChanged>(await host.ChangePasswordAsync(step.Handle!, NewPassword, verifier)).Continuation;
        }
        else
        {
            var (step, verifier) = await StartFactorAsync(host, device, replace: false);

            Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.MfaPasswordAsync(step.Handle!, WrongPassword, verifier)));

            step = Next(await host.MfaPasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.NewMfa);
            continuation = Assert.IsType<MfaChanged>(await host.ConfirmFactorAsync(step.Handle!, Code(step), verifier)).Continuation;
        }

        Assert.Equal(2L, (await StateAsync()).SecurityVersion);

        if (!hasEmail)
        {
            Assert.IsType<SessionIssued>(continuation);
            Assert.Equal(0, (await StateAsync()).FailedProofs);

            return;
        }

        var owed = Assert.IsType<ChallengeRequired>(continuation).Challenge;

        Assert.Equal((AuthenticationStep.EmailVerification, null), (owed.Step, owed.Handle));
        Assert.Equal(1, (await StateAsync()).FailedProofs);

        if (end is not null)
            Assert.Equal(end, owed.ExpiresAt);
    }

    [Theory]
    [InlineData("recovery", AuthenticationStep.MfaRecovery)]
    [InlineData("enrolled", AuthenticationStep.ExistingMfa)]
    [InlineData("mandatory", AuthenticationStep.NewMfa)]
    public async Task What_the_user_owes_since_the_password_comes_before_the_new_one_is_saved(string change, AuthenticationStep expected)
    {
        using var host = new IdentityHttpHost(fixture);

        var device = await SignInAsync(host, code: false);
        var (step, verifier) = await StartChangeAsync(host, device);

        step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.PasswordChange);

        Change(change);

        var owed = Assert.IsType<ChallengeRequired>(await host.ChangePasswordAsync(step.Handle!, NewPassword, verifier)).Challenge;

        Assert.Equal((expected, change == "recovery"), (owed.Step, owed.Handle is null));
        Assert.Equal((1L, change != "recovery"), ((await StateAsync()).SecurityVersion, (await OperationAsync()).PendingPasswordHash is not null));
        Assert.False(IsPasswordOf(NewPassword, await UserAsync()));
    }

    [Fact]
    public async Task A_code_of_a_password_change_follows_what_the_user_has_now()
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var device = await SignInAsync(host, code: true);

        NextCode();

        var (step, verifier) = await StartChangeAsync(host, device);

        step = Next(await host.ProvePasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.ExistingMfa);

        // The host no longer uses MFA, or asks for a recovery: the code answers neither.
        await UpdatePolicyAsync(x => x.MfaEnabled = false);

        Assert.Equal(AuthenticationFailure.StaleOperation, Refused(await host.PasswordMfaAsync(step.Handle!, "000000", verifier)));

        await UpdatePolicyAsync(x => x.MfaEnabled = true);
        await UpdateStateAsync(x => x.LocalMfaRecoveryRequired = true);

        Assert.Equal(AuthenticationFailure.StaleOperation, Refused(await host.PasswordMfaAsync(step.Handle!, "000000", verifier)));
        Assert.Equal((0, 0, false), await CountsAsync());
    }

    [Fact]
    public async Task A_replacement_goes_on_while_the_host_has_MFA_off()
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var device = await SignInAsync(host, code: true);

        NextCode();

        await UpdatePolicyAsync(x => x.MfaEnabled = false);

        var (step, verifier) = await StartFactorAsync(host, device, replace: true);

        step = Next(await host.ExistingFactorAsync(step.Handle!, Code(), verifier), AuthenticationStep.NewMfa);

        Assert.IsType<MfaChanged>(await host.ConfirmFactorAsync(step.Handle!, Code(step), verifier));
    }

    [Fact]
    public async Task A_step_ends_with_its_time_and_five_minutes_after_its_proof()
    {
        using var host = new IdentityHttpHost(fixture);

        var device = await SignInAsync(host, code: false);

        clock.Advance(TimeSpan.FromMinutes(13));

        var end = clock.GetUtcNow().AddMinutes(2);
        var (change, _) = await StartChangeAsync(host, device);
        var (late, lateVerifier) = await StartFactorAsync(host, device, replace: false);

        // Neither outlives the access token.
        Assert.Equal((end, end), (change.ExpiresAt, late.ExpiresAt));

        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(AuthenticationFailure.Expired, Refused(await host.MfaPasswordAsync(late.Handle!, fixture.Password, lateVerifier)));

        device = await SignInAsync(host, code: false);

        var (step, verifier) = await StartFactorAsync(host, device, replace: false);

        step = Next(await host.MfaPasswordAsync(step.Handle!, fixture.Password, verifier), AuthenticationStep.NewMfa);

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(AuthenticationFailure.Expired, Refused(await host.ConfirmFactorAsync(step.Handle!, Code(step), verifier)));
        Assert.Equal((AuthenticationOperationState.Cancelled, null), ((await OperationAsync()).State, (await OperationAsync()).ProtectedPendingTotpSecret));
        Assert.Equal((1L, 1L, false), await VersionsAsync());
    }

    private void Change(string change)
    {
        if (change == "time")
            clock.Advance(TimeSpan.FromMinutes(5));

        using var db = fixture.CreateContext();

        var user = db.Users.Single(x => x.ID == fixture.UserID);
        var state = db.Set<UserSecurityState>().Single(x => x.UserID == fixture.UserID);
        var policy = db.Set<AuthenticationPolicyState>().Single();

        switch (change)
        {
            case "hash":
                user.Salt = [.. user.Salt.Reverse()];
                break;

            case "version":
                state.SecurityVersion++;
                break;

            case "factor":
                state.FactorGeneration++;
                break;

            case "blocked":
                user.IsActive = false;
                break;

            case "locked":
                user.LockDownUntil = clock.GetUtcNow().UtcDateTime.AddMinutes(1);
                break;

            case "exhausted":
                (state.FailedProofs, state.FailureWindowStart) = (10, clock.GetUtcNow());
                break;

            case "recovery":
                state.LocalMfaRecoveryRequired = true;
                break;

            case "enrolled":
                fixture.SetSyntheticFactor(state, fixture.FactorSecret);
                break;

            case "removed":
                fixture.SetSyntheticFactor(state, null);
                break;

            case "mandatory":
                policy.MfaMandatory = true;
                break;
        }

        db.SaveChanges();
    }

    private async Task ArrangeAsync(string scenario)
    {
        await UpdateStateAsync(x =>
        {
            x.LocalMfaRecoveryRequired = scenario.Contains("recovery");

            if (scenario.Contains("code"))
                fixture.SetSyntheticFactor(x, fixture.FactorSecret);
        });

        await UpdateUserAsync(x =>
        {
            x.IsActive = scenario != "inactive";
            x.RequireChangePassword = scenario.Contains("password");
            x.Email = scenario.Contains("tenant") ? "person@held.example.invalid" : null;
        });
    }

    private static TrustedMicrosoftTenants Held()
    {
        var settings = new MicrosoftSignInSettings
        {
            Enabled = true,
            ClientId = "66666666-7777-8888-9999-000000000000",
            ClientSecret = "test",
            TrustedTenants = [new() { TenantId = "11111111-2222-3333-4444-555555555555", Domains = ["held.example.invalid"] }],
        };

        return IdentityAuthorityRegistration.CreateTrustedTenants(settings, (name, rule) => new InvalidOperationException(name + rule));
    }

    // The new session goes on, every other one ends, and the operation holds nothing any more.
    private async Task AssertDoneAsync(IdentityHttpHost host, TokenDTO session, TokenDTO? old, bool rotate)
    {
        var state = await StateAsync();

        Assert.Equal((0, null), (state.FailedProofs, state.FailureWindowStart));
        Assert.Equal(rotate ? 1 : 0, await SessionsAsync());

        var done = await OperationAsync();

        Assert.Equal((AuthenticationOperationState.Completed, clock.GetUtcNow()), (done.State, done.CompletedAt));
        Assert.Equal((0, ""), (done.HandleDigest.Length, done.CodeChallenge));
        Assert.Equal((null, null, null), (done.ProtectedPendingTotpSecret, done.PendingPasswordHash, done.PendingPasswordSalt));

        if (old is not null)
            Assert.Equal(AuthenticationFailure.StaleOperation, Refused(await host.StartPasswordChangeAsync(old.Token, IdentityHttpHost.Pkce().Challenge)));

        if (old is not null)
            Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(old.RefreshToken!));

        Assert.IsType<SessionIssued>(await host.RefreshAsync(session.RefreshToken!));
    }

    private async Task<TokenDTO> SignInAsync(IdentityHttpHost host, bool code)
    {
        var pkce = IdentityHttpHost.Pkce();
        var outcome = await host.LoginAsync(fixture, pkce.Challenge);

        if (code)
            outcome = await host.CompleteAsync(Next(outcome, AuthenticationStep.ExistingMfa).Handle!, Code(), pkce.Verifier);

        var session = Assert.IsType<SessionIssued>(outcome).Session;

        // The tests look at what comes after the sign-in.
        await using var db = fixture.CreateContext();

        await db.Set<AuthenticationAuditEvent>().ExecuteDeleteAsync(Ct);
        await db.Set<AuthenticationOperation>().ExecuteDeleteAsync(Ct);

        return session;
    }

    private async Task<(AuthenticationChallenge Step, string Verifier)> LoginStepAsync(IdentityHttpHost host, AuthenticationStep expected)
    {
        var pkce = IdentityHttpHost.Pkce();
        var outcome = await host.LoginAsync(fixture, pkce.Challenge);

        return (Next(outcome, expected), pkce.Verifier);
    }

    private static async Task<(AuthenticationChallenge Step, string Verifier)> StartChangeAsync(IdentityHttpHost host, TokenDTO session)
    {
        var pkce = IdentityHttpHost.Pkce();
        var outcome = await host.StartPasswordChangeAsync(session.Token, pkce.Challenge);

        return (Next(outcome, AuthenticationStep.Password), pkce.Verifier);
    }

    private static async Task<(AuthenticationChallenge Step, string Verifier)> StartFactorAsync(IdentityHttpHost host, TokenDTO session, bool replace)
    {
        var pkce = IdentityHttpHost.Pkce();
        var outcome = await host.StartMfaAsync(session.Token, pkce.Challenge, replace);

        return (Next(outcome, replace ? AuthenticationStep.ExistingMfa : AuthenticationStep.Password), pkce.Verifier);
    }

    private static AuthenticationChallenge Next(AuthOutcome outcome, AuthenticationStep expected)
    {
        var step = Assert.IsType<ChallengeRequired>(outcome).Challenge;

        Assert.Equal(expected, step.Step);
        Assert.NotNull(step.Handle);
        Assert.Equal(expected == AuthenticationStep.NewMfa, step.NewAuthenticator is not null);

        return step;
    }

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

    private static bool IsPasswordOf(string password, User user) =>
        AuthPasswordHash.Verify(password, user.Salt, user.PasswordHash);

    private Task EnrollAsync() => UpdateStateAsync(x => fixture.SetSyntheticFactor(x, fixture.FactorSecret));

    private void NextCode() => clock.Advance(TimeSpan.FromSeconds(30));

    private string Code() => new Totp(fixture.FactorSecret).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private string Code(AuthenticationChallenge step) =>
        new Totp(Base32Encoding.ToBytes(step.NewAuthenticator!.Secret)).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private async Task UpdateStateAsync(Action<UserSecurityState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct));

        await db.SaveChangesAsync(Ct);
    }

    private async Task UpdatePolicyAsync(Action<AuthenticationPolicyState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<AuthenticationPolicyState>().SingleAsync(Ct));

        await db.SaveChangesAsync(Ct);
    }

    private async Task UpdateUserAsync(Action<User> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Users.SingleAsync(x => x.ID == fixture.UserID, Ct));

        await db.SaveChangesAsync(Ct);
    }

    // The user's count, the count on the operation, and whether the operation is locked.
    private async Task<(int User, int Operation, bool Locked)> CountsAsync()
    {
        var operation = await OperationAsync();

        return ((await StateAsync()).FailedProofs, operation.FailedAttempts, operation.State == AuthenticationOperationState.Locked);
    }

    private async Task<(long Security, long Factor, bool Enrolled)> VersionsAsync()
    {
        var state = await StateAsync();

        return (state.SecurityVersion, state.FactorGeneration, state.ProtectedTotpSecret is not null);
    }

    private async Task<UserSecurityState> StateAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == fixture.UserID, Ct);
    }

    private async Task<User> UserAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Users.AsNoTracking().SingleAsync(x => x.ID == fixture.UserID, Ct);
    }

    // The newest one.
    private async Task<AuthenticationOperation> OperationAsync() => (await OperationsAsync())[^1];

    private async Task<List<AuthenticationOperation>> OperationsAsync()
    {
        await using var db = fixture.CreateContext();

        var audit = await db.Set<AuthenticationAuditEvent>().AsNoTracking().OrderBy(x => x.ID).Select(x => x.OperationID).ToListAsync(Ct);
        var operations = await db.Set<AuthenticationOperation>().AsNoTracking().Where(x => x.UserID == fixture.UserID).ToListAsync(Ct);

        return [.. operations.OrderBy(x => audit.IndexOf(x.ID))];
    }

    private async Task<int> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().CountAsync(x => x.AccountID == fixture.UserID, Ct);
    }

    private async Task<List<string>> AuditAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationAuditEvent>()
            .Where(x => x.UserID == fixture.UserID)
            .Select(x => x.Outcome)
            .OrderBy(x => x)
            .ToListAsync(Ct);
    }
}
