using ShiftSoftware.ShiftEntity.Core;

namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// The base class for a host's account: a ShiftEntity with the columns every sign-in method needs. A host derives from it
/// and adds its own columns. An account on a table that already exists, whose columns have other names, implements the
/// interfaces instead (<see cref="IAuthAccount"/> and the ones for the methods it uses).
/// </summary>
/// <remarks>
/// Having a column turns no sign-in method on: which methods the host offers is the host's setting.
/// <see cref="AuthAccountModel.ConfigureAuthAccount{TAccount}"/> maps these columns.
/// </remarks>
/// <typeparam name="T">The host's account entity itself.</typeparam>
public abstract class AuthAccount<T> : ShiftEntity<T>, IPhoneAuthAccount, IEmailAuthAccount, IPasswordAuthAccount
    where T : AuthAccount<T>
{
    /// <inheritdoc/>
    public string? Phone { get; set; }

    /// <inheritdoc/>
    public string? Email { get; set; }

    /// <summary>The password's hash; empty for an account without a password.</summary>
    public byte[] PasswordHash { get; set; } = [];

    /// <summary>The salt the hash was made with; empty for an account without a password.</summary>
    public byte[] Salt { get; set; } = [];

    /// <inheritdoc/>
    public bool RequireChangePassword { get; set; }

    /// <summary>
    /// Whether the account may sign in now: true unless it is deleted. Override it to add the host's own rule, such as a
    /// blocked flag. It is not a column.
    /// </summary>
    public virtual bool CanSignIn => !IsDeleted;
}
