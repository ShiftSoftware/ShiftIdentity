using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>The password of a login: a right one goes on to the next step, or to the session.</summary>
internal sealed class IdentityPasswordLoginFlow(
    IdentityAdmissionServices services,
    DateTimeOffset startedAt,
    Func<IdentitySecurityTransaction, DateTimeOffset, DateTimeOffset, Task<AuthOutcome>> proceed)
    : IdentityPasswordFlow(services, startedAt, null, proceed)
{
    // The tenant only after a correct password, so the refusal never says which usernames are held to one.
    protected override AuthenticationRefused? MethodRefusal(User account) => SignInMethodRefusal(Services, account, null, null);

    // Clears the counter the direct issuer keeps on the same account, and records the sign-in.
    protected override void OnProven(User account)
    {
        account.LoginAttempts = 0;
        account.LockDownUntil = null;
        account.UserLog ??= new UserLog();
        account.UserLog.LastSeen = Now;
    }

    protected override bool IsComplete(User account, IAuthSecurityState state) => LocalStep(Unit, false) is null;
}
