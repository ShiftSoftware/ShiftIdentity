using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary>
/// Signs out one device of the signed-in account. A session that has ended already, or is another account's, is not found.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the sign-out, <see cref="OnSignedOutAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class SignOutSessionEndpoint<TAccount, TSession> : AuthEndpoint<SignOutSessionRequest, AuthNoResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AuthNoResponse>> HandleAsync(SignOutSessionRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);

        var signedOut = services.Decode(request.ID) is { } sessionID
            && await services.Sessions.RevokeAsync(
                account.ID,
                sessionID,
                SessionRevokeReason.SignedOutByAccount,
                context.CancellationToken);

        if (!signedOut)
            throw context.Answers.Refuse(AuthResultCode.NotFound);

        await OnSignedOutAsync(request, account, context);

        return new();
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(SignOutSessionRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the device was signed out.</summary>
    protected virtual Task OnSignedOutAsync(SignOutSessionRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
