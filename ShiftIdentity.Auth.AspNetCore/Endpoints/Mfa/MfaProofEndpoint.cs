using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// What the two endpoints share that prove who asks for a new authenticator, and answer its secret. The account does not
/// change here: <see cref="MfaConfirmEndpoint{TAccount, TSession}"/> takes the first code.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The proof.</typeparam>
public abstract class MfaProofEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : NextStepRequest
{
    private protected MfaProofEndpoint()
    {
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The account's name in the authenticator app, under the host's: its email, else its phone, else its ID.</summary>
    protected virtual string AccountNameOf(TAccount account)
    {
        if ((account as IEmailAuthAccount)?.Email is { Length: > 0 } email)
            return email;

        if ((account as IPhoneAuthAccount)?.Phone is { Length: > 0 } phone)
            return phone;

        return account.ID.ToString(CultureInfo.InvariantCulture);
    }
}
