using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Removes the signed-in account's authenticator, with a code of it. This device gets a new session and every other one signs
/// in again. An account without an authenticator is refused with <see cref="AuthResultCode.Conflict"/>.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the code, <see cref="OnTurnedOffAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaTurnOffEndpoint<TAccount, TSession> : AuthEndpoint<TurnOffMfaRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(TurnOffMfaRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var caller = await host.SignedInAsync(context);

        if (host.OwedStep(caller) is { } owed)
            return AuthEndpointResult<MfaChangeAnswer>.Ok(new() { Challenge = owed });

        var answer = await host.TurnOffMfaAsync(caller, request.Code, context.CancellationToken);

        await OnTurnedOffAsync(caller.Account, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(answer);
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(TurnOffMfaRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call removed the authenticator, such as a message to the account.</summary>
    protected virtual Task OnTurnedOffAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
