using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Flows;

namespace ShiftIdentity.Auth.Sample.Flows;

/// <summary>
/// One step of the sign-in logic changed: a wrong code of the authenticator is written to the log. It holds for every endpoint
/// that takes such a code, where overriding an endpoint changes only that one.
/// </summary>
public class CustomerAuthenticatorFlow(AuthAuthenticator authenticator, AuthProofBudget budget, ILogger<CustomerAuthenticatorFlow> logger)
    : AuthAuthenticatorFlow(authenticator, budget)
{
    /// <summary>Runs after the wrong code was counted. The endpoint refuses it whatever happens here.</summary>
    protected override void OnWrongCode(IAuthenticatorState state)
    {
        logger.LogWarning("Customer {CustomerID} gave a wrong authenticator code.", state.AccountID);
    }
}
