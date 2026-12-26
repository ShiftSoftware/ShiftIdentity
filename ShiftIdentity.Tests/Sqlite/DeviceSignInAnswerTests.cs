using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact answers of device sign-in: the screen that asks for codes and polls, and the phone that looks a code up, approves
/// or denies it. Races and the clean-up are in the SQL Server tests, and the password of an approval in
/// <see cref="DeviceApprovalTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed class DeviceSignInAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string Screen = "service-screen";
    private const string Page = "https://identity.invalid/Identity/device";

    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_screen_gets_a_session_of_the_account_that_approves_it_once(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = await StartHostAsync();

        var user = await SignInAsync(host);
        var started = await SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen));
        var (deviceCode, userCode) = (Field(started, "deviceCode"), Field(started, "userCode"));

        Assert.Matches("^[BCDFGHJKLMNPQRSTVWXZ]{4}-[BCDFGHJKLMNPQRSTVWXZ]{4}$", userCode);
        Assert.Matches("^[0-9a-f]{32}\\.[A-Za-z0-9_-]{43}$", deviceCode);
        Assert.Equal(
            $$"""200 {"kind":"deviceAuthorizationStarted","deviceCode":"{{deviceCode}}","userCode":"{{userCode}}","verificationUri":"{{Page}}","verificationUriComplete":"{{Page}}?code={{userCode}}","expiresIn":600,"interval":5}""",
            started);

        Assert.Equal(Refused(14, "authorization_pending"), await PollAsync(host, deviceCode));

        // Too early, which makes the interval longer.
        Assert.Equal(Refused(15, "slow_down"), await PollAsync(host, deviceCode));

        Clock.Advance(TimeSpan.FromSeconds(9));

        Assert.Equal(Refused(15, "slow_down"), await PollAsync(host, deviceCode));

        Clock.Advance(TimeSpan.FromSeconds(15));

        Assert.Equal(Refused(14, "authorization_pending"), await PollAsync(host, deviceCode));

        // However the person types it.
        Assert.Equal(View(userCode, 1), await SendAsync(host, "device/" + userCode.ToLowerInvariant().Replace("-", "%20"), null));
        Assert.Equal(InvalidProof, await ApproveAsync(host, userCode, "not the password"));
        Assert.Equal(View(userCode, 2, user.UserData.FullName), await ApproveAsync(host, userCode));
        Assert.Equal(View(userCode, 2), await SendAsync(host, "device/" + userCode, null));
        Assert.Equal(Stale, await ApproveAsync(host, userCode));
        Assert.Equal(Stale, await DenyAsync(host, userCode));

        // An approved code is not held to the interval.
        AssertSession(user, await PollAsync(host, deviceCode));

        Assert.Equal(Refused(2, "invalid_grant"), await PollAsync(host, deviceCode));
        Assert.Equal(InvalidGrant, await SendAsync(host, "device/" + userCode, null));

        await using var db = fixture.CreateContext();

        var id = (await db.Set<DeviceAuthorization>().SingleAsync(Ct)).ID;

        Assert.Equal(
            ["DeviceApproved", "DeviceSessionIssued", "InvalidPassword"],
            await db.Set<AuthenticationAuditEvent>().Where(x => x.OperationID == id).Select(x => x.Outcome).OrderBy(x => x).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_code_works_only_on_the_host_it_was_made_for()
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        using var other = new IdentityHttpHost(fixture, new("test-client", "another-api"));

        Assert.Equal(ClientDenied, await SendAsync(other, "device/" + userCode, null));
        Assert.Equal(ClientDenied, await DenyAsync(other, userCode));
        Assert.Equal(ClientDenied, await ApproveAsync(other, userCode));

        await ApproveAsync(host, userCode);

        Assert.Equal(Refused(7, "access_denied"), await PollAsync(other, deviceCode));
        Assert.StartsWith("""200 {"kind":"session",""", await PollAsync(host, deviceCode));
    }

    [Fact]
    public async Task A_denied_code_answers_so_until_it_expires()
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        Assert.Equal(View(userCode, 3), await DenyAsync(host, userCode));
        Assert.Equal(View(userCode, 3), await SendAsync(host, "device/" + userCode, null));
        Assert.Equal(Stale, await DenyAsync(host, userCode));
        Assert.Equal(Stale, await ApproveAsync(host, userCode));
        Assert.Equal(Refused(16, "access_denied"), await PollAsync(host, deviceCode));
        Assert.Equal(Refused(16, "access_denied"), await PollAsync(host, deviceCode));

        Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(Refused(16, "access_denied"), await PollAsync(host, deviceCode));
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("look")]
    [InlineData("deny")]
    [InlineData("approve")]
    [InlineData("poll, approved")]
    [InlineData("look, approved")]
    public async Task An_expired_code_says_so_once(string scenario)
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        if (scenario.Contains("approved"))
            await ApproveAsync(host, userCode);

        Clock.Advance(TimeSpan.FromMinutes(10));

        var (expected, answer) = scenario.Split(',')[0] switch
        {
            "poll" => (Refused(17, "expired_token"), await PollAsync(host, deviceCode)),
            "look" => (View(userCode, 5), await SendAsync(host, "device/" + userCode, null)),
            "deny" => (Expired, await DenyAsync(host, userCode)),
            _ => (Expired, await ApproveAsync(host, userCode)),
        };

        Assert.Equal(expected, answer);
        Assert.Equal(Refused(2, "invalid_grant"), await PollAsync(host, deviceCode));
        Assert.Equal(InvalidGrant, await SendAsync(host, "device/" + userCode, null));

        await using var db = fixture.CreateContext();

        var row = await db.Set<DeviceAuthorization>().SingleAsync(Ct);

        Assert.Equal((DeviceAuthorizationState.Expired, null, null), (row.State, row.DeviceCodeDigest, row.UserCodeDigest));
    }

    [Theory]
    [InlineData("blocked", 6)]
    [InlineData("version", 3)]
    [InlineData("factor", 3)]
    [InlineData("password", 3)]
    [InlineData("not allowed", 18)]
    [InlineData("client", 7)]
    [InlineData("tenant", 16)]
    public async Task What_changed_since_the_approval_refuses_the_screen(string change, int code)
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        await ApproveAsync(host, userCode);

        await UpdateUserAsync(x =>
        {
            x.IsActive = change != "blocked";
            x.AllowDeviceSignIn = change != "not allowed";
            x.RequireChangePassword = change == "password";
        });

        await UpdateStateAsync(x =>
        {
            x.SecurityVersion += change == "version" ? 1 : 0;
            x.FactorGeneration += change == "factor" ? 1 : 0;
        });

        if (change == "tenant")
        {
            await UpdateUserAsync(x => x.Email = "person@held.example.invalid");

            fixture.TrustedTenants = IdentityAuthorityRegistration.CreateTrustedTenants(
                new MicrosoftSignInSettings
                {
                    Enabled = true,
                    ClientId = "66666666-7777-8888-9999-000000000000",
                    ClientSecret = "test",
                    TrustedTenants = [new() { TenantId = "11111111-2222-3333-4444-555555555555", Domains = ["held.example.invalid"] }],
                },
                (name, rule) => new InvalidOperationException(name + rule));
        }

        if (change == "client")
            fixture.Device = new(new Dictionary<string, string> { ["another"] = "Another" }, Page);

        using var later = new IdentityHttpHost(fixture);

        Assert.Equal(Refused(code, "access_denied"), await PollAsync(later, deviceCode));

        // The code stays, so an account that is right again gets its screen.
        if (change is "blocked" or "not allowed" or "client")
        {
            fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, Page);

            await UpdateUserAsync(x => (x.IsActive, x.AllowDeviceSignIn) = (true, true));

            using var again = new IdentityHttpHost(fixture);

            Assert.StartsWith("""200 {"kind":"session",""", await PollAsync(again, deviceCode));
        }
    }

    [Fact]
    public async Task An_account_that_may_not_approve_is_told_after_the_password()
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        await UpdateUserAsync(x => x.AllowDeviceSignIn = false);

        Assert.Equal(InvalidProof, await ApproveAsync(host, userCode, "not the password"));
        Assert.Equal("""400 {"kind":"refused","code":18,"passwordFailure":null}""", await ApproveAsync(host, userCode));

        await UpdateUserAsync(x => (x.AllowDeviceSignIn, x.RequireChangePassword) = (true, true));

        Assert.Equal(Step(1, "09:05:00"), await ApproveAsync(host, userCode));
        Assert.Equal(Refused(14, "authorization_pending"), await PollAsync(host, deviceCode));
    }

    [Fact]
    public async Task What_is_no_code_is_refused()
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        foreach (var client in new[] { null, "", " ", new string('x', 65) })
            Assert.Equal(InvalidRequest, await SendAsync(host, "device/authorize", null, new { ClientId = client }));

        Assert.Equal(ClientDenied, await SendAsync(host, "device/authorize", null, new { ClientId = "unknown" }));
        Assert.Equal(ClientDenied, await SendAsync(host, "device/authorize", null, new { ClientId = "SERVICE-SCREEN" }));

        foreach (var code in new[] { null, "", new string('x', 257) })
            Assert.Equal(Refused(0, "invalid_request"), await SendAsync(host, "device/token", null, new { DeviceCode = code }));

        // The code on the screen never polls, and neither does another secret for the same row.
        foreach (var code in new[] { "nonsense", userCode, deviceCode[..33] + new string('A', 43), Guid.NewGuid().ToString("N") + deviceCode[32..] })
            Assert.Equal(Refused(2, "invalid_grant"), await PollAsync(host, code));

        foreach (var code in new[] { null, "", new string('x', 65) })
        {
            Assert.Equal(InvalidRequest, await SendAsync(host, "device/deny", null, new { UserCode = code }));
            Assert.Equal(InvalidRequest, await SendAsync(host, "device/approve", null, new { UserCode = code, fixture.Username, fixture.Password }));
        }

        Assert.Equal(InvalidRequest, await SendAsync(host, "device/approve", null, new { UserCode = userCode, Username = "  ", fixture.Password }));
        Assert.Equal(InvalidRequest, await SendAsync(host, "device/approve", null, new { UserCode = userCode, fixture.Username, Password = "" }));

        // The spaces around a username do not count, for its length either.
        Assert.StartsWith("200 ", await SendAsync(host, "device/approve", null,
            new { UserCode = userCode, Username = new string(' ', 200) + fixture.Username + new string(' ', 200), fixture.Password }));

        Assert.Equal(InvalidGrant, await SendAsync(host, "device/BBBB-BBBB", null));
        Assert.Equal(InvalidGrant, await SendAsync(host, "device/not-a-code", null));
        Assert.Equal(InvalidGrant, await DenyAsync(host, "BBBB-BBBB"));
        Assert.Equal(InvalidGrant, await ApproveAsync(host, "BBBB-BBBB"));

        foreach (var route in new[] { "device/authorize", "device/token", "device/approve", "device/deny" })
        {
            Assert.Equal("400 [no-store]  ", await RawAsync(host, route, null, "null"));
            Assert.Equal("400 [no-store]  ", await RawAsync(host, route, null, ""));
            Assert.Equal("400 []  ", await RawAsync(host, route, null, "{"));
            Assert.Equal("415 []  ", await RawAsync(host, route, null, "{}", "text/plain"));
        }
    }

    [Fact]
    public async Task A_host_without_device_clients_refuses_everything()
    {
        using var host = new IdentityHttpHost(fixture);

        Assert.Equal(ClientDenied, await SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen)));
        Assert.Equal(Refused(2, "invalid_grant"), await PollAsync(host, "nonsense"));
        Assert.Equal(ClientDenied, await SendAsync(host, "device/BBBB-BBBB", null));
        Assert.Equal(ClientDenied, await DenyAsync(host, "BBBB-BBBB"));
        Assert.Equal(ClientDenied, await ApproveAsync(host, "BBBB-BBBB"));
    }

    [Theory]
    [InlineData("authorize", 60)]
    [InlineData("poll", 30)]
    [InlineData("unknown", 10)]
    [InlineData("look", 60)]
    public async Task Requests_of_one_address_are_limited(string what, int limit)
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        for (var i = what == "authorize" ? 1 : 0; i < limit; i++)
            Assert.DoesNotContain("\"code\":5", await RunAsync());

        Assert.Equal(what == "poll" ? Refused(5, "slow_down") : AttemptsExhausted, await RunAsync());

        // A screen with its own code goes on, and the phone too but where its own requests were counted.
        Assert.Equal(Refused(14, "authorization_pending"), await PollAsync(host, deviceCode));
        Assert.Equal(what is "unknown" or "look" ? AttemptsExhausted : View(userCode, 1), await SendAsync(host, "device/" + userCode, null));

        Clock.Advance(TimeSpan.FromMinutes(15));

        Assert.DoesNotContain("\"code\":5", await RunAsync());

        Task<string> RunAsync() => what switch
        {
            "authorize" => SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen)),
            "poll" => PollAsync(host, "nonsense"),
            "unknown" => DenyAsync(host, "BBBB-BBBB"),
            _ => SendAsync(host, "device/" + userCode, null),
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_database_that_fails_is_unavailable_and_the_screen_polls_again(bool conflict)
    {
        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, Page);

        await fixture.AllowDeviceSignInAsync();

        var fault = new CommitFault(conflict);

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        var (deviceCode, userCode) = await AuthorizeAsync(host);

        await SendAsync(host, "device/" + userCode, null);

        fault.On = true;

        // The count of the address is saved first.
        if (conflict)
        {
            Assert.Equal(Unavailable, await SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen)));
            Assert.Equal(Unavailable, await SendAsync(host, "device/" + userCode, null));
        }

        Assert.Equal("""503 {"kind":"refused","code":8,"passwordFailure":null,"error":"temporarily_unavailable"}""", await PollAsync(host, deviceCode));

        fault.On = false;

        await ApproveAsync(host, userCode);

        fault.On = true;

        Assert.Equal("""503 {"kind":"refused","code":8,"passwordFailure":null,"error":"temporarily_unavailable"}""", await PollAsync(host, deviceCode));

        fault.On = false;

        Assert.StartsWith("""200 {"kind":"session",""", await PollAsync(host, deviceCode));
    }

    [Fact]
    public async Task A_rule_of_the_endpoint_is_asked_after_the_password_and_before_the_session()
    {
        using var host = await StartHostAsync();

        var (deviceCode, userCode) = await AuthorizeAsync(host);
        var registrations = new ServiceCollection();

        IdentityHttpHost.AddAdmissionServices(registrations, fixture, new("test-client", "test-api"), null, runStartupMigration: false);

        await using var provider = registrations.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var services = scope.ServiceProvider.GetRequiredService<IdentityAdmissionServices>();
        var asked = 0;

        Assert.Equal(AuthenticationFailure.InvalidProof, CodeOf(await ApproveAsync("not the password", may: true)));
        Assert.Equal(0, asked);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, CodeOf(await ApproveAsync(fixture.Password, may: false)));
        Assert.IsType<AuthService.DeviceApproved>(await ApproveAsync(fixture.Password, may: true));
        Assert.Equal(AuthenticationFailure.AccountUnavailable, CodeOf(await PollAsync(may: false)));
        Assert.IsType<SessionIssued>(await PollAsync(may: true));
        Assert.Equal(4, asked);

        Task<AuthOutcome> ApproveAsync(string password, bool may) => AuthService.ApproveDeviceAuthorizationAsync(
            services, userCode, fixture.Username, password, "192.0.2.1", _ => Answer(may), Ct);

        Task<AuthOutcome> PollAsync(bool may) => AuthService.PollDeviceAuthorizationAsync(services, deviceCode, "192.0.2.1", _ => Answer(may), Ct);

        Task<bool> Answer(bool may)
        {
            asked++;

            return Task.FromResult(may);
        }

        static AuthenticationFailure CodeOf(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;
    }

    private async Task<IdentityHttpHost> StartHostAsync()
    {
        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, Page);

        await fixture.AllowDeviceSignInAsync();

        return new(fixture);
    }

    private static async Task<(string DeviceCode, string UserCode)> AuthorizeAsync(IdentityHttpHost host)
    {
        var started = await SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen));

        return (Field(started, "deviceCode"), Field(started, "userCode"));
    }

    private static string Field(string answer, string name) => answer.Split($"\"{name}\":\"")[1].Split('"')[0];

    private static string Refused(int code, string error) =>
        $$"""400 {"kind":"refused","code":{{code}},"passwordFailure":null,"error":"{{error}}"}""";

    private static string View(string userCode, int state, string? account = null) =>
        $$"""200 {"kind":"deviceAuthorization","userCode":"{{userCode}}","clientDisplayName":"Service Screen","accountName":{{(account is null ? "null" : $"\"{account}\"")}},"state":{{state}},"createdAt":"2026-01-05T09:00:00+00:00","expiresAt":"2026-01-05T09:10:00+00:00"}""";

    private static Task<string> PollAsync(IdentityHttpHost host, string deviceCode) =>
        SendAsync(host, "device/token", null, new DeviceTokenRequest(deviceCode));

    private Task<string> ApproveAsync(IdentityHttpHost host, string userCode, string? password = null) =>
        SendAsync(host, "device/approve", null, new ApproveDeviceRequest(userCode, fixture.Username, password ?? fixture.Password));

    private static Task<string> DenyAsync(IdentityHttpHost host, string userCode) =>
        SendAsync(host, "device/deny", null, new DeviceUserCodeRequest(userCode));
}
