using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary><see cref="ChangePasswordCompleteEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class ChangePasswordCompleteEndpoint<TAccount, TSession> : ChangePasswordCompleteEndpoint<TAccount, TSession, NewPasswordRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Takes the new password, of a signed-in account that changes it or of a sign-in that answered
/// <see cref="AuthOperationStep.PasswordChange"/>. It is saved and this device gets a new session, and every other one signs
/// in again. A sign-in of an account with an authenticator gives its code first, and the password is saved with it.
/// </summary>
/// <remarks>
/// The steps, in order: the host's check, the operation, whether the account may sign in, the password's rules, the new
/// password, the session, the host's own work. A password that breaks a rule leaves the handle as it is, so another one can
/// be sent.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class ChangePasswordCompleteEndpoint<TAccount, TSession, TRequest> : NewPasswordStepEndpoint<TAccount, TSession, TRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : NewPasswordRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<PasswordChangeAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, AuthOperationStep.PasswordChange);
        var (account, read) = await services.OperationAccountAsync(operation, context.CancellationToken);

        await RequireSignInAllowedAsync(operation, account, context);

        services.RequireGoodPassword(request.NewPassword, AccountServices<TAccount, TSession>.NamesOf(account), nameof(request.NewPassword));

        // The slow hash, before the lock.
        var prepared = services.PreparePassword(account, read, request.NewPassword);

        if (prepared.Failure is { } failure)
            throw context.Answers.Refuse(AuthResultCodes.Of(failure), nameof(request.NewPassword));

        var owesCode = !operation.MfaProven && services.OwesCode(read);

        if (AuthPasswordChangeFlow.NextStep(owesCode, owesNewAuthenticator: false, hasNewPassword: true) is { } step)
        {
            var next = operation with
            {
                Step = step,
                NewPasswordHash = prepared.Password!.Hash,
                NewPasswordSalt = prepared.Password.Salt,
            };

            return AuthEndpointResult<PasswordChangeAnswer>.Ok(new() { Challenge = services.ChallengeFor(next) });
        }

        return await FinishAsync(
            request,
            operation,
            account,
            state => Set(prepared, account, state, services),
            services,
            context);
    }

    private static AuthResultCode? Set(
        AuthNewPassword prepared,
        TAccount account,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        return services.PasswordChange.Set(prepared, (IPasswordAuthAccount)account, state)
            ? null
            : AuthResultCode.StepOutdated;
    }
}
