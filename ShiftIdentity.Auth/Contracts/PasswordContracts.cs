using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests of the password endpoints: forgot, reset and change.

/// <summary>Asks for a code to set a new password with.</summary>
public record ForgotPasswordRequest : PhoneOrEmailRequest;

/// <summary>Sets a new password with the code <see cref="ForgotPasswordRequest"/> asked for.</summary>
public record ResetPasswordRequest : PhoneOrEmailRequest
{
    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";

    [Required]
    [MaxLength(512)]
    public string NewPassword { get; init; } = "";
}

/// <summary>
/// Starts changing the signed-in account's password. The answer asks for the current password, then for a code when the
/// account has an authenticator, then for the new one.
/// </summary>
public record StartPasswordChangeRequest : IShiftEntityValidatable
{
    /// <summary>The challenge of the app's verifier, which every next step is proven with.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";
}
