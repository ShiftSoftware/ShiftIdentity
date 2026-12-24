using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// The sign-out ShiftIdentity and the ready-made endpoints share, and the steps a host of its own overrides.
public sealed partial class SessionTests
{
    [Fact]
    public async Task The_sign_out_flow_ends_the_tokens_session_once_and_leaves_the_others()
    {
        var phone = await SignIn();
        var tablet = await SignIn(device: Tablet);

        Assert.True(await SignOutFlow(phone.Tokens!.RefreshToken));
        Assert.False(await SignOutFlow(phone.Tokens.RefreshToken));

        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(phone.Session!.ID)).RevokeReason);
        Assert.Null((await Row(tablet.Session!.ID)).RevokedAt);
    }

    [Fact]
    public async Task The_sign_out_flow_takes_the_replaced_token_and_not_an_older_one()
    {
        var first = await SignIn();

        clock.Advance(TimeSpan.FromMinutes(5));

        var second = await Refresh(first.Tokens!.RefreshToken);

        clock.Advance(TimeSpan.FromMinutes(5));

        await Refresh(second.Tokens!.RefreshToken);

        Assert.False(await SignOutFlow(first.Tokens.RefreshToken));
        Assert.Null((await Row(first.Session!.ID)).RevokedAt);

        Assert.True(await SignOutFlow(second.Tokens.RefreshToken));
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(first.Session.ID)).RevokeReason);
    }

    [Fact]
    public async Task The_sign_out_flow_reads_an_old_format_token_and_ignores_one_it_does_not_know()
    {
        var session = await ExistingSession();

        legacy.Tokens["old-token"] = session.ID;

        await using var db = NewDb();

        var flow = new AuthSignOutFlow<Account, Device>(Sessions(db, Options(o => o.LegacyRefreshTokens = legacy)));

        Assert.False(await flow.SignOutAsync("not-a-token", Ct));
        Assert.Null((await Row(session.ID)).RevokedAt);

        Assert.True(await flow.SignOutAsync("old-token", Ct));
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(session.ID)).RevokeReason);
    }

    [Fact]
    public async Task A_host_ends_the_session_in_its_own_transaction_and_only_when_there_is_one()
    {
        var options = Options(o => o.HostTransactions = true);
        var signedIn = await SignIn();

        await using var db = NewDb();

        var flow = new HostSignOutFlow(db, Sessions(db, options));

        // The host rolls back: its session and its own record go together.
        flow.Commit = false;

        Assert.True(await flow.SignOutAsync(signedIn.Tokens!.RefreshToken, Ct));
        Assert.Null((await Row(signedIn.Session!.ID)).RevokedAt);

        flow.Commit = true;
        db.ChangeTracker.Clear();

        Assert.True(await flow.SignOutAsync(signedIn.Tokens.RefreshToken, Ct));
        Assert.Equal(SessionRevokeReason.SignedOut, (await Row(signedIn.Session.ID)).RevokeReason);
        Assert.Equal([(1L, true), (1L, true)], flow.Ended);

        // A token without a session goes to the host's own step, and one it cannot read too, as null.
        Assert.False(await flow.SignOutAsync("without-session", Ct));
        Assert.False(await flow.SignOutAsync("not-a-token", Ct));
        Assert.Equal([1L, null], flow.WithoutSession);
        Assert.Equal(2, flow.Ended.Count);
    }

    private async Task<bool> SignOutFlow(string refreshToken)
    {
        await using var db = NewDb();

        return await new AuthSignOutFlow<Account, Device>(Sessions(db)).SignOutAsync(refreshToken, Ct);
    }

    private sealed class HostSignOutFlow(SessionDb db, AuthSessions<Device, Account> sessions) : AuthSignOutFlow<Account, Device>(sessions)
    {
        public bool Commit { get; set; }

        public List<(long AccountID, bool Ended)> Ended { get; } = [];

        public List<long?> WithoutSession { get; } = [];

        protected override AuthRefreshToken? Read(string refreshToken) =>
            refreshToken == "without-session" ? new(1, null, "id", null) : base.Read(refreshToken);

        protected override async Task<bool> EndAsync(long accountID, Func<Task<bool>> signOut, CancellationToken cancellationToken)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var ended = await signOut();

            Ended.Add((accountID, ended));

            if (Commit)
                await transaction.CommitAsync(cancellationToken);

            return ended;
        }

        protected override Task<bool> SignOutWithoutSessionAsync(string refreshToken, AuthRefreshToken? token, CancellationToken cancellationToken)
        {
            WithoutSession.Add(token?.AccountID);

            return Task.FromResult(false);
        }
    }
}
