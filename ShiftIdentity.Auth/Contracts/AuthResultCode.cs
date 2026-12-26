using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

/// <summary>
/// Exactly why a request was refused, as a fixed name a program reads instead of the message text. The endpoints write the
/// name (<c>InvalidCredentials</c>) as <see cref="RefusedAnswer.Reason"/>, beside its kind
/// (<see cref="AuthFailureCode"/>). A name is never reused for another meaning, and new ones are added at the end.
/// </summary>
public enum AuthResultCode
{
    /// <summary>The request is missing a value or has one in the wrong shape.</summary>
    InvalidRequest = 1,

    /// <summary>The identifier or the password is wrong. The two are one answer, so a sign-in never says which exists.</summary>
    InvalidCredentials = 2,

    /// <summary>The account may not sign in (blocked or deleted).</summary>
    SignInNotAllowed = 3,

    /// <summary>Too many attempts for the identifier, the address or the account; try again later.</summary>
    TooManyAttempts = 4,

    /// <summary>The account changed while the request ran; sending it again may work.</summary>
    Conflict = 5,

    PasswordTooShort = 6,

    PasswordTooLong = 7,

    /// <summary>The password has characters that are not allowed.</summary>
    PasswordInvalidText = 8,

    /// <summary>The password is a known or blocked one.</summary>
    PasswordBlocked = 9,

    /// <summary>The new password is the current one.</summary>
    PasswordSameAsCurrent = 10,

    /// <summary>The code is wrong; the attempt was counted.</summary>
    CodeWrong = 11,

    /// <summary>No unused code was sent for this purpose: ask for one.</summary>
    CodeNotSent = 12,

    /// <summary>The code's time has passed: ask for a new one.</summary>
    CodeExpired = 13,

    /// <summary>The code has had all its attempts: ask for a new one.</summary>
    CodeTooManyAttempts = 14,

    /// <summary>A code was sent a moment ago; a new one can be asked for after the wait.</summary>
    ResendTooSoon = 15,

    /// <summary>The phone, the email or the address has had all the codes its window allows.</summary>
    TooManySends = 16,

    /// <summary>The code could not be sent; asking again may work.</summary>
    SendFailed = 17,

    /// <summary>The refresh token belongs to no session: sign in again.</summary>
    SessionUnknown = 18,

    /// <summary>The session has ended: sign in again.</summary>
    SessionEnded = 19,

    /// <summary>The host held the refresh: no new tokens now, the session goes on.</summary>
    SessionHeld = 20,

    /// <summary>The email, phone or username is not valid.</summary>
    IdentifierInvalid = 21,

    /// <summary>Another account has this email, phone or username.</summary>
    IdentifierInUse = 22,

    /// <summary>What the request names does not exist.</summary>
    NotFound = 23,

    /// <summary>A store the request needs could not be read or written; nothing changed.</summary>
    Unavailable = 24,

    /// <summary>The time for the steps has passed: start again.</summary>
    StepExpired = 25,

    /// <summary>
    /// The password a signed-in account proves itself with is wrong; the attempt was counted. A sign-in answers
    /// <see cref="InvalidCredentials"/>.
    /// </summary>
    PasswordWrong = 26,

    /// <summary>The ID token is not one the provider issued to this host for this sign-in, or it has expired: sign in there again.</summary>
    ProviderTokenRefused = 27,

    /// <summary>The handle is not one that works for this step, or the verifier is not its own: start again.</summary>
    StepUnknown = 28,

    /// <summary>The session ended because the account's security changed (a new password, another authenticator): sign in again.</summary>
    SessionOutdated = 29,

    /// <summary>The account's security changed since the handle was given: start again.</summary>
    StepOutdated = 30,

    /// <summary>The account owes a step that is taken at a sign-in: sign in again.</summary>
    ReauthenticationRequired = 31,

    /// <summary>The host has no such kind of device.</summary>
    DeviceUnknown = 32,

    /// <summary>No device shows this code, or it was used.</summary>
    DeviceCodeUnknown = 33,

    /// <summary>The time of the code passed: the device shows a new one.</summary>
    DeviceCodeExpired = 34,

    /// <summary>The code was approved or denied already.</summary>
    DeviceCodeDecided = 35,

