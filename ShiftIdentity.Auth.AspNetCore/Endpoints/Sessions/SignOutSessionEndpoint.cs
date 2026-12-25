using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary>
/// Signs out one device of the signed-in account. It answers a success also when the session had ended already or is not
/// the account's, with a count of zero: the account has no such device either way.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the sign-out, <see cref="OnSignedOutAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class SignOutSessionEndpoint<TAccount, TSession> : AuthEndpoint<SignOutDeviceRequest, DevicesSignedOutAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DevicesSignedOutAnswer>> HandleAsync(SignOutDeviceRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();
        var flow = context.Services.GetRequiredService<AuthDevicesFlow<TAccount, TSession>>();

        await CheckAsync(request, context);

        var caller = await host.SignedInAsync(context);
        var signedOut = await flow.SignOutAsync(caller.Device, request.SessionID, context.CancellationToken);

        if (signedOut)
            await OnSignedOutAsync(request, caller.Account, context);

        return AuthEndpointResult<DevicesSignedOutAnswer>.Ok(new() { Count = signedOut ? 1 : 0 });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(SignOutDeviceRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call signed the device out.</summary>
    protected virtual Task OnSignedOutAsync(SignOutDeviceRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
