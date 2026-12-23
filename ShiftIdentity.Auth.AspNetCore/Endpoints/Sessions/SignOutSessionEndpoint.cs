using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary>
/// Signs out one device of the signed-in account. It answers a success also when the session had ended already or is not
/// the account's: the account has no such device either way.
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

        if (services.Decode(request.ID) is not { } sessionID)
            throw context.Answers.Refuse(AuthResultCode.InvalidRequest);

        var signedOut = await services.Sessions.RevokeAsync(
            account.ID,
            sessionID,
            SessionRevokeReason.SignedOutByAccount,
            context.CancellationToken);

        if (signedOut)
            await OnSignedOutAsync(request, account, context);

        return new();
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(SignOutSessionRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after this call signed the device out.</summary>
    protected virtual Task OnSignedOutAsync(SignOutSessionRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;
}
