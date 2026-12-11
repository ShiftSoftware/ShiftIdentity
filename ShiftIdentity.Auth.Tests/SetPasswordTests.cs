using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class SetPasswordTests
{
    private const string Current = "the current long password";
    private const string Next = "a brand new long password";

    private static Account WithPassword(string password = Current)
    {
        var hashed = AuthPasswordHash.Create(password);

        return new Account
        {
            ID = 1,
            PasswordHash = hashed.Hash,
            Salt = hashed.Salt,
            RequireChangePassword = true,
        };
    }

    [Fact]
    public void A_prepared_password_is_set_with_the_security_version_raised_and_the_required_change_cleared()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "alice", Next);

        Assert.Null(prepared.Failure);
        Assert.NotNull(prepared.Password);
        Assert.Equal(1, prepared.AccountID);

        Assert.True(passwords.Set(prepared, account, state));

        Assert.True(AuthPasswordHash.Verify(Next, account.Salt, account.PasswordHash));
        Assert.False(AuthPasswordHash.Verify(Current, account.Salt, account.PasswordHash));
        Assert.False(account.RequireChangePassword);
        Assert.Equal(8, state.SecurityVersion);
    }

    [Fact]
    public void An_administrator_can_ask_for_another_change_at_the_next_sign_in()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "alice", Next);

        Assert.True(passwords.Set(prepared, account, state, requireChange: true));

        Assert.True(account.RequireChangePassword);
    }

    [Theory]
    [InlineData("short", AuthPasswordFailure.TooShort)]
    [InlineData("passwordpassword", AuthPasswordFailure.Blocked)]
    [InlineData("alice123", AuthPasswordFailure.TooShort)]
    [InlineData("aliceSAlongusername123", AuthPasswordFailure.Blocked)]
    [InlineData(Current, AuthPasswordFailure.SameAsCurrent)]
    public void A_refused_password_is_never_hashed(string password, AuthPasswordFailure failure)
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "aliceSAlongusername", password);

        Assert.Equal(failure, prepared.Failure);
        Assert.Null(prepared.Password);
        Assert.Throws<ArgumentException>(() => passwords.Set(prepared, account, state));
        Assert.Equal(7, state.SecurityVersion);
    }

    [Fact]
    public void The_policy_comes_before_the_current_password()
    {
        // A short current password (set before the rules) is refused as too short, not as the current one.
        var passwords = new AuthPasswords();
        var account = WithPassword("short");

        var prepared = passwords.Prepare(account, new State(), "alice", "short");

        Assert.Equal(AuthPasswordFailure.TooShort, prepared.Failure);
    }

    [Fact]
    public void The_host_can_add_blocked_passwords()
    {
        var passwords = new AuthPasswords(new AuthPasswordPolicy([Next]));

        var prepared = passwords.Prepare(WithPassword(), new State(), "alice", Next.ToUpperInvariant());

        Assert.Equal(AuthPasswordFailure.Blocked, prepared.Failure);
    }

    [Fact]
    public void A_password_changed_after_it_was_read_is_not_overwritten()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "alice", Next);
        var meanwhile = AuthPasswordHash.Create("someone else's long password");

        account.PasswordHash = meanwhile.Hash;
        account.Salt = meanwhile.Salt;

        Assert.False(passwords.IsCurrent(prepared, account, state));
        Assert.False(passwords.Set(prepared, account, state));
        Assert.Same(meanwhile.Hash, account.PasswordHash);
        Assert.True(account.RequireChangePassword);
        Assert.Equal(7, state.SecurityVersion);
    }

    [Fact]
    public void A_security_version_raised_after_it_was_read_refuses_the_set()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "alice", Next);

        state.SecurityVersion++;

        Assert.False(passwords.Set(prepared, account, state));
        Assert.True(AuthPasswordHash.Verify(Current, account.Salt, account.PasswordHash));
        Assert.Equal(8, state.SecurityVersion);
    }

    [Fact]
    public void A_held_password_is_set_after_a_further_step()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var held = passwords.Prepare(account, state, "alice", Next).Password!;

        passwords.Set(held, account, state);

        Assert.True(AuthPasswordHash.Verify(Next, account.Salt, account.PasswordHash));
        Assert.False(account.RequireChangePassword);
        Assert.Equal(8, state.SecurityVersion);
    }

    [Fact]
    public void A_password_prepared_for_another_account_is_refused()
    {
        var passwords = new AuthPasswords();
        var account = WithPassword();
        var state = new State();

        var prepared = passwords.Prepare(account, state, "alice", Next);

        var other = new Account
        {
            ID = 2,
            PasswordHash = account.PasswordHash,
            Salt = account.Salt,
        };

        Assert.Throws<ArgumentException>(() => passwords.Set(prepared, other, state));
    }

    private sealed class Account : IPasswordAuthAccount
    {
        public long ID { get; set; }

        public bool CanSignIn => true;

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
