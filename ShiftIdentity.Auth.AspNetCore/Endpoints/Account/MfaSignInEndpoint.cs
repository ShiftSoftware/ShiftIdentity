using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="MfaSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class MfaSignInEndpoint<TAccount, TSession> : MfaSignInEndpoint<TAccount, TSession, MfaSignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Finishes a sign-in that answered <see cref="SignInStep.Mfa"/>, with a code of the account's authenticator. Each code
/// signs in once, and a wrong one counts against the account like a wrong password.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the pending sign-in and the code, <see cref="CanSignInAsync"/>, the
/// session, <see cref="OnSignedInAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class MfaSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : MfaSignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var pending = services.Mfa!.Steps.ReadSignIn(request.Pending)
            ?? throw context.Answers.Refuse(AuthResultCode.StepExpired);

        var account = await services.Store.FindAsync(pending.AccountID, context.CancellationToken)
            ?? throw context.Answers.Refuse(AuthResultCode.StepExpired);

        var state = await AdmitAsync(request.Code, account, pending, services, context.CancellationToken);

        if (!await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (services.NextStep(account, state, pending.DeviceID, requireMfa: false) is { } step)
            return AuthEndpointResult<SignInResponse>.Ok(step);

        var (session, tokens) = await services.StartSessionAsync(account, pending.DeviceID, pending.SecurityVersion, context.CancellationToken);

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
    /// The host's own rule for an account whose password and code were right, before a session is made. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the session was saved.</summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    // Decides on the account as it is under the lock, and saves the count of a wrong code before refusing it.
    // Returns the security state the proofs were right for.
    private static async Task<AuthSecurityState> AdmitAsync(
        string code,
        TAccount account,
        AuthPendingSignIn pending,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken);

        // The password or the authenticator changed since the password was checked.
        if (state is null
            || !state.HasAuthenticator
            || state.SecurityVersion != pending.SecurityVersion
            || state.FactorGeneration != pending.FactorGeneration)
        {
            throw services.Answers.Refuse(AuthResultCode.StepExpired);
        }

        if (!account.CanSignIn)
            throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        var refusal = services.AcceptCode(state, code, clearBudget: services.IsComplete(account, state, requireMfa: false));

        await services.CommitAsync(transaction, state, cancellationToken);

        if (refusal == AuthResultCode.CodeWrong)
            throw services.Answers.Refuse(AuthResultCode.CodeWrong, nameof(MfaSignInRequest.Code));

        if (refusal is { } other)
            throw services.Answers.Refuse(other);

        return state;
    }
}
