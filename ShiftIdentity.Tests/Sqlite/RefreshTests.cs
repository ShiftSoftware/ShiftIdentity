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
/// What a refresh of Identity's own session answers and leaves in the database, for each kind of refresh token, with
/// rotation on and off. The apps' sessions, the old formats and the races are in the SQL Server tests.
/// </summary>
[Trait("Category", "Http")]
public sealed class RefreshTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private readonly ControlledClock clock = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TimeSpan Lifetime => TimeSpan.FromSeconds(fixture.Options.RefreshLifetimeSeconds);

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_current_token_gives_the_session_new_tokens_and_records_last_seen()
    {
        using var host = Host();

        var first = await SignInAsync(host);
        var before = Assert.Single(await SessionsAsync());

        clock.Advance(TimeSpan.FromMinutes(10));

        var second = await RefreshedAsync(host, first);
        var after = Assert.Single(await SessionsAsync());

        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.Equal((before.ID, before.SignedInAt, clock.GetUtcNow()), (after.ID, after.SignedInAt, after.LastSeenAt));
        Assert.Equal(clock.GetUtcNow(), await LastSeenAsync());

        await RefreshedAsync(host, second);
        Assert.Empty(await UsedTokensAsync());
    }

    [Fact]
    public async Task A_lost_answer_is_given_again_and_an_older_token_ends_the_session()
    {
        using var host = Host();

        var first = await SignInAsync(host);

        await RefreshedAsync(host, first);

        // Two tabs at once, then once more after the window.
        await RefreshedAsync(host, first);

        clock.Advance(TimeSpan.FromMinutes(1));

        var second = await RefreshedAsync(host, first);
        var third = await RefreshedAsync(host, second);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, first));
        Assert.Empty(await SessionsAsync());

        // The session is gone for its newest token too.
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, third));
    }

    [Fact]
    public async Task An_expired_token_is_refused_and_ends_only_a_session_that_was_not_refreshed_since()
    {
        using var host = Host();

        var first = await SignInAsync(host);

        clock.Advance(Lifetime / 2 + TimeSpan.FromSeconds(1));

        var second = await RefreshedAsync(host, first);

        clock.Advance(Lifetime / 2 + TimeSpan.FromSeconds(1));

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, first));
        Assert.Single(await SessionsAsync());

        var third = await RefreshedAsync(host, second);

        clock.Advance(Lifetime);

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, third));
        Assert.Empty(await SessionsAsync());
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, third));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_of_the_user_refuses_and_with_rotation_ends_the_session(bool rotate)
    {
        using var host = Host(rotate);

        var blocked = await SignInAsync(host);

        await SetUserAsync(active: false);

        Assert.Equal(AuthenticationFailure.AccountUnavailable, await RefusedAsync(host, blocked));

        await SetUserAsync(active: true);

        Assert.Empty(await SessionsAsync());

        var stale = await SignInAsync(host);

        await RaiseSecurityVersionAsync();

        Assert.Equal(AuthenticationFailure.StaleOperation, await RefusedAsync(host, stale));
        Assert.Empty(await SessionsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_user_who_owes_a_new_password_is_answered_the_step_and_the_session_stays(bool rotate)
    {
        using var host = Host(rotate);

        var session = await SignInAsync(host);

        await SetUserAsync(requireChangePassword: true);

        try
        {
            var step = Assert.IsType<ChallengeRequired>(await RefreshAsync(host, session));

            Assert.Equal((AuthenticationStep.PasswordChange, null), (step.Challenge.Step, step.Challenge.Handle));
        }
        finally
        {
            await SetUserAsync(requireChangePassword: false);
        }

        await RefreshedAsync(host, session);
    }

    [Fact]
    public async Task A_session_of_another_client_that_is_no_app_is_refused_and_stays()
    {
        using var host = Host();

        var session = await SignInAsync(host);
        var client = Assert.Single(await SessionsAsync()).ClientID;

        await SetClientAsync("another-client");

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, session));

        await SetClientAsync(client, "another-api");

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, session));
        Assert.Single(await SessionsAsync());
    }

    [Fact]
    public async Task A_token_without_a_session_starts_one_once()
    {
        var before = await SignInWithoutRotationAsync();

        using var host = Host();

        var first = await RefreshedAsync(host, before);
        var session = Assert.Single(await SessionsAsync());

        Assert.Equal((fixture.UserID, session.ID, clock.GetUtcNow()), Used(Assert.Single(await UsedTokensAsync())));

        // Another tab at once, then once more after the window: the same session.
        await RefreshedAsync(host, before);

        clock.Advance(TimeSpan.FromMinutes(1));

        await RefreshedAsync(host, before);

        Assert.Equal((fixture.UserID, session.ID, clock.GetUtcNow()), Used(Assert.Single(await UsedTokensAsync())));
        Assert.Equal(session.ID, Assert.Single(await SessionsAsync()).ID);

        await RefreshedAsync(host, first);

        clock.Advance(TimeSpan.FromMinutes(1));

        // Used again after its session went on: a copy. The session ends.
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, before));
        Assert.Empty(await SessionsAsync());
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, before));
        Assert.Single(await UsedTokensAsync());
    }

    [Fact]
    public async Task A_token_without_a_session_starts_none_when_it_is_expired_or_the_user_is_refused()
    {
        var before = await SignInWithoutRotationAsync();

        using var host = Host();

        await SetUserAsync(active: false);

        Assert.Equal(AuthenticationFailure.AccountUnavailable, await RefusedAsync(host, before));

        await SetUserAsync(active: true);

        clock.Advance(Lifetime);

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, before));
        Assert.Empty(await UsedTokensAsync());
        Assert.Empty(await SessionsAsync());
    }

    [Fact]
    public async Task With_rotation_off_a_token_renews_with_or_without_a_session_and_nothing_is_stored()
    {
        TokenDTO withSession;

        using (var rotating = Host())
            withSession = await SignInAsync(rotating);

        using var host = Host(rotate: false);

        var without = await SignInAsync(host);

        await RefreshedAsync(host, without);
        await RefreshedAsync(host, without);
        await RefreshedAsync(host, withSession);

        Assert.Single(await SessionsAsync());
        Assert.Empty(await UsedTokensAsync());

        clock.Advance(Lifetime);

        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, without));
        Assert.Equal(AuthenticationFailure.InvalidGrant, await RefusedAsync(host, withSession));
        Assert.Single(await SessionsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_no_refresh_token_is_refused(bool rotate)
    {
        using var host = Host(rotate);

        var session = await SignInAsync(host);

        Assert.Equal(AuthenticationFailure.InvalidRequest, Refused(await PostAsync(host, "refresh", new RenewSessionRequest(""))));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await PostAsync(host, "refresh", new RenewSessionRequest("nonsense"))));
        Assert.Equal(AuthenticationFailure.InvalidGrant, Refused(await PostAsync(host, "refresh", new RenewSessionRequest(session.Token))));

        await RefreshedAsync(host, session);
    }

    private ConfiguredIdentityHttpHost<IdentityTestDbContext> Host(bool rotate = true) =>
        new(fixture, s => s.Authority.RotateRefreshTokens = rotate);

    private async Task<TokenDTO> SignInWithoutRotationAsync()
    {
        using var host = Host(rotate: false);

        return await SignInAsync(host);
    }

    private async Task<TokenDTO> SignInAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        var request = new PasswordLoginRequest(fixture.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge);

        return Assert.IsType<SessionIssued>(await PostAsync(host, "login", request)).Session;
    }

    private static Task<AuthOutcome> RefreshAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session) =>
        PostAsync(host, "refresh", new RenewSessionRequest(session.RefreshToken!));

    private static async Task<TokenDTO> RefreshedAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session) =>
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session)).Session;

    private static async Task<AuthenticationFailure> RefusedAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, TokenDTO session) =>
        Refused(await RefreshAsync(host, session));

    private static AuthenticationFailure Refused(AuthOutcome outcome) => Assert.IsType<AuthenticationRefused>(outcome).Code;

    private static (long, long?, DateTimeOffset) Used(UsedRefreshToken used) => (used.UserID, used.SessionID, used.UsedAt);

    private static async Task<AuthOutcome> PostAsync<T>(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, string route, T request)
    {
        using var response = await host.Client.PostAsJsonAsync("api/identity/v2/" + route, request, Ct);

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

    private async Task SetClientAsync(string clientID, string? audience = null)
    {
        await using var db = fixture.CreateContext();

        await db.Set<UserSession>()
            .Where(x => x.AccountID == fixture.UserID)
            .ExecuteUpdateAsync(x => x
                .SetProperty(s => s.ClientID, clientID)
                .SetProperty(s => s.Audience, s => audience ?? s.Audience), Ct);
    }

    private async Task RaiseSecurityVersionAsync()
    {
        await using var db = fixture.CreateContext();

        await db.Set<UserSecurityState>()
            .Where(x => x.UserID == fixture.UserID)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1), Ct);
    }

    private async Task<DateTimeOffset?> LastSeenAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Users.Where(x => x.ID == fixture.UserID).Select(x => x.UserLog!.LastSeen).SingleAsync(Ct);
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
}
