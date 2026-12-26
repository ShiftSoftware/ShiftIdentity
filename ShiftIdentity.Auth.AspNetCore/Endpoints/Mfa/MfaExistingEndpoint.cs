using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Takes a code of the authenticator that is being replaced, and answers the secret of the new one as a text, a URI and a QR
/// code. The old one stays the account's until the first code of the new one.
/// </summary>
/// <remarks>The steps, in order: the host's check, the operation, the code, the account's name in the app.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaExistingEndpoint<TAccount, TSession> : MfaProofEndpoint<TAccount, TSession, CompleteMfaRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(CompleteMfaRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(await host.ProveExistingMfaAsync(request, AccountNameOf, context));
    }
}
