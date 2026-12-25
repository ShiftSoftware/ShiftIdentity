using ShiftSoftware.ShiftEntity.Model.Validation;
using System.ComponentModel.DataAnnotations;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and answers of the signed-in account's authenticator: status, start and turn off. The steps between take the
// requests of OperationContracts.

/// <summary>Whether the account signs in with an authenticator code after its password: <c>authenticatorStatus</c>.</summary>
public record MfaStatusAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "authenticatorStatus";

    /// <summary>Whether the account has an authenticator.</summary>
    public bool Enrolled { get; set; }

    /// <summary>Whether an administrator asked the account to set up another one; never here.</summary>
    public bool RecoveryRequired { get; set; }

    /// <summary>Whether every account must have one, so that none can be turned off; false unless the host says so.</summary>
    public bool Mandatory { get; set; }

    /// <summary>Whether the account signs in with Microsoft only, and so has no authenticator here; never here.</summary>
    public bool MicrosoftOnly { get; set; }
}

/// <summary>
/// Starts adding an authenticator, or replacing the account's. The answer asks for a proof first: the password, or a code of
/// the authenticator being replaced.
/// </summary>
public record StartMfaRequest : IShiftEntityValidatable
{
    /// <summary>The challenge of the app's verifier, which every next step is proven with.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";

    /// <summary>True exactly when the account has an authenticator already.</summary>
    public bool Replace { get; init; }
}

/// <summary>Turns the authenticator off, with a code of it.</summary>
public record TurnOffMfaRequest : IShiftEntityValidatable
{
    [Required]
    [RegularExpression("^[0-9]{6,8}$")]
    public string Code { get; init; } = "";
}
