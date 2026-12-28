using System.Data.Common;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>How many requests one network address may send to the routes that need no sign-in, other than a password.</summary>
[Trait("Category", "Http")]
public sealed class RequestLimitTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string Address = "203.0.113.7";
    private const string Another = "203.0.113.8";
    private const string Screen = "service-screen";

    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData("link", 60)]
    [InlineData("screen", 60)]
    [InlineData("poll", 30)]
    [InlineData("code", 10)]
    public async Task The_limit_refuses_the_next_request_of_the_address_and_of_no_other(string kind, int limit)
    {
        using var host = NewHost();

        var allowed = await SendAsync(host, kind, Another);

        for (var i = 0; i < limit; i++)
            Assert.Equal(Kind(allowed), Kind(await SendAsync(host, kind, Address)));

        var refused = await SendAsync(host, kind, Address);

        Assert.NotEqual(Kind(allowed), Kind(refused));
        Assert.Equal(Kind(refused), Kind(await SendAsync(host, kind, Address)));
        Assert.Equal(Kind(allowed), Kind(await SendAsync(host, kind, Another)));

        Clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(Kind(allowed), Kind(await SendAsync(host, kind, Address)));
    }

    // The code's limit counts the unknown codes. A flood of them is stopped by the limit of all requests with a code, which is 60.
    [Theory]
    [InlineData("link", 60)]
    [InlineData("mail", 20)]
    [InlineData("screen", 60)]
    [InlineData("poll", 30)]
    [InlineData("code", 60)]
    public async Task A_flood_does_not_reach_the_database(string kind, int limit)
    {
        var commands = new CommandCount();

        using var host = NewHost(commands);

        for (var i = 0; i <= limit; i++)
            await SendAsync(host, kind, Address);

        Assert.NotEqual(0, commands.Value);

        commands.Value = 0;

        for (var i = 0; i < 50; i++)
            await SendAsync(host, kind, Address);

        Assert.Equal(0, commands.Value);
    }

    // The wrong codes that the count in memory stops do not reach the database. If they were forgotten, an attacker could start
    // just before a window ends, and guess on in the next one.
    [Fact]
    public async Task A_new_window_gives_no_more_wrong_codes_than_the_limit()
    {
        using var host = NewHost();

        var unknown = await SendAsync(host, "code", Address);

        Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(20));

        for (var i = 0; i < 9; i++)
            Assert.Equal(unknown, await SendAsync(host, "code", Address));

        Clock.Advance(TimeSpan.FromSeconds(30));

        var guesses = 0;

        for (var i = 0; i < 40; i++)
        {
            if (await SendAsync(host, "code", Address) == unknown)
                guesses++;
        }

        Clock.Advance(TimeSpan.FromMinutes(2));

        for (var i = 0; i < 15; i++)
        {
            if (await SendAsync(host, "code", Address) == unknown)
                guesses++;
        }

        Assert.InRange(guesses, 1, 10);
    }

    [Fact]
    public async Task A_refused_mail_has_the_same_answer_and_leaves_one_record()
    {
        using var host = NewHost();

        for (var i = 0; i < 50; i++)
            Assert.Equal("""202 {"kind":"deliveryRequested"}""", await SendAsync(host, "mail", Address));

        await using var db = fixture.CreateContext();

        Assert.Single(await db.Set<AuthenticationAuditEvent>().Where(x => x.Outcome == "PasswordResetIngressLimited").ToListAsync(Ct));
    }

    [Theory]
    [InlineData("POST", "api/identity/v2/security-link/open")]
    [InlineData("POST", "api/identity/v2/password-reset/complete")]
    [InlineData("POST", "api/identity/v2/email-verification/complete")]
    [InlineData("GET", "api/identity/v2/providers/microsoft/callback")]
    [InlineData("GET", "api/identity/v2/providers/google/callback")]
    [InlineData("POST", "api/identity/v2/providers/microsoft/complete")]
    [InlineData("POST", "api/identity/v2/providers/google/complete")]
    [InlineData("POST", "API/Identity/V2/Security-Link/Open")]
    [InlineData("POST", "api/identity/v2/security-link/open/")]
    [InlineData("GET", "api/identity/v2/providers/Microsoft/callback")]
    [InlineData("POST", "api/identity/v2/providers/GOOGLE/complete/")]
    public async Task Every_spelling_of_a_link_route_counts(string method, string route)
    {
        fixture.DeliveryLimits = fixture.DeliveryLimits with { LinkRequestsPerIpPer15Minutes = 1 };

        using var host = NewHost();

        Assert.NotEqual(AttemptsExhausted, await SendAsync(host, method, route, Address, method == "GET" ? null : new { }));
        Assert.Equal(AttemptsExhausted, await SendAsync(host, "link", Address));
    }

    [Fact]
    public async Task A_route_without_the_mark_does_not_count()
    {
        fixture.DeliveryLimits = fixture.DeliveryLimits with { LinkRequestsPerIpPer15Minutes = 1 };

        using var host = NewHost();

        for (var i = 0; i < 3; i++)
            Assert.StartsWith("200 ", await SendAsync(host, "GET", "api/identity/v2/providers", Address, null));

        Assert.NotEqual(AttemptsExhausted, await SendAsync(host, "link", Address));
    }

    [Theory]
    [InlineData("link", 60)]
    [InlineData("screen", 60)]
    [InlineData("poll", 30)]
    public async Task An_ipv6_network_is_one_address(string kind, int limit)
    {
        using var host = NewHost();

        var allowed = await SendAsync(host, kind, "2001:db8:1:3::1");

        for (var i = 0; i < limit; i++)
            await SendAsync(host, kind, "2001:db8:1:2::" + i);

        Assert.NotEqual(Kind(allowed), Kind(await SendAsync(host, kind, "2001:db8:1:2:ffff::9")));
        Assert.Equal(Kind(allowed), Kind(await SendAsync(host, kind, "2001:db8:1:3::1")));
    }

    [Fact]
    public void In_a_host_set_up_as_a_real_one_all_requests_have_one_count_in_memory()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture);
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();

        Assert.NotNull(MemoryOf(first));
        Assert.Same(MemoryOf(first), MemoryOf(second));

        static IngressMemory? MemoryOf(IServiceScope scope) =>
            Assert.IsType<SqlIdentitySecurityStore>(scope.ServiceProvider.GetRequiredService<IIdentitySecurityStore>()).Memory;
    }

    private IdentityHttpHost NewHost(params IInterceptor[] interceptors)
    {
        fixture.Device = new(new Dictionary<string, string> { [Screen] = "Service Screen" }, "https://identity.invalid/Identity/device");

        return new IdentityHttpHost(fixture, null, null, interceptors);
    }

    // A started screen has a new code in each answer.
    private static string Kind(string answer) => answer.Split("\"deviceCode\"")[0];

    private static Task<string> SendAsync(IdentityHttpHost host, string kind, string address) => kind switch
    {
        "link" => SendAsync(host, "POST", "api/identity/v2/security-link/open", address,
            new OpenSecurityLinkRequest("unknown", AuthenticationOperationPurpose.PasswordResetEmail)),
        "mail" => SendAsync(host, "POST", "api/identity/v2/password-reset/request", address, new RequestSecurityEmail("nobody")),
        "screen" => SendAsync(host, "POST", "api/identity/v2/device/authorize", address, new StartDeviceAuthorizationRequest(Screen)),
        "poll" => SendAsync(host, "POST", "api/identity/v2/device/token", address, new DeviceTokenRequest("unknown")),
        "code" => SendAsync(host, "GET", "api/identity/v2/device/BBBB-BBBB", address, null),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static async Task<string> SendAsync(IdentityHttpHost host, string method, string route, string address, object? body)
    {
        using var message = new HttpRequestMessage(new HttpMethod(method), route);

        if (body is not null)
            message.Content = JsonContent.Create(body, body.GetType());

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
