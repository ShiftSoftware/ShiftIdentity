using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="NewPasswordSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class NewPasswordSignInEndpoint<TAccount, TSession> : NewPasswordSignInEndpoint<TAccount, TSession, NewPasswordSignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Finishes a sign-in that answered <see cref="SignInStep.ChangePassword"/>: sets the new password the account owes, and
/// signs it in. Every other device signs in again.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the pending sign-in, <see cref="CanSignInAsync"/>, the new password, the
/// session, <see cref="OnSignedInAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class NewPasswordSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : NewPasswordSignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var pending = services.NewPasswordSteps.ReadNewPassword(request.Pending)
            ?? throw context.Answers.Refuse(AuthResultCode.StepExpired);

        var account = await services.Store.FindAsync(pending.AccountID, context.CancellationToken)
            ?? throw context.Answers.Refuse(AuthResultCode.StepExpired);

        if (!await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        services.RequireGoodPassword(request.NewPassword, AccountServices<TAccount, TSession>.NamesOf(account), nameof(request.NewPassword));

        // The slow hash, before the lock.
        var read = await services.Security.ReadAsync(account.ID, context.CancellationToken);
        var prepared = services.PreparePassword(account, read, request.NewPassword);

        var state = await SetAsync(account, pending, prepared, services, context.CancellationToken);

        var (session, tokens) = await services.StartSessionAsync(account, pending.DeviceID, state.SecurityVersion, context.CancellationToken);

        await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInResponse>.Ok(new()
        {
            Step = SignInStep.SignedIn,
            Session = tokens,
        });
    }

    /// <summary>The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for an account whose other proofs were right, before its password changes. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the password and the session were saved.</summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    private static async Task<AuthSecurityState> SetAsync(
        TAccount account,
        AuthPendingSignIn pending,
        AuthNewPassword prepared,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken);

        // The password or the authenticator changed since the proofs were checked; this value was used already, for one.
        if (state is null
            || state.SecurityVersion != pending.SecurityVersion
            || state.FactorGeneration != pending.FactorGeneration)
        {
            throw services.Answers.Refuse(AuthResultCode.StepExpired);
        }

        if (!account.CanSignIn)
            throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        // Only now, when the value is known to hold: the answer says what the current password is.
        if (prepared.Failure is { } failure)
            throw services.Answers.Refuse(AuthResultCodes.Of(failure), nameof(NewPasswordSignInRequest.NewPassword));

        if (!services.Passwords.Set(prepared, (IPasswordAuthAccount)account, state))
            throw services.Answers.Refuse(AuthResultCode.StepExpired);

        services.Budget.Clear(state);

        await services.CommitAsync(transaction, account, state, cancellationToken);

        return state;
    }
}
