using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>Gives up the steps of a sign-in or of a change, whichever is waiting. The app drops its handle.</summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the operation, <see cref="OnCancelledAsync"/>. The host stores nothing for
/// an operation, so nothing changes on the server: the handle stops working when its time passes.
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
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var operation = services.ReadOperation(context, request, Enum.GetValues<AuthOperationStep>());

        var (account, _) = await services.OperationAccountAsync(operation, context.CancellationToken);

        await OnCancelledAsync(request, account, context);

        return AuthEndpointResult<CancelledAnswer>.Ok(new());
    }

    /// <summary>The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(CancelOperationRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the steps were given up.</summary>
    protected virtual Task OnCancelledAsync(CancelOperationRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
