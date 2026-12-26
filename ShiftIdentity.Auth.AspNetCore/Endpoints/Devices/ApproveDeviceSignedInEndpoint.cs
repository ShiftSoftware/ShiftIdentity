using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// Signs the device that shows a code in as the account that is signed in on the phone. Mapped only while the host turns
/// <see cref="ShiftAuthDeviceSignInOptions{TAccount}.SignedInApproval"/> on.
/// </summary>
/// <remarks>
/// The steps, in order: the host's check, the account, the code, which accounts may
/// (<see cref="ShiftAuthDeviceSignInOptions{TAccount}.Allows"/>), the host's rule, a new password the account owes, the approval,
/// the host's own work.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ApproveDeviceSignedInEndpoint<TAccount, TSession> : ApproveDeviceEndpointBase<TAccount, TSession, DeviceUserCodeRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AuthAnswer>> HandleAsync(DeviceUserCodeRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var caller = await host.SignedInAsync(context);
        var result = await host.ApproveDeviceAsync(caller, request, account => CanApproveAsync(account, context), context);

        return await AnswerAsync(request, result, context);
    }
}
