using System.Data.Common;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>How many passwords one network address may try.</summary>
[Trait("Category", "Http")]
public sealed class SignInLimitTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string Address = "203.0.113.7";
    private const string Another = "203.0.113.8";
    private const string Screen = "service-screen";

    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData("unknown")]
    [InlineData("wrong")]
    [InlineData("right")]
    public async Task Every_try_counts_and_the_next_one_is_refused_the_right_password_too(string tries)
    {
        fixture.SignInsPerAddress = 3;

        using var host = new IdentityHttpHost(fixture);

        for (var i = 0; i < 3; i++)
        {
            var answer = await (tries switch
            {
                "unknown" => LoginAsync(host, Address, username: "nobody"),
                "wrong" => LoginAsync(host, Address, password: "not the password"),
                _ => LoginAsync(host, Address),
            });

            if (tries == "right")
                Assert.StartsWith("200 ", answer);
            else
                Assert.Equal(InvalidProof, answer);
        }

        Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));
        Assert.StartsWith("200 ", await LoginAsync(host, Another));
    }

    [Fact]
    public async Task The_login_a_screens_approval_and_a_recovery_share_one_count()
    {
        fixture.SignInsPerAddress = 3;
        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, "https://identity.invalid/Identity/device");

        using var host = new IdentityHttpHost(fixture);

        var started = await SendAsync(host, "device/authorize", null, new StartDeviceAuthorizationRequest(Screen));
        var code = started.Split("\"userCode\":\"")[1].Split('"')[0];

        Assert.Equal(InvalidProof, await LoginAsync(host, Address, username: "nobody"));
        Assert.Equal(InvalidProof, await ApproveAsync());
        Assert.Equal(InvalidProof, await RecoverAsync());

        Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));
        Assert.Equal(AttemptsExhausted, await ApproveAsync());
        Assert.Equal(AttemptsExhausted, await RecoverAsync());

        Task<string> ApproveAsync() => FromAsync(host, "device/approve", Address, new ApproveDeviceRequest(code, "nobody", "not the password"));

        Task<string> RecoverAsync() => FromAsync(host, "mfa/recover", Address, new RecoverMfaRequest("nobody", "not the password", "code", Proof.Challenge));
    }

    [Fact]
    public async Task What_is_no_sign_in_does_not_count()
    {
        fixture.SignInsPerAddress = 1;

        using var host = new IdentityHttpHost(fixture);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(InvalidRequest, await FromAsync(host, "login", Address, new { }));
            Assert.Equal(InvalidRequest, await FromAsync(host, "mfa/recover", Address, new RecoverMfaRequest("nobody", "password", "code", "short")));
        }

        Assert.StartsWith("200 ", await LoginAsync(host, Address));
        Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));
    }

    // The count in memory has the computer's own clock, so it lasts a second here and the fifteen minutes only in the database.
    [Fact]
    public async Task The_address_signs_in_again_after_fifteen_minutes()
    {
        fixture.SignInsPerAddress = 2;
        fixture.SignInMemoryWindow = TimeSpan.FromSeconds(1);

        using var host = new IdentityHttpHost(fixture);

        Assert.StartsWith("200 ", await LoginAsync(host, Address));
        Assert.StartsWith("200 ", await LoginAsync(host, Address));

        Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));

        // More tries than the count in memory lets through, and longer than it lasts: the database still refuses.
        for (var i = 0; i < 15; i++)
        {
            Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));

            await Task.Delay(100, Ct);
        }

        Clock.Advance(TimeSpan.FromSeconds(1));

        await SignsInAgainAsync(host);
    }

    [Fact]
    public async Task Tries_the_database_could_not_count_do_not_refuse_the_address_for_long()
    {
        fixture.SignInsPerAddress = 1;
        fixture.SignInMemoryWindow = TimeSpan.FromSeconds(1);

        var fault = new CommitFault(conflict: false) { On = true };

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        for (var i = 0; i < 5; i++)
            Assert.False((await LoginAsync(host, Address)).StartsWith("200 "));

        fault.On = false;

        await SignsInAgainAsync(host);
    }

    private async Task SignsInAgainAsync(IdentityHttpHost host)
    {
        // A slow computer may take longer than the second that the count in memory lasts.
        for (var i = 0; i < 100; i++)
        {
            if ((await LoginAsync(host, Address)).StartsWith("200 "))
                return;

            await Task.Delay(100, Ct);
        }

        Assert.Fail("The address was still refused.");
    }

    [Fact]
    public async Task A_restart_does_not_clear_the_count()
    {
        fixture.SignInsPerAddress = 2;

        using (var host = new IdentityHttpHost(fixture))
        {
            Assert.StartsWith("200 ", await LoginAsync(host, Address));
            Assert.StartsWith("200 ", await LoginAsync(host, Address));
        }

        Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));

        using (var host = new IdentityHttpHost(fixture))
            Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));
    }

    [Fact]
    public async Task A_flood_reaches_the_database_once_more_than_the_limit_and_leaves_one_record()
    {
        fixture.SignInsPerAddress = 2;

        var commands = new CommandCount();

        using var host = new IdentityHttpHost(fixture, null, null, commands);

        for (var i = 0; i < 3; i++)
            await LoginAsync(host, Address, username: "nobody");

        commands.Value = 0;

        for (var i = 0; i < 50; i++)
            Assert.Equal(AttemptsExhausted, await LoginAsync(host, Address));

        Assert.Equal(0, commands.Value);

        await using var db = fixture.CreateContext();

        var record = Assert.Single(await db.Set<AuthenticationAuditEvent>().Where(x => x.Outcome == "SignInLimited").ToListAsync(Ct));

        Assert.Equal(0, record.UserID);
        Assert.Null(record.ActorUserID);
        Assert.Null(record.VerificationReference);

        // The address itself is not kept.
        var bucket = Assert.Single(await db.Set<AuthThrottleBucket>().ToListAsync(Ct));

        Assert.Equal(AuthThrottle.MaxKeyLength, bucket.Key.Length);
        Assert.Equal(3, bucket.Count);
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7", true)]
    [InlineData("203.0.113.7", "203.0.113.70", false)]
    public async Task An_ipv6_network_is_one_address(string first, string second, bool same)
    {
        fixture.SignInsPerAddress = 1;

        using var host = new IdentityHttpHost(fixture);

        Assert.StartsWith("200 ", await LoginAsync(host, first));

        var answer = await LoginAsync(host, second);

        if (same)
            Assert.Equal(AttemptsExhausted, answer);
        else
            Assert.StartsWith("200 ", answer);
    }

    [Fact]
    public async Task Without_the_limit_nothing_is_counted()
    {
        fixture.SignInsPerAddress = 0;

        using var host = new IdentityHttpHost(fixture);

        for (var i = 0; i < 5; i++)
            Assert.StartsWith("200 ", await LoginAsync(host, Address));

        await using var db = fixture.CreateContext();

        Assert.Empty(await db.Set<AuthThrottleBucket>().ToListAsync(Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_count_that_cannot_be_saved_is_unavailable(bool conflict)
    {
        var fault = new CommitFault(conflict) { On = true };

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        Assert.Equal(Unavailable, await LoginAsync(host, Address, username: "nobody"));
        Assert.Equal(Unavailable, await FromAsync(host, "mfa/recover", Address, new RecoverMfaRequest("nobody", "password", "code", Proof.Challenge)));
    }

    private Task<string> LoginAsync(IdentityHttpHost host, string address, string? username = null, string? password = null) =>
        FromAsync(host, "login", address, new PasswordLoginRequest(username ?? fixture.Username, password ?? fixture.Password, Proof.Challenge));

    private static async Task<string> FromAsync(IdentityHttpHost host, string route, string address, object body)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/identity/v2/" + route)
        {
            Content = JsonContent.Create(body, body.GetType()),
        };

        message.Headers.Add(IdentityHttpHost.AddressHeader, address);

        using var response = await host.Client.SendAsync(message, Ct);

        return $"{(int)response.StatusCode} {Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct))}";
    }

    private sealed class CommandCount : DbCommandInterceptor
    {
        public int Value { get; set; }

        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
        {
            Value++;

            return result;
        }
    }
}
