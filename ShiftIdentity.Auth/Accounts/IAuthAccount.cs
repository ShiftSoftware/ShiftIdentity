namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// An account the package can sign in. The host's own account entity implements it (and the interfaces for the
/// proofs it accepts); the package never asks for a base class or a fixed entity.
/// </summary>
/// <remarks>
/// An existing property of the same name satisfies a member. A column with another name is matched with an explicit
/// interface implementation (a getter and, where the member has one, a setter), so no live table needs a migration.
/// </remarks>
public interface IAuthAccount
{
    /// <summary>The account's ID, the key every table of the package refers to.</summary>
    long ID { get; }

    /// <summary>Whether the account may sign in now: false when it is blocked or deleted.</summary>
    bool CanSignIn { get; }
}

/// <summary>An account that signs in with a code sent to its phone.</summary>
public interface IPhoneAuthAccount : IAuthAccount
{
    /// <summary>
    /// The phone number the codes go to, in the form the host stores it. The package writes it when an account
    /// registers or changes its phone, after checking and normalizing it.
    /// </summary>
    string? Phone { get; set; }
}

/// <summary>An account that has an email address: needed for codes by email and for finding the account of an external login by its verified email.</summary>
public interface IEmailAuthAccount : IAuthAccount
{
    /// <summary>
    /// The account's email address. The package writes it when an account registers or changes its email, after
    /// checking and normalizing it.
    /// </summary>
    string? Email { get; set; }
}

/// <summary>
/// An account that signs in with a password. The package reads and writes the hash and salt
/// (<see cref="Passwords.AuthPasswordHash"/>); the password itself is never stored.
/// </summary>
public interface IPasswordAuthAccount : IAuthAccount
{
    /// <summary>The password's hash.</summary>
    byte[] PasswordHash { get; set; }

    /// <summary>The salt the hash was made with.</summary>
    byte[] Salt { get; set; }

    /// <summary>
    /// Whether the account owes a new password at its next sign-in. The package sets and clears it with the password
    /// (<see cref="Passwords.AuthPasswords"/>); asking for the change at sign-in is the host's step.
    /// </summary>
    bool RequireChangePassword { get; set; }
}
