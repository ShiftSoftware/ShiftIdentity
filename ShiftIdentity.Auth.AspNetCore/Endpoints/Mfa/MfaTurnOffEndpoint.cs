using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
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
public class MfaTurnOffEndpoint<TAccount, TSession> : AuthEndpoint<MfaTurnOffRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(MfaTurnOffRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);

        if (services.OwesPassword(account))
            return AuthEndpointResult<MfaChangeAnswer>.Ok(new() { Challenge = services.OwedPasswordStep() });

        var (_, answer) = await services.ChangeSecurityAsync(
            account,
            context.User.SessionID()!.Value,
            state => TurnOff(request, state, services),
            context.CancellationToken);

        await OnTurnedOffAsync(account, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(new() { Continuation = answer });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(MfaTurnOffRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call removed the authenticator, such as a message to the account.</summary>
    protected virtual Task OnTurnedOffAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static AuthResultCode? TurnOff(MfaTurnOffRequest request, AuthSecurityState state, AccountServices<TAccount, TSession> services)
    {
        // Another device may have turned it off already.
        if (!state.HasAuthenticator)
            return AuthResultCode.Conflict;

        if (services.AcceptCode(state, request.Code) is { } refusal)
            return refusal;

        AuthAuthenticator.Remove(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return null;
    }
}
