using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Takes a code of the authenticator that is being replaced, and answers the secret of the new one as a text, a URI and a QR
/// code. The old one stays the account's until the first code of the new one.
/// </summary>
/// <remarks>The steps, in order: the host's check, the operation, the code, the account's name in the app.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaExistingEndpoint<TAccount, TSession> : MfaProofEndpoint<TAccount, TSession, CompleteMfaRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(CompleteMfaRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, AuthOperationStep.ExistingMfa);
        var (account, _) = await services.OperationAccountAsync(operation, context.CancellationToken);

        await services.TakeStepAsync(
            operation,
            account,
            state => services.AcceptCode(state, request.Code, clearBudget: false),
            context.CancellationToken);

        return AnswerSecret(operation, account, services);
    }
}
