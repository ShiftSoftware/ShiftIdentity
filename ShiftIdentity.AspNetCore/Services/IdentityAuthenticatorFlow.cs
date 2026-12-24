using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared turn-off of a user's own authenticator with what is the authority's own: a locked user, the audit row of a
/// wrong code, and a recovery that ends with the authenticator. One is made for each request, inside the user's admission.
/// </summary>
internal sealed class IdentityAuthenticatorFlow(IdentityAdmissionServices services, IdentitySecurityTransaction unit, DateTimeOffset now)
    : AuthAuthenticatorFlow(services.Authenticator, services.ProofBudget)
{
    /// <summary>Turns it off, and answers the refusal or null.</summary>
    internal AuthenticationRefused? TurnOff(string code) => TurnOff(unit.Security, code, MfaMaterial.Policy(unit)) switch
    {
        AuthTurnOffStatus.TurnedOff => null,
        AuthTurnOffStatus.NotEnrolled => Refuse(AuthenticationFailure.StaleOperation),
        AuthTurnOffStatus.TooManyAttempts => Refuse(AuthenticationFailure.AttemptsExhausted),
        _ => Refuse(AuthenticationFailure.InvalidProof),
    };

    protected override bool HasUsedAttempts(IAuthenticatorState state) =>
        base.HasUsedAttempts(state) || unit.User.LockDownUntil > now.UtcDateTime;

    protected override void OnWrongCode(IAuthenticatorState state) => unit.Audit("InvalidMfa", now);

    // The new session clears the count. A user who owes another step gets none, and keeps it.
    protected override void ClearAttempts(IAuthenticatorState state)
    {
    }

    protected override void Remove(IAuthenticatorState state) => AccountSecurityService.ApplyMfaTurnOff(unit, now);
}
