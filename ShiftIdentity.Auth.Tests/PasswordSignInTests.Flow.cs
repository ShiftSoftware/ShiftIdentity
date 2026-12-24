using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// The password step of a sign-in that both kinds of host run.
public sealed partial class PasswordSignInTests
{
    private const string Wrong = "a long but wrong password";

    [Fact]
    public async Task The_flow_checks_the_password_before_the_lock_and_decides_under_it()
    {
        await using var db = NewDb();

        var flow = Flow(db);

        Assert.Equal(AuthPasswordLoginStatus.WrongPassword, await Prove(flow, password: Wrong));
        Assert.Equal(["read 1", "lock", "locked?", "wrong 1", "save"], flow.Steps);

        flow.Steps.Clear();

        Assert.Equal(AuthPasswordLoginStatus.Proven, await Prove(flow));
        Assert.Equal(["read 1", "lock", "locked?", "may go on", "proven", "complete?", "save"], flow.Steps);
        Assert.Equal((0, null), (flow.State.FailedProofs, flow.State.FailureWindowStart));
    }

    [Fact]
    public async Task The_flow_keeps_the_count_while_a_further_step_is_owed()
    {
        await using var db = NewDb();

        var flow = Flow(db);

        flow.Complete = false;

        await Prove(flow, password: Wrong);

        Assert.Equal(AuthPasswordLoginStatus.Proven, await Prove(flow));
        Assert.Equal(1, flow.State.FailedProofs);
    }

    [Fact]
    public async Task The_flow_replaces_an_old_hash_only_when_the_host_goes_on()
    {
        await using var db = NewDb();

        var flow = Flow(db);

        flow.State.FailedProofs = 1;
        flow.State.FailureWindowStart = Start;
        flow.Account.PasswordHash = System.Security.Cryptography.HMACSHA512.HashData(flow.Account.Salt, System.Text.Encoding.UTF8.GetBytes(Password));
        flow.GoOn = false;

        // The host refused a right password: nothing changed on the account.
        Assert.Equal(AuthPasswordLoginStatus.Refused, await Prove(flow));
        Assert.Equal((64, 1), (flow.Account.PasswordHash.Length, flow.State.FailedProofs));
        Assert.DoesNotContain("proven", flow.Steps);

        flow.GoOn = true;

        Assert.Equal(AuthPasswordLoginStatus.Proven, await Prove(flow));
        Assert.Equal((41, 0), (flow.Account.PasswordHash.Length, flow.State.FailedProofs));
    }

    [Fact]
    public async Task The_flow_refuses_without_counting_what_is_not_a_wrong_password()
    {
        await using var db = NewDb();

        var flow = Flow(db);

        // No such identifier, and an account that is gone: neither opens the lock.
        Assert.Equal(AuthPasswordLoginStatus.NoAccount, await Prove(flow, identifier: "bob"));
        Assert.Equal(["no account"], flow.Steps);

        flow.Steps.Clear();
        flow.Gone = true;

        Assert.Equal(AuthPasswordLoginStatus.NoAccount, await Prove(flow));
        Assert.Equal(["read 1", "no account"], flow.Steps);

        flow.Gone = false;
        flow.Locked = true;

        Assert.Equal(AuthPasswordLoginStatus.TooManyAttempts, await Prove(flow, password: Wrong));

        flow.Locked = false;
        flow.Account.Blocked = true;

        Assert.Equal(AuthPasswordLoginStatus.CannotSignIn, await Prove(flow, password: Wrong));

        flow.Account.Blocked = false;
        flow.OnLock = () => flow.Account.Salt = [.. flow.Account.Salt.Reverse()];

        Assert.Equal(AuthPasswordLoginStatus.Stale, await Prove(flow));
        Assert.Equal(0, flow.State.FailedProofs);
    }

    [Fact]
    public async Task The_flow_stops_at_the_limits_before_it_reads_the_account()
    {
        await using var db = NewDb();

        var flow = Flow(db, Limited(perIdentifier: null, perAddress: 1));

        Assert.Equal(AuthPasswordLoginStatus.Proven, await Prove(flow, address: "198.51.100.1"));

        flow.Steps.Clear();

        Assert.Equal(AuthPasswordLoginStatus.Throttled, await Prove(flow, address: "198.51.100.1"));
        Assert.Empty(flow.Steps);
    }

    private HostFlow Flow(SignInDb db, AuthPasswordSignInOptions? options = null) =>
        new(SignIn(db, options), new AuthProofBudget { Clock = clock }, WithPassword());

    private static Task<AuthPasswordLoginStatus> Prove(HostFlow flow, string identifier = "alice", string password = Password, string? address = null) =>
        flow.ProveAsync(AuthIdentifierKind.Username, identifier, password, address, Ct);

    private sealed class HostFlow(AuthPasswordSignIn signIn, AuthProofBudget budget, Account account)
        : AuthPasswordLoginFlow<Account>(signIn, budget)
    {
        public List<string> Steps { get; } = [];

        public Account Account => account;

        public State State { get; } = new();

        public bool Gone { get; set; }

        public bool Locked { get; set; }

        public bool GoOn { get; set; } = true;

        public bool Complete { get; set; } = true;

        public Action? OnLock { get; set; }

        protected override Task<Account?> ReadAsync(long accountID, CancellationToken cancellationToken)
        {
            Steps.Add("read " + accountID);

            return Task.FromResult(Gone ? null : Account);
        }

        protected override void OnNoAccount(string password)
        {
            Steps.Add("no account");

            base.OnNoAccount(password);
        }

        protected override Task<AuthPasswordLoginStatus> AdmitAsync(Account account,
            Func<Account, IAuthSecurityState, AuthPasswordLoginStatus> decide, CancellationToken cancellationToken)
        {
            Steps.Add("lock");
            OnLock?.Invoke();

            var status = decide(account, State);

            Steps.Add("save");

            return Task.FromResult(status);
        }

        protected override bool IsLocked(Account account)
        {
            Steps.Add("locked?");

            return Locked;
        }

        protected override void OnWrongPassword(Account account) => Steps.Add("wrong " + State.FailedProofs);

        protected override bool MayGoOn(Account account)
        {
            Steps.Add("may go on");

            return GoOn;
        }

        protected override void OnProven(Account account) => Steps.Add("proven");

        protected override bool IsComplete(Account account, IAuthSecurityState state)
        {
            Steps.Add("complete?");

            return Complete;
        }
    }
}
