using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// What takes more than one request: a sign-in with a next step, a password change, an authenticator added or replaced. Each
// step reads the operation from its handle, decides on the account as it is under the lock, and answers the next step or
// the session.
internal sealed partial class AccountServices<TAccount, TSession>
{
    /// <summary>An operation of the signed-in account. It never outlives the access token that started it.</summary>
    public AuthOperation StartOperation(
        AuthEndpointContext context,
        TAccount account,
        AuthSecurityState state,
        AuthOperationPurpose purpose,
        AuthOperationStep step,
        string codeChallenge,
        TimeSpan lifetime)
    {
        var expiresAt = Operations.Now + lifetime;

        return new()
        {
            Purpose = purpose,
            Step = step,
            AccountID = account.ID,
            SecurityVersion = state.SecurityVersion,
            FactorGeneration = state.FactorGeneration,
            CodeChallenge = codeChallenge,
            ExpiresAt = AccessTokenEnd(context) is { } end && end < expiresAt ? end : expiresAt,
            SessionID = context.User.SessionID(),
        };
    }

    /// <summary>The step an operation waits for, with the handle that continues it.</summary>
    public AuthChallengeStep ChallengeFor(AuthOperation operation, NewAuthenticator? newAuthenticator = null)
    {
        return new()
        {
            Step = operation.Step,
            Handle = Operations.Write(operation),
            ExpiresAt = operation.ExpiresAt,
            Purpose = operation.Purpose,
            NewAuthenticator = newAuthenticator,
        };
    }

    /// <summary>The answer for a session whose account owes a new password now: it is set by signing in again.</summary>
    public AuthChallengeStep OwedPasswordStep() => OwedStep(AuthOperationStep.PasswordChange);

    /// <summary>A step that is taken by signing in again, so it has no handle.</summary>
    public AuthChallengeStep OwedStep(AuthOperationStep step)
    {
        return new()
        {
            Step = step,
            ExpiresAt = Operations.Now + Options.Password.StepLifetime,
        };
    }

    /// <summary>The operation this request continues, its verifier right, waiting for one of <paramref name="steps"/>, and not expired.</summary>
    public AuthOperation ReadOperation(AuthEndpointContext context, NextStepRequest request, params AuthOperationStep[] steps)
    {
        if (context.Operation is not { } operation
            || !AuthOperations.IsProvenBy(operation, request.CodeVerifier)
            || !steps.Contains(operation.Step))
        {
            throw Answers.Refuse(AuthResultCode.StepUnknown);
        }

        if (Operations.IsExpired(operation))
            throw Answers.Refuse(AuthResultCode.StepExpired);

        return operation;
    }

    /// <summary>
    /// The operation's account and its state, checked before a slow hash. The step decides again on both under the lock.
    /// </summary>
    public async Task<(TAccount Account, AuthSecurityState State)> OperationAccountAsync(
        AuthOperation operation,
        CancellationToken cancellationToken)
    {
        var account = await Store.FindAsync(operation.AccountID, cancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        var state = await Security.ReadAsync(account.ID, cancellationToken);

        RequireCurrent(operation, account, state);

        return (account, state);
    }

    /// <summary>
    /// Takes one step under the account's lock and saves it. A refusal is thrown after what it counted was saved.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="account">Its account, read again under the lock.</param>
    /// <param name="step">Changes the locked state and the account, and answers null or the refusal.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthSecurityState> TakeStepAsync(
        AuthOperation operation,
        TAccount account,
        Func<AuthSecurityState, AuthResultCode?> step,
        CancellationToken cancellationToken)
    {
        await using var transaction = await Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await LockAsync(account, cancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        RequireCurrent(operation, account, state);

        var refusal = step(state);

        await CommitAsync(transaction, account, state, cancellationToken);

        if (refusal is { } code)
            throw RefuseProof(code);

        return state;
    }

    /// <summary>
    /// Takes the last step, which changes the account's security, and gives this device its new session. Every other device
    /// signs in again.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="account">Its account, read again under the lock.</param>
    /// <param name="change">Changes the locked state and answers null, or the refusal. It may run more than once.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<(TSession Session, SignInAnswer Answer)> FinishAsync(
        AuthOperation operation,
        TAccount account,
        Func<AuthSecurityState, AuthResultCode?> change,
        CancellationToken cancellationToken)
    {
        if (operation.SessionID is { } sessionID)
        {
            return await ChangeSecurityAsync(
                account,
                sessionID,
                state =>
                {
                    RequireCurrent(operation, account, state);

                    return change(state);
                },
                cancellationToken);
        }

        var state = await TakeStepAsync(operation, account, change, cancellationToken);

        return await StartSessionAsync(account, operation.DeviceID, state.SecurityVersion, null, cancellationToken);
    }

