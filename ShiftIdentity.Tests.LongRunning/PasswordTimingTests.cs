using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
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
    public async Task An_unknown_username_takes_as_long_as_a_wrong_password(string route)
    {
        using var host = new IdentityHttpHost(fixture);

        using var response = await host.Client.PostAsJsonAsync("/api/identity/v2/device/authorize", new StartDeviceAuthorizationRequest(Screen), Ct);

        var code = Assert.IsType<DeviceAuthorizationStarted>(await IdentityHttpHost.Read(response)).UserCode;

        await SetPasswordAsync(old: true);

        // The first requests also start the server up.
        await MeasureAsync("nobody");
        await MeasureAsync(fixture.Username);

        var (unknown, old, current) = (TimeSpan.MaxValue, TimeSpan.MaxValue, TimeSpan.MaxValue);

        // The shortest of a few in turn, so another program's work does not count.
        for (var i = 0; i < 3; i++)
        {
            await SetPasswordAsync(old: true);

            unknown = Min(unknown, await MeasureAsync("nobody"));
            old = Min(old, await MeasureAsync(fixture.Username));

            await SetPasswordAsync(old: false);

            current = Min(current, await MeasureAsync(fixture.Username));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{route}: unknown {unknown}, old hash {old}, current hash {current}");

        Assert.True(unknown > current / 2, $"An unknown username took {unknown}, a wrong password {current}.");
        Assert.True(old > current / 2, $"A wrong password on an old hash took {old}, on a current one {current}.");

        async Task<TimeSpan> MeasureAsync(string username)
        {
            var started = Stopwatch.GetTimestamp();

            using var answer = route == "login"
                ? await host.Client.PostAsJsonAsync("/api/identity/v2/login", new PasswordLoginRequest(username, WrongPassword, IdentityHttpHost.Pkce().Challenge), Ct)
                : await host.Client.PostAsJsonAsync("/api/identity/v2/device/approve", new ApproveDeviceRequest(code, username, WrongPassword), Ct);

            var elapsed = Stopwatch.GetElapsedTime(started);

            Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(await IdentityHttpHost.Read(answer)).Code);

            return elapsed;
        }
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
    }
}
