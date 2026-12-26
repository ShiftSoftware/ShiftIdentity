using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// The steps of a password change, and of adding or replacing an authenticator, for the package's own accounts.
internal sealed partial class AccountServices<TAccount, TSession>
{
    /// <inheritdoc/>
    public override async Task<PasswordChangeAnswer> StartPasswordChangeAsync(
        AuthCaller<TAccount> caller,
        StartPasswordChangeRequest request,
        AuthEndpointContext context)
    {
        var state = await Security.ReadAsync(caller.Device.AccountID, context.CancellationToken);

        var operation = StartOperation(
            context,
            caller.Account,
            state,
            AuthOperationPurpose.PasswordChange,
            AuthOperationStep.Password,
            request.CodeChallenge,
            Options.Password.StepLifetime);

        return new() { Challenge = ChallengeFor(operation) };
    }

    /// <inheritdoc/>
    public override async Task<PasswordChangeAnswer> ProvePasswordAsync(PasswordChangeProofRequest request, AuthEndpointContext context)
    {
        var (operation, _, state) = await TakePasswordAsync(request, context);

        var next = operation with
        {
            Step = AuthPasswordChangeFlow.NextStep(OwesCode(state), owesNewAuthenticator: false, hasNewPassword: false)!.Value,
        };

        return new() { Challenge = ChallengeFor(next) };
    }

    /// <inheritdoc/>
    public override async Task<AuthPasswordChangeResult<TAccount, TSession>> CompletePasswordChangeAsync(
        CompletePasswordChangeRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.PasswordChange);
        var (account, read) = await OperationAccountAsync(operation, context.CancellationToken);

        await RequireSignInAllowedAsync(operation, account, canSignIn);

        RequireGoodPassword(request.NewPassword, NamesOf(account), nameof(request.NewPassword));

        // The slow hash, before the lock.
        var prepared = PreparePassword(account, read, request.NewPassword);

        if (prepared.Failure is { } failure)
            throw Answers.Refuse(AuthResultCodes.Of(failure), nameof(request.NewPassword));

        var owesCode = !operation.MfaProven && OwesCode(read);

        if (AuthPasswordChangeFlow.NextStep(owesCode, owesNewAuthenticator: false, hasNewPassword: true) is { } step)
        {
            var next = operation with
            {
                Step = step,
                NewPasswordHash = prepared.Password!.Hash,
                NewPasswordSalt = prepared.Password.Salt,
            };

            return new(new() { Challenge = ChallengeFor(next) });
        }

