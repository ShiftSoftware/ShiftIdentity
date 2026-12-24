using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What logging out by refresh token leaves in the database, for each kind of token: the ended session, the audit row and
/// the record of a used token that names no session. The answers themselves are in <see cref="V2WireRecordTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed class LogOutTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_current_token_ends_the_session_once_and_is_audited_once()
    {
        using var host = Host();

        var token = await SignInAsync(host);
        var other = await SignInAsync(host);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, await LogOutAsync(host, token));

        // ShiftIdentity keeps no row of an ended session.
        Assert.Single(await SessionsAsync());

        var audit = Assert.Single(await AuditAsync());

        Assert.Equal((fixture.UserID, clock.GetUtcNow(), null, null), (audit.UserID, audit.CreatedAt, audit.ActorUserID, audit.OperationID));

        Assert.Equal(0, await LogOutAsync(host, token));
        Assert.Single(await AuditAsync());

        // The other device goes on.
        Assert.IsType<SessionIssued>(await RefreshAsync(host, other));
        Assert.Empty(await UsedTokensAsync());
    }

    [Fact]
    public async Task The_replaced_token_ends_the_session_and_an_older_one_does_not()
    {
        using var host = Host();

        var first = await SignInAsync(host);
        var second = Assert.IsType<SessionIssued>(await RefreshAsync(host, first)).Session.RefreshToken!;

        clock.Advance(TimeSpan.FromMinutes(5));

        var third = Assert.IsType<SessionIssued>(await RefreshAsync(host, second)).Session.RefreshToken!;

        Assert.NotEqual(second, third);
        Assert.Equal(0, await LogOutAsync(host, first));
        Assert.Empty(await AuditAsync());
        Assert.Single(await SessionsAsync());

        Assert.Equal(1, await LogOutAsync(host, second));
        Assert.Single(await AuditAsync());
        Assert.Empty(await SessionsAsync());
    }

    [Fact]
    public async Task An_expired_token_still_ends_its_session()
    {
        using var host = Host();

        var token = await SignInAsync(host);

        clock.Advance(TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds + 60));

        Assert.Equal(1, await LogOutAsync(host, token));
        Assert.Empty(await SessionsAsync());
        Assert.Single(await AuditAsync());
    }

    [Fact]
    public async Task A_deactivated_user_can_log_out()
    {
        using var host = Host();

        var token = await SignInAsync(host);

        await using (var db = fixture.CreateContext())
        {
            await db.Users
                .Where(x => x.ID == fixture.UserID)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, false), Ct);
        }

        try
        {
            Assert.Equal(1, await LogOutAsync(host, token));
            Assert.Single(await AuditAsync());
        }
        finally
        {
            await using var db = fixture.CreateContext();

            await db.Users
                .Where(x => x.ID == fixture.UserID)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, true), Ct);
        }
    }

    [Fact]
    public async Task A_token_without_a_session_is_recorded_as_used_once()
    {
        var token = await SignInWithoutRotationAsync();

        using var host = Host();

        Assert.Equal(0, await LogOutAsync(host, token));

        var used = Assert.Single(await UsedTokensAsync());

        Assert.Equal((fixture.UserID, null, clock.GetUtcNow()), (used.UserID, used.SessionID, used.UsedAt));

        Assert.Equal(0, await LogOutAsync(host, token));
        Assert.Single(await UsedTokensAsync());
        Assert.Empty(await AuditAsync());

        // It cannot start a session any more.
        Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, token));
        Assert.Empty(await SessionsAsync());
    }

    [Fact]
    public async Task A_token_without_a_session_ends_the_one_it_started()
    {
        var token = await SignInWithoutRotationAsync();

        using var host = Host();

        Assert.IsType<SessionIssued>(await RefreshAsync(host, token));

        Assert.Equal(1, await LogOutAsync(host, token));
        Assert.Empty(await SessionsAsync());
        Assert.Single(await AuditAsync());

        Assert.Equal(0, await LogOutAsync(host, token));
        Assert.Single(await AuditAsync());
        Assert.Single(await UsedTokensAsync());
    }

    [Fact]
    public async Task An_expired_token_without_a_session_and_a_text_that_is_no_token_leave_nothing()
    {
        var token = await SignInWithoutRotationAsync();

        clock.Advance(TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds + 60));

        using var host = Host();

        Assert.Equal(0, await LogOutAsync(host, token));
        Assert.Equal(0, await LogOutAsync(host, "nonsense"));

        Assert.Empty(await UsedTokensAsync());
        Assert.Empty(await SessionsAsync());
        Assert.Empty(await AuditAsync());
    }

    private ConfiguredIdentityHttpHost<IdentityTestDbContext> Host(bool rotate = true) =>
        new(fixture, s => s.Authority.RotateRefreshTokens = rotate);

    private async Task<string> SignInWithoutRotationAsync()
    {
        using var host = Host(rotate: false);

        return await SignInAsync(host);
    }

    private async Task<string> SignInAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        var request = new PasswordLoginRequest(fixture.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge);

        return Assert.IsType<SessionIssued>(await PostAsync(host, "login", request)).Session.RefreshToken!;
    }

    private static Task<AuthOutcome> RefreshAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string token) =>
        PostAsync(host, "refresh", new RenewSessionRequest(token));

    private static async Task<int> LogOutAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string token) =>
        Assert.IsType<DevicesSignedOut>(await PostAsync(host, "logout", new LogOutRequest(token))).Count;

    private static async Task<AuthOutcome> PostAsync<T>(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string route, T request)
    {
        using var response = await host.Client.PostAsJsonAsync("api/identity/v2/" + route, request, Ct);

        return (await response.Content.ReadFromJsonAsync<AuthOutcome>(Ct))!;
    }

    private async Task<List<UserSession>> SessionsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>().AsNoTracking().IgnoreQueryFilters().Where(x => x.AccountID == fixture.UserID).ToListAsync(Ct);
    }

    private async Task<List<UsedRefreshToken>> UsedTokensAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UsedRefreshToken>().AsNoTracking().ToListAsync(Ct);
    }

    private async Task<List<AuthenticationAuditEvent>> AuditAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationAuditEvent>().AsNoTracking().Where(x => x.Outcome == "SignedOut").ToListAsync(Ct);
    }
}
