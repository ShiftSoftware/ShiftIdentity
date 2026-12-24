using Microsoft.EntityFrameworkCore;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What a user turning off their own authenticator is answered and what is left in the database: each refusal, which one
/// comes first, and the new session, with rotation on and off. An administrator turning it off is in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class TurnOffMfaTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync(mfa: true);

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_current_code_turns_it_off_and_only_this_device_goes_on(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var other = await SignInAsync(host);

        NextCode();

        var device = await SignInAsync(host);

        // A wrong code, and the one the sign-in used, count against the account.
        Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedAsync(host, device, "000000"));
        Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedAsync(host, device, Code()));

        var counted = await StateAsync();

        Assert.Equal((2, 1L, true), (counted.FailedProofs, counted.SecurityVersion, counted.ProtectedTotpSecret is not null));
        Assert.True((await StatusAsync(host, device)).Enrolled);

        await UpdateUserAsync(x => x.TotpSecret = [1, 2, 3]);

        NextCode();

        var changed = Assert.IsType<MfaChanged>(await host.TurnOffMfaAsync(device.Token, Code()));
        var fresh = Assert.IsType<SessionIssued>(changed.Continuation).Session;
        var state = await StateAsync();

        Assert.False(changed.PasswordAlsoChanged);
        Assert.Equal((2L, 2L, 0), (state.SecurityVersion, state.FactorGeneration, state.FailedProofs));
        Assert.Equal((null, null, 0, null), (state.ProtectedTotpSecret, state.LastAcceptedTotpStep, state.TotpProtectionVersion, state.FailureWindowStart));
        Assert.Null((await UserAsync()).TotpSecret);

        // The new session is the only one left, also before another device asks.
        Assert.Equal(rotate ? 1 : 0, (await SessionsAsync()).Count);
        Assert.Equal(AuthenticationFailure.StaleOperation, await RefusedAsync(host, device, Code()));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(device.RefreshToken!));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(other.RefreshToken!));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(fresh.RefreshToken!));
        Assert.Equal(rotate ? 1 : 0, (await SessionsAsync()).Count);

        Assert.Equal(new(false, false), await StatusAsync(host, fresh));
        Assert.Equal(AuthenticationFailure.StaleOperation, await RefusedAsync(host, fresh, Code()));

        Assert.Equal(["InvalidMfa", "InvalidMfa", "MfaTurnedOff", "SessionIssued", "SessionIssued", "SessionIssued"], await AuditAsync());
        Assert.IsType<SessionIssued>(await host.LoginAsync(fixture, IdentityHttpHost.Pkce().Challenge));
    }

    [Theory]
    [InlineData("none", AuthenticationFailure.StaleOperation)]
    [InlineData("none, mandatory", AuthenticationFailure.StaleOperation)]
    [InlineData("mandatory", AuthenticationFailure.ClientDenied)]
    [InlineData("mandatory, exhausted", AuthenticationFailure.ClientDenied)]
    [InlineData("exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("inactive", AuthenticationFailure.AccountUnavailable)]
    public async Task A_refusal_changes_nothing_and_counts_nothing(string scenario, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        NextCode();

        await UpdateStateAsync(state =>
        {
            if (scenario.Contains("none"))
                fixture.SetSyntheticFactor(state, null);

            if (scenario.Contains("exhausted"))
                (state.FailedProofs, state.FailureWindowStart) = (10, clock.GetUtcNow());
        });

        await UpdatePolicyAsync(x => x.MfaMandatory = scenario.Contains("mandatory"));

        await UpdateUserAsync(user =>
        {
            user.IsActive = scenario != "inactive";
            user.LockDownUntil = scenario == "locked" ? clock.GetUtcNow().UtcDateTime.AddMinutes(1) : null;
        });

        var before = await StateAsync();
        var audit = await AuditAsync();

        Assert.Equal(expected, await RefusedAsync(host, session, Code()));

        var after = await StateAsync();

        Assert.Equal(before.RowVersion, after.RowVersion);
        Assert.Equal(before.FailedProofs, after.FailedProofs);
        Assert.Equal(before.ProtectedTotpSecret, after.ProtectedTotpSecret);
        Assert.Equal(audit, await AuditAsync());
        Assert.Single(await SessionsAsync());
    }

    [Theory]
    [InlineData("recovery", AuthenticationStep.MfaRecovery)]
    [InlineData("password", AuthenticationStep.PasswordChange)]
    [InlineData("recovery, password", AuthenticationStep.MfaRecovery)]
    public async Task A_step_the_user_owes_comes_before_the_code(string owed, AuthenticationStep expected)
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        NextCode();

        await UpdateStateAsync(x => x.LocalMfaRecoveryRequired = owed.Contains("recovery"));
        await UpdateUserAsync(x => x.RequireChangePassword = owed.Contains("password"));

        var step = Assert.IsType<ChallengeRequired>(await host.TurnOffMfaAsync(session.Token, Code())).Challenge;

        Assert.Equal((expected, null), (step.Step, step.Handle));
        Assert.NotNull((await StateAsync()).ProtectedTotpSecret);
        Assert.Equal(owed.Contains("recovery"), (await StatusAsync(host, session)).RecoveryRequired);
    }

    [Fact]
    public async Task A_user_who_still_owes_a_verified_email_gets_that_step_and_keeps_the_count()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedAsync(host, session, "000000"));

        await UpdatePolicyAsync(x => x.RequireVerifiedEmail = true);
        await UpdateUserAsync(x => x.Email = "synthetic@example.invalid");

        NextCode();

        var changed = Assert.IsType<MfaChanged>(await host.TurnOffMfaAsync(session.Token, Code()));
        var step = Assert.IsType<ChallengeRequired>(changed.Continuation).Challenge;
        var state = await StateAsync();

        Assert.Equal((AuthenticationStep.EmailVerification, null), (step.Step, step.Handle));
        Assert.Equal((null, 2L, 1), (state.ProtectedTotpSecret, state.SecurityVersion, state.FailedProofs));
        Assert.Equal(["InvalidMfa", "MfaTurnedOff", "SessionIssued"], await AuditAsync());
    }

    [Fact]
    public async Task A_code_follows_the_policy_of_the_host()
    {
        await UpdatePolicyAsync(x => (x.TotpDigits, x.TotpPeriodSeconds) = (8, 60));

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host, digits: 8, period: 60);

        NextCode(60);

        Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedAsync(host, session, Code()));
        Assert.IsType<MfaChanged>(await host.TurnOffMfaAsync(session.Token, Code(8, 60)));
    }

    [Fact]
    public async Task What_is_no_code_or_no_access_token_is_refused_uncounted()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidRequest, await RefusedAsync(host, session, "abc"));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await host.TurnOffMfaAsync(session.RefreshToken!, Code())));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await host.ReadAuthenticatorAsync(session.RefreshToken!)));
        Assert.Equal(0, (await StateAsync()).FailedProofs);
    }

    private void NextCode(int period = 30) => clock.Advance(TimeSpan.FromSeconds(period));

    private string Code(int digits = 6, int period = 30) =>
        new Totp(fixture.FactorSecret, period, totpSize: digits).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private async Task<TokenDTO> SignInAsync(IdentityHttpHost host, int digits = 6, int period = 30)
    {
        var pkce = IdentityHttpHost.Pkce();
        var step = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;

        return Assert.IsType<SessionIssued>(await host.CompleteAsync(step.Handle!, Code(digits, period), pkce.Verifier)).Session;
    }

    private static async Task<AuthenticatorStatus> StatusAsync(IdentityHttpHost host, TokenDTO session) =>
        Assert.IsType<AuthenticatorStatus>(await host.ReadAuthenticatorAsync(session.Token));

    private static async Task<AuthenticationFailure> RefusedAsync(IdentityHttpHost host, TokenDTO session, string code) =>
        Refused(await host.TurnOffMfaAsync(session.Token, code));

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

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

    private async Task<List<UserSession>> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().AsNoTracking().Where(x => x.AccountID == fixture.UserID).ToListAsync(Ct);
    }

    // Without the steps of the sign-ins before it.
    private async Task<List<string>> AuditAsync()
    {
        string[] steps = ["LoginChallenge", "MfaCompleted"];

        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationAuditEvent>()
            .Where(x => x.UserID == fixture.UserID && !steps.Contains(x.Outcome))
            .Select(x => x.Outcome)
            .OrderBy(x => x)
            .ToListAsync(Ct);
    }
}
