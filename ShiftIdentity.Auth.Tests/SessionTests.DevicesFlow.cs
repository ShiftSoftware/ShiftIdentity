using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// The device sign-outs ShiftIdentity and the ready-made endpoints share, and the steps a host of its own overrides.
public sealed partial class SessionTests
{
    [Fact]
    public async Task The_devices_flow_signs_out_one_device_of_the_account_with_the_reason_of_who_asked()
    {
        var phone = (await SignIn()).Session!;
        var tablet = (await SignIn(device: Tablet)).Session!;
        var other = (await SignIn(accountID: 2)).Session!;

        await using var db = NewDb();

        var flow = new AuthDevicesFlow<Account, Device>(Sessions(db));
        var asking = new AuthSignedInDevice(1, phone.ID);

        Assert.False(await flow.SignOutAsync(asking, other.ID, Ct));
        Assert.True(await flow.SignOutAsync(asking, tablet.ID, Ct));
        Assert.False(await flow.SignOutAsync(asking, tablet.ID, Ct));
        Assert.True(await flow.SignOutAsync(asking, phone.ID, Ct));

        Assert.Null((await Row(other.ID)).RevokedAt);
        Assert.Equal(SessionRevokeReason.SignedOutByAccount, (await Row(tablet.ID)).RevokeReason);
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(phone.ID)).RevokeReason);
    }

    [Fact]
    public async Task The_devices_flow_signs_out_the_others_with_the_askers_own_refresh_token_only()
    {
        var phone = await SignIn();
        var tablet = await SignIn(device: Tablet);
        var other = await SignIn(accountID: 2);

        await using var db = NewDb();

        var flow = new AuthDevicesFlow<Account, Device>(Sessions(db));
        var asking = new AuthSignedInDevice(1, phone.Session!.ID);

        // Another device's, another account's, no token, and an access token that names no session.
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, await StatusAsync(asking, tablet.Tokens!.RefreshToken));
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, await StatusAsync(asking, other.Tokens!.RefreshToken));
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, await StatusAsync(asking, "not-a-token"));
        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, await StatusAsync(new(1, null), phone.Tokens!.RefreshToken));
        Assert.Null((await Row(tablet.Session!.ID)).RevokedAt);

        Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, await StatusAsync(asking, phone.Tokens.RefreshToken));

        Assert.Equal(SessionRevokeReason.SignedOutOthers, (await Row(tablet.Session.ID)).RevokeReason);
        Assert.Null((await Row(phone.Session.ID)).RevokedAt);
        Assert.Null((await Row(other.Session!.ID)).RevokedAt);

        async Task<AuthSignOutOthersStatus> StatusAsync(AuthSignedInDevice who, string refreshToken) =>
            (await flow.SignOutOthersAsync(who, refreshToken, new(), Ct)).Status;
    }

    [Fact]
    public async Task The_devices_flow_ends_nothing_with_an_expired_refresh_token()
    {
        var phone = await SignIn();
        var asking = new AuthSignedInDevice(1, phone.Session!.ID);
        var tablet = await SignIn(device: Tablet);

        await using var db = NewDb();

        var flow = new ExpiredTokenFlow(Sessions(db), Now);

        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, (await flow.SignOutOthersAsync(asking, phone.Tokens!.RefreshToken, new(), Ct)).Status);

        flow.ExpiresAt = Now.AddSeconds(1);

        Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, (await flow.SignOutOthersAsync(asking, phone.Tokens.RefreshToken, new(), Ct)).Status);
        Assert.NotNull((await Row(tablet.Session!.ID)).RevokedAt);
    }

    [Fact]
    public async Task The_devices_flow_takes_an_old_format_token_of_the_session_asking()
    {
        var session = await ExistingSession();
        var tablet = (await SignIn(device: Tablet)).Session!;

        legacy.Tokens["old-token"] = session.ID;

        await using var db = NewDb();

        var flow = new AuthDevicesFlow<Account, Device>(Sessions(db, Options(o => o.LegacyRefreshTokens = legacy)));

        var another = await flow.SignOutOthersAsync(new(1, tablet.ID), "old-token", new(), Ct);

        Assert.Equal(AuthSignOutOthersStatus.UnknownToken, another.Status);
        Assert.Null((await Row(session.ID)).RevokedAt);

        var own = await flow.SignOutOthersAsync(new(1, session.ID), "old-token", new(), Ct);

        Assert.Equal((AuthSignOutOthersStatus.SignedOutOthers, 1), (own.Status, own.SignedOut));
        Assert.Equal(SessionRevokeReason.SignedOutOthers, (await Row(tablet.ID)).RevokeReason);
    }

    [Fact]
    public async Task A_host_signs_devices_out_in_its_own_transaction_after_its_own_checks_and_with_its_own_hooks()
    {
        var phone = await SignIn();
        var tablet = (await SignIn(device: Tablet)).Session!;
        var asking = new AuthSignedInDevice(1, phone.Session!.ID);

        await using var db = NewDb();

        var flow = new HostDevicesFlow(db, Sessions(db, Options(o => o.HostTransactions = true))) { Allowed = false };

        Assert.False(await flow.SignOutAsync(asking, tablet.ID, Ct));
        Assert.Equal(AuthSignOutOthersStatus.Held, (await flow.SignOutOthersAsync(asking, phone.Tokens!.RefreshToken, new(), Ct)).Status);
        Assert.Null((await Row(tablet.ID)).RevokedAt);

        flow.Allowed = true;

        var result = await flow.SignOutOthersAsync(asking, phone.Tokens.RefreshToken, new(), Ct);

        Assert.Equal((AuthSignOutOthersStatus.SignedOutOthers, 1), (result.Status, result.SignedOut));
        Assert.Equal("from the host", (await Row(phone.Session.ID)).Platform);
        Assert.NotNull((await Row(tablet.ID)).RevokedAt);

        Assert.True(await flow.SignOutAsync(asking, phone.Session.ID, Ct));
        Assert.NotNull((await Row(phone.Session.ID)).RevokedAt);
    }

    private sealed class ExpiredTokenFlow(AuthSessions<Device, Account> sessions, DateTimeOffset expiresAt) : AuthDevicesFlow<Account, Device>(sessions)
    {
        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;

        protected override AuthRefreshToken? Read(string refreshToken) => base.Read(refreshToken)! with { ExpiresAt = ExpiresAt };
    }

    private sealed class HostDevicesFlow(SessionDb db, AuthSessions<Device, Account> sessions) : AuthDevicesFlow<Account, Device>(sessions)
    {
        public bool Allowed { get; set; }

        protected override Task<bool> EndAsync(AuthSignedInDevice asking, Func<Task<bool>> signOut, CancellationToken cancellationToken) =>
            InTransactionAsync(signOut, false, cancellationToken);

        protected override Task<AuthSignOutOthersResult<Device>> EndOthersAsync(AuthSignedInDevice asking, AuthSessionHooks<Device, Account> hooks,
            Func<AuthSessionHooks<Device, Account>, Task<AuthSignOutOthersResult<Device>>> signOut, CancellationToken cancellationToken) =>
            InTransactionAsync(
                () => signOut(new() { Update = session => session.Platform = "from the host" }),
                new(AuthSignOutOthersStatus.Held),
                cancellationToken);

        private async Task<T> InTransactionAsync<T>(Func<Task<T>> signOut, T refused, CancellationToken cancellationToken)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            if (!Allowed)
                return refused;

            var result = await signOut();

            await transaction.CommitAsync(cancellationToken);

            return result;
        }
    }
}
