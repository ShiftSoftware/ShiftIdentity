using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What a sign-in with a password, and its authenticator code, is answered and leaves in the database: each refusal, which
/// one comes first, each step a user can owe, and a change of the user between the two halves of the check. Races are in the
/// SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class LoginTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string WrongPassword = "not the password";

    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();
        await UpdateUserAsync(x => x.LoginAttempts = 0);

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_right_password_signs_in_clears_the_counts_and_replaces_an_old_hash(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var old = (await UserAsync()).PasswordHash;

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await LoginAsync(host, password: WrongPassword)));
        Assert.Equal((1, clock.GetUtcNow()), Count(await StateAsync()));
        Assert.Equal(old, (await UserAsync()).PasswordHash);

        // The counter of the direct issuer, its lock over.
        await UpdateUserAsync(x => (x.LoginAttempts, x.LockDownUntil) = (3, clock.GetUtcNow().UtcDateTime));

        Assert.IsType<SessionIssued>(await LoginAsync(host, " " + fixture.Username + " "));

        var user = await UserAsync();

        Assert.Equal((0, null, clock.GetUtcNow()), (user.LoginAttempts, user.LockDownUntil, user.UserLog.LastSeen));
        Assert.Equal((0, null), Count(await StateAsync()));
        Assert.Equal(41, user.PasswordHash.Length);
        Assert.Equal(rotate ? 1 : 0, await SessionsAsync());
        Assert.Equal(["InvalidPassword", "SessionIssued"], await AuditAsync());
        Assert.Empty(await OperationsAsync());

        // The new hash is the same password's.
        Assert.IsType<SessionIssued>(await LoginAsync(host));
        Assert.Equal(user.PasswordHash, (await UserAsync()).PasswordHash);
    }

    [Theory]
    [InlineData("unknown", AuthenticationFailure.InvalidProof)]
    [InlineData("inactive", AuthenticationFailure.AccountUnavailable)]
    [InlineData("exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("inactive, exhausted", AuthenticationFailure.AccountUnavailable)]
    public async Task A_refusal_before_the_password_counts_nothing(string scenario, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture);

        await UpdateUserAsync(x =>
        {
            x.IsActive = !scenario.Contains("inactive");
            x.LoginAttempts = 3;
            x.LockDownUntil = scenario == "locked" ? clock.GetUtcNow().UtcDateTime.AddMinutes(1) : null;
        });

        if (scenario.Contains("exhausted"))
            await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (10, clock.GetUtcNow()));

        var before = (await StateAsync(), await UserAsync());
        var name = scenario == "unknown" ? "nobody" : fixture.Username;

        Assert.Equal(expected, Refused(await LoginAsync(host, name)));
        Assert.Equal(expected, Refused(await LoginAsync(host, name, WrongPassword)));

        var after = (await StateAsync(), await UserAsync());

        Assert.Equal(before.Item1.RowVersion, after.Item1.RowVersion);
        Assert.Equal(before.Item2.PasswordHash, after.Item2.PasswordHash);
        Assert.Equal((3, before.Item2.LockDownUntil), (after.Item2.LoginAttempts, after.Item2.LockDownUntil));
        Assert.Empty(await AuditAsync());
        Assert.Equal(0, await SessionsAsync());
    }

    [Theory]
    [InlineData("password", AuthenticationStep.PasswordChange, true)]
    [InlineData("password, recovery, code", AuthenticationStep.PasswordChange, true)]
    [InlineData("recovery, code", AuthenticationStep.MfaRecovery, false)]
    [InlineData("mandatory", AuthenticationStep.NewMfa, true)]
    [InlineData("code, email", AuthenticationStep.ExistingMfa, true)]
    [InlineData("email", AuthenticationStep.EmailVerification, false)]
    public async Task A_step_the_user_owes_comes_after_the_password_and_keeps_the_count(string owed, AuthenticationStep expected, bool goesOn)
    {
        using var host = new IdentityHttpHost(fixture);

        await UpdateUserAsync(x =>
        {
            x.RequireChangePassword = owed.Contains("password");
            x.Email = owed.Contains("email") ? "synthetic@example.invalid" : null;
            x.LoginAttempts = 3;
        });

        await UpdateStateAsync(x =>
        {
            x.LocalMfaRecoveryRequired = owed.Contains("recovery");
            fixture.SetSyntheticFactor(x, owed.Contains("code") ? fixture.FactorSecret : null);
        });

        await UpdatePolicyAsync(x => (x.MfaMandatory, x.RequireVerifiedEmail) = (owed == "mandatory", owed.Contains("email")));

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await LoginAsync(host, password: WrongPassword)));

        var step = Assert.IsType<ChallengeRequired>(await LoginAsync(host)).Challenge;
        var user = await UserAsync();

        Assert.Equal((expected, goesOn), (step.Step, step.Handle is not null));
        Assert.Equal(expected == AuthenticationStep.NewMfa, step.NewAuthenticator is not null);
        Assert.Equal(clock.GetUtcNow().AddMinutes(expected == AuthenticationStep.NewMfa ? 10 : 5), step.ExpiresAt);
        Assert.Equal(1, (await StateAsync()).FailedProofs);
        Assert.Equal((0, clock.GetUtcNow(), 41), (user.LoginAttempts, user.UserLog.LastSeen, user.PasswordHash.Length));
        Assert.Equal(goesOn ? 1 : 0, (await OperationsAsync()).Count);
        Assert.Equal(0, await SessionsAsync());
    }

    [Fact]
    public async Task A_user_held_to_a_tenant_is_told_so_only_after_the_right_password()
    {
        var tenant = new MicrosoftSignInSettings
        {
            Enabled = true,
            ClientId = "66666666-7777-8888-9999-000000000000",
            ClientSecret = "test",
            TrustedTenants = [new() { TenantId = "11111111-2222-3333-4444-555555555555", Domains = ["held.example.invalid"] }],
        };

        fixture.TrustedTenants = IdentityAuthorityRegistration.CreateTrustedTenants(tenant, (name, rule) => new InvalidOperationException(name + rule));

        using var host = new IdentityHttpHost(fixture);

        await UpdateUserAsync(x => (x.Email, x.LoginAttempts) = ("person@held.example.invalid", 3));

        var old = (await UserAsync()).PasswordHash;

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await LoginAsync(host, password: WrongPassword)));
        Assert.Equal(AuthenticationFailure.PasswordSignInDisabled, Refused(await LoginAsync(host)));

        var user = await UserAsync();

        Assert.Equal((3, 1), (user.LoginAttempts, (await StateAsync()).FailedProofs));
        Assert.Equal(old, user.PasswordHash);
        Assert.Equal(["InvalidPassword"], await AuditAsync());
    }

    [Theory]
    [InlineData("password", AuthenticationFailure.StaleOperation)]
    [InlineData("version", AuthenticationFailure.StaleOperation)]
    [InlineData("factor", AuthenticationFailure.StaleOperation)]
    [InlineData("blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("time", AuthenticationFailure.Expired)]
    public async Task A_change_while_the_password_is_checked_refuses_the_sign_in(string change, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture, observe: point =>
        {
            if (point != "PasswordProof")
                return;

            if (change == "time")
                clock.Advance(TimeSpan.FromMinutes(5));

            using var db = fixture.CreateContext();

            var user = db.Users.Single(x => x.ID == fixture.UserID);
            var state = db.Set<UserSecurityState>().Single(x => x.UserID == fixture.UserID);

            user.IsActive = change != "blocked";

            if (change == "password")
                user.Salt = [.. user.Salt.Reverse()];

            if (change == "version")
                state.SecurityVersion++;

            if (change == "factor")
                state.FactorGeneration++;

            db.SaveChanges();
        });

        Assert.Equal(expected, Refused(await LoginAsync(host)));
        Assert.Equal(0, (await StateAsync()).FailedProofs);
        Assert.Empty(await AuditAsync());
        Assert.Equal(0, await SessionsAsync());
    }

    [Fact]
    public async Task What_is_no_sign_in_request_is_refused()
    {
        using var host = new IdentityHttpHost(fixture);

        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await LoginAsync(host, " ")));
        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await LoginAsync(host, password: "")));
        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await host.LoginAsync(fixture, "short")));
        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await host.LoginAsync(fixture, new string('!', 43))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_code_finishes_the_sign_in_once_and_clears_the_count(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var (handle, verifier) = await StartAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.CompleteAsync(handle, "000000", verifier)));

        var pending = Assert.Single(await OperationsAsync());

        Assert.Equal((1, 1), (pending.FailedAttempts, (await StateAsync()).FailedProofs));

        Assert.IsType<SessionIssued>(await host.CompleteAsync(handle, Code(), verifier));

        var done = Assert.Single(await OperationsAsync());

        Assert.Equal((AuthenticationOperationState.Completed, clock.GetUtcNow(), clock.GetUtcNow()), (done.State, done.CompletedAt, done.MfaProvenAt));
        Assert.Equal((0, null), Count(await StateAsync()));
        Assert.Equal(rotate ? 1 : 0, await SessionsAsync());
        Assert.Equal(["InvalidMfa", "LoginChallenge", "MfaCompleted", "SessionIssued"], await AuditAsync());

        // The handle is used, and so is the code.
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await host.CompleteAsync(handle, Code(), verifier)));

        (handle, verifier) = await StartAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.CompleteAsync(handle, Code(), verifier)));
        Assert.Equal(1, (await StateAsync()).FailedProofs);
    }

    [Fact]
    public async Task Five_wrong_codes_end_the_step_and_ten_wrong_proofs_stop_the_user()
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        for (var i = 1; i <= 2; i++)
        {
            var (handle, verifier) = await StartAsync(host);

            for (var wrong = 0; wrong < 5; wrong++)
                Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.CompleteAsync(handle, "000000", verifier)));

            Assert.Equal(AuthenticationFailure.AttemptsExhausted, Refused(await host.CompleteAsync(handle, Code(), verifier)));
            Assert.Equal(i * 5, (await StateAsync()).FailedProofs);
        }

        Assert.All(await OperationsAsync(), x => Assert.Equal((AuthenticationOperationState.Locked, 5), (x.State, x.FailedAttempts)));
        Assert.Equal(AuthenticationFailure.AttemptsExhausted, Refused(await LoginAsync(host)));
        Assert.Null((await StateAsync()).LastAcceptedTotpStep);

        clock.Advance(TimeSpan.FromMinutes(15));

        var again = await StartAsync(host);

        Assert.IsType<SessionIssued>(await host.CompleteAsync(again.Handle, Code(), again.Verifier));
    }

    [Theory]
    [InlineData("verifier", AuthenticationFailure.InvalidGrant)]
    [InlineData("time", AuthenticationFailure.Expired)]
    [InlineData("blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("version", AuthenticationFailure.StaleOperation)]
    [InlineData("factor", AuthenticationFailure.StaleOperation)]
    [InlineData("exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("locked", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("mfa off", AuthenticationFailure.StaleOperation)]
    [InlineData("recovery", AuthenticationFailure.StaleOperation)]
    [InlineData("password", AuthenticationFailure.StaleOperation)]
    public async Task A_code_is_not_looked_at_when_its_step_no_longer_holds(string change, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var (handle, verifier) = await StartAsync(host);

        await UpdateUserAsync(x =>
        {
            x.IsActive = change != "blocked";
            x.RequireChangePassword = change == "password";
            x.LockDownUntil = change == "locked" ? clock.GetUtcNow().UtcDateTime.AddMinutes(1) : null;
        });

        await UpdateStateAsync(x =>
        {
            x.SecurityVersion += change == "version" ? 1 : 0;
            x.FactorGeneration += change == "factor" ? 1 : 0;
            x.LocalMfaRecoveryRequired = change == "recovery";

            if (change == "exhausted")
                (x.FailedProofs, x.FailureWindowStart) = (10, clock.GetUtcNow());
        });

        await UpdatePolicyAsync(x => x.MfaEnabled = change != "mfa off");

        if (change == "time")
            clock.Advance(TimeSpan.FromMinutes(5));

        if (change == "verifier")
            verifier = IdentityHttpHost.Pkce().Verifier;

        var before = await StateAsync();

        Assert.Equal(expected, Refused(await host.CompleteAsync(handle, "000000", verifier)));
        Assert.Equal(expected == AuthenticationFailure.Expired ? AuthenticationFailure.InvalidGrant : expected, Refused(await host.CompleteAsync(handle, Code(), verifier)));

        Assert.Equal(before.RowVersion, (await StateAsync()).RowVersion);
        Assert.Equal(["LoginChallenge"], await AuditAsync());
        Assert.Equal(0, await SessionsAsync());
    }

    [Fact]
    public async Task A_user_who_still_owes_a_verified_email_after_the_code_gets_that_step()
    {
        using var host = new IdentityHttpHost(fixture);

        await EnrollAsync();

        var (handle, verifier) = await StartAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await host.CompleteAsync(handle, "000000", verifier)));

        await UpdateUserAsync(x => x.Email = "synthetic@example.invalid");
        await UpdatePolicyAsync(x => x.RequireVerifiedEmail = true);

        var step = Assert.IsType<ChallengeRequired>(await host.CompleteAsync(handle, Code(), verifier)).Challenge;

        Assert.Equal((AuthenticationStep.EmailVerification, null), (step.Step, step.Handle));
        Assert.Equal((1, 0), ((await StateAsync()).FailedProofs, await SessionsAsync()));
        Assert.Equal(AuthenticationOperationState.Completed, Assert.Single(await OperationsAsync()).State);
    }

    private async Task<AuthOutcome> LoginAsync(IdentityHttpHost host, string? name = null, string? password = null)
    {
        var request = new PasswordLoginRequest(name ?? fixture.Username, password ?? fixture.Password, IdentityHttpHost.Pkce().Challenge);

        return await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync("/api/identity/v2/login", request, Ct));
    }

    private async Task<(string Handle, string Verifier)> StartAsync(IdentityHttpHost host)
    {
        var pkce = IdentityHttpHost.Pkce();
        var step = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;

        Assert.Equal(AuthenticationStep.ExistingMfa, step.Step);

        return (step.Handle!, pkce.Verifier);
    }

    private Task EnrollAsync() => UpdateStateAsync(x => fixture.SetSyntheticFactor(x, fixture.FactorSecret));

    private string Code() => new Totp(fixture.FactorSecret).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

    private static (int, DateTimeOffset?) Count(UserSecurityState state) => (state.FailedProofs, state.FailureWindowStart);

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

        return await db.Users.AsNoTracking().Include(x => x.UserLog).SingleAsync(x => x.ID == fixture.UserID, Ct);
    }

    private async Task<int> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().CountAsync(x => x.AccountID == fixture.UserID, Ct);
    }

    private async Task<List<AuthenticationOperation>> OperationsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationOperation>().AsNoTracking().Where(x => x.UserID == fixture.UserID).ToListAsync(Ct);
    }

    private async Task<List<string>> AuditAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationAuditEvent>().Where(x => x.UserID == fixture.UserID).Select(x => x.Outcome).OrderBy(x => x).ToListAsync(Ct);
    }
}
