using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// The refresh ShiftIdentity and the ready-made endpoints share, and the steps a host of its own overrides. The rules of
// the tokens themselves are in the other session tests.
public sealed partial class SessionTests
{
    [Fact]
    public async Task The_refresh_flow_gives_new_tokens_and_ends_the_session_for_an_older_token()
    {
        var first = await SignIn();

        clock.Advance(TimeSpan.FromMinutes(5));

        var second = await RefreshFlow(first.Tokens!.RefreshToken);

        clock.Advance(TimeSpan.FromMinutes(5));

        var third = await RefreshFlow(second.Tokens!.RefreshToken);

        Assert.Equal((AuthRefreshStatus.Refreshed, AuthRefreshStatus.Refreshed), (second.Status, third.Status));
        Assert.Equal(first.Session!.ID, third.Session!.ID);

        var reused = await RefreshFlow(first.Tokens.RefreshToken);

        Assert.Equal((AuthRefreshStatus.Ended, SessionRevokeReason.RefreshTokenReused, false), (reused.Status, reused.Reason, reused.EndedBefore));

        var after = await RefreshFlow(third.Tokens!.RefreshToken);

        Assert.Equal((AuthRefreshStatus.Ended, true), (after.Status, after.EndedBefore));
        Assert.Equal(AuthRefreshStatus.UnknownToken, (await RefreshFlow("not-a-token")).Status);
    }

    [Fact]
    public async Task Without_rotation_the_refresh_flow_takes_a_devices_first_token_as_long_as_its_session_goes_on()
    {
        var options = Options(o => o.RotateRefreshTokens = false);
        var first = (await SignIn(options: options)).Tokens!;

        clock.Advance(TimeSpan.FromDays(10));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await RefreshFlow(first.RefreshToken, options)).Status);

        // The token itself is past its time; the session, used since, is not.
        clock.Advance(TimeSpan.FromDays(10));

        Assert.True(first.RefreshTokenExpiresAt < clock.GetUtcNow());
        Assert.Equal(AuthRefreshStatus.Refreshed, (await RefreshFlow(first.RefreshToken, options)).Status);

        clock.Advance(TimeSpan.FromDays(15));

        var ended = await RefreshFlow(first.RefreshToken, options);

        Assert.Equal((AuthRefreshStatus.Ended, SessionRevokeReason.Idle), (ended.Status, ended.Reason));
    }

    [Fact]
    public async Task With_rotation_the_refresh_flow_refuses_an_expired_older_token_and_the_session_goes_on()
    {
        var first = await SignIn();

        clock.Advance(TimeSpan.FromDays(10));

        var second = await RefreshFlow(first.Tokens!.RefreshToken);

        clock.Advance(TimeSpan.FromDays(10));

        Assert.Equal(AuthRefreshStatus.UnknownToken, (await RefreshFlow(first.Tokens.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await RefreshFlow(second.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task The_refresh_flow_takes_an_old_format_token()
    {
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        var result = await RefreshFlow("old-token", Options(o => o.LegacyRefreshTokens = legacy));

        Assert.Equal((AuthRefreshStatus.Refreshed, session.ID), (result.Status, result.Session!.ID));
    }

    [Fact]
    public async Task A_host_refreshes_every_kind_of_token_in_its_own_transaction_with_its_own_checks_and_hooks()
    {
        var old = await ExistingSession();
        var tablet = await SignIn(device: Tablet);

        legacy.Tokens["old-token"] = old.ID;

        await using var db = NewDb();

        var sessions = Sessions(db, Options(o =>
        {
            o.HostTransactions = true;
            o.LegacyRefreshTokens = legacy;
        }));

        var flow = new HostRefreshFlow(db, sessions) { Allowed = false };

        Assert.Equal(AuthRefreshStatus.Held, (await flow.RefreshAsync(tablet.Tokens!.RefreshToken, new(), Ct)).Status);
        Assert.Equal("android", (await Row(tablet.Session!.ID)).Platform);

        flow.Allowed = true;

        Assert.Equal(AuthRefreshStatus.Refreshed, (await flow.RefreshAsync(tablet.Tokens.RefreshToken, new(), Ct)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await flow.RefreshAsync("old-token", new(), Ct)).Status);
        Assert.Equal("from the host", (await Row(tablet.Session.ID)).Platform);
        Assert.Equal("from the host", (await Row(old.ID)).Platform);

        // Past its lifetime, the session ends in the host's transaction too.
        clock.Advance(TimeSpan.FromDays(20));

        var ended = await flow.RefreshAsync(tablet.Tokens.RefreshToken, new(), Ct);

        Assert.NotEqual(AuthRefreshStatus.Refreshed, ended.Status);
        Assert.Equal([tablet.Session.ID, tablet.Session.ID, old.ID, tablet.Session.ID], flow.Renewed);
    }

    [Fact]
    public async Task A_host_signs_out_an_old_format_token_in_its_own_transaction()
    {
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        await using var db = NewDb();

        var sessions = Sessions(db, Options(o =>
        {
            o.HostTransactions = true;
            o.LegacyRefreshTokens = legacy;
        }));

        Assert.True(await new LegacyHostSignOutFlow(db, sessions).SignOutAsync("old-token", Ct));
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(session.ID)).RevokeReason);
    }

    private async Task<AuthRefreshResult<Device>> RefreshFlow(string refreshToken, AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        return await new AuthRefreshFlow<Account, Device>(Sessions(db, options)).RefreshAsync(refreshToken, new(), Ct);
    }

    private sealed class HostRefreshFlow(SessionDb db, AuthSessions<Device, Account> sessions) : AuthRefreshFlow<Account, Device>(sessions)
    {
        public bool Allowed { get; set; }

        public List<long> Renewed { get; } = [];

        protected override async Task<AuthRefreshResult<Device>> RenewAsync(Device session, AuthSessionHooks<Device, Account> hooks,
            Func<AuthSessionHooks<Device, Account>, Task<AuthRefreshResult<Device>>> refresh, CancellationToken cancellationToken)
        {
            Renewed.Add(session.ID);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            if (!Allowed)
                return new(AuthRefreshStatus.Held);

            var result = await refresh(new() { Update = x => x.Platform = "from the host" });

            await transaction.CommitAsync(cancellationToken);

            return result;
        }
    }

    private sealed class LegacyHostSignOutFlow(SessionDb db, AuthSessions<Device, Account> sessions) : AuthSignOutFlow<Account, Device>(sessions)
    {
        protected override async Task<bool> EndAsync(long accountID, Func<Task<bool>> signOut, CancellationToken cancellationToken)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var ended = await signOut();

            await transaction.CommitAsync(cancellationToken);

            return ended;
        }
    }
}
