using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using Xunit;
using Keys = ShiftIdentity.Auth.Tests.TestKeys;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed partial class SessionTests : IAsyncLifetime
{
    private const string Issuer = "https://identity.example.com";
    private const string Phone = "phone-1";
    private const string Tablet = "tablet-1";

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestClock clock = new(Now);
    private readonly SigningKeyRing keys = new(new() { PrivateKeyBase64 = Keys.First.PrivateBase64 });
    private readonly FakeLegacyTokens legacy = new();

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Accounts.AddRange(
            new Account { ID = 1 },
            new Account { ID = 2 });

        db.States.Add(new AccountState
        {
            AccountKey = 1,
            SecurityVersion = 1,
        });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private static readonly byte[] RefreshKey = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();

    private SessionDb NewDb() => new(new DbContextOptionsBuilder<SessionDb>().UseSqlite(connection).Options);

    private static AuthSessionOptions<Account> Options(Action<AuthSessionOptions<Account>>? change = null)
    {
        var options = new AuthSessionOptions<Account>
        {
            Issuer = Issuer,
            Audience = "example-api",
            Claims = new HostClaims(),
            RefreshTokenKey = RefreshKey,
        };

        options.UseSecurityState<AccountState>();

        change?.Invoke(options);

        return options;
    }

    private AuthSessions<Device, Account> Sessions(SessionDb db, AuthSessionOptions<Account>? options = null) =>
        new(db, keys, options ?? Options())
        {
            Clock = clock,
        };

    private async Task<AuthSignInResult<Device>> SignIn(long accountID = 1, string? device = Phone, AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        var account = await db.Accounts.AsNoTracking().SingleAsync(x => x.ID == accountID, Ct);

        return await Sessions(db, options).SignInAsync(account, device, Ct, session => session.Platform = "android");
    }

    private async Task<AuthRefreshResult<Device>> Refresh(string token, AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        return await Sessions(db, options).RefreshAsync(token, Ct, session => session.AppVersion = "2.0");
    }

    private async Task<Device> Row(long id)
    {
        await using var db = NewDb();

        return await db.Devices.AsNoTracking().SingleAsync(x => x.ID == id, Ct);
    }

    private async Task Change(Action<SessionDb> change)
    {
        await using var db = NewDb();

        change(db);

        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task A_sign_in_stores_the_token_hash_only_and_issues_the_package_and_host_claims()
    {
        var result = await SignIn();

        Assert.Equal(AuthSignInStatus.SignedIn, result.Status);

        var tokens = result.Tokens!;
        var row = await Row(result.Session!.ID);

        var refresh = new JwtSecurityTokenHandler().ReadJwtToken(tokens.RefreshToken);

        Assert.Equal(["exp", "iat", "jti", "sid", "sub"], refresh.Claims.Select(x => x.Type).Order());
        Assert.Equal(row.ID.ToString(), refresh.Claims.Single(x => x.Type == "sid").Value);
        Assert.Equal("1", refresh.Subject);
        Assert.Equal(43, refresh.Id.Length);
        Assert.Equal(refresh.Id, tokens.RefreshTokenID);
        Assert.Equal(Now.AddDays(14), tokens.RefreshTokenExpiresAt);
        Assert.Equal(Now.AddDays(14).UtcDateTime, refresh.ValidTo);
        Assert.Equal(Hash(refresh.Id), row.RefreshTokenHash);
        Assert.Equal(1, row.AccountID);
        Assert.Equal(Phone, row.DeviceID);
        Assert.Equal("android", row.Platform);
        Assert.Equal(Now, row.SignedInAt);
        Assert.Equal(Now, row.LastSeenAt);
        Assert.Equal(Now.AddDays(90), row.ExpiresAt);
        Assert.Equal(1, row.SecurityVersion);
        Assert.Null(row.RevokedAt);
        Assert.Equal(8, row.RowVersion.Length);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokens.AccessToken);

        Assert.Equal(keys.CurrentKeyId, jwt.Header.Kid);
        Assert.Equal(Issuer, jwt.Issuer);
        Assert.Equal("example-api", Assert.Single(jwt.Audiences));
        Assert.Equal("1", jwt.Subject);
        Assert.Equal(row.ID.ToString(), jwt.Claims.Single(x => x.Type == "sid").Value);
        Assert.Equal(32, jwt.Id.Length);
        Assert.Equal(Now.ToUnixTimeSeconds().ToString(), jwt.Claims.Single(x => x.Type == "iat").Value);
        Assert.Equal(Now.AddMinutes(15), tokens.AccessTokenExpiresAt);
        Assert.Equal(Now.AddMinutes(15).UtcDateTime, jwt.ValidTo);
        Assert.Equal("Example Account", jwt.Claims.Single(x => x.Type == ClaimTypes.Name).Value);
    }

    [Fact]
    public async Task Each_refresh_rotates_the_token_and_the_replaced_one_still_works_inside_the_grace_window()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(10));

        var refreshed = await Refresh(first);

        Assert.Equal(AuthRefreshStatus.Refreshed, refreshed.Status);

        var second = refreshed.Tokens!.RefreshToken;
        var row = await Row(refreshed.Session!.ID);

        Assert.NotEqual(IDOf(first), IDOf(second));
        Assert.Equal(Hash(IDOf(first)), row.PreviousRefreshTokenHash);
        Assert.Equal(Now.AddMinutes(10), row.RotatedAt);
        Assert.Equal(Now.AddMinutes(10), row.LastSeenAt);
        Assert.Equal("2.0", row.AppVersion);

        // Two refreshes sent at once: the replaced token gets a pair too, and nothing ends.
        clock.Advance(TimeSpan.FromSeconds(10));

        var concurrent = await Refresh(first);

        Assert.Equal(AuthRefreshStatus.Refreshed, concurrent.Status);
        Assert.Null((await Row(row.ID)).RevokedAt);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(concurrent.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_token_older_than_the_replaced_one_ends_the_session_at_any_time()
    {
        var first = (await SignIn()).Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;
        var third = (await Refresh(second)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromSeconds(11));

        var reused = await Refresh(first);

        Assert.Equal(AuthRefreshStatus.Ended, reused.Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, reused.Reason);

        var row = await Row(reused.Session!.ID);

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, row.RevokeReason);
        Assert.Equal(Now.AddSeconds(11), row.RevokedAt);

        // The thief and the owner are both out: the current token no longer refreshes.
        var current = await Refresh(third);

        Assert.Equal(AuthRefreshStatus.Ended, current.Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, current.Reason);
    }

    [Fact]
    public async Task Without_rotation_the_same_token_comes_back_and_keeps_working()
    {
        var options = Options(o => o.RotateRefreshTokens = false);
        var token = (await SignIn(options: options)).Tokens!.RefreshToken;

        for (var i = 0; i < 3; i++)
        {
            clock.Advance(TimeSpan.FromDays(1));

            var result = await Refresh(token, options);

            Assert.Equal(AuthRefreshStatus.Refreshed, result.Status);
            Assert.Equal(IDOf(token), IDOf(result.Tokens!.RefreshToken));
            Assert.Null((await Row(result.Session!.ID)).PreviousRefreshTokenHash);
        }
    }

    [Fact]
    public async Task An_unknown_token_is_refused_without_ending_anything()
    {
        var session = (await SignIn()).Session!;

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await Refresh("not-a-token")).Status);
        Assert.Null((await Row(session.ID)).RevokedAt);
    }

    [Fact]
    public async Task The_absolute_lifetime_ends_the_session()
    {
        var token = (await SignIn()).Tokens!.RefreshToken;

        // Refreshed every week, so neither the idle timeout nor the token's lifetime is reached.
        for (var day = 7; day < 90; day += 7)
        {
            clock.Now = Now.AddDays(day);

            token = (await Refresh(token)).Tokens!.RefreshToken;
        }

        clock.Now = Now.AddDays(90);

        var result = await Refresh(token);

        Assert.Equal(AuthRefreshStatus.Ended, result.Status);
        Assert.Equal(SessionRevokeReason.Expired, result.Reason);
    }

    [Fact]
    public async Task The_idle_timeout_ends_a_session_not_used_for_too_long()
    {
        var token = (await SignIn()).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromDays(14));

        var result = await Refresh(token);

        Assert.Equal(AuthRefreshStatus.Ended, result.Status);
        Assert.Equal(SessionRevokeReason.Idle, result.Reason);
    }

    [Fact]
    public async Task The_refresh_token_lifetime_ends_a_session_whose_token_is_never_replaced()
    {
        var options = Options(o =>
        {
            o.RotateRefreshTokens = false;
            o.IdleTimeout = null;
        });

        var token = (await SignIn(options: options)).Tokens!.RefreshToken;

        for (var day = 10; day < 30; day += 10)
        {
            clock.Now = Now.AddDays(day);

            Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(token, options)).Status);
        }

        clock.Now = Now.AddDays(30);

        var result = await Refresh(token, options);

        Assert.Equal(AuthRefreshStatus.Ended, result.Status);
        Assert.Equal(SessionRevokeReason.Expired, result.Reason);
    }

    [Fact]
    public async Task With_every_limit_off_a_session_never_expires()
    {
        var options = Options(o =>
        {
            o.RotateRefreshTokens = false;
            o.RefreshTokenLifetime = null;
            o.IdleTimeout = null;
            o.AbsoluteLifetime = null;
        });

        var signedIn = await SignIn(options: options);

        Assert.Null((await Row(signedIn.Session!.ID)).ExpiresAt);

        clock.Advance(TimeSpan.FromDays(3650));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(signedIn.Tokens!.RefreshToken, options)).Status);
    }

    [Fact]
    public async Task An_account_that_can_no_longer_sign_in_is_refused_and_its_session_ends()
    {
        var token = (await SignIn()).Tokens!.RefreshToken;

        await Change(db => db.Accounts.Single(x => x.ID == 1).Blocked = true);

        var result = await Refresh(token);

        Assert.Equal(AuthRefreshStatus.Ended, result.Status);
        Assert.Equal(SessionRevokeReason.AccountUnavailable, result.Reason);

        var refused = await SignIn();

        Assert.Equal(AuthSignInStatus.AccountUnavailable, refused.Status);
        Assert.Null(refused.Session);

        await using var db = NewDb();

        Assert.Equal(1, await db.Devices.CountAsync(Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_device_ID_is_no_device_ID_and_ends_no_other_session(string blank)
    {
        var first = await SignIn(device: blank);
        var second = await SignIn(device: blank);

        Assert.Null((await Row(first.Session!.ID)).DeviceID);
        Assert.Null((await Row(second.Session!.ID)).DeviceID);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(first.Tokens!.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(second.Tokens!.RefreshToken)).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_audience_setting_is_no_audience(string blank)
    {
        Assert.Null(new AuthSessionOptions<Account> { Audience = blank }.Audience);
    }

    [Fact]
    public async Task A_raised_security_version_ends_every_session_of_the_account()
    {
        var phone = (await SignIn()).Tokens!.RefreshToken;
        var tablet = (await SignIn(device: Tablet)).Tokens!.RefreshToken;

        await Change(db => db.States.Single(x => x.AccountKey == 1).SecurityVersion = 2);

        Assert.Equal(SessionRevokeReason.SecurityVersionChanged, (await Refresh(phone)).Reason);
        Assert.Equal(SessionRevokeReason.SecurityVersionChanged, (await Refresh(tablet)).Reason);

        // A new sign-in sees the new version.
        var again = await SignIn();

        Assert.Equal(2, (await Row(again.Session!.ID)).SecurityVersion);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(again.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_sign_in_ends_the_sessions_behind_the_security_version_without_waiting_for_their_refresh()
    {
        var phone = await SignIn();
        var tablet = await SignIn(device: Tablet);

        await Change(db => db.States.Single(x => x.AccountKey == 1).SecurityVersion = 2);

        // The device that raised the version (a password change) goes on with a new session; its old one ends now.
        var again = await SignIn();

        Assert.Equal(SessionRevokeReason.SignedInAgain, (await Row(phone.Session!.ID)).RevokeReason);
        Assert.Equal(SessionRevokeReason.SecurityVersionChanged, (await Row(tablet.Session!.ID)).RevokeReason);
        Assert.Null((await Row(again.Session!.ID)).RevokedAt);

        // Another account's sessions are not touched.
        var other = await SignIn(accountID: 2);

        Assert.Null((await Row(other.Session!.ID)).RevokedAt);
    }

    [Fact]
    public async Task Without_security_state_the_version_is_neither_stored_nor_checked()
    {
        var options = new AuthSessionOptions<Account>
        {
            Issuer = Issuer,
            RefreshTokenKey = RefreshKey,
        };

        var signedIn = await SignIn(accountID: 2, options: options);

        Assert.Null((await Row(signedIn.Session!.ID)).SecurityVersion);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(signedIn.Tokens!.RefreshToken, options)).Status);
    }

    [Fact]
    public async Task The_same_device_signing_in_again_ends_its_old_session_only()
    {
        var old = await SignIn();
        var tablet = await SignIn(device: Tablet);
        var anonymous = await SignIn(device: null);

        var again = await SignIn();

        Assert.Equal(SessionRevokeReason.SignedInAgain, (await Row(old.Session!.ID)).RevokeReason);
        Assert.Equal(SessionRevokeReason.SignedInAgain, (await Refresh(old.Tokens!.RefreshToken)).Reason);
        Assert.Null((await Row(tablet.Session!.ID)).RevokedAt);
        Assert.Null((await Row(anonymous.Session!.ID)).RevokedAt);
        Assert.Null((await Row(again.Session!.ID)).RevokedAt);

        // A device that sends no ID cannot be matched, so its sign-ins do not replace each other.
        await SignIn(device: null);

        Assert.Null((await Row(anonymous.Session.ID)).RevokedAt);
    }

    [Fact]
    public async Task Sign_out_by_refresh_token_ends_the_session_once()
    {
        var signedIn = await SignIn();

        await using (var db = NewDb())
        {
            var sessions = Sessions(db);

            Assert.True(await sessions.SignOutAsync(signedIn.Tokens!.RefreshToken, Ct));
            Assert.False(await sessions.SignOutAsync(signedIn.Tokens.RefreshToken, Ct));
            Assert.False(await sessions.SignOutAsync("not-a-token", Ct));
        }

        var refused = await Refresh(signedIn.Tokens.RefreshToken);

        Assert.Equal(AuthRefreshStatus.Ended, refused.Status);
        Assert.Equal(SessionRevokeReason.SignedOut, refused.Reason);
    }

    [Fact]
    public async Task One_session_is_revoked_only_through_its_own_account_with_any_valid_reason()
    {
        var mine = (await SignIn()).Session!;
        var other = (await SignIn(accountID: 2)).Session!;

        await using var db = NewDb();

        var sessions = Sessions(db);

        Assert.False(await sessions.RevokeAsync(1, other.ID, SessionRevokeReason.SignedOutByAccount, Ct));
        Assert.True(await sessions.RevokeAsync(1, mine.ID, (SessionRevokeReason)101, Ct));
        Assert.False(await sessions.RevokeAsync(1, mine.ID, SessionRevokeReason.Administrator, Ct));

        Assert.Equal((SessionRevokeReason)101, (await Row(mine.ID)).RevokeReason);
        Assert.Null((await Row(other.ID)).RevokedAt);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sessions.RevokeAsync(1, mine.ID, (SessionRevokeReason)50, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sessions.RevokeAsync(1, mine.ID, 0, Ct));
    }

    [Fact]
    public async Task Others_or_all_sessions_are_revoked_and_the_list_shows_the_live_ones()
    {
        var phone = (await SignIn()).Session!;

        clock.Advance(TimeSpan.FromMinutes(1));

        var tablet = (await SignIn(device: Tablet)).Session!;

        clock.Advance(TimeSpan.FromMinutes(1));

        var laptop = (await SignIn(device: "laptop-1")).Session!;
        var otherAccount = (await SignIn(accountID: 2)).Session!;

        await using var db = NewDb();

        var sessions = Sessions(db);

        Assert.Equal(
            [
                laptop.ID,
                tablet.ID,
                phone.ID,
            ],
            (await sessions.ListAsync(1, Ct)).Select(x => x.ID));

        Assert.Equal(2, await sessions.RevokeAllAsync(1, SessionRevokeReason.SignedOutOthers, Ct, exceptSessionID: tablet.ID));
        Assert.Equal([tablet.ID], (await sessions.ListAsync(1, Ct)).Select(x => x.ID));

        Assert.Equal(1, await sessions.RevokeAllAsync(1, SessionRevokeReason.SignedOutEverywhere, Ct));
        Assert.Empty(await sessions.ListAsync(1, Ct));
        Assert.Equal(0, await sessions.RevokeAllAsync(1, SessionRevokeReason.SignedOutEverywhere, Ct));

        Assert.Equal(SessionRevokeReason.SignedOutOthers, (await Row(phone.ID)).RevokeReason);
        Assert.Equal(SessionRevokeReason.SignedOutEverywhere, (await Row(tablet.ID)).RevokeReason);
        Assert.Null((await Row(otherAccount.ID)).RevokedAt);
    }

    [Fact]
    public async Task A_session_past_a_lifetime_is_not_live_before_its_next_refresh_marks_it()
    {
        var signedIn = await SignIn();

        await using var db = NewDb();

        var sessions = Sessions(db);

        Assert.True(sessions.IsLive(signedIn.Session!));

        clock.Advance(TimeSpan.FromDays(14));

        Assert.False(sessions.IsLive(signedIn.Session!));
        Assert.Empty(await sessions.ListAsync(1, Ct));
        Assert.Null((await Row(signedIn.Session!.ID)).RevokedAt);
    }

    [Fact]
    public async Task An_old_format_token_keeps_working_without_rotation()
    {
        var options = Options(o =>
        {
            o.RotateRefreshTokens = false;
            o.LegacyRefreshTokens = legacy;
        });

        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        for (var i = 0; i < 2; i++)
        {
            var result = await Refresh("old-token", options);

            Assert.Equal(AuthRefreshStatus.Refreshed, result.Status);
            Assert.Equal("old-token", result.Tokens!.RefreshToken);
        }

        Assert.Null((await Row(session.ID)).RefreshTokenHash);
    }

    [Fact]
    public async Task With_rotation_an_old_format_token_is_replaced_at_its_first_refresh()
    {
        var options = Options(o => o.LegacyRefreshTokens = legacy);
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        var first = await Refresh("old-token", options);

        Assert.Equal(AuthRefreshStatus.Refreshed, first.Status);
        Assert.NotEqual("old-token", first.Tokens!.RefreshToken);
        Assert.NotNull((await Row(session.ID)).RefreshTokenHash);

        // Sent twice at once: the second is inside the grace window.
        Assert.Equal(IDOf(first.Tokens.RefreshToken), IDOf((await Refresh("old-token", options)).Tokens!.RefreshToken));

        // The answer was lost: one retry.
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(IDOf(first.Tokens.RefreshToken), IDOf((await Refresh("old-token", options)).Tokens!.RefreshToken));

        clock.Advance(TimeSpan.FromMinutes(1));

        var reused = await Refresh("old-token", options);

        Assert.Equal(AuthRefreshStatus.Ended, reused.Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, reused.Reason);
    }

    [Fact]
    public async Task A_sign_out_with_an_old_format_token_ends_its_session()
    {
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        await using var db = NewDb();

        Assert.True(await Sessions(db, Options(o => o.LegacyRefreshTokens = legacy)).SignOutAsync("old-token", Ct));
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(session.ID)).RevokeReason);
    }

    [Fact]
    public async Task A_host_claim_of_a_package_type_is_refused_and_nothing_is_saved()
    {
        var options = Options(o => o.Claims = new HostClaims("sub"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => SignIn(options: options));

        await using var db = NewDb();

        Assert.Equal(0, await db.Devices.CountAsync(Ct));
    }

    [Fact]
    public async Task Bad_options_a_missing_table_and_a_busy_context_are_refused()
    {
        await using var db = NewDb();

        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.Issuer = "")));
        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.AccessTokenLifetime = TimeSpan.Zero)));
        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.ReuseGraceWindow = TimeSpan.FromSeconds(-1))));
        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.ReissueGraceWindow = TimeSpan.FromSeconds(-1))));
        Assert.Throws<InvalidOperationException>(() => Sessions(db, Options(o => o.IdleTimeout = TimeSpan.Zero)));

        await using (var other = new NoSessionsDb(new DbContextOptionsBuilder<NoSessionsDb>().UseSqlite(connection).Options))
            Assert.Throws<InvalidOperationException>(() => new AuthSessions<Device, Account>(other, keys, Options()));

        var sessions = Sessions(db);
        var account = await db.Accounts.SingleAsync(x => x.ID == 1, Ct);

        account.Blocked = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.SignInAsync(account, Phone, Ct));

        db.ChangeTracker.Clear();

        await using (await db.Database.BeginTransactionAsync(Ct))
            await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.RefreshAsync("token", Ct));
    }

    [Fact]
    public async Task Nothing_a_call_reads_stays_tracked()
    {
        var token = (await SignIn()).Tokens!.RefreshToken;

        await using var db = NewDb();

        var sessions = Sessions(db);

        await sessions.RefreshAsync(token, Ct);
        await sessions.RevokeAllAsync(1, SessionRevokeReason.SignedOutEverywhere, Ct);

        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Signing_out_the_others_ends_them_and_gives_this_session_new_tokens()
    {
        var phone = await SignIn();
        var tablet = (await SignIn(device: Tablet)).Session!;
        var otherAccount = (await SignIn(accountID: 2)).Session!;

        clock.Advance(TimeSpan.FromMinutes(5));

        var result = await SignOutOthers(phone.Tokens!.RefreshToken);

        Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, result.Status);
        Assert.Equal(1, result.SignedOut);
        Assert.NotEqual(IDOf(phone.Tokens!.RefreshToken), IDOf(result.Tokens!.RefreshToken));
        Assert.Equal(Now.AddMinutes(20), result.Tokens.AccessTokenExpiresAt);

        var row = await Row(phone.Session!.ID);

        Assert.Equal(Hash(IDOf(result.Tokens.RefreshToken)), row.RefreshTokenHash);
        Assert.Equal(Now.AddMinutes(5), row.RotatedAt);
        Assert.Null(row.PreviousRefreshTokenValidUntil);
        Assert.Equal(Now.AddMinutes(5), row.LastSeenAt);
        Assert.Null(row.RevokedAt);
        Assert.Equal(SessionRevokeReason.SignedOutOthers, (await Row(tablet.ID)).RevokeReason);
        Assert.Null((await Row(otherAccount.ID)).RevokedAt);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Tokens.AccessToken);

        Assert.Equal(phone.Session!.ID.ToString(), jwt.Claims.Single(x => x.Type == "sid").Value);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(result.Tokens.RefreshToken)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_answer_to_signing_out_the_others_gives_the_same_token_again(bool rotate)
    {
        var options = Options(o => o.RotateRefreshTokens = rotate);
        var old = (await SignIn(options: options)).Tokens!.RefreshToken;
        var lost = await SignOutOthers(old, options);

        clock.Advance(TimeSpan.FromMinutes(1));

        // Asked for again by a refresh, or by the same call.
        var recovered = await Refresh(old, options);
        var again = await SignOutOthers(old, options);

        Assert.Equal(AuthRefreshStatus.Refreshed, recovered.Status);
        Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, again.Status);
        Assert.Equal(IDOf(lost.Tokens!.RefreshToken), IDOf(recovered.Tokens!.RefreshToken));
        Assert.Equal(IDOf(lost.Tokens.RefreshToken), IDOf(again.Tokens!.RefreshToken));

        // A copy restored from a backup sends the old token later.
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(old, options)).Reason);
    }

    [Fact]
    public async Task Without_rotation_a_copy_of_the_device_is_signed_out_by_signing_out_the_others()
    {
        var options = Options(o => o.RotateRefreshTokens = false);
        var old = (await SignIn(options: options)).Tokens!.RefreshToken;
        var kept = (await SignOutOthers(old, options)).Tokens!.RefreshToken;
        var session = (await ListLive(1)).Single();

        Assert.Equal(Now.AddMinutes(2), (await Row(session.ID)).PreviousRefreshTokenValidUntil);

        clock.Advance(TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(1)));

        // The new token stays the device's, as without rotation.
        Assert.Equal(IDOf(kept), IDOf((await Refresh(kept, options)).Tokens!.RefreshToken));

        // No late retry, also when the new token was never used.
        var copy = await Refresh(old, options);

        Assert.Equal((AuthRefreshStatus.Ended, SessionRevokeReason.RefreshTokenReused), (copy.Status, copy.Reason));
    }

    [Fact]
    public async Task Without_rotation_the_old_token_gets_no_late_retry_when_the_new_one_was_never_used()
    {
        var options = Options(o => o.RotateRefreshTokens = false);
        var old = (await SignIn(options: options)).Tokens!.RefreshToken;

        await SignOutOthers(old, options);

        clock.Advance(TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(1)));

        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(old, options)).Reason);
    }

    [Fact]
    public async Task Signing_out_the_others_replaces_an_old_format_token_without_rotation_too()
    {
        var options = Options(o =>
        {
            o.RotateRefreshTokens = false;
            o.LegacyRefreshTokens = legacy;
        });

        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        var signedOut = await SignOutOthers("old-token", options);

        Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, signedOut.Status);
        Assert.Equal(IDOf(signedOut.Tokens!.RefreshToken), IDOf((await Refresh("old-token", options)).Tokens!.RefreshToken));

        clock.Advance(TimeSpan.FromMinutes(3));

        var copy = await Refresh("old-token", options);

        Assert.Equal(AuthRefreshStatus.Ended, copy.Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, copy.Reason);
    }

    // Whoever calls first each time, the other is one token behind at every refresh, which needs the late retry twice in a row.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stolen_token_kept_alive_by_signing_out_the_others_ends_the_session(bool thiefFirst)
    {
        var token = (await SignIn()).Tokens!.RefreshToken;
        var (thief, device) = (token, token);
        var rounds = 0;

        async Task<bool> ThiefCalls()
        {
            var result = await SignOutOthers(thief);

            thief = result.Tokens?.RefreshToken ?? thief;

            return result.Status == AuthSignOutOthersStatus.SignedOutOthers;
        }

        async Task<bool> DeviceRefreshes()
        {
            var result = await Refresh(device);

            device = result.Tokens?.RefreshToken ?? device;

            return result.Status == AuthRefreshStatus.Refreshed;
        }

        for (; rounds < 50; rounds++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));

            if (!await (thiefFirst ? ThiefCalls() : DeviceRefreshes()))
                break;

            clock.Advance(TimeSpan.FromMinutes(1));

            if (!await (thiefFirst ? DeviceRefreshes() : ThiefCalls()))
                break;
        }

        Assert.Equal(1, rounds);
        Assert.Empty(await ListLive(1));
        Assert.NotEqual(AuthRefreshStatus.Refreshed, (await Refresh(thief)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signing_out_the_others_with_an_older_token_ends_only_this_session(bool rotate)
    {
        var options = Options(o => o.RotateRefreshTokens = rotate);
        var tablet = (await SignIn(device: Tablet)).Session!;
        var phone = await SignIn();
        var first = phone.Tokens!.RefreshToken;
        var second = (await Refresh(first)).Tokens!.RefreshToken;

        clock.Advance(TimeSpan.FromMinutes(1));

        await Refresh(second);

        var reused = await SignOutOthers(first, options);

        Assert.Equal((AuthSignOutOthersStatus.Ended, SessionRevokeReason.RefreshTokenReused), (reused.Status, reused.Reason));
        Assert.Null(reused.Tokens);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Row(phone.Session!.ID)).RevokeReason);
        Assert.Null((await Row(tablet.ID)).RevokedAt);
    }

    [Fact]
    public async Task Signing_out_the_others_with_a_token_that_is_unknown_changed_or_ended_changes_nothing_else()
    {
        var phone = await SignIn();
        var tablet = await SignIn(device: Tablet);
        var otherAccount = (await SignIn(accountID: 2)).Session!;

        // An access token is not a refresh token.
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, (await SignOutOthers(phone.Tokens!.AccessToken)).Status);
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, (await SignOutOthers("random-text")).Status);

        // For a host that signs its own token: the session of another account, and one that does not exist.
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, (await SignOutOthers(1, otherAccount.ID, "id")).Status);
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, (await SignOutOthers(1, 999, "id")).Status);

        Assert.Equal(2, (await ListLive(1)).Count);

        await using (var db = NewDb())
            await Sessions(db).RevokeAsync(1, tablet.Session!.ID, SessionRevokeReason.SignedOut, Ct);

        var ended = await SignOutOthers(tablet.Tokens!.RefreshToken);

        Assert.Equal((AuthSignOutOthersStatus.Ended, SessionRevokeReason.SignedOut), (ended.Status, ended.Reason));

        await Change(db => db.Accounts.Single(x => x.ID == 1).Blocked = true);

        var blocked = await SignOutOthers(phone.Tokens.RefreshToken);

        Assert.Equal((AuthSignOutOthersStatus.Ended, SessionRevokeReason.AccountUnavailable), (blocked.Status, blocked.Reason));
        Assert.Null(blocked.Tokens);
        Assert.Equal(SessionRevokeReason.AccountUnavailable, (await Row(phone.Session!.ID)).RevokeReason);
        Assert.Null((await Row(otherAccount.ID)).RevokedAt);
    }

    [Fact]
    public async Task A_check_that_holds_or_ends_this_session_leaves_the_other_devices_signed_in()
    {
        var phone = await SignIn();
        var tablet = (await SignIn(device: Tablet)).Session!;
        var before = await Row(phone.Session!.ID);
        var tokenID = phone.Tokens!.RefreshTokenID!;

        var held = await SignOutOthers(1, phone.Session.ID, tokenID, AuthRefreshCheck.Hold);

        Assert.Equal(AuthSignOutOthersStatus.Held, held.Status);
        Assert.Null(held.Tokens);
        Assert.Equal(before.RefreshTokenHash, (await Row(phone.Session.ID)).RefreshTokenHash);
        Assert.Equal(2, (await ListLive(1)).Count);

        var ended = await SignOutOthers(1, phone.Session.ID, tokenID, AuthRefreshCheck.End(SessionRevokeReason.Administrator));

        Assert.Equal((AuthSignOutOthersStatus.Ended, SessionRevokeReason.Administrator), (ended.Status, ended.Reason));
        Assert.Equal(tablet.ID, (await ListLive(1)).Single().ID);
    }

    [Fact]
    public async Task A_host_that_signs_its_own_token_gets_the_ID_of_the_next_one()
    {
        var phone = await SignIn();

        await SignIn(device: Tablet);

        var result = await SignOutOthers(1, phone.Session!.ID, phone.Tokens!.RefreshTokenID!);

        Assert.Equal((AuthSignOutOthersStatus.SignedOutOthers, 1), (result.Status, result.SignedOut));
        Assert.Equal(Hash(result.Tokens!.RefreshTokenID!), (await Row(phone.Session.ID)).RefreshTokenHash);
        Assert.NotEqual(phone.Tokens.RefreshTokenID, result.Tokens.RefreshTokenID);
    }

    // Signing out the others once gave a random token, which a session of that time still holds.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_session_holding_the_random_token_of_before_goes_on(bool rotate)
    {
        var options = Options(o => o.RotateRefreshTokens = rotate);
        var old = (await SignIn(options: options)).Tokens!;
        var session = (await ListLive(1)).Single();

        await Change(db =>
        {
            var row = db.Devices.Single(x => x.ID == session.ID);

            row.PreviousRefreshTokenHash = row.RefreshTokenHash;
            row.RefreshTokenHash = Hash("random");
            row.RotatedAt = Now;
            row.PreviousRefreshTokenValidUntil = Now.AddMinutes(2);
        });

        clock.Advance(TimeSpan.FromMinutes(1));

        // The device lost that answer: it gets a token made from the one it holds.
        var recovered = await Refresh(old.RefreshToken, options);

        Assert.Equal(AuthRefreshStatus.Refreshed, recovered.Status);

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(recovered.Tokens!.RefreshToken, options)).Status);
        Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(old.RefreshToken, options)).Reason);
    }

    [Fact]
    public async Task One_session_is_found_only_through_its_account_and_is_live_until_it_ends()
    {
        var phone = (await SignIn()).Session!;

        await using var db = NewDb();

        var sessions = Sessions(db);

        Assert.Equal(phone.ID, (await sessions.FindAsync(1, phone.ID, Ct))!.ID);
        Assert.Null(await sessions.FindAsync(2, phone.ID, Ct));
        Assert.True(await sessions.IsLiveAsync(1, phone.ID, Ct));
        Assert.False(await sessions.IsLiveAsync(2, phone.ID, Ct));

        await sessions.RevokeAsync(1, phone.ID, SessionRevokeReason.Administrator, Ct);

        Assert.Equal(SessionRevokeReason.Administrator, (await sessions.FindAsync(1, phone.ID, Ct))!.RevokeReason);
        Assert.False(await sessions.IsLiveAsync(1, phone.ID, Ct));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task The_list_shows_the_live_sessions_then_those_ended_since_a_time_with_their_reason()
    {
        var phone = (await SignIn()).Session!;
        var tablet = (await SignIn(device: Tablet)).Session!;
        var laptop = (await SignIn(device: "laptop-1")).Session!;
        var watch = (await SignIn(device: "watch-1")).Session!;

        await using var db = NewDb();

        var sessions = Sessions(db);

        await sessions.RevokeAsync(1, phone.ID, SessionRevokeReason.SignedOut, Ct);

        clock.Advance(TimeSpan.FromDays(10));

        await sessions.RevokeAsync(1, tablet.ID, SessionRevokeReason.Administrator, Ct);

        clock.Advance(TimeSpan.FromMinutes(1));

        await sessions.RevokeAsync(1, laptop.ID, (SessionRevokeReason)101, Ct);

        clock.Advance(TimeSpan.FromMinutes(1));

        await SignIn(device: "watch-1");

        var listed = await sessions.ListAsync(1, Ct, endedSince: Now.AddDays(1));

        Assert.Equal(
            [
                (await ListLive(1)).Single().ID,
                watch.ID,
                laptop.ID,
                tablet.ID,
            ],
            listed.Select(x => x.ID));

        Assert.Equal(
            [
                null,
                SessionRevokeReason.SignedInAgain,
                (SessionRevokeReason)101,
                SessionRevokeReason.Administrator,
            ],
            listed.Select(x => x.RevokeReason));

        Assert.Single(await sessions.ListAsync(1, Ct));
    }

    [Fact]
    public async Task A_session_type_that_navigates_to_its_account_gets_one_foreign_key_through_its_navigations()
    {
        await using var db = new NavigationDb(new DbContextOptionsBuilder<NavigationDb>().UseSqlite(connection).Options);

        var entity = db.Model.FindEntityType(typeof(Login))!;
        var foreignKey = Assert.Single(entity.GetForeignKeys());

        Assert.Equal(nameof(Login.AccountID), Assert.Single(foreignKey.Properties).Name);
        Assert.Equal(nameof(Login.Owner), foreignKey.DependentToPrincipal!.Name);
        Assert.Equal(nameof(Owner.Logins), foreignKey.PrincipalToDependent!.Name);
        Assert.Equal("OwnerID", entity.FindProperty(nameof(Login.AccountID))!.GetColumnName());
        Assert.Null(entity.FindProperty("OwnerID"));

        var twoWays = new ModelBuilder();

        var refused = Assert.Throws<InvalidOperationException>(() => twoWays.ConfigureAuthSessions<TwoWayLogin, Owner>());

        Assert.Contains("more than one way", refused.Message);
    }

    private async Task<AuthSignOutOthersResult<Device>> SignOutOthers(string refreshToken, AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        return await Sessions(db, options).SignOutOthersAsync(refreshToken, Ct);
    }

    private async Task<AuthSignOutOthersResult<Device>> SignOutOthers(long accountID, long sessionID, string refreshTokenID,
        AuthRefreshCheck? check = null)
    {
        await using var db = NewDb();

        var hooks = new AuthSessionHooks<Device, Account> { Check = (_, _) => ValueTask.FromResult(check ?? AuthRefreshCheck.Continue) };

        return await Sessions(db).SignOutOthersAsync(accountID, sessionID, refreshTokenID, hooks, Ct);
    }

    private async Task<IReadOnlyList<Device>> ListLive(long accountID)
    {
        await using var db = NewDb();

        return await Sessions(db).ListAsync(accountID, Ct);
    }

    [Fact]
    public void On_SQL_Server_the_table_has_a_row_version_the_checks_and_the_indexes()
    {
        using var db = new SqlServerSessionDb();

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [Auth].[DeviceSessions]", script);
        Assert.Contains("[OwnerID] bigint NOT NULL", script);
        Assert.Contains("[DeviceID] nvarchar(200) NULL", script);
        Assert.Contains("[RefreshTokenHash] varbinary(32) NULL", script);
        Assert.Contains("[PreviousRefreshTokenHash] varbinary(32) NULL", script);
        Assert.Contains("[RowVersion] rowversion NOT NULL", script);
        Assert.Contains("CONSTRAINT [CK_DeviceSessions_Session] CHECK (([RefreshTokenHash] IS NULL OR DATALENGTH([RefreshTokenHash]) = 32)", script);
        Assert.Contains("CREATE UNIQUE INDEX [IX_DeviceSessions_RefreshTokenHash] ON [Auth].[DeviceSessions] ([RefreshTokenHash]) WHERE [RefreshTokenHash] IS NOT NULL", script);
        Assert.Contains("CREATE INDEX [IX_DeviceSessions_PreviousRefreshTokenHash]", script);
        Assert.Contains("CREATE INDEX [IX_DeviceSessions_OwnerID]", script);
        Assert.Contains("REFERENCES [Accounts] ([ID])", script);
    }

    // A row written before the host used the package: no token hash of the package's.
    private async Task<Device> ExistingSession()
    {
        var session = new Device
        {
            AccountID = 1,
            DeviceID = Phone,
            SignedInAt = Now,
            LastSeenAt = Now,
            SecurityVersion = 1,
            RowVersion = [1],
        };

        await Change(db => db.Devices.Add(session));

        return session;
    }

    public sealed class Account : IAuthAccount
    {
        public long ID { get; set; }

        public bool Blocked { get; set; }

        public bool CanSignIn => !Blocked;
    }

    public sealed class AccountState : IAuthSecurityState
    {
        public long AccountKey { get; set; }

        public long SecurityVersion { get; set; }

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }
    }

    public sealed class Device : AuthSession<Device>
    {
        public string? Platform { get; set; }

        public string? AppVersion { get; set; }
    }

    private sealed class HostClaims(string type = ClaimTypes.Name) : IAuthClaims<Account>
    {
        public ValueTask<IEnumerable<Claim>> GetClaimsAsync(Account account, long sessionID, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IEnumerable<Claim>>([new Claim(type, "Example Account")]);
    }

    private sealed class FakeLegacyTokens : ILegacyRefreshTokens
    {
        public Dictionary<string, long> Tokens { get; } = [];

        public ValueTask<long?> FindSessionAsync(string refreshToken, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Tokens.TryGetValue(refreshToken, out var id) ? id : (long?)null);
    }

    private sealed class SessionDb(DbContextOptions<SessionDb> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        public DbSet<AccountState> States => Set<AccountState>();

        public DbSet<Device> Devices => Set<Device>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();
            modelBuilder.Entity<AccountState>().HasKey(x => x.AccountKey);

            var table = new AuthSessionTable
            {
                Name = "DeviceSessions",
                AccountColumn = "OwnerID",
                ForSqlServer = false,
            };

            modelBuilder.ConfigureAuthSessions<Device, Account>(table);
            modelBuilder.ConfigureAuthSessions<Device, Account>(table); // a second call changes nothing
        }
    }

    // A host's account and session types that already navigate to each other.
    public sealed class Owner : IAuthAccount
    {
        public long ID { get; set; }

        public bool CanSignIn => true;

        public List<Login> Logins { get; set; } = [];
    }

    public sealed class Login : AuthSession<Login>
    {
        public Owner? Owner { get; set; }
    }

    public sealed class TwoWayLogin : AuthSession<TwoWayLogin>
    {
        public Owner? Owner { get; set; }

        public Owner? PreviousOwner { get; set; }
    }

    private sealed class NavigationDb(DbContextOptions<NavigationDb> options) : DbContext(options)
    {
        public DbSet<Owner> Owners => Set<Owner>();

        public DbSet<Login> Logins => Set<Login>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ConfigureAuthSessions<Login, Owner>(new()
            {
                AccountColumn = "OwnerID",
                ForSqlServer = false,
            });
    }

    private sealed class NoSessionsDb(DbContextOptions<NoSessionsDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Account>();
    }

    private sealed class SqlServerSessionDb : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().ToTable("Accounts");

            modelBuilder.ConfigureAuthSessions<Device, Account>(new()
            {
                Name = "DeviceSessions",
                Schema = "Auth",
                AccountColumn = "OwnerID",
            });
        }
    }
}
