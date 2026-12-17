using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// Signed-in devices on SQL Server. Refresh tokens are signed tokens either way. With rotation on, each sign-in is a device
/// with its app, method and browser, its refresh token names it, every refresh rotates the token, and a session that ends
/// is deleted; the account signs out a device or every other one, an administrator one or every device, and logging out
/// ends the device's session. With rotation off nothing is stored. Turning rotation on or off signs nobody out, and a
/// token issued without a session starts one only once.
/// </summary>
[Trait("Category", "Sql"), Trait("Category", "Http")]
public sealed class SignedInDevicesSqlTests(SqlIdentityFixture fixture) : IClassFixture<SqlIdentityFixture>, IAsyncLifetime
{
    private const string AdminName = "synthetic-device-admin";
    private const string ReaderName = "synthetic-device-reader";
    private const string UsersReadWrite = "{\"ShiftIdentityActions\":{\"Users\":[\"r\",\"w\"]}}";
    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string Safari = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1";
    private ControlledClock clock = null!;
    private long adminID;

    public async ValueTask InitializeAsync()
    {
        clock = new(DateTimeOffset.UtcNow);
        fixture.Clock = clock;

        await fixture.ResetAsync();

        await using var db = fixture.CreateContext();

        adminID = await db.Users.IgnoreQueryFilters().Where(x => x.Username == AdminName).Select(x => x.ID).SingleOrDefaultAsync();

        if (adminID == 0)
            adminID = await fixture.CreateSyntheticUserAsync(AdminName, UsersReadWrite);

        if (!await db.Users.IgnoreQueryFilters().AnyAsync(x => x.Username == ReaderName))
            await fixture.CreateSyntheticUserAsync(ReaderName);

        await db.Set<UserSecurityState>()
            .Where(x => x.UserID == adminID)
            .ExecuteUpdateAsync(x => x
                .SetProperty(s => s.SecurityVersion, 1)
                .SetProperty(s => s.FailedProofs, 0)
                .SetProperty(s => s.FailureWindowStart, (DateTimeOffset?)null));

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync()
    {
        fixture.Clock = TimeProvider.System;

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Each_sign_in_is_a_device_with_its_app_method_and_browser_and_this_one_is_marked()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);

        clock.Advance(TimeSpan.FromMinutes(1));

        var phone = await LoginAsync(host, fixture.Username, Safari);

        var devices = await DevicesAsync(host, phone.Token);

        Assert.Equal(2, devices.Count);
        await using (var db = fixture.CreateContext())
        {
            // An app is named by its display name.
            var app = await db.Apps.IgnoreQueryFilters().Where(x => x.AppId == "test-client").Select(x => x.DisplayName).SingleAsync();

            Assert.All(devices, x => Assert.Equal(app, x.App));
        }
        Assert.All(devices, x => Assert.Null(x.Provider));

        var current = Assert.Single(devices, x => x.Current);

        var other = Assert.Single(devices, x => !x.Current);

        Assert.Equal(("Safari 18", "iOS 18"), (current.Browser, current.OperatingSystem));
        Assert.Equal(("Chrome 131", "Windows"), (other.Browser, other.OperatingSystem));

        Assert.Single(await DevicesAsync(host, laptop.Token), x => x.Current && x.Browser == "Chrome 131");
    }

    [Fact]
    public async Task With_rotation_a_lost_answer_can_be_asked_for_once_more_and_then_the_session_ends()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await LoginAsync(host, fixture.Username, Chrome);

        // A signed token, as before, that names its session.
        Assert.NotNull(SessionOf(session.RefreshToken));

        var rotated = Assert.IsType<SessionIssued>(await host.RefreshAsync(session.RefreshToken)).Session;

        Assert.Equal(SessionOf(session.RefreshToken), SessionOf(rotated.RefreshToken));
        Assert.NotEqual(TokenIDOf(session.RefreshToken), TokenIDOf(rotated.RefreshToken));

        // The same token again within the grace: two tabs, which get the same new token.
        var repeated = Assert.IsType<SessionIssued>(await host.RefreshAsync(session.RefreshToken)).Session;

        Assert.Equal(TokenIDOf(rotated.RefreshToken), TokenIDOf(repeated.RefreshToken));

        var device = Assert.Single(await DevicesAsync(host, repeated.Token));

        Assert.Equal(clock.GetUtcNow(), device.LastSeenAt, TimeSpan.FromSeconds(1));

