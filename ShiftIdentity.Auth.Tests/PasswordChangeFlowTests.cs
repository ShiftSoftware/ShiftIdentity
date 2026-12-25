using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The steps of a password change that ShiftIdentity and the ready-made endpoints share, and the ones a host of its own
/// overrides.
/// </summary>
public sealed class PasswordChangeFlowTests
{
    private const string Current = "the current long password";
    private const string Next = "a brand new long password";

    private readonly TestClock clock = new(new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly AuthPasswords passwords = new();
    private readonly AuthProofBudget budget;
    private readonly AuthPasswordSignIn signIn;

    public PasswordChangeFlowTests()
    {
        budget = new() { Clock = clock };
        signIn = new(new NoIdentifiers(), budget);
    }

    [Theory]
    [InlineData(true, false, false, AuthOperationStep.ExistingMfa)]
    [InlineData(true, false, true, AuthOperationStep.ExistingMfa)]
    [InlineData(true, true, true, AuthOperationStep.ExistingMfa)]
    [InlineData(false, false, false, AuthOperationStep.PasswordChange)]
    [InlineData(false, true, false, AuthOperationStep.PasswordChange)]
    [InlineData(false, true, true, AuthOperationStep.NewMfa)]
    [InlineData(false, false, true, null)]
    public void The_steps_come_in_one_order(bool owesCode, bool owesNewAuthenticator, bool hasNewPassword, AuthOperationStep? expected)
    {
        Assert.Equal(expected, AuthPasswordChangeFlow.NextStep(owesCode, owesNewAuthenticator, hasNewPassword));
    }

    [Fact]
    public void A_wrong_password_is_counted_and_a_right_one_replaces_an_old_hash_and_keeps_the_count()
    {
        var flow = new AuthPasswordChangeFlow(signIn, passwords, budget);
        var (account, state) = (OldAccount(), new State());

        Assert.Equal(AuthPasswordAdmission.WrongPassword, flow.AcceptPassword(signIn.Check(account, Next), account, state));
        Assert.Equal((64, 1), (account.PasswordHash.Length, state.FailedProofs));

        Assert.Equal(AuthPasswordAdmission.Proven, flow.AcceptPassword(signIn.Check(account, Current), account, state));
        Assert.Equal((41, 1, 7L), (account.PasswordHash.Length, state.FailedProofs, state.SecurityVersion));
        Assert.True(AuthPasswordHash.Verify(Current, account.Salt, account.PasswordHash));
    }

    [Fact]
    public void What_is_not_a_wrong_password_is_not_counted()
    {
        var flow = new AuthPasswordChangeFlow(signIn, passwords, budget);
        var (account, state) = (OldAccount(), new State());
        var check = signIn.Check(account, Next);

        account.Blocked = true;

        Assert.Equal(AuthPasswordAdmission.CannotSignIn, flow.AcceptPassword(check, account, state));

        account.Blocked = false;
        account.Salt = [.. account.Salt.Reverse()];

        Assert.Equal(AuthPasswordAdmission.Stale, flow.AcceptPassword(check, account, state));
        Assert.Equal(0, state.FailedProofs);

        account = OldAccount();
        (state.FailedProofs, state.FailureWindowStart) = (10, clock.Now);

        Assert.Equal(AuthPasswordAdmission.Exhausted, flow.AcceptPassword(signIn.Check(account, Current), account, state));
        Assert.Equal((10, 64), (state.FailedProofs, account.PasswordHash.Length));
    }

    [Fact]
    public void The_new_password_raises_the_version_and_clears_the_count()
    {
        var flow = new AuthPasswordChangeFlow(signIn, passwords, budget);
        var (account, state) = (OldAccount(), Counted());
        var prepared = passwords.Prepare(account, state, "alice", Next);

        Assert.True(flow.Set(prepared, account, state));
        Assert.Equal((8L, 0, null, false), (state.SecurityVersion, state.FailedProofs, state.FailureWindowStart, account.RequireChangePassword));
        Assert.True(AuthPasswordHash.Verify(Next, account.Salt, account.PasswordHash));

        // The account changed since the password was prepared, this time by the change itself.
        state.FailedProofs = 1;

        Assert.False(flow.Set(prepared, account, state));
        Assert.Equal((8L, 1), (state.SecurityVersion, state.FailedProofs));

        // One the host kept over a further step.
        (account, state) = (OldAccount(), Counted());

        flow.Set(prepared.Password!, account, state);

        Assert.Equal((8L, 0), (state.SecurityVersion, state.FailedProofs));
        Assert.True(AuthPasswordHash.Verify(Next, account.Salt, account.PasswordHash));
    }

    [Fact]
    public void A_host_overrides_the_steps_and_their_order_stays()
    {
        var flow = new HostFlow(signIn, passwords, budget);
        var (account, state) = (OldAccount(), new State());

        flow.AcceptPassword(signIn.Check(account, Next), account, state);
        flow.AcceptPassword(signIn.Check(account, Current), account, state);
        flow.Set(passwords.Prepare(account, state, "alice", Next).Password!, account, state);

        Assert.Equal(["locked?", "wrong", "locked?", "upgrade", "clear at 8"], flow.Steps);
        Assert.Equal(1, state.FailedProofs);

        flow.Locked = true;
        flow.Steps.Clear();

        Assert.Equal(AuthPasswordAdmission.Exhausted, flow.AcceptPassword(signIn.Check(account, Current), account, state));
        Assert.Equal(["locked?"], flow.Steps);
        Assert.Equal(1, state.FailedProofs);
    }

    // Its hash is of the older form.
    private static Account OldAccount()
    {
        var salt = RandomNumberGenerator.GetBytes(128);

        return new()
        {
            ID = 1,
            Salt = salt,
            PasswordHash = HMACSHA512.HashData(salt, Encoding.UTF8.GetBytes(Current)),
            RequireChangePassword = true,
        };
    }

    private State Counted() => new() { FailedProofs = 3, FailureWindowStart = clock.Now };

    private sealed class HostFlow(AuthPasswordSignIn signIn, AuthPasswords passwords, AuthProofBudget budget)
        : AuthPasswordChangeFlow(signIn, passwords, budget)
    {
        public List<string> Steps { get; } = [];

        public bool Locked { get; set; }

        protected override bool IsLocked(IPasswordAuthAccount account)
        {
            Steps.Add("locked?");

            return Locked;
        }

        protected override void OnWrongPassword(IPasswordAuthAccount account) => Steps.Add("wrong");

        protected override void Upgrade(AuthPasswordCheck check, IPasswordAuthAccount account) => Steps.Add("upgrade");

        protected override void ClearAttempts(IAuthSecurityState state) => Steps.Add("clear at " + state.SecurityVersion);
    }

    private sealed class NoIdentifiers : IAuthIdentifierLookup
    {
        public Task<AuthIdentifierMatch?> FindAsync(AuthIdentifierKind kind, string value, CancellationToken cancellationToken) =>
            Task.FromResult<AuthIdentifierMatch?>(null);

        public Task<bool> InUseAsync(AuthIdentifierKind kind, string value, long exceptAccountID, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class Account : IPasswordAuthAccount
    {
        public long ID { get; set; }

        public bool Blocked { get; set; }

        public bool CanSignIn => !Blocked;

        public byte[] PasswordHash { get; set; } = [];

        public byte[] Salt { get; set; } = [];

        public bool RequireChangePassword { get; set; }
    }

    private sealed class State : IAuthSecurityState
    {
        public long SecurityVersion { get; set; } = 7;

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }
    }
}
