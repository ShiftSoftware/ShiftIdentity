using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// The sign-in with a password and what continues it, for the package's own accounts.
internal sealed partial class AccountServices<TAccount, TSession>
{
    /// <inheritdoc/>
    public override async Task<AuthSignInResult<TAccount, TSession>> SignInAsync(
        PasswordLoginRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context)
    {
        var flow = new AccountPasswordLoginFlow<TAccount, TSession>(this);

        var status = await flow.ProveAsync(
            KindOf(request.Username),
            request.Username,
            request.Password,
            AddressOf(context),
            context.CancellationToken);

        if (AuthResultCodes.Of(status) is { } refusal)
            throw Answers.Refuse(refusal);

        var (account, state) = flow.Proven;
        var deviceID = (request as SignInRequest)?.DeviceID;

        // Before every answer, so no later step starts for an account the host refuses.
        if (!await canSignIn(account))
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (NextStep(account, state, request.CodeChallenge, deviceID) is { } step)
            return new(step);

        var (session, answer) = await StartSessionAsync(account, deviceID, state.SecurityVersion, null, context.CancellationToken);

        return new(answer, account, session);
    }

    /// <inheritdoc/>
    public override async Task<AuthSignInResult<TAccount, TSession>> SignInWithCodeAsync(
        CompleteMfaRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, AuthOperationStep.ExistingMfa);
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        var state = await TakeStepAsync(
            operation,
            account,
            state => AcceptCode(state, request.Code),
            context.CancellationToken);

        if (!await canSignIn(account))
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        // Asked for since the password was checked: the next sign-in starts with it.
        if (OwesPassword(account, operation.Provider))
            return new(new() { Challenge = OwedPasswordStep() });

        var (session, answer) = await StartSessionAsync(
            account,
            operation.DeviceID,
            state.SecurityVersion,
            operation.Provider,
            context.CancellationToken);

        return new(answer, account, session);
    }

    /// <inheritdoc/>
    public override async Task<TAccount> CancelAsync(CancelOperationRequest request, AuthEndpointContext context)
    {
        var operation = ReadOperation(context, request, Enum.GetValues<AuthOperationStep>());
        var (account, _) = await OperationAccountAsync(operation, context.CancellationToken);

        return account;
    }

    // An email has an @. A phone has digits and the signs numbers are written with. Anything else is a username, which a
    // host gives its accounts through AuthIdentifiers.
    private static AuthIdentifierKind KindOf(string identifier)
    {
        if (identifier.Contains('@'))
            return AuthIdentifierKind.Email;

        return identifier.Any(char.IsDigit) && identifier.All(x => char.IsDigit(x) || char.IsWhiteSpace(x) || "+-().".Contains(x))
            ? AuthIdentifierKind.Phone
            : AuthIdentifierKind.Username;
    }
}
