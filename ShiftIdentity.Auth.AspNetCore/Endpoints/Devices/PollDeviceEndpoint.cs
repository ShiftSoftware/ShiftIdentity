using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// The poll of a device. Once its code was approved it answers a session of that account, as a sign-in does, and once only.
/// Until then, and when the code ended, it refuses with an error code of OAuth in <see cref="RefusedAnswer.Error"/>
/// (<see cref="DeviceTokenErrors"/>), always with 400, or 503 when the same poll may work later.
/// </summary>
/// <remarks>
/// The steps, in order: the code, <see cref="CanSignInAsync"/> on the account as it is now, the session,
/// <see cref="OnSignedInAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class PollDeviceEndpoint<TAccount, TSession> : AuthEndpoint<DeviceTokenRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(DeviceTokenRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        var result = await host.PollDeviceAsync(request, account => CanSignInAsync(account, context), context);

        if (result is { Account: { } account, Session: { } session })
            await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(result.Answer);
    }

    /// <summary>
    /// The host's own rule for the account of an approved code, before the device gets its session. False refuses, and the code
    /// stays approved until its time passes.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the device's session was saved.</summary>
    protected virtual Task OnSignedInAsync(DeviceTokenRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
