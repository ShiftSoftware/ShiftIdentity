using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary><see cref="CompleteProviderSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class CompleteProviderSignInEndpoint<TAccount, TSession> : CompleteProviderSignInEndpoint<TAccount, TSession, CompleteProviderSignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Completes a sign-in by redirect, with the handle the app's page was opened with and the verifier the app started with. The
/// account is the one this person signed in to with the provider before; else the one that has the email the provider verified,
/// linked to the person now; else a new one, unless the host turned that off.
/// </summary>
/// <remarks>
/// <para>
/// The steps, in order: <see cref="CheckAsync"/>, the handle, the account (a new one: <see cref="FillAccountAsync"/> and
/// <see cref="OnRegisteredAsync"/>), <see cref="CanSignInAsync"/>, the session, <see cref="OnSignedInAsync"/>.
/// </para>
/// <para>
/// ShiftIdentity finds and links its user when the provider sends the browser back, and makes no accounts: of the steps, only
/// <see cref="CheckAsync"/> and <see cref="CanSignInAsync"/> run there.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class CompleteProviderSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : CompleteProviderSignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var steps = new AuthProviderSteps<TAccount>(
            (identity, account) => FillAccountAsync(request, identity, account, context),
            account => OnRegisteredAsync(request, account, context),
            account => CanSignInAsync(account, context));

        var result = await host.CompleteProviderAsync(request, steps, context);

        if (result is { Account: { } account, Session: { } session })
            await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(result.Answer);
    }

    /// <summary>The host's own check, before the handle is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// Sets the host's own columns of a new account, before it is saved. Its email is set already when the provider verified
    /// one: leave it as it is.
    /// </summary>
    protected virtual Task FillAccountAsync(TRequest request, ProviderIdentity identity, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after a new account was saved, such as a welcome message.</summary>
    protected virtual Task OnRegisteredAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for the account, before a session is made or the next step is asked for. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>; a new account exists by then.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>
    /// The host's own work after the session was saved. A sign-in with another step ends in that step's endpoint, which has
    /// this one too.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
