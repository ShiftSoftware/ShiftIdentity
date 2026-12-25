using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>Gives up the steps of a sign-in or of a change, whichever is waiting. The app drops its handle.</summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the operation, <see cref="OnCancelledAsync"/>. Nothing is stored
/// for an operation, so nothing changes on the server: the handle stops working when its time passes. ShiftIdentity stores
/// its operations, and ends the one that is given up.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class CancelOperationEndpoint<TAccount, TSession> : AuthEndpoint<CancelOperationRequest, CancelledAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<CancelledAnswer>> HandleAsync(CancelOperationRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await host.CancelAsync(request, context);

        await OnCancelledAsync(request, account, context);

        return AuthEndpointResult<CancelledAnswer>.Ok(new());
    }

    /// <summary>The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(CancelOperationRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the steps were given up.</summary>
    protected virtual Task OnCancelledAsync(CancelOperationRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
