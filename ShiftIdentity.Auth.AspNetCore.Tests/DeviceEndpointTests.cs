using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Data.Common;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Signing a device in with a code: the device that asks and polls, and the phone that approves it, with a password or as the
/// account it is signed in with. What the shared flow does with a row is in the level 2 tests.
/// </summary>
public sealed class DeviceEndpointTests
{
    private const string Page = "https://shop.example/device";

    private readonly Outbox outbox = new();
    private readonly TestClock clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_password_on_the_phone_signs_the_device_in_once_and_the_phone_not_at_all()
    {
        await using var host = await StartAsync();

        await host.RegisterAsync(outbox);

        var started = await host.PostAsync("device/authorize", new { ClientId = "tv" });
        var (deviceCode, userCode) = Codes(started);

        Assert.Equal((200, "deviceAuthorizationStarted"), (started.Status, started.Kind));
        Assert.Equal((Page, Page + "?code=" + userCode), (Text(started, "VerificationUri"), Text(started, "VerificationUriComplete")));
        Assert.Equal((600, 5), (started.Body.Get("ExpiresIn").GetInt32(), started.Body.Get("Interval").GetInt32()));

        Assert.Equal((400, 14, "authorization_pending", "DevicePending"), Poll(await PollAsync(host, deviceCode)));
        Assert.Equal((400, 15, "slow_down", "DeviceSlowDown"), Poll(await PollAsync(host, deviceCode)));

        var seen = await host.GetAsync("device/" + userCode.Replace("-", "").ToLowerInvariant());

        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", null, 1), View(seen));
        Assert.Equal((400, "InvalidCredentials"), (await ApproveAsync(host, userCode, "another long password")).Refusal);

        var approved = await ApproveAsync(host, userCode);

        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", "+964 750 123 4567", 2), View(approved));
        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", null, 2), View(await host.GetAsync("device/" + userCode)));
        Assert.Equal(1, await SessionsAsync(host));

        // An approved code is not held to the interval.
        var answer = await PollAsync(host, deviceCode);

        Assert.Equal((200, "session"), (answer.Status, answer.Kind));
        Assert.Equal(200, (await host.GetAsync("me", answer.Session.AccessToken)).Status);
        Assert.Equal(200, (await host.PostAsync("refresh", new { answer.Session.RefreshToken })).Status);
        Assert.Equal(2, await SessionsAsync(host));

        Assert.Equal((400, 2, "invalid_grant", "DeviceCodeUnknown"), Poll(await PollAsync(host, deviceCode)));
        Assert.Equal((400, "DeviceCodeUnknown"), (await host.GetAsync("device/" + userCode)).Refusal);
    }

