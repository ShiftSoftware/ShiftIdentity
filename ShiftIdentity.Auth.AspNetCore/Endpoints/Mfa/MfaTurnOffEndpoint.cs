using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Removes the signed-in account's authenticator, with a code of it. This device stays signed in and every other one signs
/// in again. An account without an authenticator is answered as it is, and nothing changes.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the code, <see cref="OnTurnedOffAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaTurnOffEndpoint<TAccount, TSession> : AuthEndpoint<MfaTurnOffRequest, MfaStatusResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaStatusResponse>> HandleAsync(MfaTurnOffRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);
        var turnedOff = false;

        await services.ChangeSecurityAsync(
            account,
            context.User.SessionID()!.Value,
            state =>
            {
                turnedOff = state.HasAuthenticator;

                return turnedOff ? TurnOff(request, state, services) : null;
            },
            context.CancellationToken);

        if (turnedOff)
            await OnTurnedOffAsync(account, context);

        return AuthEndpointResult<MfaStatusResponse>.Ok(new() { Enabled = false });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(MfaTurnOffRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call removed the authenticator, such as a message to the account.</summary>
    protected virtual Task OnTurnedOffAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static AuthResultCode? TurnOff(MfaTurnOffRequest request, AuthSecurityState state, AccountServices<TAccount, TSession> services)
    {
        if (services.AcceptCode(state, request.Code) is { } refusal)
            return refusal;

        AuthAuthenticator.Remove(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return null;
    }
}
