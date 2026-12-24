using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What an account's own device sign-outs answer and leave in the database: signing out one device, and every other one with
/// this device's refresh token. The administrator's sign-outs and the reuse rules are in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class DeviceSignOutTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string OneSignedOut = "DeviceSignedOut";
    private const string OthersSignedOut = "OtherDevicesSignedOut";

    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Another_device_is_signed_out_once_and_audited_once()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);
        var phone = await SignInAsync(host);
        var other = (await DevicesAsync(host, laptop)).Single(x => !x.Current).ID;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, await SignOutAsync(host, laptop, other));

        var audit = Assert.Single(await AuditAsync(OneSignedOut));

        Assert.Equal((fixture.UserID, clock.GetUtcNow(), null, null), (audit.UserID, audit.CreatedAt, audit.ActorUserID, audit.OperationID));

        Assert.Equal(0, await SignOutAsync(host, laptop, other));
        Assert.Equal(0, await SignOutAsync(host, laptop, 987654));
        Assert.Single(await AuditAsync(OneSignedOut));

        Assert.True(Assert.Single(await DevicesAsync(host, laptop)).Current);
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await RefreshAsync(host, phone)));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, laptop));
    }

    [Fact]
    public async Task The_device_asking_can_sign_itself_out_and_its_access_token_still_answers()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);
        var own = Assert.Single(await DevicesAsync(host, laptop)).ID;

        Assert.Equal(1, await SignOutAsync(host, laptop, own));
        Assert.Single(await AuditAsync(OneSignedOut));
        Assert.Empty(await SessionsAsync());

        // The access token works until it runs out.
        Assert.Empty(await DevicesAsync(host, laptop));
        Assert.Equal(0, await SignOutAsync(host, laptop, own));

        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SendAsync(host, "sessions/sign-out", laptop, new SignOutDeviceRequest(own))));
    }

    [Fact]
    public async Task A_deactivated_user_and_a_bad_request_sign_nothing_out()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);

        await SignInAsync(host);

        var other = (await DevicesAsync(host, laptop)).Single(x => !x.Current).ID;

        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await SendAsync(host, "sessions/sign-out", laptop, new SignOutDeviceRequest(0))));

        await SetUserAsync(active: false);

        try
        {
            Assert.Equal(AuthenticationFailure.AccountUnavailable, Refused(await SendAsync(host, "sessions/sign-out", laptop, new SignOutDeviceRequest(other))));
            Assert.Equal(AuthenticationFailure.AccountUnavailable, Refused(await SignOutOthersAsync(host, laptop, laptop.RefreshToken!)));
        }
        finally
        {
            await SetUserAsync(active: true);
        }

        Assert.Equal(2, (await SessionsAsync()).Count);
        Assert.Empty(await AuditAsync(OneSignedOut));
        Assert.Empty(await AuditAsync(OthersSignedOut));
    }

    [Fact]
    public async Task Signing_out_the_others_keeps_this_device_and_is_audited_only_when_there_was_one()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);
        var phone = await SignInAsync(host);

        await SignInAsync(host);

        clock.Advance(TimeSpan.FromMinutes(1));

        var kept = Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, laptop, laptop.RefreshToken!)).Session;

        Assert.NotEqual(laptop.RefreshToken, kept.RefreshToken);
        Assert.Single(await SessionsAsync());

        var audit = Assert.Single(await AuditAsync(OthersSignedOut));

        Assert.Equal((fixture.UserID, clock.GetUtcNow(), null, null), (audit.UserID, audit.CreatedAt, audit.ActorUserID, audit.OperationID));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await RefreshAsync(host, phone)));

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.IsType<SessionIssued>(await SignOutOthersAsync(host, kept, kept.RefreshToken!));
        Assert.Single(await AuditAsync(OthersSignedOut));
    }

    [Fact]
    public async Task Signing_out_the_others_takes_only_this_devices_own_unexpired_refresh_token()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);
        var phone = await SignInAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await SignOutOthersAsync(host, laptop, "")));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, laptop, "not-a-token")));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, laptop, laptop.Token)));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, laptop, phone.RefreshToken!)));

        // The session goes on past its first token's lifetime, which then ends nothing.
        var half = TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds / 2 + 1);

        clock.Advance(half);

        var second = Assert.IsType<SessionIssued>(await RefreshAsync(host, laptop)).Session;

        clock.Advance(half);

        var third = Assert.IsType<SessionIssued>(await RefreshAsync(host, second)).Session;

        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, third, laptop.RefreshToken!)));
        Assert.Empty(await AuditAsync(OthersSignedOut));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, third));
    }

    [Fact]
    public async Task An_older_refresh_token_ends_only_this_device()
    {
        using var host = Host();

        var first = await SignInAsync(host);
        var phone = await SignInAsync(host);
        var second = Assert.IsType<SessionIssued>(await RefreshAsync(host, first)).Session;

        clock.Advance(TimeSpan.FromMinutes(5));

        var third = Assert.IsType<SessionIssued>(await RefreshAsync(host, second)).Session;

        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, third, first.RefreshToken!)));
        Assert.Single(await SessionsAsync());
        Assert.Empty(await AuditAsync(OthersSignedOut));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, phone));
    }

    [Fact]
    public async Task A_device_that_owes_a_new_password_signs_out_one_device_and_not_the_others()
    {
        using var host = Host();

        var laptop = await SignInAsync(host);

        await SignInAsync(host);
        await SignInAsync(host);

        await SetUserAsync(requireChangePassword: true);

        try
        {
            Assert.Equal(AuthenticationFailure.ReauthenticationRequired, Refused(await SignOutOthersAsync(host, laptop, laptop.RefreshToken!)));
            Assert.Equal(3, (await SessionsAsync()).Count);

            Assert.Equal(1, await SignOutAsync(host, laptop, (await DevicesAsync(host, laptop)).First(x => !x.Current).ID));
        }
        finally
        {
            await SetUserAsync(requireChangePassword: false);
        }
    }

    [Fact]
    public async Task An_access_token_from_before_sessions_signs_out_a_device_and_not_the_others()
    {
        TokenDTO before;

        using (var old = Host(rotate: false))
            before = await SignInAsync(old);

        using var host = Host();

        await SignInAsync(host);

        var device = Assert.Single(await DevicesAsync(host, before));

        Assert.False(device.Current);
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await SignOutOthersAsync(host, before, before.RefreshToken!)));
        Assert.Equal(1, await SignOutAsync(host, before, device.ID));
        Assert.Single(await AuditAsync(OneSignedOut));
    }

    private ConfiguredIdentityHttpHost<IdentityTestDbContext> Host(bool rotate = true) =>
        new(fixture, s => s.Authority.RotateRefreshTokens = rotate);

    private async Task<TokenDTO> SignInAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        var request = new PasswordLoginRequest(fixture.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge);

        return Assert.IsType<SessionIssued>(await SendAsync(host, "login", null, request)).Session;
    }

    private static Task<AuthOutcome> RefreshAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session) =>
        SendAsync(host, "refresh", null, new RenewSessionRequest(session.RefreshToken!));

    private static async Task<IReadOnlyList<SignedInDeviceView>> DevicesAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session) =>
        Assert.IsType<SignedInDevicesRead>(await SendAsync<object>(host, "sessions", session, null)).Devices;

    private static async Task<int> SignOutAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session, long id) =>
        Assert.IsType<DevicesSignedOut>(await SendAsync(host, "sessions/sign-out", session, new SignOutDeviceRequest(id))).Count;

    private static Task<AuthOutcome> SignOutOthersAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session, string refreshToken) =>
        SendAsync(host, "sessions/sign-out-others", session, new SignOutOtherDevicesRequest(refreshToken));

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

    // Without a body it is a GET.
    private static async Task<AuthOutcome> SendAsync<T>(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string route,
        TokenDTO? signedIn, T? body) where T : class
    {
        using var message = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, "api/identity/v2/" + route);

        if (body is not null)
            message.Content = JsonContent.Create(body);

        if (signedIn is not null)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.Token);

        using var response = await host.Client.SendAsync(message, Ct);

        return (await response.Content.ReadFromJsonAsync<AuthOutcome>(Ct))!;
    }

    private async Task SetUserAsync(bool active = true, bool requireChangePassword = false)
    {
        await using var db = fixture.CreateContext();

        await db.Users
            .Where(x => x.ID == fixture.UserID)
            .ExecuteUpdateAsync(x => x
                .SetProperty(u => u.IsActive, active)
                .SetProperty(u => u.RequireChangePassword, requireChangePassword), Ct);
    }

    private async Task<List<UserSession>> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().AsNoTracking().IgnoreQueryFilters().Where(x => x.AccountID == fixture.UserID).ToListAsync(Ct);
    }

    private async Task<List<AuthenticationAuditEvent>> AuditAsync(string outcome)
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationAuditEvent>().AsNoTracking().Where(x => x.Outcome == outcome).ToListAsync(Ct);
    }
}
