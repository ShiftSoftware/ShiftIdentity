using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// The shared device sign-in on the package's own table and accounts. One is made for each request.
/// </summary>
/// <param name="services">The account endpoints' services.</param>
/// <param name="settings">The host's devices.</param>
/// <param name="rows">The table.</param>
/// <param name="throttle">The attempt counts.</param>
/// <param name="canSignIn">The endpoint's own rule for the account of a poll.</param>
internal sealed class AccountDeviceSignInFlow<TAccount, TSession>(
    AccountServices<TAccount, TSession> services,
    DeviceSignInServices settings,
    AuthDeviceSignIns rows,
    AuthThrottle throttle,
    Func<TAccount, Task<bool>>? canSignIn = null)
    : AuthDeviceSignInFlow<AuthDeviceSignIn>(settings.Options, settings.Key)
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private AuthDeviceSignIn? locked;
    private TAccount? account;
    private AuthSecurityState? state;

    /// <summary>The account of a poll that was right, and its state then: the session is issued for them.</summary>
    public (TAccount Account, AuthSecurityState State) Collected => (account!, state!);

    /// <summary>
    /// The device ID of the session: which client it is, and an ending of its own. A second device of the same client would
    /// otherwise sign the first one out.
    /// </summary>
    public string DeviceID => $"{locked!.ClientID}-{locked.ID.ToString("N")[^8..]}";

    /// <summary>Why the account of a poll may not have its session.</summary>
    public AuthResultCode? Refusal { get; private set; }

    protected override DateTimeOffset Now => services.Operations.Now;

    /// <summary>Saves what the flow changed on the row it locked, with the account's state, and commits.</summary>
    public async Task CommitAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, AuthSecurityState state,
        CancellationToken cancellationToken)
    {
        if (locked is not null)
            rows.Changed(locked);

        await services.CommitAsync(transaction, state, cancellationToken);
    }

    protected override Task<bool> AddAsync(AuthDeviceSignIn row, CancellationToken cancellationToken) => rows.AddAsync(row, cancellationToken);

    protected override Task<AuthDeviceSignIn?> ReadAsync(Guid id, CancellationToken cancellationToken) => rows.ReadAsync(id, cancellationToken);

    protected override Task<AuthDeviceSignIn?> FindAsync(byte[] userCodeDigest, CancellationToken cancellationToken) =>
        rows.FindAsync(userCodeDigest, cancellationToken);

    protected override async Task<AuthDeviceSignIn?> LockAsync(Guid id, CancellationToken cancellationToken) =>
        locked = await rows.LockAsync(id, cancellationToken);

    protected override async Task<TResult> ChangeAsync<TResult>(Guid id, Func<AuthDeviceSignIn?, TResult> change, CancellationToken cancellationToken)
    {
        try
        {
            return await rows.ChangeAsync(id, change, cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw services.Answers.Refuse(AuthResultCode.Conflict);
        }
    }

    protected override Task<bool> CountAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken) =>
        throttle.ConsumeAsync(key, limit, window, cancellationToken);

    protected override Task<bool> IsUsedUpAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken) =>
        throttle.ExhaustedAsync(key, limit, window, cancellationToken);

    protected override async Task<AuthDeviceSignInStatus> AdmitAsync(long accountID, Func<Task<AuthDeviceSignInStatus>> collect,
        CancellationToken cancellationToken)
    {
        account = await services.Store.FindAsync(accountID, cancellationToken);

        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        state = account is null
            ? null
            : await services.LockAsync(account, cancellationToken);

        if (state is null)
        {
            Refusal = AuthResultCode.SignInNotAllowed;

            return AuthDeviceSignInStatus.Refused;
        }

        var status = await collect();

        await CommitAsync(transaction, state, cancellationToken);

        return status;
    }

    protected override async Task<bool> CanIssueAsync(AuthDeviceSignIn row, CancellationToken cancellationToken)
    {
        Refusal = await RefusalForAsync(row);

        return Refusal is null;
    }

    // The sessions are saved in a transaction of their own: the endpoint starts this one when the code is used up.
    protected override Task IssueAsync(AuthDeviceSignIn row, CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<AuthResultCode?> RefusalForAsync(AuthDeviceSignIn row)
    {
        if (!account!.CanSignIn)
            return AuthResultCode.SignInNotAllowed;

        // A new password, another authenticator, signed out everywhere: whoever approved it did so for the account as it was.
        if (state!.SecurityVersion != row.SecurityVersion || state.FactorGeneration != row.FactorGeneration)
            return AuthResultCode.StepOutdated;

        if (!services.AllowsDevice(account))
            return AuthResultCode.DeviceSignInNotAllowed;

        if (canSignIn is not null && !await canSignIn(account))
            return AuthResultCode.SignInNotAllowed;

        // The device cannot take a step, and a session that owes one gets no tokens.
        return services.OwesPassword(account) ? AuthResultCode.StepOutdated : null;
    }
}
