using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Where Google or Microsoft sends the browser back to. It always sends it on to the app's page, with a handle that completes the
/// sign-in in the fragment (<c>#google=</c> and the handle), or with why there is none (<c>#google-error=</c> and the name of an
/// <see cref="AuthFailureCode"/>). It signs nobody in: the app completes with the handle and its verifier.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ProviderCallbackEndpoint<TAccount, TSession> : AuthEndpoint<AuthNoRequest, AuthNoAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AuthNoAnswer>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();
        var query = context.HttpContext.Request.Query;

        // An error without a text is one too.
        var returned = new AuthProviderCallback(
            query["code"],
            query["state"],
            query["error"].Count > 0 ? query["error"].ToString() : null);

        return AuthEndpointResult<AuthNoAnswer>.Redirect(await host.ReturnFromProviderAsync(context.Provider, returned, context));
    }
}
