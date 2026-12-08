using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public sealed partial class AuthenticationFlow
{
    /// <summary>
    /// Creates a one-time code that signs the user in to another app, from this application's own session. The app
    /// exchanges the code at <c>api/identity/v2/app-code/token</c> within five minutes. An account that owes a step
    /// (a password change or an MFA step) answers with a challenge that this request cannot continue: the user must
    /// sign in again. The request never reads, replaces or removes the browser's stored session.
    /// </summary>
    public Task<AuthOutcome> CreateAppCodeAsync(string access, CreateAppCodeRequest request)
    {
        return SecurityRequestAsync("app-code", request, AcceptsAppCode, access);
    }

    // The code's expiry is not checked here. The Identity host checks it at the exchange. A browser whose clock runs
    // fast would see a new code as expired, and the code page would then end the session for nothing.
    private static bool AcceptsAppCode(AuthOutcome result)
    {
        return result is AppCodeIssued or ChallengeRequired;
    }
}
