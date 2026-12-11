using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Passwords;

/// <summary>
/// A new password checked and hashed outside the host's lock (<see cref="AuthPasswords.Prepare"/>). It carries the
/// password and security version the account had when it was read, so setting it inside the lock knows nothing changed
/// meanwhile.
/// </summary>
public sealed class AuthNewPassword
{
    internal AuthNewPassword(long accountID, byte[] hash, byte[] salt, long securityVersion, AuthPasswordFailure? failure,
        AuthHashedPassword? password)
    {
        AccountID = accountID;
        Hash = hash;
        Salt = salt;
        SecurityVersion = securityVersion;
        Failure = failure;
        Password = password;
    }

    /// <summary>The account the password is for.</summary>
    public long AccountID { get; }

    /// <summary>Why the password may not be set; null when it may.</summary>
    public AuthPasswordFailure? Failure { get; }

    /// <summary>
    /// The new password's hash and salt; null when it was refused. A host that sets it only after a further step (a code)
    /// keeps it until then and sets it with <see cref="AuthPasswords.Set(AuthHashedPassword, IPasswordAuthAccount, IAuthSecurityState, bool)"/>.
    /// </summary>
    public AuthHashedPassword? Password { get; }

    internal byte[] Hash { get; }

    internal byte[] Salt { get; }

    internal long SecurityVersion { get; }
}

/// <summary>
/// Setting an account's password, in two calls so the slow hash never runs while the host holds its lock: check and hash
/// the new password against the account as the host read it (<see cref="Prepare"/>), then, inside the host's transaction
/// with the account and its security state locked, set it (<see cref="Set(AuthNewPassword, IPasswordAuthAccount, IAuthSecurityState, bool)"/>).
/// Setting it raises the security version, so every session of the account ends at its next refresh; a host that lets
/// this device go on issues it a session afterwards, replacing the one it had. How the person got here (a reset link,
/// the current password, an administrator) is the host's.
/// </summary>
/// <param name="policy">The rules for a new password; the defaults when null.</param>
public sealed class AuthPasswords(AuthPasswordPolicy? policy = null)
{
    /// <summary>The rules a new password is checked against.</summary>
    public AuthPasswordPolicy Policy { get; } = policy ?? new();

    /// <summary>
    /// Checks <paramref name="password"/> against the policy and the account's current password, and hashes it when it
    /// passes. Called outside the host's lock, on the account and security state as the host read them.
    /// </summary>
    /// <param name="account">The account, as read.</param>
    /// <param name="state">The account's security state, as read.</param>
    /// <param name="username">The account's username, which the password may not be based on.</param>
    /// <param name="password">The new password.</param>
    public AuthNewPassword Prepare(IPasswordAuthAccount account, IAuthSecurityState state, string username, string? password)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(username);

        var failure = Policy.Validate(password, username);

        if (failure is null && AuthPasswordHash.Verify(password, account.Salt, account.PasswordHash))
            failure = AuthPasswordFailure.SameAsCurrent;

        var hashed = failure is null
            ? AuthPasswordHash.Create(password!)
            : null;

        return new(
            account.ID,
            [.. account.PasswordHash],
            [.. account.Salt],
            state.SecurityVersion,
            failure,
            hashed);
    }

    /// <summary>
    /// Whether the account still has the password and security version it had when <paramref name="prepared"/> was made.
    /// Called inside the host's transaction, for a host that answers a change with its own refusal before it sets.
    /// </summary>
    public bool IsCurrent(AuthNewPassword prepared, IPasswordAuthAccount account, IAuthSecurityState state)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(state);

        if (account.ID != prepared.AccountID)
            throw new ArgumentException("The password was prepared for another account.", nameof(account));

        return state.SecurityVersion == prepared.SecurityVersion &&
            CryptographicOperations.FixedTimeEquals(prepared.Hash, account.PasswordHash) &&
            CryptographicOperations.FixedTimeEquals(prepared.Salt, account.Salt);
    }

    /// <summary>
    /// Sets the prepared password inside the host's transaction, on the account and its security state as the host locked
    /// them; the host saves both with the rest of its change. False, and nothing written, when the account's password or
    /// security version changed since it was read.
    /// </summary>
    /// <param name="prepared">The password <see cref="Prepare"/> accepted.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    /// <param name="requireChange">Whether the account owes another new password at its next sign-in (an administrator's choice).</param>
    /// <exception cref="ArgumentException"><see cref="Prepare"/> refused the password.</exception>
    public bool Set(AuthNewPassword prepared, IPasswordAuthAccount account, IAuthSecurityState state, bool requireChange = false)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        if (prepared.Password is not { } password)
            throw new ArgumentException("The password was refused; it cannot be set.", nameof(prepared));

        if (!IsCurrent(prepared, account, state))
            return false;

        Set(password, account, state, requireChange);

        return true;
    }

    /// <summary>
    /// Sets a password the host held across a further step (<see cref="AuthNewPassword.Password"/>), inside its
    /// transaction. The host has checked itself that the account did not change since the password was prepared.
    /// </summary>
    /// <param name="password">The hash and salt to set.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    /// <param name="requireChange">Whether the account owes another new password at its next sign-in.</param>
    public void Set(AuthHashedPassword password, IPasswordAuthAccount account, IAuthSecurityState state, bool requireChange = false)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(state);

        account.PasswordHash = password.Hash;
        account.Salt = password.Salt;
        account.RequireChangePassword = requireChange;

        state.SecurityVersion = checked(state.SecurityVersion + 1);
    }
}
