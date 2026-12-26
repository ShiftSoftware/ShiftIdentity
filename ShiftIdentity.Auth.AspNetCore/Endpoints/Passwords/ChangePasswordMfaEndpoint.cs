using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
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
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var result = await host.TakePasswordChangeCodeAsync(request, account => CanSignInAsync(account, context), context);

        return await AnswerAsync(request, result, context);
    }
}
