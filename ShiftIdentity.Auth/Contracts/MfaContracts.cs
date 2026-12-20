using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and responses of the authenticator endpoints: status, set up, activate, turn off, and the sign-in step
// that takes a code.

/// <summary>Whether the account signs in with an authenticator code after its password.</summary>
public record MfaStatusResponse
{
    public bool Enabled { get; set; }
}

/// <summary>
/// Starts adding an authenticator. The caller proves again who they are: with the password, or, when the account already
/// has an authenticator, with a code of that one.
/// </summary>
public record MfaSetupRequest : IShiftEntityValidatable
{
    /// <summary>The account's password, when it has no authenticator yet.</summary>
    [MaxLength(1024)]
    public string? Password { get; init; }

    /// <summary>A code of the authenticator being replaced.</summary>
    [MaxLength(16)]
    public string? Code { get; init; }
}

/// <summary>A new authenticator to add to an app. Nothing has changed on the account until it is activated with a code.</summary>
public record MfaSetupResponse
{
    /// <summary>What activating sends back with the first code.</summary>
    public string Pending { get; set; } = "";

    /// <summary>The secret, to type into an app that cannot scan.</summary>
    public string ManualKey { get; set; } = "";

    /// <summary>The <c>otpauth://</c> URI, to open the app on the same device.</summary>
    public string Uri { get; set; } = "";

    /// <summary>The URI as a QR code, in SVG.</summary>
    public string QrCodeSvg { get; set; } = "";

    public static MfaSetupResponse From(AuthPendingSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);

        return new()
        {
            Pending = setup.Pending,
            ManualKey = setup.ManualKey,
            Uri = setup.Uri,
            QrCodeSvg = setup.QrCodeSvg,
        };
    }
}

/// <summary>Turns the authenticator on, with its first code.</summary>
public record MfaActivateRequest : IShiftEntityValidatable
{
    /// <summary>The pending value the setup answered.</summary>
    [Required]
    [MaxLength(2048)]
    public string Pending { get; init; } = "";

    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";
}

/// <summary>Turns the authenticator off, with a code of it.</summary>
public record MfaTurnOffRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";
}

/// <summary>Finishes a sign-in that answered <see cref="SignInStep.Mfa"/>.</summary>
public record MfaSignInRequest : IShiftEntityValidatable
{
    /// <summary>The pending value the sign-in answered.</summary>
    [Required]
    [MaxLength(2048)]
    public string Pending { get; init; } = "";

    [Required]
    [MaxLength(16)]
    public string Code { get; init; } = "";
}
