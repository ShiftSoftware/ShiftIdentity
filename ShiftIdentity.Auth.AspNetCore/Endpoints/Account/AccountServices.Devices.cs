using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// Device sign-in, for the package's own accounts.
internal sealed partial class AccountServices<TAccount, TSession>
{
    /// <summary>Whether the host lets the account be signed in on a device.</summary>
    public bool AllowsDevice(TAccount account) => Options.DeviceSignIn.Allows?.Invoke(account) != false;

    /// <inheritdoc/>
    public override async Task<DeviceAuthorizationStartedAnswer> StartDeviceAsync(StartDeviceAuthorizationRequest request, AuthEndpointContext context)
    {
        var flow = DeviceSignIn();
        var start = await flow.StartAsync(request.ClientId, CallerOf(context), context.CancellationToken);

        if (AuthResultCodes.Of(start.Status) is { } refusal)
            throw Answers.Refuse(refusal);

        return DeviceAnswers.Of(start, flow.Options!);
    }

    /// <inheritdoc/>
    public override async Task<AuthSignInResult<TAccount, TSession>> PollDeviceAsync(
        DeviceTokenRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context)
    {
        try
        {
            var flow = DeviceSignIn(canSignIn);
            var status = await flow.PollAsync(request.DeviceCode, CallerOf(context), context.CancellationToken);

            if (status == AuthDeviceSignInStatus.Refused)
                throw Answers.Refuse(flow.Refusal!.Value);

            if (AuthResultCodes.OfPoll(status) is { } refusal)
                throw Answers.Refuse(refusal);

            var (account, state) = flow.Collected;
            var (session, answer) = await StartSessionAsync(account, flow.DeviceID, state.SecurityVersion, null, context.CancellationToken);

            return new(answer, account, session);
        }
        catch (ShiftEntityException e) when (AuthFailure.IsFor(e, AuthResultCode.Conflict))
        {
            // Another change came first, a second poll or the approval. The device keeps its code and polls again.
            throw Answers.Refuse(AuthResultCode.Unavailable);
        }
    }

    /// <inheritdoc/>
    public override async Task<DeviceAuthorizationAnswer> LookUpDeviceAsync(string userCode, AuthEndpointContext context)
    {
        return AnswerOf(await DeviceSignIn().LookUpAsync(userCode, CallerOf(context), context.CancellationToken));
    }

    /// <inheritdoc/>
    public override async Task<DeviceAuthorizationAnswer> DenyDeviceAsync(DeviceUserCodeRequest request, AuthEndpointContext context)
    {
        return AnswerOf(await DeviceSignIn().DenyAsync(request.UserCode, CallerOf(context), context.CancellationToken));
    }

    /// <inheritdoc/>
    public override async Task<AuthDeviceApprovalResult<TAccount>> ApproveDeviceAsync(
        ApproveDeviceRequest request,
        Func<TAccount, Task<bool>> canApprove,
        AuthEndpointContext context)
    {
        var flow = DeviceSignIn();
        var found = await FindDeviceAsync(flow, request, context);
        var password = new AccountPasswordLoginFlow<TAccount, TSession>(this);

        var status = await password.ProveAsync(
            KindOf(request.Username),
            request.Username,
            request.Password,
            AddressOf(context),
            context.CancellationToken);

        if (AuthResultCodes.Of(status) is { } refusal)
            throw Answers.Refuse(refusal);

        var (account, proven) = password.Proven;
        var (version, generation) = (proven.SecurityVersion, proven.FactorGeneration);

        return await ApproveAsync(
            flow,
            found,
            account,
            state => Task.FromResult(state.SecurityVersion == version && state.FactorGeneration == generation),
            Operations.Now,
            codeProven: false,
            canApprove,
            context.CancellationToken);
    }