    /// <summary>Checks the current password under the lock. A right one proves it; the caller's operation goes on.</summary>
    public AuthResultCode? AcceptPassword(AuthPasswordCheck check, TAccount account, AuthSecurityState state)
    {
        switch (PasswordChange.AcceptPassword(check, (IPasswordAuthAccount)account, state))
        {
            case AuthPasswordAdmission.Proven:
                return null;

            case AuthPasswordAdmission.WrongPassword:
                return AuthResultCode.PasswordWrong;

            case AuthPasswordAdmission.Stale:
                return AuthResultCode.StepOutdated;

            case var other:
                return AuthResultCodes.Of(other);
        }
    }

    /// <summary>
    /// What the session methods get: a session of an account that owes a new password is held, and one a provider signed in
    /// is not, as its person may not know the password. The refresh token carries which provider it was.
    /// </summary>
    /// <param name="provider">The provider that signed the session in, or null.</param>
    /// <param name="found">Gets the account, as the check read it.</param>
    public AuthSessionHooks<TSession, TAccount> SessionHooks(AuthProvider? provider, Action<TAccount>? found = null)
    {
        return new()
        {
            Check = (_, account) =>
            {
                found?.Invoke(account);

                return new(provider is null && OwesPassword(account) ? AuthRefreshCheck.Hold : AuthRefreshCheck.Continue);
            },
            RefreshTokenClaims = (_, _) => provider is { } value
                ? [new(ProviderClaim, value.ToString())]
                : [],
        };
    }

    /// <summary>The provider that signed in the session of a refresh token; null for a password or a code.</summary>
    public AuthProvider? ProviderOf(string refreshToken)
    {
        var claim = Sessions.ReadRefreshToken(refreshToken)?.Claims.FirstOrDefault(x => x.Type == ProviderClaim);

        return Enum.TryParse<AuthProvider>(claim?.Value, out var provider) ? provider : null;
    }

    /// <summary>The refusal of a session that ended for <paramref name="reason"/>, or a sign-in again when its account may sign in once more.</summary>
    public async Task<AuthResultCode> EndedAsync(long accountID, SessionRevokeReason? reason, CancellationToken cancellationToken)
    {
        var code = AuthResultCodes.OfEnded(reason);

        if (code != AuthResultCode.SignInNotAllowed)
            return code;

        var account = await Store.FindAsync(accountID, cancellationToken);

        return account is { CanSignIn: true } ? AuthResultCode.SessionOutdated : code;
    }

    private void RequireCurrent(AuthOperation operation, TAccount account, AuthSecurityState state)
    {
        if (!account.CanSignIn)
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        // The password or the authenticator changed since; a last step that was taken already is one of these too.
        if (state.SecurityVersion != operation.SecurityVersion || state.FactorGeneration != operation.FactorGeneration)
            throw Answers.Refuse(AuthResultCode.StepOutdated);

        if (Budget.IsExhausted(state))
            throw Answers.Refuse(AuthResultCode.TooManyAttempts);
    }

    // The requests of the steps name the same thing the same way.
    private Exception RefuseProof(AuthResultCode code)
    {
        if (code == AuthResultCode.CodeWrong)
            return Answers.Refuse(code, nameof(CompleteMfaRequest.Code));

        if (code == AuthResultCode.PasswordWrong)
            return Answers.Refuse(code, nameof(PasswordChangeProofRequest.CurrentPassword));

        return Answers.Refuse(code);
    }

    private static DateTimeOffset? AccessTokenEnd(AuthEndpointContext context)
    {
        return long.TryParse(context.User.FindFirst("exp")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
    }
}
