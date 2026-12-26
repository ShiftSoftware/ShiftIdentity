using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// Takes the current password in a password change that <see cref="ChangePasswordEndpoint{TAccount, TSession}"/> started. The
/// next step is a code when the account has an authenticator, else the new password.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the operation, the password.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ChangePasswordProofEndpoint<TAccount, TSession> : AuthEndpoint<PasswordChangeProofRequest, PasswordChangeAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<PasswordChangeAnswer>> HandleAsync(PasswordChangeProofRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        return AuthEndpointResult<PasswordChangeAnswer>.Ok(await host.ProvePasswordAsync(request, context));
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(PasswordChangeProofRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
