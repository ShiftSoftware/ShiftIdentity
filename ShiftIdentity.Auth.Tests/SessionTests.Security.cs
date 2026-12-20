using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// A change of the account's security from one of its sessions: that session goes on, and the others end.
public sealed partial class SessionTests
{
    private async Task<bool> ChangeSecurity(long sessionID, Action<AccountState> change, AuthSessionOptions<Account>? options = null)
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
            Ct);
    }

    [Fact]
    public async Task A_raised_version_keeps_the_session_that_asked_and_ends_the_others()
    {
        var mine = await SignIn();
        var other = await SignIn(device: Tablet);
        var stranger = await SignIn(accountID: 2);

        Assert.True(await ChangeSecurity(mine.Session!.ID, x => x.SecurityVersion++));

        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(mine.Tokens!.RefreshToken)).Status);
        Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(stranger.Tokens!.RefreshToken)).Status);

        Assert.Equal(2, (await Row(mine.Session.ID)).SecurityVersion);

        var ended = await Row(other.Session!.ID);

        Assert.Equal((Now, SessionRevokeReason.SecurityVersionChanged), (ended.RevokedAt, ended.RevokeReason));
    }

    [Fact]
    public async Task A_change_that_leaves_the_version_is_saved_and_ends_nothing()
    {
        var mine = await SignIn();
        var other = await SignIn(device: Tablet);

        Assert.True(await ChangeSecurity(mine.Session!.ID, x => x.FailedProofs = 4));

        await using var db = NewDb();

        Assert.Equal(4, (await db.States.SingleAsync(x => x.AccountKey == 1, Ct)).FailedProofs);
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

        Assert.False(await ChangeSecurity(ended.Session!.ID, Fail));
        Assert.False(await ChangeSecurity(behind.Session!.ID, Fail));
        Assert.False(await ChangeSecurity(stranger.Session!.ID, Fail));
        Assert.False(await ChangeSecurity(99, Fail));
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
