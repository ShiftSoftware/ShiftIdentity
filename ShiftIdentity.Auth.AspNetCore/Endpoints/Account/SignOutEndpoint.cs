using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// Ends the session a refresh token belongs to. It answers a success also when the session had ended already or the token
/// is unknown, with a count of zero: the device is signed out either way.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the sign-out, <see cref="OnSignedOutAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class SignOutEndpoint<TAccount, TSession> : AuthEndpoint<LogOutRequest, DevicesSignedOutAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DevicesSignedOutAnswer>> HandleAsync(LogOutRequest request, AuthEndpointContext context)
    {
        var flow = context.Services.GetRequiredService<AuthSignOutFlow<TAccount, TSession>>();

        await CheckAsync(request, context);

        var signedOut = await flow.SignOutAsync(request.RefreshToken, context.CancellationToken);

        if (signedOut)
            await OnSignedOutAsync(request, context);

        return AuthEndpointResult<DevicesSignedOutAnswer>.Ok(new() { Count = signedOut ? 1 : 0 });
    }

    /// <summary>The host's own check, before the sign-out. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(LogOutRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call ended the session.</summary>
    protected virtual Task OnSignedOutAsync(LogOutRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
