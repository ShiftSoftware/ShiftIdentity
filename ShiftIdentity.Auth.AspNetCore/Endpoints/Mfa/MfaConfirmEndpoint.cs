using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Makes the new authenticator the account's, with its first code. This device gets a new session and every other one signs
/// in again, now with a code.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the operation, the code, <see cref="OnActivatedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaConfirmEndpoint<TAccount, TSession> : AuthEndpoint<CompleteMfaRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(CompleteMfaRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var (answer, account) = await host.ConfirmMfaAsync(request, context);

        await OnActivatedAsync(account, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(answer);
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(CompleteMfaRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the authenticator was added or replaced, such as a message to the account.</summary>
    protected virtual Task OnActivatedAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
