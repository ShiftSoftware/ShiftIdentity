using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary><see cref="ChangePasswordMfaEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class ChangePasswordMfaEndpoint<TAccount, TSession> : ChangePasswordMfaEndpoint<TAccount, TSession, CompleteMfaRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Takes a code of the account's authenticator in a password change. A signed-in account gives it before the new password,
/// which is the next step then. A sign-in that owed a new password gives it after, and the password is saved with it.
/// </summary>
/// <remarks>
/// The steps, in order: the host's check, the operation, whether the account may sign in, the code, and, when the new
/// password is there already, saving it, the session and the host's own work.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class ChangePasswordMfaEndpoint<TAccount, TSession, TRequest> : NewPasswordStepEndpoint<TAccount, TSession, TRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : CompleteMfaRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<PasswordChangeAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, AuthOperationStep.ExistingMfa);
        var (account, _) = await services.OperationAccountAsync(operation, context.CancellationToken);

        await RequireSignInAllowedAsync(operation, account, context);

        if (operation is { NewPasswordHash: { } hash, NewPasswordSalt: { } salt })
        {
            return await FinishAsync(
                request,
                operation,
                account,
                state => AcceptAndSet(request.Code, new(hash, salt), account, state, services),
                services,
                context);
        }

        await services.TakeStepAsync(
            operation,
            account,
            state => services.AcceptCode(state, request.Code, clearBudget: false),
            context.CancellationToken);

        var next = operation with
        {
            Step = AuthOperationStep.PasswordChange,
            MfaProven = true,
        };

        return AuthEndpointResult<PasswordChangeAnswer>.Ok(new() { Challenge = services.ChallengeFor(next) });
    }

    private static AuthResultCode? AcceptAndSet(
        string code,
        AuthHashedPassword password,
        TAccount account,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        if (services.AcceptCode(state, code, clearBudget: false) is { } refusal)
            return refusal;

        // Clears the count of wrong proofs too.
        services.PasswordChange.Set(password, (IPasswordAuthAccount)account, state);

        return null;
    }
}
