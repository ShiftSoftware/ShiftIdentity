using Microsoft.EntityFrameworkCore;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact answers of the authenticator's status and of turning it off. What turning it off does is in
/// <see cref="TurnOffMfaTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed class MfaAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private readonly SqliteIdentityFixture fixture = fixture;

    protected override bool Mfa => true;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_status_answers_what_the_user_has_and_must_have(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        Assert.Equal(Status(enrolled: true), await StatusAsync(host, session.Token));

        await UpdateStateAsync(x => x.LocalMfaRecoveryRequired = true);

        Assert.Equal(Status(enrolled: true, recovery: true), await StatusAsync(host, session.Token));

        await UpdatePolicyAsync(x => x.MfaMandatory = true);

        Assert.Equal(Status(enrolled: true, recovery: true, mandatory: true), await StatusAsync(host, session.Token));

        await UpdateStateAsync(x => (x.LocalMfaRecoveryRequired, x.ProtectedTotpSecret) = (false, null));

        Assert.Equal(Status(enrolled: false, mandatory: true), await StatusAsync(host, session.Token));

        // A step the user owes does not hide it.
        await UpdateUserAsync(x => x.RequireChangePassword = true);

        Assert.Equal(Status(enrolled: false, mandatory: true), await StatusAsync(host, session.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_code_answers_a_new_session_or_the_step_that_is_owed(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        await UpdateUserAsync(x => x.RequireChangePassword = true);

        Assert.Equal(Step(1, "09:05:30"), await TurnOffAsync(host, session.Token, Code()));

        await UpdateStateAsync(x => x.LocalMfaRecoveryRequired = true);

        Assert.Equal(Step(2, "09:05:30"), await TurnOffAsync(host, session.Token, Code()));

        await UpdateUserAsync(x => x.RequireChangePassword = false);
        await UpdateStateAsync(x => x.LocalMfaRecoveryRequired = false);

        AssertMfaChanged(session, await TurnOffAsync(host, session.Token, Code()));

        Assert.Equal(Stale, await StatusAsync(host, session.Token));
        Assert.Equal(Stale, await TurnOffAsync(host, session.Token, Code()));
    }

    [Fact]
    public async Task A_verified_email_that_is_owed_is_the_answer_after_the_change()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        await UpdatePolicyAsync(x => x.RequireVerifiedEmail = true);
        await UpdateUserAsync(x => x.Email = "synthetic@example.invalid");

        Assert.Equal(
            $$"""200 {"kind":"mfaChanged","continuation":{{Step(4, "09:05:30")[4..]}},"passwordAlsoChanged":false}""",
            await TurnOffAsync(host, session.Token, Code()));
    }

    [Fact]
    public async Task What_is_no_code_is_refused_before_who_asks()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        foreach (var token in new[] { session.Token, "nonsense", null })
        {
            Assert.Equal(InvalidRequest, await TurnOffAsync(host, token, ""));
            Assert.Equal(InvalidRequest, await TurnOffAsync(host, token, "abcdef"));
            Assert.Equal(InvalidRequest, await TurnOffAsync(host, token, "12345"));
            Assert.Equal(InvalidRequest, await TurnOffAsync(host, token, "123456789"));
            Assert.Equal(InvalidRequest, await SendAsync(host, "mfa/turn-off", token, new { }));
            Assert.Equal(InvalidRequest, await SendAsync(host, "mfa/turn-off", token, new { code = (string?)null }));
        }

        Assert.Equal(InvalidProof, await TurnOffAsync(host, session.Token, "000000"));
        Assert.Equal(InvalidProof, await TurnOffAsync(host, session.Token, "00000000"));
        AssertMfaChanged(session, await TurnOffAsync(host, session.Token, Code()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_no_access_token_is_refused(bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        foreach (var token in new[] { null, "nonsense", session.RefreshToken })
        {
            Assert.Equal(InvalidGrant, await StatusAsync(host, token));
            Assert.Equal(InvalidGrant, await TurnOffAsync(host, token, Code()));
        }

        Clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(InvalidGrant, await StatusAsync(host, session.Token));
        Assert.Equal(InvalidGrant, await TurnOffAsync(host, session.Token, Code()));
    }

    [Fact]
    public async Task A_user_who_changed_or_has_none_to_turn_off_is_told_so()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await StatusAsync(host, session.Token));
        Assert.Equal(AccountUnavailable, await TurnOffAsync(host, session.Token, Code()));

        await UpdateUserAsync(x => (x.IsActive, x.LockDownUntil) = (true, Clock.GetUtcNow().UtcDateTime.AddMinutes(1)));

        Assert.Equal(AttemptsExhausted, await TurnOffAsync(host, session.Token, Code()));

        await UpdateUserAsync(x => x.LockDownUntil = null);
        await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (10, Clock.GetUtcNow()));

        Assert.Equal(AttemptsExhausted, await TurnOffAsync(host, session.Token, Code()));

        await UpdatePolicyAsync(x => x.MfaMandatory = true);

        Assert.Equal(ClientDenied, await TurnOffAsync(host, session.Token, Code()));

        await UpdateStateAsync(x => x.ProtectedTotpSecret = null);

        Assert.Equal(Stale, await TurnOffAsync(host, session.Token, Code()));

        await UpdateStateAsync(x => x.SecurityVersion++);

        Assert.Equal(Stale, await StatusAsync(host, session.Token));
    }

    [Theory]
    [InlineData(false, Unavailable)]
    [InlineData(true, Stale)]
    public async Task A_database_that_fails_is_unavailable_and_a_change_at_the_same_time_is_stale(bool conflict, string expected)
    {
        var fault = new CommitFault(conflict);

        using var host = new IdentityHttpHost(fixture, null, null, fault);

        var session = await SignInWithCodeAsync(host);

        fault.On = true;

        Assert.Equal(expected, await StatusAsync(host, session.Token));
        Assert.Equal(expected, await TurnOffAsync(host, session.Token, Code()));
        Assert.Equal(expected, await TurnOffAsync(host, session.Token, "000000"));

        fault.On = false;

        AssertMfaChanged(session, await TurnOffAsync(host, session.Token, Code()));
    }

    [Fact]
    public async Task A_secret_that_cannot_be_opened_is_unavailable()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await SignInWithCodeAsync(host);

        await UpdateStateAsync(x => x.ProtectedTotpSecret = new byte[64]);

        Assert.Equal(Status(enrolled: true), await StatusAsync(host, session.Token));
        Assert.Equal(Unavailable, await TurnOffAsync(host, session.Token, Code()));
    }

    private static string Status(bool enrolled, bool recovery = false, bool mandatory = false) =>
        $$"""200 {"kind":"authenticatorStatus","enrolled":{{Json(enrolled)}},"recoveryRequired":{{Json(recovery)}},"mandatory":{{Json(mandatory)}},"microsoftOnly":false}""";

    private static string Json(bool value) => value ? "true" : "false";

    private static string Step(int step, string expiresAt) =>
        $$$"""200 {"kind":"challenge","challenge":{"step":{{{step}}},"handle":null,"expiresAt":"2026-01-05T{{{expiresAt}}}+00:00","purpose":1,"newAuthenticator":null,"provider":null}}""";

    private static Task<string> StatusAsync(IdentityHttpHost host, string? token) => SendAsync(host, "mfa", token);

    private static Task<string> TurnOffAsync(IdentityHttpHost host, string? token, string code) =>
        SendAsync(host, "mfa/turn-off", token, new TurnOffMfaRequest(code));

    /// <summary>Signs in with a code, and waits for the next one: a code works once.</summary>
    private async Task<TokenDTO> SignInWithCodeAsync(IdentityHttpHost host)
    {
        var (verifier, challenge) = IdentityHttpHost.Pkce();
        var step = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, challenge)).Challenge;
        var session = Assert.IsType<SessionIssued>(await host.CompleteAsync(step.Handle!, Code(), verifier)).Session;

        Clock.Advance(TimeSpan.FromSeconds(30));

        return session;
    }

    private string Code() => new Totp(fixture.FactorSecret).ComputeTotp(Clock.GetUtcNow().UtcDateTime);

    private async Task UpdatePolicyAsync(Action<AuthenticationPolicyState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<AuthenticationPolicyState>().SingleAsync(Ct));

        await db.SaveChangesAsync(Ct);
    }
}
