using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared steps of a password change with what is the authority's own: a locked user, and the audit row of a wrong
/// password and its count on the operation it is for. One is made for each request, inside the user's admission.
/// </summary>
/// <param name="services">The authority's services.</param>
/// <param name="unit">The admission, with the operation the password is a step of.</param>
/// <param name="now">The time of the admission.</param>
internal sealed class IdentityPasswordChangeFlow(
    IdentityAdmissionServices services,
    IdentitySecurityTransaction unit,
    DateTimeOffset now)
    : AuthPasswordChangeFlow(services.PasswordSignIn, services.Passwords, services.ProofBudget)
{
    /// <summary>Takes the current password, and answers the refusal or null. The new session clears the count.</summary>
    internal AuthenticationRefused? AcceptPassword(AuthPasswordCheck check) =>
        AcceptPassword(check, unit.User, unit.Security) switch
        {
            AuthPasswordAdmission.Proven => null,
            AuthPasswordAdmission.CannotSignIn => Refuse(AuthenticationFailure.AccountUnavailable),
            AuthPasswordAdmission.Exhausted => Refuse(AuthenticationFailure.AttemptsExhausted),
            AuthPasswordAdmission.Stale => Refuse(AuthenticationFailure.StaleOperation),
            _ => Refuse(AuthenticationFailure.InvalidProof),
        };

    /// <summary>Sets the new password of the operation.</summary>
    internal void Set(AuthHashedPassword password) => Set(password, unit.User, unit.Security);

    protected override bool IsLocked(IPasswordAuthAccount account) => unit.User.LockDownUntil > now.UtcDateTime;

    protected override void OnWrongPassword(IPasswordAuthAccount account)
    {
        AdmissionOperations.CountAttempt(unit.Operation!, now);

        unit.Audit("InvalidPassword", now, unit.Operation!.ID);
    }

    // Adding an authenticator only looks at the password.
    protected override void Upgrade(AuthPasswordCheck check, IPasswordAuthAccount account)
    {
        if (unit.Operation!.Purpose != AuthenticationOperationPurpose.MfaEnrollment)
            base.Upgrade(check, account);
    }

    // The new session clears the count. A user who owes another step gets none, and keeps it.
    protected override void ClearAttempts(IAuthSecurityState state)
    {
    }
}