    /// <summary>To a device that polls: nobody has approved its code yet.</summary>
    DevicePending = 36,

    /// <summary>To a device that polls: it polls too often.</summary>
    DeviceSlowDown = 37,

    /// <summary>To a device that polls: its code was denied.</summary>
    DeviceDenied = 38,

    /// <summary>To a device that polls: the time of its code passed.</summary>
    DeviceEnded = 39,

    /// <summary>The account may not be signed in on a device.</summary>
    DeviceSignInNotAllowed = 40,
}

/// <summary>The code for each refusal the package's services answer; null for an answer that is not a refusal.</summary>
public static class AuthResultCodes
{
    public static AuthResultCode? Of(AuthPasswordSignInStatus status) => status switch
    {
        AuthPasswordSignInStatus.Found => null,
        AuthPasswordSignInStatus.NotFound => AuthResultCode.InvalidCredentials,
        AuthPasswordSignInStatus.Throttled => AuthResultCode.TooManyAttempts,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(AuthPasswordAdmission admission) => admission switch
    {
        AuthPasswordAdmission.Proven => null,
        AuthPasswordAdmission.Stale => AuthResultCode.Conflict,
        AuthPasswordAdmission.CannotSignIn => AuthResultCode.SignInNotAllowed,
        AuthPasswordAdmission.Exhausted => AuthResultCode.TooManyAttempts,
        AuthPasswordAdmission.WrongPassword => AuthResultCode.InvalidCredentials,
        _ => throw Unknown(admission),
    };

    public static AuthResultCode Of(AuthPasswordFailure failure) => failure switch
    {
        AuthPasswordFailure.TooShort => AuthResultCode.PasswordTooShort,
        AuthPasswordFailure.TooLong => AuthResultCode.PasswordTooLong,
        AuthPasswordFailure.InvalidText => AuthResultCode.PasswordInvalidText,
        AuthPasswordFailure.Blocked => AuthResultCode.PasswordBlocked,
        AuthPasswordFailure.SameAsCurrent => AuthResultCode.PasswordSameAsCurrent,
        _ => throw Unknown(failure),
    };

    public static AuthResultCode? Of(PhoneCodeSendStatus status) => status switch
    {
        PhoneCodeSendStatus.Sent => null,
        PhoneCodeSendStatus.ResendTooSoon => AuthResultCode.ResendTooSoon,
        PhoneCodeSendStatus.TooManySends => AuthResultCode.TooManySends,
        PhoneCodeSendStatus.SendFailed => AuthResultCode.SendFailed,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(PhoneCodeCheckStatus status) => status switch
    {
        PhoneCodeCheckStatus.Accepted => null,
        PhoneCodeCheckStatus.Wrong => AuthResultCode.CodeWrong,
        PhoneCodeCheckStatus.NoCode => AuthResultCode.CodeNotSent,
        PhoneCodeCheckStatus.Expired => AuthResultCode.CodeExpired,
        PhoneCodeCheckStatus.TooManyAttempts => AuthResultCode.CodeTooManyAttempts,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(EmailCodeSendStatus status) => Of((PhoneCodeSendStatus)status);

    public static AuthResultCode? Of(EmailCodeCheckStatus status) => Of((PhoneCodeCheckStatus)status);

    public static AuthResultCode? Of(AuthSignInStatus status) => status switch
    {
        AuthSignInStatus.SignedIn => null,
        AuthSignInStatus.AccountUnavailable => AuthResultCode.SignInNotAllowed,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(AuthRefreshStatus status) => status switch
    {
        AuthRefreshStatus.Refreshed => null,
        AuthRefreshStatus.UnknownToken => AuthResultCode.SessionUnknown,
        AuthRefreshStatus.Ended => AuthResultCode.SessionEnded,
        AuthRefreshStatus.Held => AuthResultCode.SessionHeld,
        _ => throw Unknown(status),
    };

    /// <summary>The refusal of a session that ended for <paramref name="reason"/>.</summary>
    public static AuthResultCode OfEnded(SessionRevokeReason? reason) => reason switch
    {
        SessionRevokeReason.AccountUnavailable => AuthResultCode.SignInNotAllowed,
        SessionRevokeReason.SecurityVersionChanged => AuthResultCode.SessionOutdated,
        _ => AuthResultCode.SessionEnded,
    };

    public static AuthResultCode? Of(AuthSignOutOthersStatus status) => status switch
    {
        AuthSignOutOthersStatus.SignedOutOthers => null,
        AuthSignOutOthersStatus.UnknownToken => AuthResultCode.SessionUnknown,
        AuthSignOutOthersStatus.Ended => AuthResultCode.SessionEnded,
        AuthSignOutOthersStatus.Held => AuthResultCode.ReauthenticationRequired,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(AuthAuthenticatorStatus status) => status switch
    {
        AuthAuthenticatorStatus.Accepted => null,
        AuthAuthenticatorStatus.NotEnrolled => AuthResultCode.Conflict,
        AuthAuthenticatorStatus.TooManyAttempts => AuthResultCode.TooManyAttempts,
        AuthAuthenticatorStatus.WrongCode => AuthResultCode.CodeWrong,
        _ => throw Unknown(status),
    };

    /// <remarks><see cref="AuthPasswordLoginStatus.Refused"/> is a rule of the host's own, which has its own answer.</remarks>
    public static AuthResultCode? Of(AuthPasswordLoginStatus status) => status switch
    {
        AuthPasswordLoginStatus.Proven => null,
        AuthPasswordLoginStatus.Throttled => AuthResultCode.TooManyAttempts,
        AuthPasswordLoginStatus.NoAccount => AuthResultCode.InvalidCredentials,
        AuthPasswordLoginStatus.WrongPassword => AuthResultCode.InvalidCredentials,
        AuthPasswordLoginStatus.CannotSignIn => AuthResultCode.SignInNotAllowed,
        AuthPasswordLoginStatus.TooManyAttempts => AuthResultCode.TooManyAttempts,
        AuthPasswordLoginStatus.Stale => AuthResultCode.Conflict,
        AuthPasswordLoginStatus.Refused => AuthResultCode.SignInNotAllowed,
        _ => throw Unknown(status),
    };

    public static AuthResultCode? Of(AuthIdentifierSetResult result) => result switch
    {
        AuthIdentifierSetResult.Set => null,
        AuthIdentifierSetResult.Invalid => AuthResultCode.IdentifierInvalid,
        AuthIdentifierSetResult.InUse => AuthResultCode.IdentifierInUse,
        _ => throw Unknown(result),
    };

    /// <summary>What a phone or a device that starts is refused with.</summary>
    /// <remarks><see cref="AuthDeviceSignInStatus.Refused"/> is a rule of the host's own, which has its own answer.</remarks>
    public static AuthResultCode? Of(AuthDeviceSignInStatus status) => status switch
    {
        AuthDeviceSignInStatus.Done => null,
        AuthDeviceSignInStatus.UnknownClient => AuthResultCode.DeviceUnknown,
        AuthDeviceSignInStatus.UnknownCode => AuthResultCode.DeviceCodeUnknown,
        AuthDeviceSignInStatus.TooManyRequests => AuthResultCode.TooManyAttempts,
        AuthDeviceSignInStatus.Expired => AuthResultCode.DeviceCodeExpired,
        AuthDeviceSignInStatus.AlreadyDecided => AuthResultCode.DeviceCodeDecided,
        AuthDeviceSignInStatus.Pending => AuthResultCode.DevicePending,
        AuthDeviceSignInStatus.SlowDown => AuthResultCode.DeviceSlowDown,
        AuthDeviceSignInStatus.Denied => AuthResultCode.DeviceDenied,
        AuthDeviceSignInStatus.Refused => AuthResultCode.DeviceSignInNotAllowed,
        AuthDeviceSignInStatus.Unavailable => AuthResultCode.Unavailable,
        _ => throw Unknown(status),
    };

    /// <summary>What a device that polls is refused with.</summary>
    public static AuthResultCode? OfPoll(AuthDeviceSignInStatus status) => status == AuthDeviceSignInStatus.Expired
        ? AuthResultCode.DeviceEnded
        : Of(status);

    private static ArgumentOutOfRangeException Unknown<T>(T value) where T : struct, Enum =>
        new(nameof(value), value, $"No result code for {typeof(T).Name}.{value}.");
}
