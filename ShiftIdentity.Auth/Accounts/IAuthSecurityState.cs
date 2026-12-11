namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// An account's security state, in a table of the host's keyed by the account ID. The host's own state type implements
/// it; the package finds the row by its primary key.
/// </summary>
public interface IAuthSecurityState
{
    /// <summary>
    /// Raised by the host to sign the account out everywhere: a session whose sign-in saw a lower version ends at its
    /// next refresh.
    /// </summary>
    long SecurityVersion { get; set; }

    /// <summary>The wrong proofs in the current window (<see cref="AuthProofBudget"/>).</summary>
    int FailedProofs { get; set; }

    /// <summary>When the current window of wrong proofs started; null when there is none.</summary>
    DateTimeOffset? FailureWindowStart { get; set; }
}
