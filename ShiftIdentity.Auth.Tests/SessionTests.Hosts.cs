using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// What a host that checks and issues inside its own sign-in needs from sessions: derived rotation, its own transaction,
// its checks, its access token, and the sign-ins it made before it used the package.
public sealed partial class SessionTests
{
    [Fact]
    public async Task Two_refreshes_of_one_token_at_once_get_the_same_new_token_so_the_device_keeps_its_session()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));

        var one = await Refresh(first);
        var other = await Refresh(first);

        Assert.Equal(AuthRefreshStatus.Refreshed, one.Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, other.Status);
        Assert.Equal(IDOf(one.Tokens!.RefreshToken), IDOf(other.Tokens!.RefreshToken));

        var row = await Row(one.Session!.ID);

        Assert.Equal(Hash(IDOf(one.Tokens.RefreshToken)), row.RefreshTokenHash);
        Assert.Equal(Hash(IDOf(first)), row.PreviousRefreshTokenHash);

        // Whichever answer the device kept, it is the session's token.
        clock.Advance(TimeSpan.FromMinutes(1));

        var next = await Refresh(one.Tokens.RefreshToken);

        Assert.Equal(AuthRefreshStatus.Refreshed, next.Status);
        Assert.NotEqual(IDOf(one.Tokens.RefreshToken), IDOf(next.Tokens!.RefreshToken));
    }

    [Fact]
    public async Task Sessions_need_a_refresh_token_key_of_at_least_32_bytes_with_rotation_or_without()
    {
        await using var db = NewDb();

        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.RefreshTokenKey = null)));
        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.RefreshTokenKey = new byte[31])));

        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o =>
        {
            o.RotateRefreshTokens = false;
            o.RefreshTokenKey = null;
        })));
    }

    [Fact]
    public async Task In_the_hosts_transaction_a_session_reads_the_hosts_pending_changes_and_commits_with_it_or_not_at_all()
    {
        var options = Options(o => o.HostTransactions = true);

        await using (var db = NewDb())
        {
            var account = await db.Accounts.SingleAsync(x => x.ID == 1, Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => Sessions(db, options).SignInAsync(account, Phone, Ct));

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            // The host raised the version in the same change: the new session signs in with it.
            (await db.States.SingleAsync(Ct)).SecurityVersion = 2;

            var signedIn = await Sessions(db, options).SignInAsync(account, Phone, Ct);

            Assert.Equal(2, signedIn.Session!.SecurityVersion);

            await transaction.RollbackAsync(Ct);
        }

        Assert.Equal(0, await Count(1));
        Assert.Equal(1, await Version(1));

        string token;

        await using (var db = NewDb())
        {
            var account = await db.Accounts.SingleAsync(x => x.ID == 1, Ct);

            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            token = (await Sessions(db, options).SignInAsync(account, Phone, Ct)).Tokens!.RefreshToken;

            await transaction.CommitAsync(Ct);
        }

        await using (var db = NewDb())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var refreshed = await Sessions(db, options).RefreshAsync(token, Ct);

            Assert.Equal(AuthRefreshStatus.Refreshed, refreshed.Status);

            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1, await Count(1));
    }

    [Fact]
    public async Task A_hosts_check_holds_a_refresh_without_changing_anything_or_ends_the_session_with_its_reason()
    {
        var signedIn = await SignIn();
        var token = signedIn.Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));

        var held = await RefreshWith(token, new() { Check = (_, _) => ValueTask.FromResult(AuthRefreshCheck.Hold) });

        Assert.Equal(AuthRefreshStatus.Held, held.Status);
        Assert.Null(held.Tokens);

        var row = await Row(signedIn.Session!.ID);

        Assert.Equal(Now, row.LastSeenAt);
        Assert.Equal(Hash(IDOf(token)), row.RefreshTokenHash);

        var hostReason = SessionRevokeReason.HostReasons + 1;
        var ended = await RefreshWith(token, new() { Check = (_, _) => ValueTask.FromResult(AuthRefreshCheck.End(hostReason)) });

        Assert.Equal(AuthRefreshStatus.Ended, ended.Status);
        Assert.Equal(hostReason, ended.Reason);
        Assert.Equal(hostReason, (await Row(row.ID)).RevokeReason);
    }

    [Fact]
    public async Task The_host_shapes_the_access_token_which_never_outlives_its_session()
    {
        var hooks = new AuthSessionHooks<Device, Account>
        {
            Describe = session => session.ExpiresAt = Now.AddMinutes(5),
            AccessToken = (_, _) => new("account-key", [new Claim("team", "a")])
            {
                Audience = "app-2",
            },
        };

        AuthSignInResult<Device> signedIn;

        await using (var db = NewDb())
        {
            var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.ID == 1, Ct);

            signedIn = await Sessions(db).SignInAsync(account, Phone, hooks, Ct);
        }

        var tokens = signedIn.Tokens!;
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokens.AccessToken);

        Assert.Equal("account-key", jwt.Subject);
        Assert.Equal(["app-2"], jwt.Audiences);
        Assert.Equal(signedIn.Session!.ID.ToString(), jwt.Claims.Single(x => x.Type == "sid").Value);
        Assert.Equal("a", jwt.Claims.Single(x => x.Type == "team").Value);
        Assert.DoesNotContain(jwt.Claims, x => x.Type == ClaimTypes.Name);
        Assert.Equal(Now.AddMinutes(5), tokens.AccessTokenExpiresAt);
        Assert.Equal(Now.AddMinutes(5), tokens.RefreshTokenExpiresAt);
        Assert.Equal(Now.AddMinutes(5), (await Row(signedIn.Session.ID)).ExpiresAt);

        // Without a deadline of the host's: the earliest of the absolute, idle and token lifetimes.
        var plain = (await SignIn(device: Tablet)).Tokens!;

        Assert.Equal(Now.AddDays(14), plain.RefreshTokenExpiresAt);

        var sid = new AuthSessionHooks<Device, Account>
        {
            AccessToken = (_, _) => new("account-key", [new Claim("sid", "1")]),
        };

        await using (var db = NewDb())
        {
            var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.ID == 1, Ct);

            await Assert.ThrowsAsync<InvalidOperationException>(() => Sessions(db).SignInAsync(account, null, sid, Ct));
        }
    }

    [Fact]
    public async Task An_old_sign_in_is_adopted_once_and_every_old_token_of_it_gets_the_same_token()
    {
        var first = await Adopt(1, "sign-in-1");
        var again = await Adopt(1, "sign-in-1");
        var another = await Adopt(1, "sign-in-2");

        Assert.Equal(AuthRefreshStatus.Refreshed, first.Status);
        Assert.Equal(first.Session!.ID, again.Session!.ID);
        Assert.Equal(IDOf(first.Tokens!.RefreshToken), IDOf(again.Tokens!.RefreshToken));
        Assert.NotEqual(first.Session.ID, another.Session!.ID);
        Assert.Equal("web", (await Row(first.Session.ID)).Platform);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes("sign-in-1")), (await Row(first.Session.ID)).AdoptionKey);

        // The adopted token refreshes like any other, rotation on: an old token repeated inside the window lands on the
        // rotation's result, and after it no longer reaches the session, which goes on.
        clock.Advance(TimeSpan.FromMinutes(1));

        var rotated = await Refresh(first.Tokens.RefreshToken);
        var repeated = await Adopt(1, "sign-in-1");

        Assert.Equal(IDOf(rotated.Tokens!.RefreshToken), IDOf(repeated.Tokens!.RefreshToken));

        clock.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Adopt(1, "sign-in-1")).Status);
        Assert.Null((await Row(first.Session.ID)).RevokedAt);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(rotated.Tokens.RefreshToken)).Status);
    }

    [Fact]
    public async Task Without_rotation_an_adopted_sign_in_keeps_its_one_token()
    {
        var options = Options(o => o.RotateRefreshTokens = false);

        var adopted = await Adopt(1, "sign-in-1", options);
        var token = adopted.Tokens!.RefreshToken;

        Assert.Equal(IDOf(token), IDOf((await Refresh(token, options)).Tokens!.RefreshToken));
        Assert.Equal(IDOf(token), IDOf((await Adopt(1, "sign-in-1", options)).Tokens!.RefreshToken));
    }

    [Fact]
    public async Task Adoption_needs_an_account_that_can_sign_in_and_does_not_reopen_an_ended_session()
    {
        await Change(db => db.Accounts.Single(x => x.ID == 2).Blocked = true);

        var blocked = await Adopt(2, "sign-in-1");

        Assert.Equal(AuthRefreshStatus.Ended, blocked.Status);
        Assert.Equal(SessionRevokeReason.AccountUnavailable, blocked.Reason);

        var adopted = await Adopt(1, "sign-in-1");

        await using (var db = NewDb())
        {
            await Sessions(db).RevokeAsync(1, adopted.Session!.ID, SessionRevokeReason.SignedOut, Ct);
        }

        var ended = await Adopt(1, "sign-in-1");

        Assert.Equal(AuthRefreshStatus.Ended, ended.Status);
        Assert.Equal(SessionRevokeReason.SignedOut, ended.Reason);
    }

    [Fact]
    public async Task A_session_behind_the_accounts_security_version_is_not_listed_as_live()
    {
        var signedIn = await SignIn();

        await Change(db => db.States.Single(x => x.AccountKey == 1).SecurityVersion = 2);

        await using var db = NewDb();

        Assert.Empty(await Sessions(db).ListAsync(1, Ct));
        Assert.False(await Sessions(db).IsLiveAsync(1, signedIn.Session!.ID, Ct));
    }

    [Fact]
    public async Task With_deleted_ended_sessions_a_sign_out_removes_the_row_and_its_token_finds_no_session()
    {
        var options = Options(o => o.DeleteEndedSessions = true);

        var phone = await SignIn(device: Phone, options: options);
        var tablet = await SignIn(device: Tablet, options: options);
        var laptop = await SignIn(device: "laptop-1", options: options);

        await using (var db = NewDb())
            Assert.True(await Sessions(db, options).SignOutAsync(phone.Tokens!.RefreshToken, Ct));

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(phone.Tokens.RefreshToken, options)).Status);

        await using (var db = NewDb())
        {
            var others = await Sessions(db, options).SignOutOthersAsync(tablet.Tokens!.RefreshToken, Ct);

            Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, others.Status);
            Assert.Equal(1, others.SignedOut);
        }

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(laptop.Tokens!.RefreshToken, options)).Status);
        Assert.Equal(1, await Count(1));
    }

    [Fact]
    public async Task With_deleted_ended_sessions_a_refresh_past_the_idle_timeout_or_a_reused_token_removes_the_row()
    {
        var options = Options(o => o.DeleteEndedSessions = true);

        var idle = await SignIn(device: Phone, options: options);
        var reused = await SignIn(device: Tablet, options: options);

        var rotated = await Refresh(reused.Tokens!.RefreshToken, options);

        rotated = await Refresh(rotated.Tokens!.RefreshToken, options);

        clock.Advance(TimeSpan.FromSeconds(11));

        var replayed = await Refresh(reused.Tokens.RefreshToken, options);

        Assert.Equal(AuthRefreshStatus.Ended, replayed.Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, replayed.Reason);
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(rotated.Tokens!.RefreshToken, options)).Status);

        clock.Advance(TimeSpan.FromDays(15));

        var expired = await Refresh(idle.Tokens!.RefreshToken, options);

        Assert.Equal(AuthRefreshStatus.Ended, expired.Status);
        Assert.Equal(SessionRevokeReason.Idle, expired.Reason);
        Assert.Equal(0, await Count(1));
    }

    [Fact]
    public async Task With_deleted_ended_sessions_a_sign_in_removes_the_rows_behind_the_security_version()
    {
        var options = Options(o => o.DeleteEndedSessions = true);

        var phone = await SignIn(device: Phone, options: options);
        var tablet = await SignIn(device: Tablet, options: options);

        await Change(db => db.States.Single(x => x.AccountKey == 1).SecurityVersion = 2);

        var laptop = await SignIn(device: "laptop-1", options: options);

        Assert.Equal(1, await Count(1));
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(phone.Tokens!.RefreshToken, options)).Status);
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(tablet.Tokens!.RefreshToken, options)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(laptop.Tokens!.RefreshToken, options)).Status);
    }

    [Fact]
    public async Task The_hosts_own_values_are_in_every_refresh_token_and_come_from_the_session_and_the_account()
    {
        var hooks = new AuthSessionHooks<Device, Account>
        {
            RefreshTokenClaims = (session, account) => [new("host_device", $"{account.ID}:{session.ID}")],
        };

        await using var db = NewDb();

        var reader = AuthRefreshTokens.ForSessions(new(), RefreshKey, db.Model.FindEntityType(typeof(Device))!.GetSchemaQualifiedTableName()!);

        void Check(AuthTokens? tokens, long sessionID)
        {
            var read = reader.Read(tokens!.RefreshToken, clock.GetUtcNow());

            Assert.NotNull(read);
            Assert.Equal((1, sessionID, tokens.RefreshTokenID), (read.AccountID, read.SessionID, read.TokenID));
            Assert.Equal($"1:{sessionID}", Assert.Single(read.Claims, x => x.Type == "host_device").Value);
        }

        var signedIn = await SignIn();
        var refreshed = await RefreshWith(signedIn.Tokens!.RefreshToken, hooks);

        Check(refreshed.Tokens, signedIn.Session!.ID);

        var others = await Sessions(db).SignOutOthersAsync(refreshed.Tokens!.RefreshToken, hooks, Ct);

        Check(others.Tokens, signedIn.Session.ID);
    }

    [Fact]
    public async Task A_value_of_the_hosts_that_uses_the_packages_own_name_issues_nothing_and_leaves_the_token_working()
    {
        var signedIn = await SignIn();

        await Assert.ThrowsAsync<InvalidOperationException>(() => RefreshWith(signedIn.Tokens!.RefreshToken, new()
        {
            RefreshTokenClaims = (_, _) => [new("sid", "2")],
        }));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(signedIn.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_signed_token_that_names_no_session_is_the_hosts_to_accept_and_the_sessions_refuse_it()
    {
        var format = new AuthRefreshTokenFormat { SigningKey = RefreshKey };
        var options = Options(o => o.RefreshTokenFormat = format);

        var signedIn = await SignIn(options: options);

        var token = new AuthRefreshTokens(format).Write(new(1, null, "no-session", clock.GetUtcNow().AddDays(1)), clock.GetUtcNow());

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh(token, options)).Status);

        await using (var db = NewDb())
            Assert.False(await Sessions(db, options).SignOutAsync(token, Ct));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(signedIn.Tokens!.RefreshToken, options)).Status);
    }

    private async Task<AuthRefreshResult<Device>> RefreshWith(string token, AuthSessionHooks<Device, Account> hooks)
    {
        await using var db = NewDb();

        return await Sessions(db).RefreshAsync(token, hooks, Ct);
    }

    private async Task<AuthRefreshResult<Device>> Adopt(long accountID, string key, AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.ID == accountID, Ct);

        var hooks = new AuthSessionHooks<Device, Account>
        {
            Describe = session => session.Platform = "web",
        };

        return await Sessions(db, options).AdoptAsync(account, key, hooks, Ct);
    }

    private async Task<int> Count(long accountID)
    {
        await using var db = NewDb();

        return await db.Devices.CountAsync(x => x.AccountID == accountID, Ct);
    }

    private async Task<long> Version(long accountID)
    {
        await using var db = NewDb();

        return (await db.States.SingleAsync(x => x.AccountKey == accountID, Ct)).SecurityVersion;
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