        return await FinishPasswordChangeAsync(
            operation,
            account,
            state => PasswordChange.Set(prepared, (IPasswordAuthAccount)account, state) ? null : AuthResultCode.StepOutdated,
            context.CancellationToken);
    }

    /// <inheritdoc/>
    public override async Task<AuthPasswordChangeResult<TAccount, TSession>> TakePasswordChangeCodeAsync(
        CompleteMfaRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.ExistingMfa);
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        await RequireSignInAllowedAsync(operation, account, canSignIn);

        if (operation is { NewPasswordHash: { } hash, NewPasswordSalt: { } salt })
        {
            return await FinishPasswordChangeAsync(
                operation,
                account,
                state => AcceptCodeAndSet(state, request.Code, account, new(hash, salt)),
                context.CancellationToken);
        }

        await TakeStepAsync(
            operation,
            account,
            state => AcceptCode(state, request.Code, clearBudget: false),
            context.CancellationToken);

        var next = operation with
        {
            Step = AuthOperationStep.PasswordChange,
            MfaProven = true,
        };

        return new(new() { Challenge = ChallengeFor(next) });
    }

    /// <inheritdoc/>
    public override async Task<MfaChangeAnswer> StartMfaAsync(AuthCaller<TAccount> caller, StartMfaRequest request, AuthEndpointContext context)
    {
        var state = await Security.ReadAsync(caller.Device.AccountID, context.CancellationToken);

        if (AuthAuthenticatorFlow.FirstStep(state, request.Replace) is not { } step)
            throw Answers.Refuse(AuthResultCode.StepUnknown);

        var operation = StartOperation(
            context,
            caller.Account,
            state,
            request.Replace ? AuthOperationPurpose.MfaReplacement : AuthOperationPurpose.MfaEnrollment,
            step,
            request.CodeChallenge,
            Options.Mfa.StepLifetime);

        return new() { Challenge = ChallengeFor(operation) };
    }

    /// <inheritdoc/>
    public override async Task<MfaChangeAnswer> ProveMfaPasswordAsync(
        PasswordChangeProofRequest request,
        Func<TAccount, string> nameOf,
        AuthEndpointContext context)
    {
        var (operation, account, _) = await TakePasswordAsync(request, context);

        return NewAuthenticatorFor(operation, nameOf(account));
    }

    /// <inheritdoc/>
    public override async Task<MfaChangeAnswer> ProveExistingMfaAsync(
        CompleteMfaRequest request,
        Func<TAccount, string> nameOf,
        AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.ExistingMfa);
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        await TakeStepAsync(
            operation,
            account,
            state => AcceptCode(state, request.Code, clearBudget: false),
            context.CancellationToken);

        return NewAuthenticatorFor(operation, nameOf(account));
    }

    /// <inheritdoc/>
    public override async Task<(MfaChangeAnswer Answer, TAccount Account)> ConfirmMfaAsync(CompleteMfaRequest request, AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.NewMfa);
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        var (_, answer) = await FinishAsync(
            operation,
            account,
            state => ActivateAuthenticator(state, request.Code, operation),
            context.CancellationToken);

        return (new() { Continuation = answer }, account);
    }

    // The step that takes the account's password, in a password change and in adding an authenticator.
    private async Task<(AuthOperation Operation, TAccount Account, AuthSecurityState State)> TakePasswordAsync(
        PasswordChangeProofRequest request,
        AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.Password);
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        // The slow hash, before the lock.
        var check = PasswordSignIn.Check((IPasswordAuthAccount)account, request.CurrentPassword);

        var state = await TakeStepAsync(
            operation,
            account,
            state => AcceptPassword(check, account, state),
            context.CancellationToken);

        return (operation, account, state);
    }

    private async Task RequireSignInAllowedAsync(AuthOperation operation, TAccount account, Func<TAccount, Task<bool>> canSignIn)
    {
        if (operation.SessionID is null && !await canSignIn(account))
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);
    }

    private AuthResultCode? AcceptCodeAndSet(AuthSecurityState state, string code, TAccount account, AuthHashedPassword password)
    {
        if (AcceptCode(state, code, clearBudget: false) is { } refusal)
            return refusal;

        // Clears the count of wrong proofs too.
        PasswordChange.Set(password, (IPasswordAuthAccount)account, state);

        return null;
    }

    private async Task<AuthPasswordChangeResult<TAccount, TSession>> FinishPasswordChangeAsync(
        AuthOperation operation,
        TAccount account,
        Func<AuthSecurityState, AuthResultCode?> change,
        CancellationToken cancellationToken)
    {
        var (session, answer) = await FinishAsync(operation, account, change, cancellationToken);

        return new(new() { Continuation = answer }, account, operation.SessionID is null ? session : null);
    }

    // The account does not change here: the first code of the new authenticator makes it the account's.
    private MfaChangeAnswer NewAuthenticatorFor(AuthOperation operation, string accountName)
    {
        var mfa = Mfa!;
        var setup = mfa.Authenticator.Prepare(accountName, MfaServices.PurposeOf(operation), mfa.Policy);

        var next = operation with
        {
            Step = AuthOperationStep.NewMfa,
            NewSecret = setup.ProtectedSecret,
        };

        return new() { Challenge = ChallengeFor(next, new(setup.ManualKey, setup.Uri, setup.QrCodeSvg)) };
    }
}
