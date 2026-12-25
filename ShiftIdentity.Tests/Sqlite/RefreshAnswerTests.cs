using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>The exact answers of a refresh. What it does is in <see cref="RefreshTests"/>.</summary>
[Trait("Category", "Http")]
public sealed class RefreshAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_answers_a_session_and_a_step_the_user_owes(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        AssertSession(session, await RefreshAsync(host, session));

        // The access token of another person's browser does not matter: the refresh token says who it is.
        AssertSession(session, await SendAsync(host, "refresh", "nonsense", new RenewSessionRequest(session.RefreshToken)));

        await UpdateUserAsync(x => x.RequireChangePassword = true);

        Assert.Equal(
            """200 {"kind":"challenge","challenge":{"step":1,"handle":null,"expiresAt":"2026-01-05T09:05:00+00:00","purpose":1,"newAuthenticator":null,"provider":null}}""",
            await RefreshAsync(host, session));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_no_refresh_token_is_refused(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        Assert.Equal(InvalidRequest, await SendAsync(host, "refresh", session.Token, new RenewSessionRequest("")));
        Assert.Equal(InvalidRequest, await SendAsync(host, "refresh", session.Token, new RenewSessionRequest(new string('x', 16385))));
        Assert.Equal(InvalidRequest, await SendAsync(host, "refresh", session.Token, new { }));
        Assert.Equal(InvalidGrant, await SendAsync(host, "refresh", session.Token, new RenewSessionRequest("nonsense")));
        Assert.Equal(InvalidGrant, await SendAsync(host, "refresh", session.Token, new RenewSessionRequest(session.Token)));

        Clock.Advance(TimeSpan.FromDays(30));

        Assert.Equal(InvalidGrant, await RefreshAsync(host, session));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_user_who_changed_is_told_so(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInAsync(host);

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await RefreshAsync(host, session));

        await UpdateUserAsync(x => x.IsActive = true);

        // With rotation the session is gone.
        if (rotate)
            Assert.Equal(InvalidGrant, await RefreshAsync(host, session));

        session = await SignInAsync(host);

        await using (var db = fixture.CreateContext())
        {
            (await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct)).FactorGeneration++;

            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(Stale, await RefreshAsync(host, session));
        Assert.Equal(rotate ? InvalidGrant : Stale, await RefreshAsync(host, session));
    }

    [Theory]
    [InlineData(true, false, Unavailable)]
    [InlineData(true, true, Stale)]
    [InlineData(false, false, Unavailable)]
    [InlineData(false, true, Stale)]
    public async Task A_database_that_fails_is_unavailable_and_a_change_at_the_same_time_is_stale(bool rotate, bool conflict, string expected)
    {
        fixture.RotateRefreshTokens(rotate);

        var fault = new CommitFault(conflict);

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        var session = await SignInAsync(host);

        fault.On = true;

        Assert.Equal(expected, await RefreshAsync(host, session));

        fault.On = false;

        AssertSession(session, await RefreshAsync(host, session));
    }

    [Fact]
    public async Task A_token_without_a_session_answers_one_and_once()
    {
        fixture.RotateRefreshTokens(false);

        using var host = new IdentityHttpHost(fixture);

        var before = await SignInAsync(host);

        fixture.RotateRefreshTokens(true);

        var answer = await RefreshAsync(host, before);

        AssertSession(before, answer);

        // It answers again until its session was used.
        AssertSession(before, await RefreshAsync(host, before));

        var renewed = await RenewAsync(host, before);

        AssertSession(before, await RefreshAsync(host, renewed));

        Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(InvalidGrant, await RefreshAsync(host, before));
    }

    private static Task<string> RefreshAsync(IdentityHttpHost host, TokenDTO session) =>
        SendAsync(host, "refresh", null, new RenewSessionRequest(session.RefreshToken));

    private static async Task<TokenDTO> RenewAsync(IdentityHttpHost host, TokenDTO before) =>
        Assert.IsType<SessionIssued>(await host.RefreshAsync(before.RefreshToken)).Session;
}