        // The device never got the answer and comes back later: the same new token, once.
        clock.Advance(TimeSpan.FromMinutes(30));

        var retried = Assert.IsType<SessionIssued>(await host.RefreshAsync(session.RefreshToken)).Session;

        Assert.Equal(TokenIDOf(rotated.RefreshToken), TokenIDOf(retried.RefreshToken));

        clock.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(AuthenticationFailure.InvalidGrant,
            Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(session.RefreshToken)).Code);
        Assert.Equal(0, await SessionCountAsync());
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(rotated.RefreshToken));
    }

    [Fact]
    public async Task With_rotation_lost_answers_on_two_refreshes_in_a_row_end_the_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var first = await LoginAsync(host, fixture.Username, Chrome);

        await host.RefreshAsync(first.RefreshToken);
        clock.Advance(TimeSpan.FromMinutes(1));

        var second = Assert.IsType<SessionIssued>(await host.RefreshAsync(first.RefreshToken)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        var third = Assert.IsType<SessionIssued>(await host.RefreshAsync(second.RefreshToken)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthenticationFailure.InvalidGrant,
            Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(second.RefreshToken)).Code);
        Assert.Equal(0, await SessionCountAsync());
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(third.RefreshToken));
    }

    [Fact]
    public async Task With_rotation_a_token_older_than_the_replaced_one_ends_the_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var first = await LoginAsync(host, fixture.Username, Chrome);
        var second = Assert.IsType<SessionIssued>(await host.RefreshAsync(first.RefreshToken)).Session;
        var third = Assert.IsType<SessionIssued>(await host.RefreshAsync(second.RefreshToken)).Session;

        // Logging out with it ends nothing.
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, first.RefreshToken)).Count);
        Assert.Equal(1, await SessionCountAsync());

        Assert.Equal(AuthenticationFailure.InvalidGrant,
            Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(first.RefreshToken)).Code);
        Assert.Equal(0, await SessionCountAsync());
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(third.RefreshToken));
    }

    [Fact]
    public async Task An_expired_older_token_ends_nothing()
    {
        using var host = new IdentityHttpHost(fixture);

        var half = TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds / 2 + 1);
        var first = await LoginAsync(host, fixture.Username, Chrome);

        clock.Advance(half);

        var second = Assert.IsType<SessionIssued>(await host.RefreshAsync(first.RefreshToken)).Session;
        var third = Assert.IsType<SessionIssued>(await host.RefreshAsync(second.RefreshToken)).Session;

        clock.Advance(half);

        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(first.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(third.RefreshToken));
    }

    [Fact]
    public async Task A_security_change_or_the_refresh_lifetime_ends_the_session_at_its_next_refresh_and_removes_it()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);

        await using (var db = fixture.CreateContext())
        {
            await db.Set<UserSecurityState>()
                .Where(x => x.UserID == fixture.UserID)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1));
        }

        // The row stays until the device refreshes: the refusal says why, and the row goes.
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(laptop.RefreshToken)).Code);
        Assert.Equal(1, await SessionCountAsync());
        Assert.Equal(AuthenticationFailure.InvalidGrant, Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(laptop.RefreshToken)).Code);

        var signedIn = await LoginAsync(host, fixture.Username, Chrome);

        clock.Advance(TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds + 1));

        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(signedIn.RefreshToken));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(phone.RefreshToken));
        Assert.Equal(0, await SessionCountAsync());
    }

    [Fact]
    public async Task Without_rotation_the_refresh_tokens_are_signed_and_no_device_is_stored()
    {
        fixture.RotateRefreshTokens(false);

        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);

        Assert.Null(SessionOf(laptop.RefreshToken));
        Assert.Null(SessionOf(laptop.Token));

        clock.Advance(TimeSpan.FromMinutes(5));

        var renewed = Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken)).Session;

        Assert.Null(SessionOf(renewed.RefreshToken));
        Assert.Null(SessionOf(renewed.Token));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken));
        Assert.Equal(0, await SessionCountAsync());

        // Nothing to list or end; the routes answer as much.
        Assert.Empty(await DevicesAsync(host, renewed.Token));
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await SendAsync(host, "sessions/sign-out", renewed.Token, new SignOutDeviceRequest(1))).Count);
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await SendAsync(host, "sessions/sign-out-others", renewed.Token, new SignOutOtherDevicesRequest(renewed.RefreshToken))).Count);
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, renewed.RefreshToken)).Count);

        // An administrator's sign-out everywhere still ends every device, through the security version.
        var admin = await LoginAsync(host, AdminName, Chrome);

        var everywhere = Assert.IsType<DevicesSignedOut>(await SendAsync(host, "admin/sessions/sign-out-everywhere", admin.Token,
            new AdminSignOutEverywhereRequest(fixture.UserID)));

        Assert.Equal(0, everywhere.Count);
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(renewed.RefreshToken)).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_server_of_the_version_before_reads_every_refresh_token(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        void Check(string refreshToken, bool session)
        {
            var read = PreviousRefreshTokenReader.Read(refreshToken, fixture.Options, clock);

            Assert.NotNull(read);
            Assert.Equal(fixture.UserID, read.Proof.UserID);
            Assert.Equal(session, read.SessionID is not null);
            Assert.Equal(SessionOf(refreshToken), read.SessionID?.ToString());
            Assert.Equal(session ? TokenIDOf(refreshToken) : null, read.TokenID);
        }

        var signedIn = await LoginAsync(host, fixture.Username, Chrome);

        Check(signedIn.RefreshToken, rotate);

        clock.Advance(TimeSpan.FromMinutes(1));

        var refreshed = Assert.IsType<SessionIssued>(await host.RefreshAsync(signedIn.RefreshToken)).Session;

        Check(refreshed.RefreshToken, rotate);

        if (rotate)
        {
            Check(Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, refreshed.Token, refreshed.RefreshToken)).Session.RefreshToken, true);
            return;
        }

        // Without rotation there is no other device to sign out. Once it is on, the token gets a session.
        fixture.RotateRefreshTokens(true);

        using var rotating = new IdentityHttpHost(fixture);

        Check(Assert.IsType<SessionIssued>(await rotating.RefreshAsync(refreshed.RefreshToken)).Session.RefreshToken, true);
    }

    [Fact]
    public async Task Turning_rotation_on_later_gives_a_token_without_a_session_one_session_once()
    {
        fixture.RotateRefreshTokens(false);

        string held;
        string earlier;

        using (var before = new IdentityHttpHost(fixture))
        {
            earlier = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;

            clock.Advance(TimeSpan.FromMinutes(1));

            held = Assert.IsType<SessionIssued>(await before.RefreshAsync(earlier)).Session.RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var host = new IdentityHttpHost(fixture);

        var adopted = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        Assert.NotNull(SessionOf(adopted.RefreshToken));
        Assert.Equal(1, await SessionCountAsync());
        Assert.Single(await DevicesAsync(host, adopted.Token), x => x.Current);

        // Two tabs that held the same token: the same session and the same token.
        var tab = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        Assert.Equal(TokenIDOf(adopted.RefreshToken), TokenIDOf(tab.RefreshToken));

        clock.Advance(TimeSpan.FromSeconds(11));

        // After the window, once more, in case the answer was lost: the same session and token, and nothing new.
        var retried = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        Assert.Equal(TokenIDOf(adopted.RefreshToken), TokenIDOf(retried.RefreshToken));
        Assert.Equal(1, await SessionCountAsync());

        // Another token without a session (here an earlier one of the same device) starts its own session, once: the
        // server cannot tell whose it is, as nothing was stored when it was issued.
        Assert.IsType<SessionIssued>(await host.RefreshAsync(earlier));
        Assert.Equal(2, await SessionCountAsync());

        Assert.IsType<SessionIssued>(await host.RefreshAsync(adopted.RefreshToken));
    }

    [Fact]
    public async Task After_a_token_without_a_session_the_rule_against_two_lost_answers_holds_from_the_sessions_first_rotation()
    {
        fixture.RotateRefreshTokens(false);

        string held;

        using (var before = new IdentityHttpHost(fixture))
        {
            held = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var host = new IdentityHttpHost(fixture);

        var token = held;

        // Every answer is lost once: the token without a session, then the first two of the session.
        for (var refresh = 0; refresh < 2; refresh++)
        {
            await host.RefreshAsync(token);
            clock.Advance(TimeSpan.FromMinutes(1));

            token = Assert.IsType<SessionIssued>(await host.RefreshAsync(token)).Session.RefreshToken;

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.IsType<SessionIssued>(await host.RefreshAsync(token));
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(token));
        Assert.Equal(0, await SessionCountAsync());
    }

    [Theory]
    [InlineData("second-retry")]
    [InlineData("session-refreshed")]
    public async Task A_token_without_a_session_used_again_too_late_ends_the_session_it_started(string use)
    {
        fixture.RotateRefreshTokens(false);

        string held;

        using (var before = new IdentityHttpHost(fixture))
        {
            held = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var host = new IdentityHttpHost(fixture);

        var adopted = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        if (use == "second-retry")
        {
            // Four tabs that retry at once share the one retry.
            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => host.RefreshAsync(held)));

            Assert.All(answers, x => Assert.Equal(TokenIDOf(adopted.RefreshToken), TokenIDOf(Assert.IsType<SessionIssued>(x).Session.RefreshToken)));
        }

        var last = Assert.IsType<SessionIssued>(await host.RefreshAsync(use == "second-retry" ? held : adopted.RefreshToken)).Session;

        // Once the session's token was used, the window does not matter.
        if (use == "second-retry")
            clock.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(AuthenticationFailure.InvalidGrant, Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(held)).Code);
        Assert.Equal(0, await SessionCountAsync());
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(last.RefreshToken));
    }

    [Fact]
    public async Task Tabs_refreshing_one_token_without_a_session_at_the_same_moment_share_one_session()
    {
        fixture.RotateRefreshTokens(false);

        string held;

        using (var before = new IdentityHttpHost(fixture))
        {
            held = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var host = new IdentityHttpHost(fixture);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => host.RefreshAsync(held)));

        var sessions = answers
            .Select(x => Assert.IsType<SessionIssued>(x).Session)
            .ToList();

        Assert.Single(sessions.Select(x => SessionOf(x.RefreshToken)).Distinct());
        Assert.Single(sessions.Select(x => TokenIDOf(x.RefreshToken)).Distinct());
        Assert.Equal(1, await SessionCountAsync());

        await using var db = fixture.CreateContext();

        Assert.Equal(1, await db.Set<UsedRefreshToken>().CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refresh_racing_an_administrators_sign_out_leaves_the_device_signed_out(bool everywhere)
    {
        using var host = new IdentityHttpHost(fixture);

        var admin = await LoginAsync(host, AdminName, Chrome);
        var key = new HashIdService(Microsoft.Extensions.Options.Options.Create(new ShiftEntityOptions())).Encode<UserDTO>(fixture.UserID);

        // Several rounds, so the refresh and the sign-out take the account lock in either order.
        for (var round = 0; round < 5; round++)
        {
            var laptop = await LoginAsync(host, fixture.Username, Chrome);
            var device = Assert.Single(await DevicesAsync(host, admin.Token, key));

            var refresh = host.RefreshAsync(laptop.RefreshToken);

            var signOut = everywhere
                ? SendAsync(host, "admin/sessions/sign-out-everywhere", admin.Token, new AdminSignOutEverywhereRequest(fixture.UserID))
                : SendAsync(host, "admin/sessions/sign-out", admin.Token, new AdminSignOutDeviceRequest(0, device.ID, key));

            await Task.WhenAll(refresh, signOut);

            // The sign-out found the device whichever came first, and no token either answer gave still works.
            Assert.Equal(1, Assert.IsType<DevicesSignedOut>(await signOut).Count);

            if (await refresh is SessionIssued refreshed)
            {
                Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(refreshed.Session.RefreshToken));
            }

            Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(laptop.RefreshToken));
            Assert.Empty(await DevicesAsync(host, admin.Token, key));
        }

        Assert.IsType<SessionIssued>(await host.RefreshAsync(admin.RefreshToken));
    }

    [Fact]
    public async Task A_token_without_a_session_stays_used_after_the_session_it_started_ends()
    {
        fixture.RotateRefreshTokens(false);

        string held;

        using (var before = new IdentityHttpHost(fixture))
        {
            held = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var host = new IdentityHttpHost(fixture);

        var adopted = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        Assert.Equal(1, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, adopted.RefreshToken)).Count);
        Assert.Equal(0, await SessionCountAsync());

        // Inside the window and after it: the session is gone, and the token does not start another one.
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(held));

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(held));
        Assert.Equal(0, await SessionCountAsync());

        // Logging out with a token that was never used records it, so it cannot start a session later.
        string unused;

        fixture.RotateRefreshTokens(false);

        using (var before = new IdentityHttpHost(fixture))
        {
            unused = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(true);

        using var after = new IdentityHttpHost(fixture);

        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await LogOutAsync(after, unused)).Count);
        Assert.IsType<AuthenticationRefused>(await after.RefreshAsync(unused));
        Assert.Equal(0, await SessionCountAsync());
    }

    [Fact]
    public async Task Turning_rotation_off_later_keeps_a_sessions_token_working_until_it_expires()
    {
        string held;

        using (var before = new IdentityHttpHost(fixture))
        {
            held = (await LoginAsync(before, fixture.Username, Chrome)).RefreshToken;
        }

        fixture.RotateRefreshTokens(false);

        using var host = new IdentityHttpHost(fixture);

        var renewed = Assert.IsType<SessionIssued>(await host.RefreshAsync(held)).Session;

        // The access token names no session either: the dashboard asks for the device list only with one that does.
        Assert.Null(SessionOf(renewed.RefreshToken));
        Assert.Null(SessionOf(renewed.Token));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(held));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(renewed.RefreshToken));
    }

    [Fact]
    public async Task The_account_signs_out_another_device_and_it_leaves_the_list()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);

        var other = (await DevicesAsync(host, laptop.Token)).Single(x => !x.Current);

        var signedOut = Assert.IsType<DevicesSignedOut>(await SendAsync(host, "sessions/sign-out", laptop.Token, new SignOutDeviceRequest(other.ID)));

        Assert.Equal(1, signedOut.Count);
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(phone.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken));

        Assert.Single(await DevicesAsync(host, laptop.Token), x => x.Current);

        // Again: nothing is left to sign out.
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await SendAsync(host, "sessions/sign-out", laptop.Token, new SignOutDeviceRequest(other.ID))).Count);
    }

    [Fact]
    public async Task Signing_out_every_other_device_refreshes_this_one_by_the_rules_of_a_refresh()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);
        var tablet = await LoginAsync(host, fixture.Username, Safari);

        var kept = Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, laptop.Token, laptop.RefreshToken)).Session;

        Assert.NotEqual(TokenIDOf(laptop.RefreshToken), TokenIDOf(kept.RefreshToken));
        Assert.Equal(SessionOf(laptop.RefreshToken), SessionOf(kept.RefreshToken));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(phone.RefreshToken));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(tablet.RefreshToken));

        // The laptop lost the answer: the token it still holds gives the same new one, once after the first seconds.
        clock.Advance(TimeSpan.FromMinutes(1));

        var recovered = Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken)).Session;

        Assert.Equal(TokenIDOf(kept.RefreshToken), TokenIDOf(recovered.RefreshToken));

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.IsType<SessionIssued>(await host.RefreshAsync(recovered.RefreshToken));

        // A copy of the laptop that still holds the old token is refused, and the session ends.
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(laptop.RefreshToken));
        Assert.Equal(0, await SessionCountAsync());

        await using var db = fixture.CreateContext();

        Assert.Single(await db.Set<AuthenticationAuditEvent>()
            .Where(x => x.Outcome == "OtherDevicesSignedOut")
            .ToListAsync());
    }

    [Fact]
    public async Task Signing_out_every_other_device_needs_this_devices_own_refresh_token()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);
        var otherUser = await LoginAsync(host, AdminName, Chrome);

        // What an app from before sends, and a blank one.
        Assert.Equal(AuthenticationFailure.InvalidRequest, await RefusalAsync(new { }));
        Assert.Equal(AuthenticationFailure.InvalidRequest, await RefusalAsync(new SignOutOtherDevicesRequest("")));

        // An access token, another device of the account, another account, and text that is no token.
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusalAsync(new SignOutOtherDevicesRequest(laptop.Token)));
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusalAsync(new SignOutOtherDevicesRequest(phone.RefreshToken)));
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusalAsync(new SignOutOtherDevicesRequest(otherUser.RefreshToken)));
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusalAsync(new SignOutOtherDevicesRequest("not-a-token")));

        // The refresh token without an access token.
        Assert.Equal(AuthenticationFailure.InvalidGrant,
            Assert.IsType<AuthenticationRefused>(await SignOutOthersAsync(host, "not-a-token", laptop.RefreshToken)).Code);

        Assert.Equal(3, await SessionCountAsync());
        Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(phone.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(otherUser.RefreshToken));

        async Task<AuthenticationFailure> RefusalAsync<T>(T body) =>
            Assert.IsType<AuthenticationRefused>(await SendAsync(host, "sessions/sign-out-others", laptop.Token, body)).Code;
    }

    [Fact]
    public async Task Signing_out_every_other_device_with_an_expired_refresh_token_ends_nothing()
    {
        using var host = new IdentityHttpHost(fixture);

        var half = TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds / 2 + 1);
        var first = await LoginAsync(host, fixture.Username, Chrome);

        clock.Advance(half);

        var second = Assert.IsType<SessionIssued>(await host.RefreshAsync(first.RefreshToken)).Session;

        clock.Advance(half);

        // The first token is past its lifetime; its session, refreshed since, goes on.
        var third = Assert.IsType<SessionIssued>(await host.RefreshAsync(second.RefreshToken)).Session;
        var phone = await LoginAsync(host, fixture.Username, Safari);

        var refused = Assert.IsType<AuthenticationRefused>(await SignOutOthersAsync(host, third.Token, first.RefreshToken));

        Assert.Equal(AuthenticationFailure.InvalidGrant, refused.Code);
        Assert.Equal(2, await SessionCountAsync());
        Assert.IsType<SessionIssued>(await host.RefreshAsync(third.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(phone.RefreshToken));
    }

    [Fact]
    public async Task Signing_out_every_other_device_with_an_older_refresh_token_ends_only_this_one()
    {
        using var host = new IdentityHttpHost(fixture);

        var first = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);
        var second = Assert.IsType<SessionIssued>(await host.RefreshAsync(first.RefreshToken)).Session;
        var third = Assert.IsType<SessionIssued>(await host.RefreshAsync(second.RefreshToken)).Session;

        Assert.IsType<AuthenticationRefused>(await SignOutOthersAsync(host, third.Token, first.RefreshToken));

        Assert.Equal(1, await SessionCountAsync());
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(third.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(phone.RefreshToken));
    }

    [Fact]
    public async Task Signing_out_every_other_device_again_and_again_with_a_stolen_token_ends_the_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);

        // The thief calls first each time, more than the reuse window before the laptop's own refresh.
        var stolen = Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, laptop.Token, laptop.RefreshToken)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        var held = Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        stolen = Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, stolen.Token, stolen.RefreshToken)).Session;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(held.RefreshToken));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(stolen.RefreshToken));
        Assert.Equal(0, await SessionCountAsync());
    }

    [Fact]
    public async Task A_device_that_owes_a_step_signs_out_no_other_device_and_gets_no_new_tokens()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);

        await SetRequireChangePasswordAsync(true);

        var refused = Assert.IsType<AuthenticationRefused>(await SignOutOthersAsync(host, laptop.Token, laptop.RefreshToken));

        Assert.Equal(AuthenticationFailure.ReauthenticationRequired, refused.Code);
        Assert.Equal(2, await SessionCountAsync());

        await SetRequireChangePasswordAsync(false);

        Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(phone.RefreshToken));
    }

    private async Task SetRequireChangePasswordAsync(bool value)
    {
        await using var db = fixture.CreateContext();

        await db.Users.IgnoreQueryFilters()
            .Where(x => x.ID == fixture.UserID)
            .ExecuteUpdateAsync(x => x.SetProperty(u => u.RequireChangePassword, value));
    }

    [Fact]
    public async Task An_administrator_reads_a_users_devices_and_signs_out_one_or_every_device()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);
        var admin = await LoginAsync(host, AdminName, Chrome);
        var key = new HashIdService(Microsoft.Extensions.Options.Options.Create(new ShiftEntityOptions())).Encode<UserDTO>(fixture.UserID);

        var devices = await DevicesAsync(host, admin.Token, key);

        Assert.Equal(2, devices.Count);
        Assert.All(devices, x => Assert.False(x.Current));

        var one = Assert.IsType<DevicesSignedOut>(await SendAsync(host, "admin/sessions/sign-out", admin.Token,
            new AdminSignOutDeviceRequest(0, devices[0].ID, key)));

        Assert.Equal(1, one.Count);

        var everywhere = Assert.IsType<DevicesSignedOut>(await SendAsync(host, "admin/sessions/sign-out-everywhere", admin.Token,
            new AdminSignOutEverywhereRequest(fixture.UserID)));

        Assert.Equal(1, everywhere.Count);
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(laptop.RefreshToken));
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(phone.RefreshToken));
        Assert.IsType<SessionIssued>(await host.RefreshAsync(admin.RefreshToken));

        await using var db = fixture.CreateContext();

        var audits = await db.Set<AuthenticationAuditEvent>()
            .Where(x => x.UserID == fixture.UserID && x.ActorUserID == adminID)
            .Select(x => x.Outcome)
            .OrderBy(x => x)
            .ToListAsync();

        Assert.Equal(["DeviceSignedOutByAdministrator", "SignedOutEverywhere"], audits);
        Assert.Equal(2, await db.Set<UserSecurityState>().Where(x => x.UserID == fixture.UserID).Select(x => x.SecurityVersion).SingleAsync());
    }

    [Fact]
    public async Task Without_the_user_rights_another_accounts_devices_stay_closed()
    {
        using var host = new IdentityHttpHost(fixture);

        await LoginAsync(host, fixture.Username, Chrome);

        var reader = await LoginAsync(host, ReaderName, Chrome);
        var key = new HashIdService(Microsoft.Extensions.Options.Options.Create(new ShiftEntityOptions())).Encode<UserDTO>(fixture.UserID);

        Assert.IsType<AuthenticationRefused>(await GetAsync(host, "sessions/" + key, reader.Token));
        Assert.IsType<AuthenticationRefused>(await SendAsync(host, "admin/sessions/sign-out-everywhere", reader.Token,
            new AdminSignOutEverywhereRequest(fixture.UserID)));

        Assert.Single(await DevicesAsync(host, (await LoginAsync(host, fixture.Username, Chrome)).Token), x => !x.Current);
    }

    [Fact]
    public async Task Logging_out_ends_the_devices_session_with_or_without_its_access_token()
    {
        using var host = new IdentityHttpHost(fixture);

        var laptop = await LoginAsync(host, fixture.Username, Chrome);
        var phone = await LoginAsync(host, fixture.Username, Safari);

        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(1, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, phone.RefreshToken)).Count);
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, phone.RefreshToken)).Count);
        Assert.Equal(0, Assert.IsType<DevicesSignedOut>(await LogOutAsync(host, "not-a-token")).Count);
        Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(phone.RefreshToken));

        var renewed = Assert.IsType<SessionIssued>(await host.RefreshAsync(laptop.RefreshToken)).Session;

        Assert.Single(await DevicesAsync(host, renewed.Token), x => x.Current);
    }

    private async Task<ShiftSoftware.ShiftIdentity.Core.DTOs.TokenDTO> LoginAsync(IdentityHttpHost host, string username, string userAgent)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/login")
        {
            Content = JsonContent.Create(new PasswordLoginRequest(username, fixture.Password, IdentityHttpHost.Pkce().Challenge)),
        };

        request.Headers.UserAgent.ParseAdd(userAgent);

        return Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.SendAsync(request))).Session;
    }

    private static async Task<IReadOnlyList<SignedInDeviceView>> DevicesAsync(IdentityHttpHost host, string access, string? userKey = null) =>
        Assert.IsType<SignedInDevicesRead>(await GetAsync(host, "sessions" + (userKey is null ? "" : "/" + userKey), access)).Devices;

    private static async Task<AuthOutcome> GetAsync(IdentityHttpHost host, string route, string access)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/identity/v2/" + route);

        request.Headers.Authorization = new("Bearer", access);

        return await IdentityHttpHost.Read(await host.Client.SendAsync(request));
    }

    private static async Task<AuthOutcome> SendAsync<T>(IdentityHttpHost host, string route, string access, T body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/" + route)
        {
            Content = JsonContent.Create(body),
        };

        request.Headers.Authorization = new("Bearer", access);

        return await IdentityHttpHost.Read(await host.Client.SendAsync(request));
    }

    private static Task<AuthOutcome> SignOutOthersAsync(IdentityHttpHost host, string access, string refreshToken) =>
        SendAsync(host, "sessions/sign-out-others", access, new SignOutOtherDevicesRequest(refreshToken));

    private static string? SessionOf(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.SingleOrDefault(x => x.Type == "sid")?.Value;

    private static string TokenIDOf(string refreshToken) =>
        new JwtSecurityTokenHandler().ReadJwtToken(refreshToken).Claims.Single(x => x.Type == "jti").Value;

    private async Task<int> SessionCountAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().CountAsync();
    }

    private static async Task<AuthOutcome> LogOutAsync(IdentityHttpHost host, string refreshToken) =>
        await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync("/api/identity/v2/logout", new LogOutRequest(refreshToken)));
}
