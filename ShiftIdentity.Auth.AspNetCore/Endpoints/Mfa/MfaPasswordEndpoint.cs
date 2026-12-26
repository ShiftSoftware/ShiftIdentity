using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Takes the password in adding a first authenticator, and answers the new secret as a text, a URI and a QR code.
/// </summary>
/// <remarks>The steps, in order: the host's check, the operation, the password, the account's name in the app.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaPasswordEndpoint<TAccount, TSession> : MfaProofEndpoint<TAccount, TSession, PasswordChangeProofRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaChangeAnswer>> HandleAsync(PasswordChangeProofRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        return AuthEndpointResult<MfaChangeAnswer>.Ok(await host.ProveMfaPasswordAsync(request, AccountNameOf, context));
    }
}
