using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Signs in with an ID token an app got from the provider itself. The account is the one this person signed in to with the
/// provider before; else the one that has the email the provider verified, linked to the person now; else a new one, unless
/// the host turned that off.
/// </summary>
/// <remarks>
/// <para>
/// The steps, in order: <see cref="CheckAsync"/>, the token, the account (a new one: <see cref="FillAccountAsync"/> and
/// <see cref="OnRegisteredAsync"/>), <see cref="CanSignInAsync"/>, the session, <see cref="OnSignedInAsync"/>.
/// </para>
/// <para>
/// The token must carry the request's nonce, which ties it to one sign-in of the app. A host that also wants each token to
/// work once hands the nonce out itself and checks it in <see cref="CheckAsync"/>.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public abstract class ProviderSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : ProviderSignInRequest
{
    private protected ProviderSignInEndpoint()
    {
    }

    private protected abstract AuthProvider Provider { get; }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var identity = await services.Providers!.ReadAsync(Provider, request, context.CancellationToken);

        var steps = new AuthProviderSteps<TAccount>(
            (person, account) => FillAccountAsync(request, person, account, context),
            account => OnRegisteredAsync(request, account, context),
            account => CanSignInAsync(account, context));

        var result = await services.SignInWithProviderAsync(
            Provider,
            identity,
            nameof(request.IdToken),
            request.CodeChallenge,
            request.DeviceID,
            steps,
            context);

        if (result is { Account: { } account, Session: { } session })
            await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(result.Answer);
    }

    /// <summary>
    /// The host's own check, before the token is read: that it gave this nonce to the app, for a host that hands them out.
    /// Throw <see cref="AuthFailure.Exception"/> to refuse.
    /// </summary>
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
