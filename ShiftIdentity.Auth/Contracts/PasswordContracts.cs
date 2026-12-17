using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests of the password endpoints: forgot, reset, change, and the sign-in step that takes a new password.

/// <summary>Asks for a code to set a new password with.</summary>
public record ForgotPasswordRequest : PhoneOrEmailRequest;

/// <summary>Sets a new password with the code <see cref="ForgotPasswordRequest"/> asked for.</summary>
public record ResetPasswordRequest : PhoneOrEmailRequest
{
    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";

    [Required]
    [MaxLength(1024)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Changes the signed-in account's password.</summary>
public record ChangePasswordRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(1024)]
    public string CurrentPassword { get; init; } = "";

    [Required]
    [MaxLength(1024)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Finishes a sign-in that answered <see cref="SignInStep.ChangePassword"/>.</summary>
public record NewPasswordSignInRequest : IShiftEntityValidatable
{
    /// <summary>The pending value the sign-in answered.</summary>
    [Required]
    [MaxLength(2048)]
    public string Pending { get; init; } = "";

    [Required]
    [MaxLength(1024)]
    public string NewPassword { get; init; } = "";
}
