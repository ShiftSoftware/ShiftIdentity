using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// The signed refresh token, and which of a session's tokens still refresh: the current one, the one before it while the
// answer that replaced it may be lost, and no older one.
public sealed partial class SessionTests
{
    [Fact]
    public async Task A_lost_answer_can_be_asked_for_once_more_whenever_the_device_comes_back()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;
        var lost = await Refresh(first);

        clock.Advance(TimeSpan.FromDays(1));

        var retried = await Refresh(first);

        Assert.Equal(AuthRefreshStatus.Refreshed, retried.Status);
        Assert.Equal(IDOf(lost.Tokens!.RefreshToken), IDOf(retried.Tokens!.RefreshToken));

        // Two tabs that retry at once.
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(IDOf(lost.Tokens.RefreshToken), IDOf((await Refresh(first)).Tokens!.RefreshToken));

        // The next refresh goes through, so the lost answer after it can be asked for again.
        clock.Advance(TimeSpan.FromDays(1));

        var arrived = (await Refresh(retried.Tokens.RefreshToken)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(1));

        var next = await Refresh(arrived);

        clock.Advance(TimeSpan.FromDays(1));

        var retriedNext = await Refresh(arrived);

        Assert.Equal(AuthRefreshStatus.Refreshed, retriedNext.Status);
        Assert.Equal(IDOf(next.Tokens!.RefreshToken), IDOf(retriedNext.Tokens!.RefreshToken));
    }

    // Also how a stolen token one behind the device's is noticed: it needs the retry at every refresh.
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task Lost_answers_on_two_refreshes_in_a_row_end_the_session(int windowSeconds)
    {
        var options = Options(o => o.ReuseGraceWindow = TimeSpan.FromSeconds(windowSeconds));
        var first = (await SignIn(options: options)).Tokens!.RefreshToken;

        await Refresh(first, options);

        clock.Advance(TimeSpan.FromMinutes(1));

        var second = (await Refresh(first, options)).Tokens!.RefreshToken;

        // Another tab that retries in the same window.
        clock.Advance(TimeSpan.FromSeconds(windowSeconds));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(first, options)).Status);

        clock.Advance(TimeSpan.FromMinutes(1));

        var third = (await Refresh(second, options)).Tokens!.RefreshToken;

        // Two tabs are still no lost answer.
        clock.Advance(TimeSpan.FromSeconds(windowSeconds));
        Assert.Equal(IDOf(third), IDOf((await Refresh(second, options)).Tokens!.RefreshToken));

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(second, options)).Reason);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(third, options)).Reason);
    }

    [Fact]
    public async Task A_retry_made_while_rotation_was_off_counts_for_the_next_refresh()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn()).Tokens!.RefreshToken;

        await Refresh(first);
        clock.Advance(TimeSpan.FromMinutes(1));

        var second = (await Refresh(first, off)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second)).Status);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(second)).Reason);
    }

    [Fact]
    public async Task A_lost_answer_to_an_old_format_token_counts_for_the_next_refresh()
    {
        var options = Options(o => o.LegacyRefreshTokens = legacy);
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        await Refresh("old-token", options);
        clock.Advance(TimeSpan.FromMinutes(1));

        var second = (await Refresh("old-token", options)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second, options)).Status);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(second, options)).Reason);
    }

    [Fact]
    public async Task Two_tabs_at_one_refresh_do_not_use_up_the_retry_of_the_next()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromSeconds(10));
        await Refresh(first);

        await Refresh(second);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second)).Status);
    }

    [Fact]
    public async Task Signing_out_the_others_does_not_use_up_the_retry_of_the_next_refresh()
    {
        var phone = await SignIn();

        clock.Advance(TimeSpan.FromMinutes(5));

        var token = (await SignOutOthers(phone.Tokens!.RefreshToken)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));
        await Refresh(token);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(token)).Status);
    }

    [Fact]
    public async Task A_refresh_that_went_through_while_rotation_was_off_allows_the_next_retry()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn()).Tokens!.RefreshToken;

        await Refresh(first);
        clock.Advance(TimeSpan.FromMinutes(1));

        var second = (await Refresh(first)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));
        await Refresh(second, off);
        clock.Advance(TimeSpan.FromMinutes(1));

        await Refresh(second);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second)).Status);
    }

    [Fact]
    public async Task A_second_lost_answer_ends_the_session()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(first)).Status);

        clock.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first)).Reason);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(second)).Reason);
    }

    [Fact]
    public async Task A_replaced_token_ends_the_session_once_the_new_one_was_used()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;
        var third = (await Refresh(second)).Tokens!.RefreshToken;

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first)).Reason);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(third)).Reason);
    }

    [Fact]
    public async Task A_check_that_holds_the_retry_does_not_use_it_up()
    {
        var signedIn = await SignIn();
        var first = signedIn.Tokens!.RefreshToken;

        await Refresh(first);

        clock.Advance(TimeSpan.FromMinutes(1));

        await using (var db = NewDb())
        {
            var held = await Sessions(db).RefreshAsync(
                first,
                new AuthSessionHooks<Device, Account> { Check = (_, _) => ValueTask.FromResult(AuthRefreshCheck.Hold) },
                Ct);

            Assert.Equal(AuthRefreshStatus.Held, held.Status);
        }

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(first)).Status);
    }

    [Fact]
    public async Task A_token_rotated_before_the_one_retry_existed_gets_none()
    {
        var signedIn = await SignIn();
        var first = signedIn.Tokens!.RefreshToken;

        await Refresh(first);

        // How a rotation wrote the row before: the end of the window.
        await Change(db => db.Devices.Single(x => x.ID == signedIn.Session!.ID).PreviousRefreshTokenValidUntil = Now.AddSeconds(10));

        clock.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first)).Reason);
    }

    [Fact]
    public async Task Turning_rotation_on_or_off_signs_nobody_out()
    {
        var off = Options(o => o.RotateRefreshTokens = false);

        var token = (await SignIn(options: off)).Tokens!.RefreshToken;

        token = (await Refresh(token, off)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(1));

        var rotated = (await Refresh(token)).Tokens!.RefreshToken;

        Assert.NotEqual(IDOf(token), IDOf(rotated));

        clock.Advance(TimeSpan.FromDays(1));

        var kept = await Refresh(rotated, off);

        Assert.Equal(AuthRefreshStatus.Refreshed, kept.Status);
        Assert.Equal(IDOf(rotated), IDOf(kept.Tokens!.RefreshToken));
    }

    [Fact]
    public async Task Without_rotation_a_token_renewed_meanwhile_keeps_working_past_its_own_expiry()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var token = (await SignIn(options: off)).Tokens!.RefreshToken;

        // The app keeps the first answer's token; the session is used every ten days, so its idle end moves.
        clock.Advance(TimeSpan.FromDays(10));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(token, off)).Status);

        clock.Advance(TimeSpan.FromDays(10));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(token, off)).Status);
    }

    [Fact]
    public async Task A_replaced_or_older_token_past_its_own_expiry_is_refused_and_ends_nothing()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(10));

        var second = (await Refresh(first)).Tokens!.RefreshToken;

        // The first token was good for 14 days of no use; the second one is still good.
        clock.Advance(TimeSpan.FromDays(5));

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(first)).Status);

        var third = (await Refresh(second)).Tokens!.RefreshToken;

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(first)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(third)).Status);
    }

    [Fact]
    public async Task A_forged_or_changed_token_is_refused_and_ends_nothing()
    {
        var victim = await SignIn();
        var other = await SignIn(accountID: 2, device: Tablet);
        var good = victim.Tokens!.RefreshToken;
        var parts = good.Split('.');

        var otherParts = other.Tokens!.RefreshToken.Split('.');

        string[] bad =
        [
            // Another session's payload under this signature, and this payload under the other's.
            $"{parts[0]}.{otherParts[1]}.{parts[2]}",
            $"{parts[0]}.{parts[1]}.{otherParts[2]}",
            // No signature, the token ID alone, and one signed with the host's key itself.
            $"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""")}.{parts[1]}.",
            IDOf(good),
            Forge(victim.Session!.ID, RefreshKey),
            Forge(victim.Session.ID, RandomNumberGenerator.GetBytes(32)),
            // The session's own access token.
            victim.Tokens.AccessToken,
        ];

        foreach (var token in bad)
            Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(token)).Status);

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(good)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(other.Tokens.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_refresh_token_is_not_an_access_token()
    {
        var tokens = (await SignIn()).Tokens!;

        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = false,
            IssuerSigningKeys = keys.ValidationKeys,
        };

        new JwtSecurityTokenHandler().ValidateToken(tokens.AccessToken, parameters, out _);

        Assert.ThrowsAny<SecurityTokenException>(() =>
            new JwtSecurityTokenHandler().ValidateToken(tokens.RefreshToken, parameters, out _));
    }

    [Fact]
    public async Task A_session_without_any_limit_gets_a_refresh_token_without_an_expiry()
    {
        var options = Options(o =>
        {
            o.RefreshTokenLifetime = null;
            o.IdleTimeout = null;
            o.AbsoluteLifetime = null;
        });

        var token = (await SignIn(options: options)).Tokens!.RefreshToken;

        Assert.Null(new JwtSecurityTokenHandler().ReadJwtToken(token).Payload.Expiration);

        clock.Advance(TimeSpan.FromDays(3650));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(token, options)).Status);
    }

    [Fact]
    public async Task A_token_of_one_account_or_of_another_kind_of_session_ends_nothing_elsewhere()
    {
        var signedIn = await SignIn();

        // Signed with the right key for the right session, but for another account.
        await using var db = NewDb();

        var tokens = AuthRefreshTokens.ForSessions(new(), RefreshKey, db.Model.FindEntityType(typeof(Device))!.GetSchemaQualifiedTableName()!);
        var otherTable = AuthRefreshTokens.ForSessions(new(), RefreshKey, "Staff");

        Assert.Equal(signedIn.Session!.ID, tokens.Read(signedIn.Tokens!.RefreshToken, Now)!.SessionID);

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(tokens.Write(new(2, signedIn.Session.ID, "guess", null), Now))).Status);
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(otherTable.Write(new(1, signedIn.Session.ID, "guess", null), Now))).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(signedIn.Tokens.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_lost_answer_is_given_once_more_after_rotation_is_turned_off_too()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn()).Tokens!.RefreshToken;
        var lost = await Refresh(first);

        clock.Advance(TimeSpan.FromMinutes(1));

        var retried = await Refresh(first, off);

        Assert.Equal(lost.Tokens!.RefreshTokenID, retried.Tokens?.RefreshTokenID);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first, off)).Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_token_used_while_rotation_was_off_leaves_no_retry(bool rotate)
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn()).Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second, off)).Status);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first, Options(o => o.RotateRefreshTokens = rotate))).Reason);
    }

    [Fact]
    public async Task An_old_format_token_two_rotations_old_does_not_bring_the_session_back()
    {
        var options = Options(o => o.LegacyRefreshTokens = legacy);
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        var second = (await Refresh("old-token", options)).Tokens!.RefreshToken;

        await Refresh(second, options);

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh("old-token", options)).Reason);
    }

    [Fact]
    public async Task Two_tabs_with_a_token_past_its_own_expiry_both_refresh_when_rotation_is_turned_on()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var token = (await SignIn(options: off)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(10));
        await Refresh(token, off);
        clock.Advance(TimeSpan.FromDays(10));

        var one = await Refresh(token);
        var other = await Refresh(token);

        Assert.Equal(AuthRefreshStatus.Refreshed, one.Status);
        Assert.Equal(one.Tokens!.RefreshTokenID, other.Tokens?.RefreshTokenID);
    }

    [Fact]
    public async Task Without_a_reuse_window_the_one_retry_remains()
    {
        var options = Options(o => o.ReuseGraceWindow = TimeSpan.Zero);
        var first = (await SignIn(options: options)).Tokens!.RefreshToken;
        var lost = await Refresh(first, options);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(lost.Tokens!.RefreshTokenID, (await Refresh(first, options)).Tokens?.RefreshTokenID);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(first, options)).Reason);
    }

    [Fact]
    public async Task A_sign_out_takes_the_sessions_own_token_even_expired_and_no_older_one()
    {
        var off = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn(options: off)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(10));
        await Refresh(first, off);
        clock.Advance(TimeSpan.FromDays(5));

        await using (var db = NewDb())
            Assert.True(await Sessions(db).SignOutAsync(first, Ct));

        var old = (await SignIn()).Tokens!.RefreshToken;
        var current = (await Refresh((await Refresh(old)).Tokens!.RefreshToken)).Tokens!.RefreshToken;

        await using (var db = NewDb())
        {
            Assert.False(await Sessions(db).SignOutAsync(old, Ct));
            Assert.True(await Sessions(db).SignOutAsync(current, Ct));
        }
    }

    [Fact]
    public async Task A_host_that_signs_its_own_refresh_token_refreshes_and_signs_out_by_what_the_token_names()
    {
        var signedIn = await SignIn();
        var id = signedIn.Session!.ID;
        var first = signedIn.Tokens!.RefreshTokenID!;

        var second = (await RefreshByID(1, id, first)).Tokens!.RefreshTokenID!;

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(second, (await RefreshByID(1, id, first)).Tokens!.RefreshTokenID);

        // Another account's session, or none, is not found.
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await RefreshByID(2, id, second)).Status);
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await RefreshByID(1, id + 100, second)).Status);

        var third = (await RefreshByID(1, id, second)).Tokens!.RefreshTokenID!;

        await using (var db = NewDb())
        {
            Assert.False(await Sessions(db).SignOutAsync(1, id, first, Ct));
            Assert.False(await Sessions(db).SignOutAsync(2, id, third, Ct));
        }

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await RefreshByID(1, id, first)).Reason);

        var again = await SignIn();

        await using (var db = NewDb())
            Assert.True(await Sessions(db).SignOutAsync(1, again.Session!.ID, again.Tokens!.RefreshTokenID!, Ct));
    }

    private async Task<AuthRefreshResult<Device>> RefreshByID(long accountID, long sessionID, string tokenID)
    {
        await using var db = NewDb();

        return await Sessions(db).RefreshAsync(accountID, sessionID, tokenID, new AuthSessionHooks<Device, Account>(), Ct);
    }

    // A refresh token's own ID.
    private static string IDOf(string refreshToken) => new JwtSecurityTokenHandler().ReadJwtToken(refreshToken).Id;

    private static string Forge(long sessionID, byte[] key) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims: [new("sub", "1"), new("sid", sessionID.ToString()), new("jti", "guess")],
            signingCredentials: new(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256)));
}
