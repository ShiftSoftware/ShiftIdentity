using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>What <see cref="AuthPasswordLoginFlow{TAccount}.ProveAsync"/> decided.</summary>
public enum AuthPasswordLoginStatus
{
    /// <summary>The password is right. The host asks for the next step, or starts the session.</summary>
    Proven = 1,

    /// <summary>The identifier or the caller's address has used its attempts for the window.</summary>
    Throttled = 2,

    /// <summary>No account signs in with this identifier. The host answers as it does a wrong password.</summary>
    NoAccount = 3,

    /// <summary>The password is wrong; it was counted against the account.</summary>
    WrongPassword = 4,

    /// <summary>The account may not sign in. Nothing was counted.</summary>
    CannotSignIn = 5,

    /// <summary>The account has used its attempts, or the host holds it locked. Nothing was counted.</summary>
    TooManyAttempts = 6,

    /// <summary>The account's password changed while it was checked. Nothing was counted.</summary>
    Stale = 7,

    /// <summary>A rule of the host's own refused; the host knows which.</summary>
    Refused = 8,
}

/// <summary>
/// The first half of a sign-in with a password, for every kind of host: the account is found, the password checked, and the
/// sign-in decided on the locked account. ShiftIdentity's own sign-in and the ready-made endpoints both run it.
/// </summary>
/// <remarks>
/// The slow hash runs before the host's lock, and the password is compared with the account again under it. The host derives
/// from it for its account, its transaction and its own rules, one for each request. The order of the steps stays.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity, an <see cref="IPasswordAuthAccount"/>.</typeparam>
public abstract class AuthPasswordLoginFlow<TAccount>
    where TAccount : class, IAuthAccount
{
    private readonly AuthPasswordSignIn signIn;
    private readonly AuthProofBudget budget;

    protected AuthPasswordLoginFlow(AuthPasswordSignIn signIn, AuthProofBudget budget)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(budget);

        this.signIn = signIn;
        this.budget = budget;
    }

    /// <summary>Checks a password for the account an identifier belongs to.</summary>
    /// <param name="kind">What the identifier is.</param>
    /// <param name="identifier">The identifier as the person typed it.</param>
    /// <param name="password">The password.</param>
    /// <param name="address">The caller's address, for the per-address limit; null when the host has none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthPasswordLoginStatus> ProveAsync(AuthIdentifierKind kind, string identifier, string password, string? address,
        CancellationToken cancellationToken)
    {
        var start = await signIn.FindAsync(kind, identifier, address, cancellationToken);

        if (start.Status == AuthPasswordSignInStatus.Throttled)
            return AuthPasswordLoginStatus.Throttled;

        var account = start.AccountID is { } accountID
            ? await ReadAsync(accountID, cancellationToken)
            : null;

        if (account is null)
        {
            OnNoAccount(password);

            return AuthPasswordLoginStatus.NoAccount;
        }

        var check = signIn.Check((IPasswordAuthAccount)account, password);

        return await AdmitAsync(account, (locked, state) => Decide(check, locked, state), cancellationToken);
    }

    /// <summary>The account as it is now, not locked; null when it is gone.</summary>
    protected abstract Task<TAccount?> ReadAsync(long accountID, CancellationToken cancellationToken);

    /// <summary>
    /// Does the hashing work of a wrong password when no account was found, so the time of the answer does not say that the
    /// identifier is unknown.
    /// </summary>
    protected virtual void OnNoAccount(string password) => AuthPasswordSignIn.CheckNoAccount(password);

    /// <summary>
    /// Locks the account and its security state in the host's transaction, calls <paramref name="decide"/> with them, and
    /// saves both whatever it answers: a wrong password is counted on the state.
    /// </summary>
    /// <param name="account">The account as it was read, before the lock.</param>
    /// <param name="decide">Decides the sign-in on the locked account and state.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    protected abstract Task<AuthPasswordLoginStatus> AdmitAsync(TAccount account,
        Func<TAccount, IAuthSecurityState, AuthPasswordLoginStatus> decide, CancellationToken cancellationToken);

    /// <summary>A lock of the host's own on the account, besides the count of wrong proofs.</summary>
    protected virtual bool IsLocked(TAccount account) => false;

    /// <summary>The host's own record of a wrong password, which is counted already.</summary>
    protected virtual void OnWrongPassword(TAccount account)
    {
    }

    /// <summary>
    /// The host's own rule for an account whose password was right, before anything is changed on it. False answers
    /// <see cref="AuthPasswordLoginStatus.Refused"/>.
    /// </summary>
    protected virtual bool MayGoOn(TAccount account) => true;

    /// <summary>The host's own record of a right password, also when a further step is owed.</summary>
    protected virtual void OnProven(TAccount account)
    {
    }

    /// <summary>
    /// Whether the account owes no further step, such as a code. Only then is the count of wrong proofs cleared: cleared by the
    /// password alone, whoever knows it could try codes without end.
    /// </summary>
    protected abstract bool IsComplete(TAccount account, IAuthSecurityState state);

    private AuthPasswordLoginStatus Decide(AuthPasswordCheck check, TAccount account, IAuthSecurityState state)
    {
        var withPassword = (IPasswordAuthAccount)account;

        switch (signIn.Admit(check, withPassword, state, IsLocked(account)))
        {
            case AuthPasswordAdmission.Proven:
                break;

            case AuthPasswordAdmission.WrongPassword:
                OnWrongPassword(account);

                return AuthPasswordLoginStatus.WrongPassword;

            case AuthPasswordAdmission.CannotSignIn:
                return AuthPasswordLoginStatus.CannotSignIn;

            case AuthPasswordAdmission.Exhausted:
                return AuthPasswordLoginStatus.TooManyAttempts;

            default:
                return AuthPasswordLoginStatus.Stale;
        }

        if (!MayGoOn(account))
            return AuthPasswordLoginStatus.Refused;

        OnProven(account);

        signIn.Upgrade(check, withPassword);

        if (IsComplete(account, state))
            budget.Clear(state);

        return AuthPasswordLoginStatus.Proven;
    }
}
