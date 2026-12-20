using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="CodeSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class CodeSignInEndpoint<TAccount, TSession> : CodeSignInEndpoint<TAccount, TSession, CodeSignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Signs an account in with a code sent to its phone or email. An account with an authenticator gives its code next, as after
/// a password.
/// </summary>
/// <remarks>
/// <para>
/// The steps, in order: <see cref="CheckAsync"/>, the code, <see cref="CanSignInAsync"/>, the session,
/// <see cref="OnSignedInAsync"/>.
/// </para>
/// <para>
/// The code proves the phone or the email. When nobody had proven it, whoever registered it may be someone else, so the
/// password and the authenticator they set are removed and their devices signed out. An app that asks for a password at
/// register sends the code with it, and the account keeps it.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class CodeSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : CodeSignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var from = services.ReadDestination(request);
        var account = await services.AcceptSentCodeAsync(from, AuthCodePurposes.SignIn, request.Code, context.CancellationToken);

        var state = await AdmitAsync(account, from, services, context.CancellationToken);

        if (!await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (services.NextStep(account, state, request.DeviceID) is { } step)
            return AuthEndpointResult<SignInResponse>.Ok(step);

        var (session, tokens) = await services.StartSessionAsync(account, request.DeviceID, state.SecurityVersion, context.CancellationToken);

        await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInResponse>.Ok(new()
        {
            Step = SignInStep.SignedIn,
            Session = tokens,
        });
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for an account whose code was right, before a session is made or the next step is asked for. False
    /// refuses with <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>
    /// The host's own work after the session was saved. A sign-in with another step ends in that step's endpoint, which has
    /// this one too.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    // Under the lock: the account as it is now, and the phone or email still its own.
    private static async Task<AuthSecurityState> AdmitAsync(
        TAccount account,
        AuthDestination from,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken)
            ?? throw services.Answers.Refuse(AuthResultCode.Conflict);

        if (!account.CanSignIn)
            throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (!await services.ProveAsync(account, state, from, cancellationToken))
            throw services.Answers.Refuse(AuthResultCode.Conflict);

        if (services.IsComplete(account, state))
            services.Budget.Clear(state);

        await services.CommitAsync(transaction, account, state, cancellationToken);

        return state;
    }
}
