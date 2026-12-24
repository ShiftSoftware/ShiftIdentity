using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The time of a refusal does not tell whether a username exists: an unknown one takes the hashing work of a wrong password,
/// and so does a user whose password still has an old, fast hash. Measured on the real clock.
/// </summary>
[Trait("Category", "Http")]
public sealed class PasswordTimingTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string Screen = "service-screen";
    private const string WrongPassword = "not the password";
    private const string AdminName = "synthetic-timing-admin";
    private const string RecoveryPermission = "{\"ShiftIdentityActions\":{\"ManageMfaRecovery\":[\"m\"]}}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = TimeProvider.System;

        await fixture.ResetAsync();

        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, "https://identity.invalid/Identity/device");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData("login")]
    [InlineData("device/approve")]
    [InlineData("mfa/recover")]
    public async Task An_unknown_username_takes_as_long_as_a_wrong_password(string route)
    {
        using var host = new IdentityHttpHost(fixture);

        using var response = await host.Client.PostAsJsonAsync("/api/identity/v2/device/authorize", new StartDeviceAuthorizationRequest(Screen), Ct);

        var code = Assert.IsType<DeviceAuthorizationStarted>(await IdentityHttpHost.Read(response)).UserCode;

        var recovery = route == "mfa/recover" ? await StartRecoveryAsync(host) : "";

        await CompareAsync(route, MeasureAsync);

        async Task<TimeSpan> MeasureAsync(string username)
        {
            var started = Stopwatch.GetTimestamp();

            var answer = route switch
            {
                "login" => await host.Client.PostAsJsonAsync("/api/identity/v2/login", new PasswordLoginRequest(username, WrongPassword, IdentityHttpHost.Pkce().Challenge), Ct),
                "device/approve" => await host.Client.PostAsJsonAsync("/api/identity/v2/device/approve", new ApproveDeviceRequest(code, username, WrongPassword), Ct),
                _ => await host.Client.PostAsJsonAsync("/api/identity/v2/mfa/recover", new RecoverMfaRequest(username, WrongPassword, recovery, IdentityHttpHost.Pkce().Challenge), Ct),
            };

            var elapsed = Stopwatch.GetElapsedTime(started);

            Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(await IdentityHttpHost.Read(answer)).Code);

            return elapsed;
        }
    }

    /// <summary>The direct issuer of a host without the authority, such as an Azure Functions login.</summary>
    [Fact]
    public async Task The_direct_issuer_takes_as_long_for_an_unknown_username_as_for_a_wrong_password()
    {
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture);

        await CompareAsync("direct", async username =>
        {
            using var scope = host.Services.CreateScope();

            var service = scope.ServiceProvider.GetRequiredService<AuthService>();
            var started = Stopwatch.GetTimestamp();

            var answer = await service.LoginAsync(new LoginDTO { Username = username, Password = WrongPassword });

            var elapsed = Stopwatch.GetElapsedTime(started);

            Assert.Equal(username == "nobody" ? LoginResultEnum.UsernameIncorrect : LoginResultEnum.PasswordIncorrect, answer.Result);

            return elapsed;
        });
    }

    /// <summary>Most accounts have no recovery in progress. Theirs is refused as an unknown username's, in the same time.</summary>
    [Fact]
    public async Task A_recovery_nobody_started_takes_as_long_as_a_wrong_password()
    {
        using var host = new IdentityHttpHost(fixture);

        var recovery = await StartRecoveryAsync(host);

        await SetPasswordAsync(old: false);

        // The first requests also start the server up.
        await MeasureAsync(AdminName);
        await MeasureAsync(fixture.Username);

        var (none, started) = (TimeSpan.MaxValue, TimeSpan.MaxValue);

        for (var i = 0; i < 3; i++)
        {
            none = Min(none, await MeasureAsync(AdminName));
            started = Min(started, await MeasureAsync(fixture.Username));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"recovery: not started {none}, started {started}");

        Assert.True(none > started / 2, $"An account without a recovery took {none}, one with it {started}.");

        async Task<TimeSpan> MeasureAsync(string username)
        {
            var from = Stopwatch.GetTimestamp();

            var answer = await host.RecoverMfaAsync(username, WrongPassword, recovery, IdentityHttpHost.Pkce().Challenge);

            var elapsed = Stopwatch.GetElapsedTime(from);

            Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(answer).Code);

            return elapsed;
        }
    }

    // An unknown username, a wrong password on an old hash and one on a current hash.
    private async Task CompareAsync(string name, Func<string, Task<TimeSpan>> measureAsync)
    {
        await SetPasswordAsync(old: true);

        // The first requests also start the server up.
        await measureAsync("nobody");
        await measureAsync(fixture.Username);

        var (unknown, old, current) = (TimeSpan.MaxValue, TimeSpan.MaxValue, TimeSpan.MaxValue);

        // The shortest of a few in turn, so another program's work does not count.
        for (var i = 0; i < 3; i++)
        {
            await SetPasswordAsync(old: true);

            unknown = Min(unknown, await measureAsync("nobody"));
            old = Min(old, await measureAsync(fixture.Username));

            await SetPasswordAsync(old: false);

            current = Min(current, await measureAsync(fixture.Username));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{name}: unknown {unknown}, old hash {old}, current hash {current}");

        Assert.True(unknown > current / 2, $"An unknown username took {unknown}, a wrong password {current}.");
        Assert.True(old > current / 2, $"A wrong password on an old hash took {old}, on a current one {current}.");
    }

    // An administrator gives the user a recovery code.
    private async Task<string> StartRecoveryAsync(IdentityHttpHost host)
    {
        await using (var db = fixture.CreateContext())
        {
            if (!await db.Users.AnyAsync(x => x.Username == AdminName, Ct))
                await fixture.CreateSyntheticUserAsync(AdminName, RecoveryPermission, mfa: true);

            // The tests share the administrator, and one code signs in once.
            await db.Set<UserSecurityState>()
                .Where(x => x.UserID != fixture.UserID)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.LastAcceptedTotpStep, (long?)null).SetProperty(s => s.FailedProofs, 0), Ct);
        }

        var pkce = IdentityHttpHost.Pkce();

        using var login = await host.Client.PostAsJsonAsync("/api/identity/v2/login", new PasswordLoginRequest(AdminName, fixture.Password, pkce.Challenge), Ct);

        var step = Assert.IsType<ChallengeRequired>(await IdentityHttpHost.Read(login)).Challenge;
        var code = new Totp(fixture.FactorSecret).ComputeTotp(DateTime.UtcNow);
        var session = Assert.IsType<SessionIssued>(await host.CompleteAsync(step.Handle!, code, pkce.Verifier)).Session;

        return Assert.IsType<MfaRecoveryCodeIssued>(await host.IssueRecoveryAsync(session.Token, fixture.UserID, "Synthetic timing check")).Code;
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;

    // The count of wrong passwords starts again.
    private async Task SetPasswordAsync(bool old)
    {
        await using var db = fixture.CreateContext();

        var user = await db.Users.SingleAsync(x => x.ID == fixture.UserID, Ct);
        var state = await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct);

        if (old)
        {
            user.Salt = new byte[64];
            user.PasswordHash = System.Security.Cryptography.HMACSHA512.HashData(user.Salt, System.Text.Encoding.UTF8.GetBytes(fixture.Password));
        }
        else
        {
            var hashed = AuthPasswordHash.Create(fixture.Password);

            (user.PasswordHash, user.Salt) = (hashed.Hash, hashed.Salt);
        }

        (state.FailedProofs, state.FailureWindowStart) = (0, null);

        await db.SaveChangesAsync(Ct);

        await db.Set<AuthenticationOperation>().ExecuteUpdateAsync(x => x.SetProperty(o => o.FailedAttempts, 0), Ct);
    }
}
