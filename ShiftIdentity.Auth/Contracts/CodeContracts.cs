using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and responses of the one-time codes: asking for one, and signing in with one.

/// <summary>A request about one phone number or one email address, whichever the caller uses.</summary>
public abstract record PhoneOrEmailRequest : IShiftEntityValidatable
{
    /// <summary>The phone number; leave it out when <see cref="Email"/> is sent.</summary>
    [MaxLength(32)]
    public string? Phone { get; init; }

    /// <summary>The email address; leave it out when <see cref="Phone"/> is sent.</summary>
    [MaxLength(256)]
    [EmailAddress]
    public string? Email { get; init; }
}

/// <summary>What a code is asked for. A code for one purpose is never accepted for another.</summary>
public enum CodePurpose
{
    /// <summary>To sign in to the account that has the phone or the email.</summary>
    SignIn = 1,

    /// <summary>To register an account with the phone or the email.</summary>
    Register = 2,
}

/// <summary>Asks for a code.</summary>
public record SendCodeRequest : PhoneOrEmailRequest
{
    /// <summary>What the code is for.</summary>
    [Required]
    [EnumDataType(typeof(CodePurpose))]
    public CodePurpose? Purpose { get; init; }
}

/// <summary>
/// The answer to asking for a code. It is the same whether or not an account has the phone or the email; a sign-in code is
/// sent only when one does: <c>deliveryRequested</c>.
/// </summary>
public record CodeSentAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "deliveryRequested";

    /// <summary>The earliest time a new code can be asked for.</summary>
    public DateTimeOffset ResendAfter { get; set; }

    /// <summary>When the code stops being accepted.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Signs in with a code sent for <see cref="CodePurpose.SignIn"/>.</summary>
public record CodeSignInRequest : PhoneOrEmailRequest
{
    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";

    /// <summary>The challenge of the app's verifier, which a next step is proven with.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";

    /// <summary>The device's own ID, when the app has one, kept on the session.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}
