using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The password a person types on the phone to let a screen sign in: what each case is answered and leaves in the database.
/// It is checked as the login checks it; what differs is what follows, because the phone itself never signs in. The rest of
/// the screen sign-in is in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class DeviceApprovalTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string Screen = "service-screen";
    private const string WrongPassword = "not the password";

    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();

        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, "https://identity.invalid/Identity/device");

        await fixture.AllowDeviceSignInAsync();
        await UpdateUserAsync(x => (x.LoginAttempts, x.LockDownUntil) = (3, clock.GetUtcNow().UtcDateTime));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_right_password_approves_the_screen_and_does_not_count_as_a_sign_in_of_the_user()
    {
        using var host = new IdentityHttpHost(fixture);

        var code = await StartAsync(host);
        var before = await UserAsync();

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await ApproveAsync(host, code, password: WrongPassword)));
        Assert.Equal((1, clock.GetUtcNow()), Count(await StateAsync()));

        var view = Assert.IsType<DeviceAuthorizationView>(await ApproveAsync(host, code, " " + fixture.Username + " "));

        Assert.Equal(DeviceAuthorizationState.Approved, view.State);
        Assert.Equal((0, null), Count(await StateAsync()));

        var user = await UserAsync();
        var row = await RowAsync();

        // The counter and the lock of the direct issuer, and the last sign-in, stay as they were.
        Assert.Equal((3, before.LockDownUntil, before.UserLog?.LastSeen), (user.LoginAttempts, user.LockDownUntil, user.UserLog?.LastSeen));
        Assert.Equal(41, user.PasswordHash.Length);
        Assert.Equal((DeviceAuthorizationState.Approved, fixture.UserID, clock.GetUtcNow(), clock.GetUtcNow()),
            (row.State, row.UserID, row.AuthenticatedAt, row.ApprovedAt));
        Assert.Equal(["DeviceApproved", "InvalidPassword"], await AuditAsync(row));
        Assert.Equal(0, await SessionsAsync());
    }

    [Theory]
    [InlineData("unknown", AuthenticationFailure.InvalidProof)]
    [InlineData("inactive", AuthenticationFailure.AccountUnavailable)]
    [InlineData("exhausted", AuthenticationFailure.AttemptsExhausted)]
    [InlineData("locked", AuthenticationFailure.AttemptsExhausted)]
    public async Task A_refusal_before_the_password_counts_nothing(string scenario, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture);

        var code = await StartAsync(host);

        await UpdateUserAsync(x =>
        {
            x.IsActive = scenario != "inactive";
            x.LockDownUntil = scenario == "locked" ? clock.GetUtcNow().UtcDateTime.AddMinutes(1) : null;
        });

        if (scenario == "exhausted")
            await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (10, clock.GetUtcNow()));

        var before = (await StateAsync(), await UserAsync());
        var name = scenario == "unknown" ? "nobody" : fixture.Username;

        Assert.Equal(expected, Refused(await ApproveAsync(host, code, name)));
        Assert.Equal(expected, Refused(await ApproveAsync(host, code, name, WrongPassword)));

        Assert.Equal(before.Item1.RowVersion, (await StateAsync()).RowVersion);
        Assert.Equal(before.Item2.PasswordHash, (await UserAsync()).PasswordHash);
        await AssertPendingAsync();
    }

    [Theory]
    [InlineData("tenant", AuthenticationFailure.PasswordSignInDisabled)]
    [InlineData("tenant, not allowed", AuthenticationFailure.PasswordSignInDisabled)]
    [InlineData("not allowed", AuthenticationFailure.DeviceSignInNotAllowed)]
    [InlineData("not allowed, owes a password", AuthenticationFailure.DeviceSignInNotAllowed)]
    [InlineData("owes a password", null)]
    public async Task What_the_account_may_not_do_is_told_only_after_the_right_password_and_keeps_the_count(string scenario, AuthenticationFailure? expected)
    {
        if (scenario.Contains("tenant"))
            fixture.TrustedTenants = Held();

        using var host = new IdentityHttpHost(fixture);

        var code = await StartAsync(host);

        await UpdateUserAsync(x =>
        {
            x.Email = "person@held.example.invalid";
            x.AllowDeviceSignIn = !scenario.Contains("not allowed");
            x.RequireChangePassword = scenario.Contains("owes");
        });

        Assert.Equal(AuthenticationFailure.InvalidProof, Refused(await ApproveAsync(host, code, password: WrongPassword)));

        var answer = await ApproveAsync(host, code);

        if (expected is { } failure)
        {
            Assert.Equal(failure, Refused(answer));
        }
        else
        {
            var step = Assert.IsType<ChallengeRequired>(answer).Challenge;

            Assert.Equal((AuthenticationStep.PasswordChange, null, clock.GetUtcNow().AddMinutes(5)), (step.Step, step.Handle, step.ExpiresAt));
        }

        // The password was right, so an old hash is replaced; nothing was approved, so the count stays.
        Assert.Equal((3, 41), ((await UserAsync()).LoginAttempts, (await UserAsync()).PasswordHash.Length));
        Assert.Equal(1, (await StateAsync()).FailedProofs);
        await AssertPendingAsync(expected is null ? ["InvalidPassword"] : ["DeviceSignInRefused", "InvalidPassword"]);
    }

    [Theory]
    [InlineData("password", AuthenticationFailure.StaleOperation)]
    [InlineData("version", AuthenticationFailure.StaleOperation)]
    [InlineData("factor", AuthenticationFailure.StaleOperation)]
    [InlineData("blocked", AuthenticationFailure.AccountUnavailable)]
    [InlineData("time", AuthenticationFailure.Expired)]
    public async Task A_change_of_the_user_while_the_password_is_checked_refuses_it(string change, AuthenticationFailure expected)
    {
        using var host = new IdentityHttpHost(fixture, observe: AtPassword(db =>
        {
            var user = db.Users.Single(x => x.ID == fixture.UserID);
            var state = db.Set<UserSecurityState>().Single(x => x.UserID == fixture.UserID);

            user.IsActive = change != "blocked";

            if (change == "time")
                clock.Advance(TimeSpan.FromMinutes(5));

            if (change == "password")
                user.Salt = [.. user.Salt.Reverse()];

            if (change == "version")
                state.SecurityVersion++;

            if (change == "factor")
                state.FactorGeneration++;
        }));

        var old = (await UserAsync()).PasswordHash;

        Assert.Equal(expected, Refused(await ApproveAsync(host, await StartAsync(host))));
        Assert.Equal(old, (await UserAsync()).PasswordHash);
        Assert.Equal(0, (await StateAsync()).FailedProofs);
        await AssertPendingAsync();
    }

    [Theory]
    [InlineData("denied", AuthenticationFailure.StaleOperation, DeviceAuthorizationState.Denied)]
    [InlineData("expired", AuthenticationFailure.Expired, DeviceAuthorizationState.Expired)]
    [InlineData("used", AuthenticationFailure.InvalidGrant, DeviceAuthorizationState.Pending)]
    public async Task A_code_that_ends_while_the_password_is_checked_is_not_approved_and_keeps_the_count(string change, AuthenticationFailure expected,
        DeviceAuthorizationState state)
    {
        using var host = new IdentityHttpHost(fixture, observe: AtPassword(db =>
        {
            var row = db.Set<DeviceAuthorization>().Single();

            if (change == "denied")
                row.State = DeviceAuthorizationState.Denied;

            if (change == "expired")
                clock.Advance(TimeSpan.FromMinutes(4));

            if (change == "used")
                row.UserCodeDigest = null;
        }));

        var code = await StartAsync(host);

        await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (1, clock.GetUtcNow()));

        clock.Advance(TimeSpan.FromMinutes(7));

        Assert.Equal(expected, Refused(await ApproveAsync(host, code)));

        var after = await RowAsync();

        Assert.Equal((state, null), (after.State, after.UserID));
        Assert.Equal((1, 41), ((await StateAsync()).FailedProofs, (await UserAsync()).PasswordHash.Length));
        Assert.Empty(await AuditAsync(after));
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

    // A change made after the password was checked and before the user is locked.
    private Action<string> AtPassword(Action<ShiftIdentityDbContext> change) => point =>
    {
        if (point != "PasswordProof")
            return;

        using var db = fixture.CreateContext();

        change(db);

        db.SaveChanges();
    };

    private static async Task<string> StartAsync(IdentityHttpHost host)
    {
        using var response = await host.Client.PostAsJsonAsync("/api/identity/v2/device/authorize", new StartDeviceAuthorizationRequest(Screen), Ct);

        return Assert.IsType<DeviceAuthorizationStarted>(await IdentityHttpHost.Read(response)).UserCode;
    }

    private async Task<AuthOutcome> ApproveAsync(IdentityHttpHost host, string code, string? name = null, string? password = null)
    {
        var request = new ApproveDeviceRequest(code, name ?? fixture.Username, password ?? fixture.Password);

        return await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync("/api/identity/v2/device/approve", request, Ct));
    }

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

    private static (int, DateTimeOffset?) Count(UserSecurityState state) => (state.FailedProofs, state.FailureWindowStart);

    private async Task AssertPendingAsync(params string[] audit)
    {
        var row = await RowAsync();

        Assert.Equal((DeviceAuthorizationState.Pending, null, null), (row.State, row.UserID, row.ApprovedAt));
        Assert.Equal(audit, await AuditAsync(row));
        Assert.Equal(0, await SessionsAsync());
    }

    private async Task UpdateStateAsync(Action<UserSecurityState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct));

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

    private async Task<DeviceAuthorization> RowAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<DeviceAuthorization>().AsNoTracking().SingleAsync(Ct);
    }

    private async Task<int> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().CountAsync(x => x.AccountID == fixture.UserID, Ct);
    }

    // Each row names the screen's request.
    private async Task<List<string>> AuditAsync(DeviceAuthorization row)
    {
        await using var db = fixture.CreateContext();

        var events = await db.Set<AuthenticationAuditEvent>().AsNoTracking().Where(x => x.UserID == fixture.UserID).ToListAsync(Ct);

        Assert.All(events, x => Assert.Equal(row.ID, x.OperationID));

        return [.. events.Select(x => x.Outcome).Order()];
    }
}
