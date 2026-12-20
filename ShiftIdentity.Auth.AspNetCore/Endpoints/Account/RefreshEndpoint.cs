using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// Gives a session new tokens for its refresh token. A session that ended, or ends now (an old token used again, its
/// account blocked, its password changed, a lifetime passed), is refused and the person signs in again.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the refresh, <see cref="OnRefreshedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class RefreshEndpoint<TAccount, TSession> : AuthEndpoint<RefreshRequest, SessionResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SessionResponse>> HandleAsync(RefreshRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var result = await services.Sessions.RefreshAsync(request.RefreshToken, context.CancellationToken);

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw context.Answers.Refuse(refusal);

        await OnRefreshedAsync(request, result.Session!, context);

        return AuthEndpointResult<SessionResponse>.Ok(SessionResponse.From(result.Tokens!));
    }

    /// <summary>The host's own check, before the refresh. Throw <see cref="AuthFailure.Exception"/> to refuse; the session goes on.</summary>
    protected virtual Task CheckAsync(RefreshRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the new tokens were saved. Keep it short and safe: an exception here loses the answer, and
    /// the device tries the old token again.
    /// </summary>
    protected virtual Task OnRefreshedAsync(RefreshRequest request, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
