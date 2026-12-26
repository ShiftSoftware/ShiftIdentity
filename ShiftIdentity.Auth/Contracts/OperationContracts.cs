using ShiftSoftware.ShiftEntity.Model.Validation;
using System.ComponentModel.DataAnnotations;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// What starts and continues a sign-in or a change of more than one request. The app makes a random verifier, starts with its
// challenge (the SHA-256 of the verifier, in Base64Url), and proves each next request with the verifier itself, so a handle
// alone, seen on its way, continues nothing.

/// <summary>The shapes of a code challenge and of its verifier.</summary>
public static class CodeChallengeFormat
{
    /// <summary>32 bytes in Base64Url.</summary>
    public const string Challenge = "^[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]$";

    public const int VerifierMinLength = 43;

    public const int VerifierMaxLength = 128;
}

/// <summary>Continues with the verifier. The handle is in the request's header, <c>Authorization: Operation {handle}</c>.</summary>
public abstract record NextStepRequest : IShiftEntityValidatable
{
    /// <summary>The verifier whose challenge the first request sent.</summary>
    [Required]
    [StringLength(CodeChallengeFormat.VerifierMaxLength, MinimumLength = CodeChallengeFormat.VerifierMinLength)]
    public string CodeVerifier { get; init; } = "";
}

/// <summary>Gives a code of an authenticator: the account's own, or the new one's first.</summary>
public record CompleteMfaRequest : NextStepRequest
{
    [Required]
    [RegularExpression("^[0-9]{6,8}$")]
    public string Code { get; init; } = "";
}

/// <summary>Gives the account's current password.</summary>
public record PasswordChangeProofRequest : NextStepRequest
{
    [Required]
    [MaxLength(1024)]
    public string CurrentPassword { get; init; } = "";
}

/// <summary>Gives the new password.</summary>
public record CompletePasswordChangeRequest : NextStepRequest
{
    [Required]
    [MaxLength(512)]
    public string NewPassword { get; init; } = "";
}

/// <summary>Gives the steps up.</summary>
public record CancelOperationRequest : NextStepRequest;
