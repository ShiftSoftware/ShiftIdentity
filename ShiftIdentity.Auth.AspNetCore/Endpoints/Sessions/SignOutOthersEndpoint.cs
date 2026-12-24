using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary>
/// Signs out every other device of the account and gives this one new tokens. It takes this device's refresh token too, of
/// the same session as its access token: with an access token alone, a thief could keep taking new sessions from here. An
/// account that owes a new password signs in again first.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the sign-out, <see cref="OnSignedOutAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class SignOutOthersEndpoint<TAccount, TSession> : AuthEndpoint<SignOutOthersRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(SignOutOthersRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);
        var asking = await services.Sessions.FindByRefreshTokenAsync(request.RefreshToken, context.CancellationToken);

        if (asking is null || asking.ID != context.User.SessionID())
            throw context.Answers.Refuse(AuthResultCode.SessionUnknown);

        var result = await services.Sessions.SignOutOthersAsync(
            request.RefreshToken,
            services.SessionHooks(services.ProviderOf(request.RefreshToken)),
            context.CancellationToken);

        if (result.Status == AuthSignOutOthersStatus.Ended)
            throw context.Answers.Refuse(await services.EndedAsync(account.ID, result.Reason, context.CancellationToken));

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw context.Answers.Refuse(refusal);

        await OnSignedOutAsync(request, result.Session!, context);

        return AuthEndpointResult<SignInAnswer>.Ok(new()
        {
            Session = await services.TokensOfAsync(account, result.Tokens!, context.CancellationToken),
        });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(SignOutOthersRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the other devices were signed out; <paramref name="session"/> is this device's. Keep it short
    /// and safe: an exception here loses this device's new tokens.
    /// </summary>
    protected virtual Task OnSignedOutAsync(SignOutOthersRequest request, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
