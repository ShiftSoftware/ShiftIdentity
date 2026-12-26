using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// Gives a device without a keyboard its two codes: the secret one it polls with, and the one it shows, for a person to approve
/// on a phone. It takes no sign-in.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the kind of device, the limit of the address, the codes.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class StartDeviceEndpoint<TAccount, TSession> : AuthEndpoint<StartDeviceAuthorizationRequest, DeviceAuthorizationStartedAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DeviceAuthorizationStartedAnswer>> HandleAsync(
        StartDeviceAuthorizationRequest request,
        AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        return AuthEndpointResult<DeviceAuthorizationStartedAnswer>.Ok(await host.StartDeviceAsync(request, context));
    }

    /// <summary>The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(StartDeviceAuthorizationRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
