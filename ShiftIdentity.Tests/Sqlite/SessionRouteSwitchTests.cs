using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The signed-in device routes follow the host's one switch, <c>RotateRefreshTokens</c>: a host built through the public
/// registration maps them only while it is on, so with it off they answer 404 and the dashboard shows no device section.
/// </summary>
[Trait("Category", "Http")]
public sealed class SessionRouteSwitchTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string AdminName = "devices-admin";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Routes =
    [
        "GET sessions", "GET sessions/someone", "POST sessions/sign-out", "POST sessions/sign-out-others",
        "POST admin/sessions/sign-out", "POST admin/sessions/sign-out-everywhere", "POST logout"
    ];

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = TimeProvider.System;
        await fixture.ResetAsync();
        await using var db = fixture.CreateContext();
        if (!await db.Users.AnyAsync(x => x.Username == AdminName, Ct))
            await fixture.CreateSyntheticUserAsync(AdminName, FullAccessTree.BuildJson([typeof(ShiftIdentityActions)]));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task With_rotation_off_no_device_route_is_mapped()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, s => s.Authority.RotateRefreshTokens = false);
        var (access, _) = await SignInAsync(host);

        foreach (var route in Routes)
        {
            using var response = await SendAsync(host, route, access);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{route}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task With_rotation_on_the_device_routes_answer()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, s => s.Authority.RotateRefreshTokens = true);
        var (access, refresh) = await SignInAsync(host);

        using (var list = await SendAsync(host, "GET sessions", access))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var read = Assert.IsType<SignedInDevicesRead>(await list.Content.ReadFromJsonAsync<AuthOutcome>(Ct));
            Assert.True(Assert.Single(read.Devices).Current);
        }

        // Logging out ends the device: its refresh token no longer renews.
        using (var logout = await host.Client.PostAsJsonAsync("api/identity/v2/logout", new LogOutRequest(refresh), Ct))
            Assert.Equal(new DevicesSignedOut(1), await logout.Content.ReadFromJsonAsync<AuthOutcome>(Ct));

        using var renewed = await host.Client.PostAsJsonAsync("api/identity/v2/refresh", new RenewSessionRequest(refresh), Ct);
        Assert.IsType<AuthenticationRefused>(await renewed.Content.ReadFromJsonAsync<AuthOutcome>(Ct));
    }

    private async Task<(string Access, string Refresh)> SignInAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        using var response = await host.Client.PostAsJsonAsync("api/identity/v2/login",
            new PasswordLoginRequest(AdminName, fixture.Password, IdentityHttpHost.Pkce().Challenge), Ct);
        var session = Assert.IsType<SessionIssued>(await response.Content.ReadFromJsonAsync<AuthOutcome>(Ct)).Session;
        return (session.Token!, session.RefreshToken!);
    }

    private static Task<HttpResponseMessage> SendAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string route, string access)
    {
        var (method, path) = (route.Split(' ')[0], route.Split(' ')[1]);
        var request = new HttpRequestMessage(new HttpMethod(method), "api/identity/v2/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        if (method == "POST") request.Content = JsonContent.Create(new { sessionID = 1, userID = 1, refreshToken = "x" });
        return host.Client.SendAsync(request, Ct);
    }
}
