using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// Gives a session new tokens for its refresh token. A session that ended, or ends now (an old token used again, its
/// account blocked, its password changed, a lifetime passed), is refused and the person signs in again. An account that owes
/// a new password by now is answered that step, without a handle: the person sets it by signing in again.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the refresh, <see cref="OnRefreshedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class RefreshEndpoint<TAccount, TSession> : AuthEndpoint<RenewSessionRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(RenewSessionRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();
        var flow = context.Services.GetRequiredService<AuthRefreshFlow<TAccount, TSession>>();

        await CheckAsync(request, context);

        TAccount? account = null;

        var result = await flow.RefreshAsync(
            request.RefreshToken,
            host.HooksFor(request.RefreshToken, found => account = found),
            context.CancellationToken);

        if (result.Status == AuthRefreshStatus.Held)
            return AuthEndpointResult<SignInAnswer>.Ok(host.HeldAnswer());

        // Why a session ended is said once, by the refresh that found it out. After that it is one that is no longer there.
        if (result is { Status: AuthRefreshStatus.Ended, EndedBefore: false, Session: { } ended })
            throw await host.RefuseEndedAsync(ended.AccountID, result.Reason, context.CancellationToken);

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw host.Refuse(refusal);

        // ShiftIdentity stores no session while its refresh tokens do not rotate.
        if (result.Session is { } session)
            await OnRefreshedAsync(request, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(await host.SessionAnswerAsync(account, result.Tokens, context.CancellationToken));
    }

    /// <summary>The host's own check, before the refresh. Throw <see cref="AuthFailure.Exception"/> to refuse; the session goes on.</summary>
    protected virtual Task CheckAsync(RenewSessionRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the new tokens were saved. Keep it short and safe: an exception here loses the answer, and
    /// the device tries the old token again.
    /// </summary>
    protected virtual Task OnRefreshedAsync(RenewSessionRequest request, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
