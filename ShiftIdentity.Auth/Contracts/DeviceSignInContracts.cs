using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// Device sign-in (the OAuth 2.0 device authorization grant, RFC 8628). A device without a keyboard asks for two codes and shows
// the public one, also as a QR code. A person opens it on a phone, checks that the phone names the same code as the device, and
// approves it. The device polls with its secret code and gets a session.

/// <summary>A device asks for its codes. <see cref="ClientId"/> is one of the kinds of devices the host named; it is no secret.</summary>
public record StartDeviceAuthorizationRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(64)]
    public string ClientId { get; init; } = "";
}

/// <summary>A device polls with the secret code it was given. The code it shows cannot poll.</summary>
public record DeviceTokenRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(256)]
    public string DeviceCode { get; init; } = "";
}

/// <summary>Names the code a device shows, however the person typed it: to deny it, or to approve it for the signed-in account.</summary>
public record DeviceUserCodeRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(64)]
    public string UserCode { get; init; } = "";
}

/// <summary>
/// Signs the device that shows <see cref="DeviceUserCodeRequest.UserCode"/> in as the account of this username and password. The
/// phone that sends it does not sign in.
/// </summary>
public record ApproveDeviceRequest : DeviceUserCodeRequest
{
    /// <summary>The account's username, email or phone. The spaces around it do not count.</summary>
    [Required]
    [MaxLength(255)]
    public string Username
    {
        get;
        init => field = value?.Trim() ?? "";
    } = "";

    [Required]
    [MaxLength(1024)]
    public string Password { get; init; } = "";
}

/// <summary>
/// The codes of a device: <c>deviceAuthorizationStarted</c>. It keeps <see cref="DeviceCode"/> to itself, shows
/// <see cref="UserCode"/> with a QR code of <see cref="VerificationUriComplete"/>, polls every <see cref="Interval"/> seconds, and
/// asks for new codes when <see cref="ExpiresIn"/> seconds have passed.
/// </summary>
public record DeviceAuthorizationStartedAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "deviceAuthorizationStarted";

    /// <summary>The secret the device polls with. Never show it, and never put it in an address.</summary>
    public string DeviceCode { get; set; } = "";

    /// <summary>The code the device shows, as <c>XXXX-XXXX</c>.</summary>
    public string UserCode { get; set; } = "";

    /// <summary>The page a person types the code on.</summary>
    public string VerificationUri { get; set; } = "";

    /// <summary>The same page with the code in it, for the QR code.</summary>
    public string VerificationUriComplete { get; set; } = "";

    /// <summary>How many seconds the codes work.</summary>
    public int ExpiresIn { get; set; }

    /// <summary>How many seconds to wait between two polls. After a <c>slow_down</c> wait 5 more.</summary>
    public int Interval { get; set; }
}

/// <summary>What a phone shows of a code: <c>deviceAuthorization</c>. It never carries a session.</summary>
public record DeviceAuthorizationAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "deviceAuthorization";

    /// <summary>The code, as <c>XXXX-XXXX</c>. The person compares it with the one on the device.</summary>
    public string UserCode { get; set; } = "";

    /// <summary>The name the host gave this kind of device.</summary>
    public string ClientDisplayName { get; set; } = "";

    /// <summary>The account the device signs in as, for the one who approved it; null for anyone else.</summary>
    public string? AccountName { get; set; }

    public AuthDeviceSignInState State { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>The error codes of OAuth (RFC 8628 and RFC 6749) for the refusals of a poll, which tell the device what to do next.</summary>
public static class DeviceTokenErrors
{
    /// <summary>
    /// The error of a refusal. A device polls on after <c>authorization_pending</c>, <c>slow_down</c> and
    /// <c>temporarily_unavailable</c>, asks for new codes after <c>expired_token</c> and <c>invalid_grant</c>, and stops after
    /// <c>access_denied</c>.
    /// </summary>
    public static string Of(AuthFailureCode code) => code switch
    {
        AuthFailureCode.AuthorizationPending => "authorization_pending",
        AuthFailureCode.SlowDown or AuthFailureCode.AttemptsExhausted => "slow_down",
        AuthFailureCode.ExpiredToken => "expired_token",
        AuthFailureCode.InvalidRequest => "invalid_request",
        AuthFailureCode.InvalidGrant => "invalid_grant",
        AuthFailureCode.Unavailable => "temporarily_unavailable",
        // Denied, or the account can no longer sign the device in: blocked, changed, not allowed, or the kind of device is gone.
        _ => "access_denied",
    };
}
