using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>Answers whether the signed-in account has an authenticator.</summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaStatusEndpoint<TAccount, TSession> : AuthEndpoint<AuthNoRequest, MfaStatusResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaStatusResponse>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(context);

        var account = await services.SignedInAccountAsync(context);
        var state = await services.Security.ReadAsync(account.ID, context.CancellationToken);

        return AuthEndpointResult<MfaStatusResponse>.Ok(new() { Enabled = state.HasAuthenticator });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(AuthEndpointContext context) => Task.CompletedTask;
}
