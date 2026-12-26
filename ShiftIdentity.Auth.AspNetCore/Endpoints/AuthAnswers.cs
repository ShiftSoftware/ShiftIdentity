using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// The status code and the text of each refusal, so every endpoint says the same refusal the same way. The text is said
/// through <see cref="ShiftAuthLocalizer"/>, in the request's language. One for the host, from the services.
/// </summary>
/// <remarks>
/// The status codes are the ones ShiftIdentity's own sign-in answers, so one client reads both: 400 for a refusal, a missing
/// or ended access token included, 403 when the person must sign in again first, 409 when the account changed meanwhile, and
/// 503 when the same request may work later. A handle that is missing or unknown answers 401, and one of other steps 403.
/// Which refusal it is, a program reads in <c>Code</c> and <c>Reason</c>. A client may take 429 for a busy server and 404 for
/// a server without the endpoint, so no refusal answers either.
/// </remarks>
internal sealed class AuthAnswers(ShiftAuthLocalizer localizer)
{
    /// <summary>The field of when a new code may be asked for.</summary>
    public const string ResendAfterKey = "ResendAfter";

    /// <summary>A refusal to throw.</summary>
    public ShiftEntityException Refuse(AuthResultCode code)
    {
        var (status, title) = Of(code);

        return AuthFailure.Exception(status, code, title);
    }

    /// <summary>A code that was not sent, with when to ask again while that is known.</summary>
    public ShiftEntityException RefuseSend(AuthResultCode code, DateTimeOffset? resendAfter)
    {
        var refusal = Refuse(code);

        if (resendAfter is { } at)
            refusal.AdditionalData![ResendAfterKey] = at;

        return refusal;
    }

    /// <summary>A refusal about one field of the request, named as ShiftEntity's validation names it, so a form shows it there.</summary>
    public ShiftEntityException Refuse(AuthResultCode code, string field)
    {
        var (status, title) = Of(code);

        var message = new Message(title)
        {
            SubMessages =
            [
                new()
                {
                    Title = localizer[field],
                    For = field,
                    SubMessages = [new(title)],
                },
            ],
        };

        return new(message, status, AuthFailure.Additional(code));
    }

    private (int Status, string Title) Of(AuthResultCode code)
    {
        return code switch
        {
            AuthResultCode.InvalidRequest => (400, localizer["The request is missing a value."]),
            AuthResultCode.InvalidCredentials => (400, localizer["The sign-in name or the password is wrong."]),
            AuthResultCode.SignInNotAllowed => (400, localizer["This account cannot sign in."]),
            AuthResultCode.TooManyAttempts => (400, localizer["Too many attempts. Try again later."]),
            AuthResultCode.Conflict => (409, localizer["The account changed meanwhile. Try again."]),
            AuthResultCode.PasswordTooShort => (400, localizer["The password is too short."]),
            AuthResultCode.PasswordTooLong => (400, localizer["The password is too long."]),
            AuthResultCode.PasswordInvalidText => (400, localizer["The password has characters that are not allowed."]),
            AuthResultCode.PasswordBlocked => (400, localizer["The password is too easy to guess."]),
            AuthResultCode.PasswordSameAsCurrent => (400, localizer["The new password is the current one."]),
            AuthResultCode.CodeWrong => (400, localizer["The code is wrong."]),
            AuthResultCode.CodeNotSent => (400, localizer["No code is waiting. Ask for a new one."]),
            AuthResultCode.CodeExpired => (400, localizer["The code has expired. Ask for a new one."]),
            AuthResultCode.CodeTooManyAttempts => (400, localizer["Too many wrong codes. Ask for a new one."]),
            AuthResultCode.ResendTooSoon => (400, localizer["A code was sent a moment ago. Wait before asking for another."]),
            AuthResultCode.TooManySends => (400, localizer["Too many codes were sent. Try again later."]),
            AuthResultCode.SendFailed => (503, localizer["The code could not be sent. Try again."]),
            AuthResultCode.SessionUnknown => (400, localizer["Sign in again."]),
            AuthResultCode.SessionEnded => (400, localizer["The session has ended. Sign in again."]),
            AuthResultCode.SessionHeld => (503, localizer["The session cannot be renewed now."]),
            AuthResultCode.IdentifierInvalid => (400, localizer["The phone number or the email address is not valid."]),
            AuthResultCode.IdentifierInUse => (400, localizer["Another account has this phone number or email address."]),
            AuthResultCode.Unavailable => (503, localizer["The service is not available now. Try again later."]),
            AuthResultCode.SessionOutdated => (409, localizer["The session has ended. Sign in again."]),
            AuthResultCode.ReauthenticationRequired => (403, localizer["Sign in again."]),
            AuthResultCode.StepExpired => (400, localizer["This took too long, or the account changed meanwhile. Start again."]),
            AuthResultCode.StepUnknown => (400, localizer["This took too long, or the account changed meanwhile. Start again."]),
            AuthResultCode.StepOutdated => (409, localizer["This took too long, or the account changed meanwhile. Start again."]),
            AuthResultCode.PasswordWrong => (400, localizer["The password is wrong."]),
            AuthResultCode.NotFound => (400, localizer["It was not found."]),
            AuthResultCode.ProviderTokenRefused => (400, localizer["The sign-in was not accepted. Try again."]),
            AuthResultCode.DeviceUnknown => (400, localizer["This kind of device cannot be signed in here."]),
            AuthResultCode.DeviceCodeUnknown => (400, localizer["This code does not work. Check the code on the device."]),
            AuthResultCode.DeviceCodeExpired => (400, localizer["The code has expired. Use the new one on the device."]),
            AuthResultCode.DeviceCodeDecided => (409, localizer["This code was approved or denied already."]),
            AuthResultCode.DevicePending => (400, localizer["The code is waiting for approval."]),
            AuthResultCode.DeviceSlowDown => (400, localizer["The device asks too often."]),
            AuthResultCode.DeviceDenied => (400, localizer["The code was denied."]),
            AuthResultCode.DeviceEnded => (400, localizer["The code has expired. Use the new one on the device."]),
            AuthResultCode.DeviceSignInNotAllowed => (400, localizer["This account cannot be signed in on a device."]),
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "No answer for this code."),
        };
    }
}