    /// <inheritdoc/>
    public override async Task<AuthDeviceApprovalResult<TAccount>> ApproveDeviceAsync(
        AuthCaller<TAccount> caller,
        DeviceUserCodeRequest request,
        Func<TAccount, Task<bool>> canApprove,
        AuthEndpointContext context)
    {
        var flow = DeviceSignIn();
        var found = await FindDeviceAsync(flow, request, context);
        var (accountID, sessionID) = (caller.Device.AccountID, caller.Device.SessionID!.Value);

        var session = await Sessions.FindAsync(accountID, sessionID, context.CancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.SessionEnded);

        // The phone's own sign-in gave the authenticator's code. It is asked again under the lock whether it is still signed in.
        return await ApproveAsync(
            flow,
            found,
            caller.Account,
            _ => Sessions.IsLiveAsync(accountID, sessionID, context.CancellationToken),
            session.SignedInAt,
            codeProven: true,
            canApprove,
            context.CancellationToken);
    }

    // Under the account's lock: the proof still holds, the account may, and it owes nothing, as the device cannot take a step.
    private async Task<AuthDeviceApprovalResult<TAccount>> ApproveAsync(
        AccountDeviceSignInFlow<TAccount, TSession> flow,
        AuthDeviceSignInLookup<AuthDeviceSignIn> found,
        TAccount account,
        Func<AuthSecurityState, Task<bool>> stillProven,
        DateTimeOffset authenticatedAt,
        bool codeProven,
        Func<TAccount, Task<bool>> canApprove,
        CancellationToken cancellationToken)
    {
        await using var transaction = await Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await LockAsync(account, cancellationToken);

        if (state is null || !account.CanSignIn)
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (!await stillProven(state))
            throw Answers.Refuse(AuthResultCode.Conflict);

        if (!AllowsDevice(account))
            throw Answers.Refuse(AuthResultCode.DeviceSignInNotAllowed);

        if (!await canApprove(account))
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (OwesPassword(account))
            return new(new SignInAnswer { Challenge = OwedStep(AuthOperationStep.PasswordChange) });

        if (!codeProven && OwesCode(state))
            return new(new SignInAnswer { Challenge = OwedStep(AuthOperationStep.ExistingMfa) });

        var approval = new AuthDeviceApproval(account.ID, state.SecurityVersion, state.FactorGeneration, authenticatedAt);
        var approved = await flow.ApproveAsync(found, approval, Operations.Now, cancellationToken);

        // Also when it was not approved: a code whose time passed ends here.
        await flow.CommitAsync(transaction, state, cancellationToken);

        if (AuthResultCodes.Of(approved.Status) is { } refusal)
            throw Answers.Refuse(refusal);

        var user = await UserOfAsync(account, cancellationToken);

        return new(DeviceAnswers.Of(approved, user.FullName.Length > 0 ? user.FullName : user.Username), account);
    }

    private async Task<AuthDeviceSignInLookup<AuthDeviceSignIn>> FindDeviceAsync(
        AccountDeviceSignInFlow<TAccount, TSession> flow,
        DeviceUserCodeRequest request,
        AuthEndpointContext context)
    {
        var found = await flow.FindAsync(request.UserCode, CallerOf(context), context.CancellationToken);

        if (AuthResultCodes.Of(found.Status) is { } refusal)
            throw Answers.Refuse(refusal);

        return found;
    }

    private DeviceAuthorizationAnswer AnswerOf(AuthDeviceSignInLookup<AuthDeviceSignIn> found)
    {
        if (AuthResultCodes.Of(found.Status) is { } refusal)
            throw Answers.Refuse(refusal);

        return DeviceAnswers.Of(found);
    }

    private AccountDeviceSignInFlow<TAccount, TSession> DeviceSignIn(Func<TAccount, Task<bool>>? canSignIn = null)
    {
        return new(
            this,
            provider.GetRequiredService<DeviceSignInServices>(),
            provider.GetRequiredService<AuthDeviceSignIns>(),
            throttle,
            canSignIn);
    }

    // A caller without an address shares one count with the others that have none.
    private static string CallerOf(AuthEndpointContext context) => AddressOf(context) ?? "unknown";
}
