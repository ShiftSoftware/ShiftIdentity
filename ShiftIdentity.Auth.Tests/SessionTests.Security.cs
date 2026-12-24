using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// A change of the account's security from one of its sessions: every session ends, and the one that asked is replaced by a
// new one.
public sealed partial class SessionTests
{
    private async Task<AuthSecurityChangeResult<Device>> ChangeSecurity(
        long sessionID,
        Action<AccountState> change,
        AuthSessionOptions<Account>? options = null)
    {
        await using var db = NewDb();

        return await Sessions(db, options).ChangeSecurityAsync(
            1,
            sessionID,
            async token =>
            {
                change(await db.States.SingleAsync(x => x.AccountKey == 1, token));

                await db.SaveChangesAsync(token);
            },
            new AuthSessionHooks<Device, Account>(),
            Ct);
    }

    [Fact]
    public async Task A_raised_version_ends_every_session_and_gives_the_one_that_asked_a_new_one()
    {
        var mine = await SignIn();
        var other = await SignIn(device: Tablet);
        var stranger = await SignIn(accountID: 2);

        var result = await ChangeSecurity(mine.Session!.ID, x => x.SecurityVersion++);

        Assert.True(result.Live);
        Assert.NotEqual(mine.Session.ID, result.Session!.ID);

        Assert.Equal(AuthRefreshStatus.Ended, (await Refresh(mine.Tokens!.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(result.Tokens!.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(stranger.Tokens!.RefreshToken)).Status);

        // The same device, with what the host wrote on its session.
        var row = await Row(result.Session.ID);

        Assert.Equal((2L, Phone, "android"), (row.SecurityVersion, row.DeviceID, row.Platform));

        foreach (var id in new[] { mine.Session.ID, other.Session!.ID })
        {
            var ended = await Row(id);

            Assert.Equal((Now, SessionRevokeReason.SecurityVersionChanged), (ended.RevokedAt, ended.RevokeReason));
        }
    }

    [Fact]
    public async Task A_change_that_leaves_the_version_is_saved_and_ends_nothing()
    {
        var mine = await SignIn();
        var other = await SignIn(device: Tablet);

        var result = await ChangeSecurity(mine.Session!.ID, x => x.FailedProofs = 4);

        Assert.Equal((true, null), (result.Live, result.Tokens));

        await using var db = NewDb();

        Assert.Equal(4, (await db.States.SingleAsync(x => x.AccountKey == 1, Ct)).FailedProofs);
        Assert.Null((await Row(mine.Session.ID)).RevokedAt);
        Assert.Null((await Row(other.Session!.ID)).RevokedAt);
    }

    [Fact]
    public async Task A_session_that_is_not_live_changes_nothing()
    {
        var ended = await SignIn();
        var behind = await SignIn(device: Tablet);
        var stranger = await SignIn(accountID: 2);

        await using (var db = NewDb())
            await Sessions(db).RevokeAsync(1, ended.Session!.ID, SessionRevokeReason.SignedOut, Ct);

        await Change(db => db.States.Single(x => x.AccountKey == 1).SecurityVersion = 5);

        static void Fail(AccountState state) => Assert.Fail("The change ran.");

        async Task<(bool, SessionRevokeReason?)> TryAsync(long sessionID)
        {
            var result = await ChangeSecurity(sessionID, Fail);

            return (result.Live, result.Reason);
        }

        Assert.Equal((false, SessionRevokeReason.SignedOut), await TryAsync(ended.Session!.ID));
        Assert.Equal((false, SessionRevokeReason.SecurityVersionChanged), await TryAsync(behind.Session!.ID));

        // Nothing says that the account has no such session.
        Assert.Equal((false, null), await TryAsync(stranger.Session!.ID));
        Assert.Equal((false, null), await TryAsync(99));
    }

    [Fact]
    public async Task A_change_that_fails_leaves_the_version_and_the_sessions()
    {
        var mine = await SignIn();
        var other = await SignIn(device: Tablet);

        await using (var db = NewDb())
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Sessions(db).ChangeSecurityAsync(
                1,
                mine.Session!.ID,
                async token =>
                {
                    (await db.States.SingleAsync(x => x.AccountKey == 1, token)).SecurityVersion++;

                    await db.SaveChangesAsync(token);

                    throw new InvalidDataException();
                },
                new AuthSessionHooks<Device, Account>(),
                Ct));
        }

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(mine.Tokens!.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(other.Tokens!.RefreshToken)).Status);
    }

    [Fact]
    public async Task A_change_of_security_without_a_security_state_is_refused()
    {
        var options = new AuthSessionOptions<Account> { Issuer = Issuer, RefreshTokenKey = RefreshKey };

        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeSecurity(1, _ => { }, options));
    }
}
