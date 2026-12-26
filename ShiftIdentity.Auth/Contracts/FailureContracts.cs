using ShiftSoftware.ShiftIdentity.Auth.Passwords;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

/// <summary>
/// What kind of refusal an answer is. The names and the numbers are those of ShiftIdentity's own sign-in, so one client reads
/// both; <see cref="AuthResultCode"/> says which refusal it is.
/// </summary>
public enum AuthFailureCode
{
    /// <summary>The request is missing a value or has one in the wrong shape.</summary>
    InvalidRequest = 0,

    /// <summary>The password or the code is wrong. The same step can be tried again.</summary>
    InvalidProof = 1,

    /// <summary>The token or the handle is not one that works: sign in again, or start again.</summary>
    InvalidGrant = 2,

    /// <summary>The account changed since: sign in again, or start again.</summary>
    StaleOperation = 3,

    /// <summary>The time for it has passed.</summary>
    Expired = 4,

    /// <summary>Too many attempts.</summary>
    AttemptsExhausted = 5,

    /// <summary>The account may not sign in.</summary>
    AccountUnavailable = 6,

    /// <summary>The app may not do this.</summary>
    ClientDenied = 7,

    /// <summary>The same request may work later.</summary>
    Unavailable = 8,

    /// <summary>The new password breaks a rule. Another one can be sent.</summary>
    InvalidNewPassword = 9,

    /// <summary>Another account has the phone, the email or the username.</summary>
    DuplicateIdentifier = 10,

    /// <summary>The person signs in again before this is done.</summary>
    ReauthenticationRequired = 11,

    // 12 and 13 are of ShiftIdentity's sign-in with a provider.

    /// <summary>Nobody has approved the device's code yet. The device polls on.</summary>
    AuthorizationPending = 14,

    /// <summary>The device polled before its interval passed. It waits 5 seconds more from now on.</summary>
    SlowDown = 15,

    /// <summary>The device's code was denied. The device stops.</summary>
    AccessDenied = 16,

    /// <summary>The device's code expired before it got a session. The device asks for a new one.</summary>
    ExpiredToken = 17,

    /// <summary>The account may not be signed in on a device. Said only after its password was right.</summary>
    DeviceSignInNotAllowed = 18,
}

/// <summary>The kind of each refusal.</summary>
public static class AuthFailureCodes
{
    public static AuthFailureCode Of(AuthResultCode code) => code switch
    {
        AuthResultCode.InvalidRequest or
        AuthResultCode.IdentifierInvalid or
        AuthResultCode.NotFound => AuthFailureCode.InvalidRequest,

        AuthResultCode.InvalidCredentials or
        AuthResultCode.PasswordWrong or
        AuthResultCode.CodeWrong => AuthFailureCode.InvalidProof,

        AuthResultCode.SessionUnknown or
        AuthResultCode.SessionEnded or
        AuthResultCode.StepUnknown or
        AuthResultCode.CodeNotSent or
        AuthResultCode.ProviderTokenRefused => AuthFailureCode.InvalidGrant,

        AuthResultCode.Conflict or
        AuthResultCode.SessionOutdated or
        AuthResultCode.StepOutdated => AuthFailureCode.StaleOperation,

        AuthResultCode.StepExpired or
        AuthResultCode.CodeExpired => AuthFailureCode.Expired,

        AuthResultCode.TooManyAttempts or
        AuthResultCode.CodeTooManyAttempts or
        AuthResultCode.ResendTooSoon or
        AuthResultCode.TooManySends => AuthFailureCode.AttemptsExhausted,

        AuthResultCode.SignInNotAllowed => AuthFailureCode.AccountUnavailable,

        AuthResultCode.SendFailed or
        AuthResultCode.SessionHeld or
        AuthResultCode.Unavailable => AuthFailureCode.Unavailable,

        AuthResultCode.PasswordTooShort or
        AuthResultCode.PasswordTooLong or
        AuthResultCode.PasswordInvalidText or
        AuthResultCode.PasswordBlocked or
        AuthResultCode.PasswordSameAsCurrent => AuthFailureCode.InvalidNewPassword,

        AuthResultCode.IdentifierInUse => AuthFailureCode.DuplicateIdentifier,

        AuthResultCode.ReauthenticationRequired => AuthFailureCode.ReauthenticationRequired,

        AuthResultCode.DeviceUnknown => AuthFailureCode.ClientDenied,
        AuthResultCode.DeviceCodeUnknown => AuthFailureCode.InvalidGrant,
        AuthResultCode.DeviceCodeExpired => AuthFailureCode.Expired,
        AuthResultCode.DeviceCodeDecided => AuthFailureCode.StaleOperation,
        AuthResultCode.DevicePending => AuthFailureCode.AuthorizationPending,
        AuthResultCode.DeviceSlowDown => AuthFailureCode.SlowDown,
        AuthResultCode.DeviceDenied => AuthFailureCode.AccessDenied,
        AuthResultCode.DeviceEnded => AuthFailureCode.ExpiredToken,
        AuthResultCode.DeviceSignInNotAllowed => AuthFailureCode.DeviceSignInNotAllowed,

        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "No failure code for this result code."),
    };

    /// <summary>The rule of a new password that a refusal is about; null for any other refusal.</summary>
    public static AuthPasswordFailure? PasswordFailureOf(AuthResultCode code) => code switch
    {
        AuthResultCode.PasswordTooShort => AuthPasswordFailure.TooShort,
        AuthResultCode.PasswordTooLong => AuthPasswordFailure.TooLong,
        AuthResultCode.PasswordInvalidText => AuthPasswordFailure.InvalidText,
        AuthResultCode.PasswordBlocked => AuthPasswordFailure.Blocked,
        AuthResultCode.PasswordSameAsCurrent => AuthPasswordFailure.SameAsCurrent,
        _ => null,
    };
}
