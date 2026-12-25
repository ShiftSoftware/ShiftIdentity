using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// Takes the current password in a password change that <see cref="ChangePasswordEndpoint{TAccount, TSession}"/> started. The
/// next step is a code when the account has an authenticator, else the new password.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the operation, the password.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ChangePasswordProofEndpoint<TAccount, TSession> : AuthEndpoint<CurrentPasswordRequest, PasswordChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<PasswordChangeAnswer>> HandleAsync(CurrentPasswordRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, AuthOperationStep.Password);
        var (account, _) = await services.OperationAccountAsync(operation, context.CancellationToken);

        // The slow hash, before the lock.
        var check = services.PasswordSignIn.Check((IPasswordAuthAccount)account, request.CurrentPassword);

        var state = await services.TakeStepAsync(
            operation,
            account,
            state => services.AcceptPassword(check, account, state),
            context.CancellationToken);

        var next = operation with
        {
            Step = AuthPasswordChangeFlow.NextStep(services.OwesCode(state), owesNewAuthenticator: false, hasNewPassword: false)!.Value,
        };

        return AuthEndpointResult<PasswordChangeAnswer>.Ok(new() { Challenge = services.ChallengeFor(next) });
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(CurrentPasswordRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
