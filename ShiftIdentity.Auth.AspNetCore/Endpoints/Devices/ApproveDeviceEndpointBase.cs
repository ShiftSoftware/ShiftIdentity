using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// What the two endpoints share that give a device an account. The answer is a <see cref="DeviceAuthorizationAnswer"/>, or the
/// step the account owes first (<c>challenge</c>, without a handle): the person takes it by signing in on the phone.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request.</typeparam>
public abstract class ApproveDeviceEndpointBase<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, AuthAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : DeviceUserCodeRequest
{
    private protected ApproveDeviceEndpointBase()
    {
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for an account that is proven, before it is given to the device. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanApproveAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after a device was approved, such as a message to the account.</summary>
    protected virtual Task OnApprovedAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private protected async Task<AuthEndpointResult<AuthAnswer>> AnswerAsync(
        TRequest request,
        AuthDeviceApprovalResult<TAccount> result,
        AuthEndpointContext context)
    {
        if (result.Approved is { } account)
            await OnApprovedAsync(request, account, context);

        return AuthEndpointResult<AuthAnswer>.Ok(result.Answer);
    }
}
