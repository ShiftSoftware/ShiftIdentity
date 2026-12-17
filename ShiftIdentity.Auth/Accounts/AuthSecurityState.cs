namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// The package's own security state, one row per account in <c>AuthSecurityStates</c>
/// (<see cref="AuthSecurityStateModel.ConfigureAuthSecurityStates{TAccount}"/>). A host that already keeps these values in a
/// table of its own implements <see cref="IAuthSecurityState"/> on that instead.
/// </summary>
/// <remarks>
/// It is apart from the account on purpose: a wrong password writes it, and the account's row, its audit fields and its
/// history stay untouched.
/// </remarks>
public sealed class AuthSecurityState : IAuthSecurityState
{
    /// <summary>The account, and the row's key.</summary>
    public long AccountID { get; set; }

    /// <inheritdoc/>
    public long SecurityVersion { get; set; }

    /// <inheritdoc/>
    public int FailedProofs { get; set; }

    /// <inheritdoc/>
    public DateTimeOffset? FailureWindowStart { get; set; }

    /// <summary>Refuses a lost update.</summary>
    public byte[] RowVersion { get; set; } = [];
}
