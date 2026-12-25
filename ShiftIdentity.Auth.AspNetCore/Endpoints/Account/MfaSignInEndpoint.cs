using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="MfaSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class MfaSignInEndpoint<TAccount, TSession> : MfaSignInEndpoint<TAccount, TSession, CompleteMfaRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Finishes a sign-in that answered <see cref="AuthOperationStep.ExistingMfa"/>, with a code of the account's authenticator.
/// Each code signs in once, and a wrong one counts against the account like a wrong password.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the operation and the code, <see cref="CanSignInAsync"/>, the session,
/// <see cref="OnSignedInAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class MfaSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : CompleteMfaRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(request, context);

        var result = await host.SignInWithCodeAsync(request, account => CanSignInAsync(account, context), context);

        if (result is { Account: { } account, Session: { } session })
            await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(result.Answer);
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for an account whose password and code were right, before a session is made. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the session was saved.</summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;
}
