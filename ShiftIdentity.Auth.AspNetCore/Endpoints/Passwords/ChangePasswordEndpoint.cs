using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// Starts changing the signed-in account's password. The steps that follow ask for the current password
/// (<see cref="ChangePasswordProofEndpoint{TAccount, TSession}"/>), for a code when the account has an authenticator
/// (<see cref="ChangePasswordMfaEndpoint{TAccount, TSession}"/>), and for the new password
/// (<see cref="ChangePasswordCompleteEndpoint{TAccount, TSession}"/>). An account that never had a password sets its first
/// with the forgot and reset endpoints.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the operation.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ChangePasswordEndpoint<TAccount, TSession> : AuthEndpoint<StartPasswordChangeRequest, PasswordChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<PasswordChangeAnswer>> HandleAsync(StartPasswordChangeRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);
        var state = await services.Security.ReadAsync(account.ID, context.CancellationToken);

        var operation = services.StartOperation(
            context,
            account,
            state,
            AuthOperationPurpose.PasswordChange,
            AuthOperationStep.Password,
            request.CodeChallenge,
            services.Options.Password.StepLifetime);

        return AuthEndpointResult<PasswordChangeAnswer>.Ok(new() { Challenge = services.ChallengeFor(operation) });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(StartPasswordChangeRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
