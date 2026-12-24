using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Security.Cryptography;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Makes the new authenticator the account's, with its first code. This device gets a new session and every other one signs
/// in again, now with a code.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the operation, the code, <see cref="OnActivatedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaConfirmEndpoint<TAccount, TSession> : AuthEndpoint<MfaCodeRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(MfaCodeRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, AuthOperationStep.NewMfa);
        var (account, _) = await services.OperationAccountAsync(operation, context.CancellationToken);

        var (_, answer) = await services.FinishAsync(
            operation,
            account,
            state => Activate(request.Code, operation, state, services),
            context.CancellationToken);

        await OnActivatedAsync(account, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(new() { Continuation = answer });
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(MfaCodeRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the authenticator was added or replaced, such as a message to the account.</summary>
    protected virtual Task OnActivatedAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static AuthResultCode? Activate(
        string code,
        AuthOperation operation,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        var mfa = services.Mfa!;
        var secret = mfa.Authenticator.ReadPending(operation.NewSecret, MfaServices.PurposeOf(operation));

        try
        {
            if (!mfa.Authenticator.VerifyPending(secret, code, mfa.Policy, out var step))
            {
                services.Budget.Fail(state);

                return AuthResultCode.CodeWrong;
            }

            mfa.Authenticator.Activate(state, secret, step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        services.Budget.Clear(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return null;
    }
}
