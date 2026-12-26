using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// Refuses the code a device shows. It takes no sign-in: whoever sees the code may deny it, and the device then asks for a new
/// one.
/// </summary>
/// <remarks>The steps, in order: the limits of the address, the code, <see cref="OnDeniedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class DenyDeviceEndpoint<TAccount, TSession> : AuthEndpoint<DeviceUserCodeRequest, DeviceAuthorizationAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DeviceAuthorizationAnswer>> HandleAsync(DeviceUserCodeRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        var answer = await host.DenyDeviceAsync(request, context);

        await OnDeniedAsync(request, context);

        return AuthEndpointResult<DeviceAuthorizationAnswer>.Ok(answer);
    }

    /// <summary>The host's own work after a code was denied.</summary>
    protected virtual Task OnDeniedAsync(DeviceUserCodeRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
