using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>The shared password sign-in on the package's own account store and security state. One is made for each request.</summary>
internal sealed class AccountPasswordLoginFlow<TAccount, TSession>(AccountServices<TAccount, TSession> services)
    : AuthPasswordLoginFlow<TAccount>(services.PasswordSignIn, services.Budget)
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private TAccount? account;
    private AuthSecurityState? state;

    /// <summary>The account whose password was right, and its state then.</summary>
    public (TAccount Account, AuthSecurityState State) Proven => (account!, state!);

    protected override async Task<TAccount?> ReadAsync(long accountID, CancellationToken cancellationToken)
    {
        return account = await services.Store.FindAsync(accountID, cancellationToken);
    }

    // The count of a wrong password is saved before the endpoint refuses it.
    protected override async Task<AuthPasswordLoginStatus> AdmitAsync(TAccount account,
        Func<TAccount, IAuthSecurityState, AuthPasswordLoginStatus> decide, CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        state = await services.LockAsync(account, cancellationToken)
            ?? throw services.Answers.Refuse(AuthResultCode.InvalidCredentials);

        var status = decide(account, state);

        await services.CommitAsync(transaction, state, cancellationToken);

        return status;
    }

    protected override bool IsComplete(TAccount account, IAuthSecurityState state) =>
        services.IsComplete(account, (AuthSecurityState)state);
}
