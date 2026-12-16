namespace ShiftSoftware.ShiftIdentity.Core.Models;

public class SecuritySettingsModel
{
    /// <summary>
    /// How many wrong passwords and codes an account takes before every further one is refused, the correct ones too. One
    /// count covers passwords, authenticator codes and recovery codes, so it is also what protects a six-digit code from
    /// being guessed. A completed sign-in clears it. Applies as written, stricter or looser. Zero (not set) means 10; a
    /// negative value stops the host. Whatever the value, one sign-in takes at most five wrong codes and then starts again
    /// from the password.
    /// </summary>
    /// <remarks>
    /// A host without the identity authority (an Azure Functions login) has no default and no check: zero or less locks the
    /// account at the first wrong password, if <see cref="LockDownInMinutes"/> is above zero. It keeps a count of its own,
    /// of passwords only, which a sign-in clears and time does not.
    /// </remarks>
    public int LoginAttemptsForLockDown { get; set; }

    /// <summary>
    /// How many minutes <see cref="LoginAttemptsForLockDown"/> covers. They count from the first wrong attempt, not from
    /// the last one: when they have passed, the account can be tried again and the count starts over. A lock ends
    /// sooner when an administrator sets a password for the account, or when its owner signs in with Microsoft or Google and
    /// is not asked for a Shift authenticator code. A password set through a reset link does not end it, and nobody can set
    /// the password of a built-in account. Anyone who knows a username can cause a lock, so keep the time short. Applies as
    /// written. Zero (not set) means 15; a negative value stops the host.
    /// </summary>
    /// <remarks>
    /// A host without the identity authority (an Azure Functions login) counts them from the attempt that locked the
    /// account, and there zero or less means that no account is locked. A Microsoft or Google sign-in does not end its lock.
    /// </remarks>
    public int LockDownInMinutes { get; set; }

    public bool RequirePasswordChange { get; set; }

    /// <summary>
    /// For legacy clients that cannot complete interactive steps. Login and refresh refuse accounts requiring
    /// password change, an authenticator or MFA recovery. Does not change token lifetimes or authority policy.
    /// </summary>
    public bool PasswordOnly { get; set; }
}
