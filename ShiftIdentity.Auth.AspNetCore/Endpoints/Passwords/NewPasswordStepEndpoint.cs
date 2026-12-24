using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// What the two endpoints share that can save a new password: the one that takes it, and the one that takes the code after
/// it. Both end a sign-in that owed a new password too.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public abstract class NewPasswordStepEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, PasswordChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : NextStepRequest
{
    private protected NewPasswordStepEndpoint()
    {
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for the account of a sign-in that owed a new password, before it is saved. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the new password was saved, such as a message to the account.</summary>
    protected virtual Task OnChangedAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the session of a sign-in that owed a new password was saved. A change of a signed-in account
    /// does not come here.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    private protected async Task RequireSignInAllowedAsync(AuthOperation operation, TAccount account, AuthEndpointContext context)
    {
        if (operation.SessionID is null && !await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);
    }

    private protected async Task<AuthEndpointResult<PasswordChangeAnswer>> FinishAsync(
        TRequest request,
        AuthOperation operation,
        TAccount account,
        Func<AuthSecurityState, AuthResultCode?> change,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        var (session, answer) = await services.FinishAsync(operation, account, change, context.CancellationToken);

        await OnChangedAsync(request, account, context);

        if (operation.SessionID is null)
            await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<PasswordChangeAnswer>.Ok(new() { Continuation = answer });
    }
}
