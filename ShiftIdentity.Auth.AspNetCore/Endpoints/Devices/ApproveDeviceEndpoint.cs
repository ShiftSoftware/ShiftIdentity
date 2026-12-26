using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// Signs the device that shows a code in as the account whose username and password are typed on the phone. The phone itself does
/// not sign in, so the account it is signed in with is not given away. The password is checked as at a sign-in, and a wrong one
/// counts against the account.
/// </summary>
/// <remarks>
/// <para>
/// The steps, in order: the host's check, the code, the password, which accounts may
/// (<see cref="ShiftAuthDeviceSignInOptions{TAccount}.Allows"/>), the host's rule, a step the account owes, the approval, the
/// host's own work.
/// </para>
/// <para>
/// An account with an authenticator is answered that step and approves nothing here: its password alone is not enough. It
/// approves with <see cref="ApproveDeviceSignedInEndpoint{TAccount, TSession}"/>, where the host has that on.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ApproveDeviceEndpoint<TAccount, TSession> : ApproveDeviceEndpointBase<TAccount, TSession, ApproveDeviceRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AuthAnswer>> HandleAsync(ApproveDeviceRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var result = await host.ApproveDeviceAsync(request, account => CanApproveAsync(account, context), context);

        return await AnswerAsync(request, result, context);
    }
}
