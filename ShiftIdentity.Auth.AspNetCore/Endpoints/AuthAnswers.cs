using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>The status code and the text of each refusal, so every endpoint says the same refusal the same way.</summary>
internal static class AuthAnswers
{
    /// <summary>A refusal to throw.</summary>
    public static ShiftEntityException Refuse(AuthResultCode code)
    {
        var (status, title) = Of(code);

        return AuthFailure.Exception(status, code, title);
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
            AuthResultCode.SessionUnknown => (401, "Sign in again."),
            AuthResultCode.SessionEnded => (401, "The session has ended. Sign in again."),
            AuthResultCode.SessionHeld => (409, "The session cannot be renewed now."),
            AuthResultCode.IdentifierInvalid => (400, "The phone number or the email address is not valid."),
            AuthResultCode.IdentifierInUse => (409, "Another account has this phone number or email address."),
            AuthResultCode.Unavailable => (503, "The service is not available now. Try again later."),
            AuthResultCode.StepExpired => (400, "This took too long, or the account changed meanwhile. Start again."),
            AuthResultCode.PasswordWrong => (400, "The password is wrong."),
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "No answer for this code."),
        };
    }
}
