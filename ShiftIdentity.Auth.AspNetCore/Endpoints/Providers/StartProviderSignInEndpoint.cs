using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Answers the address at Google or Microsoft that the app opens in the browser to sign in there. Nothing is stored: what the host
/// needs when the browser comes back is in the address, encrypted.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the address.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class StartProviderSignInEndpoint<TAccount, TSession> : AuthEndpoint<StartProviderSignInRequest, ProviderRedirectAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<ProviderRedirectAnswer>> HandleAsync(StartProviderSignInRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        return AuthEndpointResult<ProviderRedirectAnswer>.Ok(new()
        {
            Url = host.StartProvider(context.Provider, request, context),
        });
    }

    /// <summary>The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(StartProviderSignInRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
