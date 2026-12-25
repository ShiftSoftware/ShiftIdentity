using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftEntity.Model.HashIds;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>The signed-in account's devices: the list, signing one out, and signing out all the others.</summary>
public sealed class SessionEndpointTests
{
    private const string Phone = Flow.Phone;
    private const string Password = Flow.Password;

    private readonly Outbox outbox = new();

    [Fact]
    public async Task An_account_sees_its_devices_and_signs_one_out()
    {
        await using var host = await Flow.StartAsync(outbox);

        var laptop = await host.RegisterAsync(outbox);
        var phone = (await host.PostAsync("login", new { Username = Phone, Password, CodeChallenge = Proof.Challenge, DeviceID = "phone-1" })).Session;

        var list = (await host.GetAsync("sessions", laptop.AccessToken)).Body.Get("Devices");

        Assert.Equal(2, list.GetArrayLength());

        // The most recently used first.
        Assert.Equal(("phone-1", false), (list[0].Get("DeviceID").GetString(), list[0].Get("Current").GetBoolean()));
        Assert.True(list[1].Get("Current").GetBoolean());

        // Left out when the app sent none.
        Assert.False(list[1].TryGetProperty("DeviceID", out _));
        Assert.True(list[0].Get("SignedInAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));

        var id = list[0].Get("ID").GetInt64();

        Assert.Equal((200, 1), Count(await host.PostAsync("sessions/sign-out", new { SessionID = id }, laptop.AccessToken)));
        Assert.Equal(400, (await host.GetAsync("me", phone.AccessToken)).Status);
        Assert.Equal(400, (await host.PostAsync("refresh", new { phone.RefreshToken })).Status);
        Assert.Equal(1, (await host.GetAsync("sessions", laptop.AccessToken)).Body.Get("Devices").GetArrayLength());

        // It has ended already, so there is nothing left to do; a value that is no session ID is refused.
        Assert.Equal((200, 0), Count(await host.PostAsync("sessions/sign-out", new { SessionID = id }, laptop.AccessToken)));
        Assert.Equal((400, "InvalidRequest"), (await host.PostAsync("sessions/sign-out", new { SessionID = 0 }, laptop.AccessToken)).Refusal);
    }

    [Fact]
    public async Task Another_account_s_device_stays_signed_in()
    {
        await using var host = await Flow.StartAsync(outbox);

        var mine = await host.RegisterAsync(outbox);
        var theirs = await host.RegisterAsync(outbox, phone: Flow.OtherPhone);

        var id = (await host.GetAsync("sessions", theirs.AccessToken)).Body.Get("Devices")[0].Get("ID").GetInt64();

        Assert.Equal((200, 0), Count(await host.PostAsync("sessions/sign-out", new { SessionID = id }, mine.AccessToken)));
        Assert.Equal(200, (await host.GetAsync("me", theirs.AccessToken)).Status);
    }

    [Fact]
    public async Task Signing_out_the_others_keeps_this_device_with_new_tokens()
    {
        await using var host = await Flow.StartAsync(outbox);

        var laptop = await host.RegisterAsync(outbox);
        var phone = (await host.SignInAsync()).Session;

        // Both of its tokens: an access token alone signs nobody out, and neither does the refresh token of another device.
        Assert.Equal((400, "SessionUnknown"), (await host.PostAsync("sessions/sign-out-others", new { laptop.RefreshToken })).Refusal);
        Assert.Equal((400, "SessionUnknown"), (await host.PostAsync("sessions/sign-out-others", new { phone.RefreshToken }, laptop.AccessToken)).Refusal);

        var answer = await host.PostAsync("sessions/sign-out-others", new { laptop.RefreshToken }, laptop.AccessToken);

        Assert.Equal((200, "session"), (answer.Status, answer.Kind));

        var refreshed = answer.Session.RefreshToken;

        Assert.NotEqual(laptop.RefreshToken, refreshed);
        Assert.Equal(200, (await host.PostAsync("refresh", new { RefreshToken = refreshed })).Status);
        Assert.Equal(400, (await host.PostAsync("refresh", new { phone.RefreshToken })).Status);

        // An access token, or a token of nobody's, does not do it.
        Assert.Equal(
            (400, "SessionUnknown"),
            (await host.PostAsync("sessions/sign-out-others", new { RefreshToken = laptop.AccessToken }, answer.Session.AccessToken)).Refusal);
    }

    [Fact]
    public async Task The_group_is_not_there_while_refresh_tokens_do_not_rotate()
    {
        await using var host = await Flow.StartAsync(outbox, o => o.Sessions.RotateRefreshTokens = false);

        var device = await host.RegisterAsync(outbox);

        Assert.Equal(404, (await host.GetAsync("sessions", device.AccessToken)).Status);
        Assert.Equal(404, (await host.PostAsync("sessions/sign-out", new { SessionID = 1 }, device.AccessToken)).Status);
        Assert.Equal(404, (await host.PostAsync("sessions/sign-out-others", new { device.RefreshToken })).Status);
    }

    [Fact]
    public async Task The_signed_in_endpoints_need_a_signed_in_device()
    {
        await using var host = await Flow.StartAsync(outbox);

        Assert.Equal(400, (await host.GetAsync("sessions")).Status);
        Assert.Equal(400, (await host.PostAsync("sessions/sign-out", new { SessionID = 1 })).Status);
    }

    [Fact]
    public async Task The_account_ID_is_encoded_as_the_host_encodes_it_and_the_session_is_a_number()
    {
        await using var host = await Flow.StartAsync(outbox, services: x =>
        {
            x.AddScoped<HashedRepository>();
            x.Configure<ShiftEntityOptions>(o => o.HashId.RegisterHashId(acceptUnencodedIds: false));
        });

        var device = await host.RegisterAsync(outbox);
        var signedIn = await host.SignInAsync();

        Assert.Equal(12, signedIn.Body.Get("Session").Get("UserData").Get("ID").GetString()!.Length);
        Assert.Equal(2, (await host.GetAsync("sessions", device.AccessToken)).Body.Get("Devices")[0].Get("ID").GetInt64());
        Assert.Equal((200, 1), Count(await host.PostAsync("sessions/sign-out", new { SessionID = 2 }, device.AccessToken)));
    }

    [Fact]
    public async Task The_steps_run_in_order_and_the_hosts_fields_are_in_the_list()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(
            outbox,
            endpoints: x => x.Replace<LoggedSessions>().Replace<LoggedSignOut>().Replace<LoggedSignOutOthers>(),
            services: x => x.AddSingleton(log));

        var device = await host.RegisterAsync(outbox);

        await host.SignInAsync();

        var list = (await host.GetAsync("sessions", device.AccessToken)).Body.Get("Devices");

        Assert.Equal(["check", "row", "row"], log);

        // A field the package does not answer, mapped from the session by its name; the package's own stay its own.
        Assert.True(list[0].Get("ExpiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.Equal((false, true), (list[0].Get("Current").GetBoolean(), list[1].Get("Current").GetBoolean()));

        log.Clear();

        await host.PostAsync("sessions/sign-out", new { SessionID = list[0].Get("ID").GetInt64() }, device.AccessToken);

        Assert.Equal(["check", "signed out"], log);

        log.Clear();

        // Once more: a success, and nothing was signed out for the host to act on.
        await host.PostAsync("sessions/sign-out", new { SessionID = list[0].Get("ID").GetInt64() }, device.AccessToken);

        Assert.Equal(["check"], log);

        log.Clear();

        await host.PostAsync("sessions/sign-out-others", new { device.RefreshToken }, device.AccessToken);

        Assert.Equal(["check", "signed out others"], log);
    }

    private static (int Status, int Count) Count(Answer answer) => (answer.Status, answer.Body.Get("Count").GetInt32());

    public sealed class HashedRow : ShiftEntityDTOBase
    {
        [JsonHashIdConverter("a salt of the host", 12)]
        public override string? ID { get; set; }
    }

    public sealed class HashedRepository(TestDb db) : ShiftRepository<TestDb, Customer, HashedRow, HashedRow>(db);

    public sealed record DeviceView : SessionView
    {
        public DateTimeOffset ExpiresAt { get; set; }
    }

    public sealed class LoggedSessions(List<string> log) : SessionsEndpoint<Customer, CustomerSession, DeviceView>
    {
        protected override Task CheckAsync(AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task<DeviceView> ToResponseAsync(CustomerSession session, AuthEndpointContext context)
        {
            log.Add("row");

            return base.ToResponseAsync(session, context);
        }
    }

    public sealed class LoggedSignOut(List<string> log) : SignOutSessionEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(SignOutDeviceRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnSignedOutAsync(SignOutDeviceRequest request, Customer account, AuthEndpointContext context)
        {
            log.Add("signed out");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedSignOutOthers(List<string> log) : SignOutOthersEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(SignOutOtherDevicesRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnSignedOutAsync(SignOutOtherDevicesRequest request, CustomerSession session, AuthEndpointContext context)
        {
            log.Add("signed out others");

            return Task.CompletedTask;
        }
    }
}
