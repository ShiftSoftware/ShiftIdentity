using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Starts adding an authenticator to the signed-in account, or replacing the one it has. The next step proves again who is
/// asking, with the password (<see cref="MfaPasswordEndpoint{TAccount, TSession}"/>) or with a code of the authenticator that
/// is replaced (<see cref="MfaExistingEndpoint{TAccount, TSession}"/>): an access token alone, which a thief may hold, changes
/// no authenticator.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the operation.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaStartEndpoint<TAccount, TSession> : AuthEndpoint<StartMfaRequest, MfaChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(StartMfaRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var caller = await host.SignedInAsync(context);

        if (host.OwedStep(caller) is { } owed)
            return AuthEndpointResult<MfaChangeAnswer>.Ok(new() { Challenge = owed });

        return AuthEndpointResult<MfaChangeAnswer>.Ok(await host.StartMfaAsync(caller, request, context));
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(StartMfaRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
