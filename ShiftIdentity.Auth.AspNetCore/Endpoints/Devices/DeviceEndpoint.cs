using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// What a phone shows of a code before anybody decides: the name of the device that asks, and where its code stands. It takes no
/// sign-in.
/// </summary>
/// <remarks>The steps, in order: the limits of the address, the code.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class DeviceEndpoint<TAccount, TSession> : AuthEndpoint<AuthNoRequest, DeviceAuthorizationAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DeviceAuthorizationAnswer>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        var userCode = context.HttpContext.GetRouteValue("userCode") as string
            ?? context.HttpContext.Request.Query["userCode"].ToString();

        return AuthEndpointResult<DeviceAuthorizationAnswer>.Ok(await host.LookUpDeviceAsync(userCode, context));
    }
}
