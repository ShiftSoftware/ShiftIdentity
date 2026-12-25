using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact status code and body of logging out, the device list and the device sign-outs, field by field: a client of
/// another version reads them. What they do is in <see cref="LogOutTests"/> and <see cref="DeviceSignOutTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed partial class DeviceAnswerTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string Chrome =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string NoDevice = """200 {"kind":"devicesSignedOut","count":0}""";
    private const string OneDevice = """200 {"kind":"devicesSignedOut","count":1}""";
    private const string InvalidRequest = """400 {"kind":"refused","code":0,"passwordFailure":null}""";
    private const string InvalidGrant = """400 {"kind":"refused","code":2,"passwordFailure":null}""";
    private const string Stale = """409 {"kind":"refused","code":3,"passwordFailure":null}""";
    private const string AccountUnavailable = """400 {"kind":"refused","code":6,"passwordFailure":null}""";
    private const string Unavailable = """503 {"kind":"refused","code":8,"passwordFailure":null}""";
    private const string SignInAgain = """403 {"kind":"refused","code":11,"passwordFailure":null}""";

    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_list_says_the_app_the_provider_and_the_browser_of_each_device()
    {
        using var host = new IdentityHttpHost(fixture);

        await SignInAsync(host);
        await SignInAsync(host, Chrome);

        clock.Advance(TimeSpan.FromMinutes(1));

        var asking = await SignInAsync(host);

        await using var db = fixture.CreateContext();

        var app = await db.Apps.IgnoreQueryFilters().Where(x => x.AppId == "test-client").Select(x => x.DisplayName).SingleAsync(Ct);
        var sessions = await db.Set<UserSession>().Where(x => x.AccountID == fixture.UserID).OrderBy(x => x.ID).ToListAsync(Ct);

        // One came with Google, and one from a client that is no app here.
        (sessions[0].Provider, sessions[0].ClientID) = (SignInProvider.Google, "gone-client");

        await db.SaveChangesAsync(Ct);

        const string first = "2026-01-05T09:00:00+00:00";
        const string last = "2026-01-05T09:01:00+00:00";

        string[] devices =
        [
            Device(sessions[2].ID, app, "null", "null", "null", last, "true"),
            Device(sessions[1].ID, app, "null", "\"Chrome 131\"", "\"Windows\"", first, "false"),
            Device(sessions[0].ID, "gone-client", "2", "null", "null", first, "false"),
        ];

        var answer = await SendAsync(host, "sessions", asking.Token);

        Assert.StartsWith("""200 {"kind":"signedInDevices","devices":[{""", answer);
        Assert.Contains(devices[0], answer);
        Assert.Contains(devices[1], answer);
        Assert.Contains(devices[2], answer);
        Assert.Equal("""200 {"kind":"signedInDevices","devices":[]}""".Length + devices.Sum(x => x.Length) + 2, answer.Length);

        static string Device(long id, string name, string provider, string browser, string system, string at, string current) =>
            $$"""{"id":{{id}},"app":"{{name}}","provider":{{provider}},"browser":{{browser}},"operatingSystem":{{system}},"signedInAt":"{{at}}","lastSeenAt":"{{at}}","current":{{current}}}""";
    }

    [Fact]
    public async Task Signing_out_says_how_many_and_the_others_give_this_device_a_new_session()
    {
        using var host = new IdentityHttpHost(fixture);

        await SignInAsync(host);

        var asking = await SignInAsync(host);
        var device = await SessionIDAsync();

        Assert.Equal(OneDevice, await SendAsync(host, "sessions/sign-out", asking.Token, new SignOutDeviceRequest(device)));
        Assert.Equal(NoDevice, await SendAsync(host, "sessions/sign-out", asking.Token, new SignOutDeviceRequest(device)));

        var others = await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(asking.RefreshToken));

        var user = $$"""{"id":"{{asking.UserData.ID}}","username":"{{fixture.Username}}","fullName":"{{asking.UserData.FullName}}","emails":null""";

        Assert.Equal(
            """200 {"kind":"session","session":{"token":"…","tokenLifeTimeInSeconds":900,"refreshToken":"…","refreshTokenLifeTimeInSeconds":2592000""" +
            $$""","flow":0,"userData":{{user}}""" +
            ""","phones":null,"userSignature":null,"companyType":0}}}""",
            Tokens().Replace(others, "oken\":\"…\""));

        Assert.Equal(OneDevice, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));
        Assert.Equal(NoDevice, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));
    }

    [Theory]
    [InlineData("inactive", AccountUnavailable, OneDevice)]
    [InlineData("version", Stale, OneDevice)]
    public async Task A_user_who_changed_reads_and_signs_out_no_device_but_logs_out(string change, string expected, string logout)
    {
        using var host = new IdentityHttpHost(fixture);

        var asking = await SignInAsync(host);

        await using (var db = fixture.CreateContext())
        {
            (await db.Users.SingleAsync(x => x.ID == fixture.UserID, Ct)).IsActive = change != "inactive";

            if (change == "version")
                (await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct)).SecurityVersion++;

            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(expected, await SendAsync(host, "sessions", asking.Token));
        Assert.Equal(expected, await SendAsync(host, "sessions/sign-out", asking.Token, new SignOutDeviceRequest(1)));
        Assert.Equal(expected, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(asking.RefreshToken)));
        Assert.Equal(logout, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));
    }

    [Fact]
    public async Task What_is_no_request_or_no_token_is_refused()
    {
        using var host = new IdentityHttpHost(fixture);

        var asking = await SignInAsync(host);
        var tooLong = new string('x', 16385);

        // The request comes before the token.
        Assert.Equal(InvalidRequest, await SendAsync(host, "sessions/sign-out", null, new SignOutDeviceRequest(0)));
        Assert.Equal(InvalidRequest, await SendAsync(host, "sessions/sign-out-others", null, new SignOutOtherDevicesRequest("")));
        Assert.Equal(InvalidRequest, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(tooLong)));
        Assert.Equal(InvalidRequest, await SendAsync(host, "logout", null, new LogOutRequest(tooLong)));

        foreach (var token in new[] { null, "nonsense", asking.RefreshToken })
        {
            Assert.Equal(InvalidGrant, await SendAsync(host, "sessions", token));
            Assert.Equal(InvalidGrant, await SendAsync(host, "sessions/sign-out", token, new SignOutDeviceRequest(1)));
            Assert.Equal(InvalidGrant, await SendAsync(host, "sessions/sign-out-others", token, new SignOutOtherDevicesRequest(asking.RefreshToken)));
        }

        Assert.Equal(InvalidGrant, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest("nonsense")));
        Assert.Equal(NoDevice, await SendAsync(host, "logout", null, new LogOutRequest("nonsense")));

        await using (var db = fixture.CreateContext())
            await db.Users.Where(x => x.ID == fixture.UserID).ExecuteUpdateAsync(x => x.SetProperty(u => u.RequireChangePassword, true), Ct);

        Assert.Equal(SignInAgain, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(asking.RefreshToken)));

        clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(InvalidGrant, await SendAsync(host, "sessions", asking.Token));
    }

    [Theory]
    [InlineData(false, Unavailable)]
    [InlineData(true, Stale)]
    public async Task A_database_that_fails_is_unavailable_and_a_change_at_the_same_time_is_stale(bool conflict, string expected)
    {
        var fault = new CommitFault(conflict);

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        var asking = await SignInAsync(host);
        var device = await SessionIDAsync();

        fault.On = true;

        Assert.Equal(expected, await SendAsync(host, "sessions", asking.Token));
        Assert.Equal(expected, await SendAsync(host, "sessions/sign-out", asking.Token, new SignOutDeviceRequest(device)));
        Assert.Equal(expected, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(asking.RefreshToken)));
        Assert.Equal(expected, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));

        fault.On = false;

        Assert.Equal(OneDevice, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));
    }

    // Only the tests map these routes with rotation off: a real host leaves them out.
    [Fact]
    public async Task With_rotation_off_there_is_no_device()
    {
        fixture.RotateRefreshTokens(false);

        using var host = new IdentityHttpHost(fixture);

        var asking = await SignInAsync(host);

        Assert.Equal("""200 {"kind":"signedInDevices","devices":[]}""", await SendAsync(host, "sessions", asking.Token));
        Assert.Equal(NoDevice, await SendAsync(host, "sessions/sign-out", asking.Token, new SignOutDeviceRequest(1)));
        Assert.Equal(NoDevice, await SendAsync(host, "sessions/sign-out-others", asking.Token, new SignOutOtherDevicesRequest(asking.RefreshToken)));
        Assert.Equal(NoDevice, await SendAsync(host, "logout", null, new LogOutRequest(asking.RefreshToken)));
        Assert.Equal(InvalidGrant, await SendAsync(host, "sessions/sign-out-others", null, new SignOutOtherDevicesRequest(asking.RefreshToken)));
    }

    private async Task<TokenDTO> SignInAsync(IdentityHttpHost host, string? userAgent = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/identity/v2/login")
        {
            Content = JsonContent.Create(new PasswordLoginRequest(fixture.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge)),
        };

        if (userAgent is not null)
            message.Headers.TryAddWithoutValidation("User-Agent", userAgent);

        return Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.SendAsync(message, Ct))).Session;
    }

    // The oldest device.
    private async Task<long> SessionIDAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().Where(x => x.AccountID == fixture.UserID).MinAsync(x => x.ID, Ct);
    }

    // Without a body it is a GET. The status code and the body as it was sent.
    private static async Task<string> SendAsync(IdentityHttpHost host, string route, string? token, object? body = null)
    {
        using var message = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, "api/identity/v2/" + route);

        if (body is not null)
            message.Content = JsonContent.Create(body, body.GetType());

        if (token is not null)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await host.Client.SendAsync(message, Ct);

        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        return $"{(int)response.StatusCode} {Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct))}";
    }

    [GeneratedRegex("oken\":\"[^\"]+\"")]
    private static partial Regex Tokens();

    private sealed class CommitFault(bool conflict) : DbTransactionInterceptor
    {
        public bool On { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!On)
                return ValueTask.FromResult(result);

            throw conflict
                ? new DbUpdateConcurrencyException("A change at the same time.")
                : new IOException("The database is gone.");
        }
    }
}
