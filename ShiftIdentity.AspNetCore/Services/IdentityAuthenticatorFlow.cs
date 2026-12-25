using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared use of a user's authenticator with what is the authority's own: a locked user, the audit row of a wrong code and
/// its count on the operation it is for, and a recovery that ends with the authenticator. One is made for each request,
/// inside the user's admission.
/// </summary>
/// <param name="services">The authority's services.</param>
/// <param name="unit">The admission.</param>
/// <param name="now">The time of the admission.</param>
/// <param name="operation">The operation the code is a step of; null when a signed-in user turns the authenticator off.</param>
internal sealed class IdentityAuthenticatorFlow(
    IdentityAdmissionServices services,
    IdentitySecurityTransaction unit,
    DateTimeOffset now,
    AuthenticationOperation? operation = null)
    : AuthAuthenticatorFlow(services.Authenticator, services.ProofBudget)
{
    /// <summary>Takes a code of the authenticator, and answers the refusal or null. The new session clears the count.</summary>
    internal AuthenticationRefused? AcceptCode(string code) =>
        RefusalOf(AcceptCode(unit.Security, code, MfaMaterial.Policy(unit), completes: false));

    /// <summary>Turns it off, and answers the refusal or null.</summary>
    internal AuthenticationRefused? TurnOff(string code) => RefusalOf(TurnOff(unit.Security, code, MfaMaterial.Policy(unit)));

    /// <summary>
    /// Makes the operation's new authenticator the user's, with its first code, and answers the refusal or null. The version
    /// goes up with the new password when the operation is a password change.
    /// </summary>
    internal AuthenticationRefused? Activate(string code) => RefusalOf(Activate(
        unit.Security,
        operation!.ProtectedPendingTotpSecret,
        MfaMaterial.PendingPurpose(operation),
        code,
        MfaMaterial.Policy(unit),
        withNewPassword: operation.Purpose == AuthenticationOperationPurpose.PasswordChange));

    protected override bool HasUsedAttempts(IAuthenticatorState state) =>
        base.HasUsedAttempts(state) || unit.User.LockDownUntil > now.UtcDateTime;

    protected override void OnWrongCode(IAuthenticatorState state) => Record("InvalidMfa");

    protected override void OnWrongFirstCode(IAuthenticatorState state) => Record("InvalidNewMfa");

    // The new session clears the count. A user who owes another step gets none, and keeps it.
    protected override void ClearAttempts(IAuthenticatorState state)
    {
    }

    protected override void Remove(IAuthenticatorState state) => AccountSecurityService.ApplyMfaTurnOff(unit, now);

    private void Record(string outcome)
    {
        if (operation is not null)
            AdmissionOperations.CountAttempt(operation, now);

        unit.Audit(outcome, now, operation?.ID);
    }

    private static AuthenticationRefused? RefusalOf(AuthAuthenticatorStatus status) => status switch
    {
        AuthAuthenticatorStatus.Accepted => null,
        AuthAuthenticatorStatus.NotEnrolled => Refuse(AuthenticationFailure.StaleOperation),
        AuthAuthenticatorStatus.TooManyAttempts => Refuse(AuthenticationFailure.AttemptsExhausted),
        _ => Refuse(AuthenticationFailure.InvalidProof),
    };
}
