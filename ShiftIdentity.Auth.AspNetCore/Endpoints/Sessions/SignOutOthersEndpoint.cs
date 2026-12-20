using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary>
/// Signs out every other device of the account and gives this one new tokens. This device's refresh token says who asks, as
/// in a refresh, so no access token is needed.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the sign-out, <see cref="OnSignedOutAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class SignOutOthersEndpoint<TAccount, TSession> : AuthEndpoint<SignOutOthersRequest, SessionResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SessionResponse>> HandleAsync(SignOutOthersRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var result = await services.Sessions.SignOutOthersAsync(request.RefreshToken, context.CancellationToken);

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw context.Answers.Refuse(refusal);

        await OnSignedOutAsync(request, result.Session!, context);

        return AuthEndpointResult<SessionResponse>.Ok(SessionResponse.From(result.Tokens!));
    }

    /// <summary>The host's own check, before the sign-out. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(SignOutOthersRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the other devices were signed out; <paramref name="session"/> is this device's. Keep it short
    /// and safe: an exception here loses this device's new tokens.
    /// </summary>
    protected virtual Task OnSignedOutAsync(SignOutOthersRequest request, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
