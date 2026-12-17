using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>The status code and the text of each refusal, so every endpoint says the same refusal the same way.</summary>
internal static class AuthAnswers
{
    /// <summary>The key in <c>Additional</c> of when a new code may be asked for.</summary>
    public const string ResendAfterKey = "ResendAfter";

    /// <summary>A refusal to throw.</summary>
    public static ShiftEntityException Refuse(AuthResultCode code)
    {
        var (status, title) = Of(code);

        return AuthFailure.Exception(status, code, title);
    }

    /// <summary>A code that was not sent, with when to ask again while that is known.</summary>
    public static ShiftEntityException RefuseSend(AuthResultCode code, DateTimeOffset? resendAfter)
    {
        var refusal = Refuse(code);

        if (resendAfter is { } at)
            refusal.AdditionalData![ResendAfterKey] = at;

        return refusal;
    }

    /// <summary>A refusal about one field of the request, named as ShiftEntity's validation names it, so a form shows it there.</summary>
    public static ShiftEntityException Refuse(AuthResultCode code, string field)
    {
        var (status, title) = Of(code);

        var message = new Message(title)
        {
            SubMessages =
            [
                new()
                {
                    Title = field,
                    For = field,
                    SubMessages = [new(title)],
                },
            ],
        };

        return new(message, status, AuthFailure.Additional(code));
    }

    private static (int Status, string Title) Of(AuthResultCode code)
    {
        return code switch
        {
            AuthResultCode.InvalidRequest => (400, "The request is missing a value."),
            AuthResultCode.InvalidCredentials => (401, "The sign-in name or the password is wrong."),
            AuthResultCode.SignInNotAllowed => (403, "This account cannot sign in."),
            AuthResultCode.TooManyAttempts => (429, "Too many attempts. Try again later."),
            AuthResultCode.Conflict => (409, "The account changed meanwhile. Try again."),
            AuthResultCode.PasswordTooShort => (400, "The password is too short."),
            AuthResultCode.PasswordTooLong => (400, "The password is too long."),
            AuthResultCode.PasswordInvalidText => (400, "The password has characters that are not allowed."),
            AuthResultCode.PasswordBlocked => (400, "The password is too easy to guess."),
            AuthResultCode.PasswordSameAsCurrent => (400, "The new password is the current one."),
            AuthResultCode.CodeWrong => (400, "The code is wrong."),
            AuthResultCode.CodeNotSent => (400, "No code is waiting. Ask for a new one."),
            AuthResultCode.CodeExpired => (400, "The code has expired. Ask for a new one."),
            AuthResultCode.CodeTooManyAttempts => (400, "Too many wrong codes. Ask for a new one."),
            AuthResultCode.ResendTooSoon => (429, "A code was sent a moment ago. Wait before asking for another."),
            AuthResultCode.TooManySends => (429, "Too many codes were sent. Try again later."),
            AuthResultCode.SendFailed => (503, "The code could not be sent. Try again."),
            AuthResultCode.SessionUnknown => (401, "Sign in again."),
            AuthResultCode.SessionEnded => (401, "The session has ended. Sign in again."),
            AuthResultCode.SessionHeld => (409, "The session cannot be renewed now."),
            AuthResultCode.IdentifierInvalid => (400, "The phone number or the email address is not valid."),
            AuthResultCode.IdentifierInUse => (409, "Another account has this phone number or email address."),
            AuthResultCode.Unavailable => (503, "The service is not available now. Try again later."),
            AuthResultCode.StepExpired => (400, "This took too long, or the account changed meanwhile. Start again."),
            AuthResultCode.PasswordWrong => (400, "The password is wrong."),
            AuthResultCode.NotFound => (404, "It was not found."),
            AuthResultCode.ProviderTokenRefused => (401, "The sign-in was not accepted. Try again."),
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "No answer for this code."),
        };
    }
}