    [Fact]
    public async Task A_signed_in_phone_approves_for_its_own_account_where_the_host_lets_it()
    {
        // Not mapped: only the route that looks a code up has the address, for a GET.
        await using (var without = await StartAsync())
            Assert.Equal(405, (await without.PostAsync("device/approve-signed-in", new { UserCode = "BBBB-BBBB" })).Status);

        await using var host = await StartAsync(o => o.DeviceSignIn.SignedInApproval = true);

        var phone = await host.RegisterAsync(outbox);
        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        Assert.Equal((400, "SessionUnknown"), (await ApproveSignedInAsync(host, userCode, null)).Refusal);

        var approved = await ApproveSignedInAsync(host, userCode, phone);

        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", "+964 750 123 4567", 2), View(approved));
        Assert.Equal((409, "DeviceCodeDecided"), (await ApproveSignedInAsync(host, userCode, phone)).Refusal);

        var signedIn = host.App.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(x => x.Metadata.GetMetadata<ShiftAuthEndpointMetadata>()?.Group == AuthEndpointGroups.Devices)
            .Where(x => x.Metadata.GetMetadata<SignedInEndpointMetadata>() is not null)
            .Select(x => x.Metadata.GetMetadata<ShiftAuthEndpointMetadata>()!.Name);

        Assert.Equal([AuthEndpoints.ApproveDeviceSignedIn], signedIn);

        var row = await RowAsync(host);
        var signedInAt = await host.WithAsync((TestDb db) => db.Set<CustomerSession>().AsNoTracking().Select(x => x.SignedInAt).SingleAsync(Ct));

        Assert.Equal((1L, signedInAt), (row.AccountID, row.AuthenticatedAt));
        Assert.Equal(200, (await PollAsync(host, deviceCode)).Status);

        // A phone that was signed out gives nothing away, though its access token has not expired.
        (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await host.PostAsync("logout", new { phone.RefreshToken });

        Assert.Equal((400, "SessionEnded"), (await ApproveSignedInAsync(host, userCode, phone)).Refusal);
        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", null, 1), View(await host.GetAsync("device/" + userCode)));
    }

    [Fact]
    public async Task Each_device_has_a_name_of_its_own_among_the_sessions_and_signs_no_other_one_out()
    {
        await using var host = await StartAsync();

        var phone = await host.RegisterAsync(outbox);

        for (var i = 0; i < 2; i++)
        {
            var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

            await ApproveAsync(host, userCode);

            Assert.Equal(200, (await PollAsync(host, deviceCode)).Status);
        }

        var names = (await host.GetAsync("sessions", phone.AccessToken)).Body.Get("Devices").EnumerateArray()
            .Select(x => x.TryGetProperty("DeviceID", out var id) ? id.GetString() : null)
            .OfType<string>()
            .Where(x => x.StartsWith("tv-"))
            .ToList();

        Assert.Equal(2, names.Distinct().Count());
        Assert.All(names, x => Assert.Matches("^tv-[0-9a-f]{8}$", x));
    }

    [Fact]
    public async Task With_an_authenticator_the_password_alone_approves_nothing_and_a_signed_in_phone_does()
    {
        await using var host = await StartAsync(o =>
        {
            o.DeviceSignIn.SignedInApproval = true;
            o.Mfa.Enabled = true;
            o.Mfa.AppName = "Example";
            o.Mfa.ActiveKeyId = "test";
            o.Mfa.Keys["test"] = Convert.ToBase64String(new byte[32]);
        });

        var (_, phone) = await host.EnableMfaAsync((await host.RegisterAsync(outbox)).AccessToken);
        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        var step = await ApproveAsync(host, userCode);

        Assert.Equal((200, AuthOperationStep.ExistingMfa, null), (step.Status, step.Step, step.Handle));
        Assert.Equal(AuthDeviceSignInState.Pending, (await RowAsync(host)).State);

        Assert.Equal(200, (await ApproveSignedInAsync(host, userCode, phone)).Status);
        Assert.Equal((200, "session"), (await PollAsync(host, deviceCode)) is var answer ? (answer.Status, answer.Kind) : default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_password_that_is_owed_comes_before_an_approval_and_before_the_session(bool signedIn)
    {
        await using var host = await StartAsync(o => o.DeviceSignIn.SignedInApproval = true);

        var phone = await host.RegisterAsync(outbox);
        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = signedIn ? await ApproveSignedInAsync(host, userCode, phone) : await ApproveAsync(host, userCode);

        Assert.Equal((200, AuthOperationStep.PasswordChange, null), (step.Status, step.Step, step.Handle));

        await host.ChangeAccountAsync(x => x.RequireChangePassword = false);
        await ApproveAsync(host, userCode);
        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        Assert.Equal((400, 3, "access_denied", "StepOutdated"), Poll(await PollAsync(host, deviceCode)));
        Assert.Equal(1, await SessionsAsync(host));
    }

    [Theory]
    [InlineData("blocked", 6, "SignInNotAllowed")]
    [InlineData("password", 3, "StepOutdated")]
    [InlineData("not allowed", 18, "DeviceSignInNotAllowed")]
    [InlineData("deleted row", 2, "DeviceCodeUnknown")]
    public async Task What_changed_since_the_approval_refuses_the_device(string change, int code, string reason)
    {
        await using var host = await StartAsync(o => o.DeviceSignIn.Allows = x => x.City != "Nowhere");

        var phone = await host.RegisterAsync(outbox);
        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await ApproveAsync(host, userCode);

        if (change == "password")
            Assert.Equal(200, (await host.ChangePasswordAsync(phone.AccessToken, Flow.Password, Flow.NewPassword)).Status);
        else if (change == "deleted row")
            await host.WithAsync((TestDb db) => db.Set<AuthDeviceSignIn>().ExecuteDeleteAsync(Ct));
        else
            await host.ChangeAccountAsync(x => (x.Blocked, x.City) = (change == "blocked", change == "not allowed" ? "Nowhere" : null));

        Assert.Equal((400, code, code == 2 ? "invalid_grant" : "access_denied", reason), Poll(await PollAsync(host, deviceCode)));

        // The code stays, so an account that is right again gets its device.
        if (change is "blocked" or "not allowed")
        {
            await host.ChangeAccountAsync(x => (x.Blocked, x.City) = (false, null));

            Assert.Equal(200, (await PollAsync(host, deviceCode)).Status);
        }
    }

    [Fact]
    public async Task Which_accounts_may_is_told_only_after_the_proof()
    {
        await using var host = await StartAsync(o => (o.DeviceSignIn.SignedInApproval, o.DeviceSignIn.Allows) = (true, _ => false));

        var phone = await host.RegisterAsync(outbox);
        var (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        Assert.Equal((400, "InvalidCredentials"), (await ApproveAsync(host, userCode, "another long password")).Refusal);
        Assert.Equal((400, "DeviceSignInNotAllowed"), (await ApproveAsync(host, userCode)).Refusal);
        Assert.Equal((400, "DeviceSignInNotAllowed"), (await ApproveSignedInAsync(host, userCode, phone)).Refusal);
        Assert.Equal(AuthDeviceSignInState.Pending, (await RowAsync(host)).State);
    }

    [Fact]
    public async Task A_denied_code_and_an_expired_one_say_so()
    {
        await using var host = await StartAsync();

        await host.RegisterAsync(outbox);

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        Assert.Equal((200, "deviceAuthorization", userCode, "The TV", null, 3), View(await host.PostAsync("device/deny", new { UserCode = userCode })));
        Assert.Equal((409, "DeviceCodeDecided"), (await ApproveAsync(host, userCode)).Refusal);
        Assert.Equal((400, 16, "access_denied", "DeviceDenied"), Poll(await PollAsync(host, deviceCode)));

        (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal((400, 17, "expired_token", "DeviceEnded"), Poll(await PollAsync(host, deviceCode)));

        (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal((400, "DeviceCodeExpired"), (await ApproveAsync(host, userCode)).Refusal);

        // It ended there, though nothing was approved.
        Assert.Equal((400, "DeviceCodeUnknown"), (await host.GetAsync("device/" + userCode)).Refusal);
    }

    [Fact]
    public async Task What_is_no_code_is_refused_and_the_poll_says_it_in_the_words_of_OAuth()
    {
        await using var host = await StartAsync();

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        Assert.Equal((400, "DeviceUnknown"), (await host.PostAsync("device/authorize", new { ClientId = "TV" })).Refusal);
        Assert.Equal((400, "InvalidRequest", "ClientId"), (await host.PostAsync("device/authorize", new { })).FieldRefusal);
        Assert.Equal((400, 0, "invalid_request", "InvalidRequest"), Poll(await PollAsync(host, "")));
        Assert.Equal((400, 2, "invalid_grant", "DeviceCodeUnknown"), Poll(await PollAsync(host, userCode)));
        Assert.Equal((400, 2, "invalid_grant", "DeviceCodeUnknown"), Poll(await PollAsync(host, deviceCode[..^1] + "?")));
        Assert.Equal((400, "DeviceCodeUnknown"), (await host.GetAsync("device/BBBB-BBBB")).Refusal);
        Assert.Equal((400, "DeviceCodeUnknown"), (await ApproveAsync(host, "BBBB-BBBB")).Refusal);

        // No other refusal has the field.
        Assert.False((await host.GetAsync("device/BBBB-BBBB")).Body.TryGetProperty("Error", out _));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("poll")]
    [InlineData("look")]
    [InlineData("guess")]
    public async Task Requests_of_one_address_are_limited(string what)
    {
        await using var host = await StartAsync(o =>
        {
            o.DeviceSignIn.StartsPerAddress = 3;
            o.DeviceSignIn.UnknownPollsPerAddress = 2;
            o.DeviceSignIn.LookupsPerAddress = what == "guess" ? 50 : 2;
            o.DeviceSignIn.UnknownCodesPerAddress = 2;
        });

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        for (var i = 0; i < 2; i++)
            Assert.NotEqual(5, (await RunAsync()) is { Kind: "refused" } early ? early.Body.Get("Code").GetInt32() : 0);

        var refused = await RunAsync();

        Assert.Equal((400, "TooManyAttempts"), refused.Refusal);
        Assert.Equal(what == "poll", refused.Body.TryGetProperty("Error", out var error) && error.GetString() == "slow_down");

        // The device's own code is limited by nothing but its interval.
        Assert.Equal("DevicePending", (await PollAsync(host, deviceCode)).Refusal.Reason);

        Task<Answer> RunAsync() => what switch
        {
            "start" => host.PostAsync("device/authorize", new { ClientId = "tv" }),
            "poll" => PollAsync(host, "unknown"),
            "look" => host.GetAsync("device/" + userCode),
            _ => host.PostAsync("device/deny", new { UserCode = "BBBB-BBBB" }),
        };
    }

    [Fact]
    public async Task The_steps_of_every_endpoint_run_in_order()
    {
        var log = new List<string>();

        await using var host = await StartAsync(
            o => o.DeviceSignIn.SignedInApproval = true,
            x => x.Replace<LoggedStart>().Replace<LoggedPoll>().Replace<LoggedDeny>().Replace<LoggedApprove>().Replace<LoggedApproveSignedIn>(),
            x => x.AddSingleton(log));

        var phone = await host.RegisterAsync(outbox);
        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await ApproveAsync(host, userCode, "another long password");

        Assert.Equal(["check start", "check"], Take(log));

        await ApproveAsync(host, userCode);
        await PollAsync(host, deviceCode);

        Assert.Equal(["check", "may approve", "approved", "may sign in", "signed in"], Take(log));

        (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await ApproveSignedInAsync(host, userCode, phone);

        Assert.Equal(["check start", "check signed in", "may approve signed in", "approved signed in"], Take(log));

        (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await host.PostAsync("device/deny", new { UserCode = userCode });
        await host.PostAsync("device/deny", new { UserCode = userCode });

        Assert.Equal(["check start", "denied"], Take(log));
    }

    [Fact]
    public async Task A_rule_of_the_host_refuses_the_approval_and_the_session()
    {
        await using var host = await StartAsync(endpoints: x => x.Replace<RefusedPoll>());

        await host.RegisterAsync(outbox);

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await ApproveAsync(host, userCode);

        Assert.Equal((400, 6, "access_denied", "SignInNotAllowed"), Poll(await PollAsync(host, deviceCode)));
        Assert.Equal(AuthDeviceSignInState.Approved, (await RowAsync(host)).State);

        await using var strict = await StartAsync(endpoints: x => x.Replace<RefusedApprove>());

        await strict.RegisterAsync(outbox);

        (_, userCode) = Codes(await strict.PostAsync("device/authorize", new { ClientId = "tv" }));

        Assert.Equal((400, "SignInNotAllowed"), (await ApproveAsync(strict, userCode)).Refusal);
        Assert.Equal(AuthDeviceSignInState.Pending, (await RowAsync(strict)).State);
    }

    [Fact]
    public async Task A_poll_that_another_change_overtakes_gives_no_session_and_can_come_again()
    {
        var log = new List<string>();

        await using var host = await StartAsync(endpoints: x => x.Replace<OvertakenPoll>(), services: x => x.AddSingleton(log));

        await host.RegisterAsync(outbox);

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        await ApproveAsync(host, userCode);

        Assert.Equal((503, 8, "temporarily_unavailable", "Unavailable"), Poll(await PollAsync(host, deviceCode)));
        Assert.Equal(1, await SessionsAsync(host));
        Assert.Equal(200, (await PollAsync(host, deviceCode)).Status);
        Assert.Equal(2, await SessionsAsync(host));
    }

    [Fact]
    public async Task Every_change_of_the_row_renews_its_version_so_the_later_of_two_fails_on_any_database()
    {
        await using var host = await StartAsync();

        await host.RegisterAsync(outbox);

        var (deviceCode, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));
        var versions = new List<string> { await VersionAsync() };

        await PollAsync(host, deviceCode);
        versions.Add(await VersionAsync());

        await ApproveAsync(host, userCode);
        versions.Add(await VersionAsync());

        await PollAsync(host, deviceCode);
        versions.Add(await VersionAsync());

        Assert.Equal(4, versions.Distinct().Count());

        async Task<string> VersionAsync() => Convert.ToHexString((await RowAsync(host)).RowVersion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_proof_that_ended_before_the_account_was_locked_approves_nothing(bool signedIn)
    {
        var between = new Between();

        await using var host = await StartAsync(
            o => o.DeviceSignIn.SignedInApproval = true,
            services: x => x.ConfigureDbContext<TestDb>(db => db.AddInterceptors(between)));

        var phone = await host.RegisterAsync(outbox);
        var (_, userCode) = Codes(await host.PostAsync("device/authorize", new { ClientId = "tv" }));

        // Signed out while the code is looked up, and signed out everywhere just after the password was right.
        between.Do = signedIn
            ? ("AuthThrottleBuckets", "UPDATE AuthSessions SET RevokedAt = 1")
            : ("AuthSecurityStates", "UPDATE AuthSecurityStates SET SecurityVersion = SecurityVersion + 1");

        var answer = signedIn ? await ApproveSignedInAsync(host, userCode, phone) : await ApproveAsync(host, userCode);

        Assert.Null(between.Do);
        Assert.Equal((409, "Conflict"), answer.Refusal);
        Assert.Equal(AuthDeviceSignInState.Pending, (await RowAsync(host)).State);
    }

    [Fact]
    public async Task The_store_refuses_a_taken_code_and_a_lost_update_and_cleans_up()
    {
        await using var host = await StartAsync();

        await host.PostAsync("device/authorize", new { ClientId = "tv" });

        var row = await RowAsync(host);

        await host.WithAsync(async (TestDb db) =>
        {
            var rows = new AuthDeviceSignIns(db);

            AuthDeviceSignIn New(byte[] digest) => new()
            {
                ID = Guid.NewGuid(),
                ClientID = "tv",
                State = AuthDeviceSignInState.Pending,
                UserCodeDigest = digest,
                CreatedAt = clock.Now,
                ExpiresAt = clock.Now.AddMinutes(10),
                Interval = 5,
            };

            Assert.False(await rows.AddAsync(New(row.UserCodeDigest!), Ct));
            Assert.True(await rows.AddAsync(New(new byte[32]), Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => rows.LockAsync(row.ID, Ct));

            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => rows.ChangeAsync(
                row.ID,
                locked =>
                {
                    db.Database.ExecuteSql($"UPDATE AuthDeviceSignIns SET RowVersion = {new byte[8]} WHERE ID = {row.ID}");

                    return locked!.Interval = 10;
                },
                Ct));

            Assert.Equal(5, (await rows.ReadAsync(row.ID, Ct))!.Interval);

            Assert.Equal(0, await AuthDeviceSignIns.DeleteExpiredAsync(db, clock.Now.AddMinutes(5), Ct));
            Assert.Equal(1, await AuthDeviceSignIns.DeleteExpiredAsync(db, clock.Now.AddMinutes(11), Ct, batchSize: 1));

            return await AuthDeviceSignIns.DeleteExpiredAsync(db, clock.Now.AddMinutes(11), Ct);
        });
    }

    [Fact]
    public async Task It_is_off_with_its_table_unless_the_host_turns_it_on()
    {
        await using var host = await TestHost.StartAsync();

        foreach (var route in new[] { "device/authorize", "device/token", "device/approve", "device/approve-signed-in", "device/deny" })
            Assert.Equal(404, (await host.PostAsync(route, new { ClientId = "tv" })).Status);

        Assert.False(await host.WithAsync((TestDb db) => Task.FromResult(db.Model.FindEntityType(typeof(AuthDeviceSignIn)) is not null)));
    }

    [Theory]
    [InlineData("clients", "DeviceSignIn is on but has no Clients")]
    [InlineData("client id", "has the client ID 'a tv'")]
    [InlineData("client name", "has no name for the client 'tv'")]
    [InlineData("page", "needs a VerificationUri")]
    [InlineData("page query", "needs a VerificationUri")]
    [InlineData("lifetime", "needs a CodeLifetime")]
    [InlineData("interval", "needs a PollingInterval")]
    [InlineData("nobody", "nobody could approve a device")]
    public async Task A_missing_setting_stops_the_mapping(string missing, string message)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(o =>
        {
            var devices = o.DeviceSignIn;

            switch (missing)
            {
                case "clients": devices.Clients.Clear(); break;
                case "client id": devices.Clients["a tv"] = "TV"; break;
                case "client name": devices.Clients["tv"] = " "; break;
                case "page": devices.VerificationUri = "/device"; break;
                case "page query": devices.VerificationUri = Page + "?x=1"; break;
                case "lifetime": devices.CodeLifetime = TimeSpan.FromHours(1); break;
                case "interval": devices.PollingInterval = 0; break;
                case "nobody": o.Password.Enabled = false; break;
            }
        }));

        Assert.Contains(message, error.Message);
    }

    private async Task<TestHost> StartAsync(
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<IServiceCollection>? services = null)
    {
        var host = await Flow.StartAsync(
            outbox,
            o =>
            {
                o.DeviceSignIn.Enabled = true;
                o.DeviceSignIn.Clients["tv"] = "The TV";
                o.DeviceSignIn.VerificationUri = Page;

                options?.Invoke(o);
            },
            endpoints,
            services);

        host.App.Services.GetRequiredService<AuthOperations>().Clock = clock;

        return host;
    }

    private static (string DeviceCode, string UserCode) Codes(Answer started) => (Text(started, "DeviceCode")!, Text(started, "UserCode")!);

    private static string? Text(Answer answer, string name) => answer.Body.Get(name).GetString();

    private static (int, int, string?, string?) Poll(Answer answer) =>
        (answer.Status, answer.Body.Get("Code").GetInt32(), Text(answer, "Error"), Text(answer, "Reason"));

    private static (int, string?, string?, string?, string?, int) View(Answer answer) =>
        (answer.Status, answer.Kind, Text(answer, "UserCode"), Text(answer, "ClientDisplayName"), Text(answer, "AccountName"), answer.Body.Get("State").GetInt32());

    private static Task<Answer> PollAsync(TestHost host, string deviceCode) => host.PostAsync("device/token", new { DeviceCode = deviceCode });

    private static Task<Answer> ApproveAsync(TestHost host, string userCode, string password = Flow.Password) =>
        host.PostAsync("device/approve", new { UserCode = userCode, Username = Flow.Phone, Password = password });

    private static Task<Answer> ApproveSignedInAsync(TestHost host, string userCode, Tokens? phone) =>
        host.PostAsync("device/approve-signed-in", new { UserCode = userCode }, phone?.AccessToken);

    private static Task<int> SessionsAsync(TestHost host) => host.WithAsync((TestDb db) => db.Set<CustomerSession>().CountAsync(Ct));

    private static Task<AuthDeviceSignIn> RowAsync(TestHost host) =>
        host.WithAsync((TestDb db) => db.Set<AuthDeviceSignIn>().AsNoTracking().SingleAsync(Ct));

    private static string[] Take(List<string> log)
    {
        var taken = log.ToArray();

        log.Clear();

        return taken;
    }

    private static Task Log(List<string> log, string step)
    {
        log.Add(step);

        return Task.CompletedTask;
    }

    /// <summary>Runs a statement once, after the next commit that wrote to a table, as another request would.</summary>
    private sealed class Between : DbTransactionInterceptor
    {
        private bool written;

        public (string Table, string Sql)? Do { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            written = Do is { Table: var table } && eventData.Context!.ChangeTracker.Entries().Any(x => x.Metadata.GetTableName() == table);

            return ValueTask.FromResult(result);
        }

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (!written || Do is not { Sql: var sql })
                return;

            (written, Do) = (false, null);

            await using var command = eventData.Context!.Database.GetDbConnection().CreateCommand();

            command.CommandText = sql;

            Assert.True(await command.ExecuteNonQueryAsync(cancellationToken) > 0);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan time) => Now += time;
    }

    public sealed class LoggedStart(List<string> log) : StartDeviceEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(StartDeviceAuthorizationRequest request, AuthEndpointContext context) => Log(log, "check start");
    }

    public sealed class LoggedPoll(List<string> log) : PollDeviceEndpoint<Customer, CustomerSession>
    {
        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await Log(log, "may sign in");

            return true;
        }

        protected override Task OnSignedInAsync(DeviceTokenRequest request, Customer account, CustomerSession session, AuthEndpointContext context) =>
            Log(log, "signed in");
    }

    public sealed class LoggedDeny(List<string> log) : DenyDeviceEndpoint<Customer, CustomerSession>
    {
        protected override Task OnDeniedAsync(DeviceUserCodeRequest request, AuthEndpointContext context) => Log(log, "denied");
    }

    public sealed class LoggedApprove(List<string> log) : ApproveDeviceEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(ApproveDeviceRequest request, AuthEndpointContext context) => Log(log, "check");

        protected override async Task<bool> CanApproveAsync(Customer account, AuthEndpointContext context)
        {
            await Log(log, "may approve");

            return true;
        }

        protected override Task OnApprovedAsync(ApproveDeviceRequest request, Customer account, AuthEndpointContext context) => Log(log, "approved");
    }

    public sealed class LoggedApproveSignedIn(List<string> log) : ApproveDeviceSignedInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(DeviceUserCodeRequest request, AuthEndpointContext context) => Log(log, "check signed in");

        protected override async Task<bool> CanApproveAsync(Customer account, AuthEndpointContext context)
        {
            await Log(log, "may approve signed in");

            return true;
        }

        protected override Task OnApprovedAsync(DeviceUserCodeRequest request, Customer account, AuthEndpointContext context) =>
            Log(log, "approved signed in");
    }

    // The first time, the row changes between its lock and its save, as another instance would change it.
    public sealed class OvertakenPoll(TestDb db, List<string> log) : PollDeviceEndpoint<Customer, CustomerSession>
    {
        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            if (log.Count == 0)
                await db.Database.ExecuteSqlAsync($"UPDATE AuthDeviceSignIns SET RowVersion = {new byte[8]}", Ct);

            await Log(log, "asked");

            return true;
        }
    }

    public sealed class RefusedPoll : PollDeviceEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }

    public sealed class RefusedApprove : ApproveDeviceEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanApproveAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }
}
