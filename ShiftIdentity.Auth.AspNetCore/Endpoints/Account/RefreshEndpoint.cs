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
public class RefreshEndpoint<TAccount, TSession> : AuthEndpoint<RefreshRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(RefreshRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();
        var flow = context.Services.GetRequiredService<AuthRefreshFlow<TAccount, TSession>>();

        await CheckAsync(request, context);

        TAccount? account = null;

        var result = await flow.RefreshAsync(
            request.RefreshToken,
            services.SessionHooks(services.ProviderOf(request.RefreshToken), found => account = found),
            context.CancellationToken);

        if (result.Status == AuthRefreshStatus.Held)
            return AuthEndpointResult<SignInAnswer>.Ok(new() { Challenge = services.OwedPasswordStep() });

        // Why a session ended is said once, by the refresh that found it out. After that it is one that is no longer there.
        if (result is { Status: AuthRefreshStatus.Ended, EndedBefore: false, Session: { } ended })
            throw context.Answers.Refuse(await services.EndedAsync(ended.AccountID, result.Reason, context.CancellationToken));

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw context.Answers.Refuse(refusal);

        await OnRefreshedAsync(request, result.Session!, context);

        return AuthEndpointResult<SignInAnswer>.Ok(new()
        {
            Session = await services.TokensOfAsync(account!, result.Tokens!, context.CancellationToken),
        });
    }

    /// <summary>The host's own check, before the refresh. Throw <see cref="AuthFailure.Exception"/> to refuse; the session goes on.</summary>
    protected virtual Task CheckAsync(RefreshRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own work after the new tokens were saved. Keep it short and safe: an exception here loses the answer, and
    /// the device tries the old token again.
    /// </summary>
    protected virtual Task OnRefreshedAsync(RefreshRequest request, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
