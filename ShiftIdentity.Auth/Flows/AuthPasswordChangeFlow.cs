using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>
/// A change of an account's password, for every kind of host: the current password is taken, the steps come in one order, and
/// the new password is set. ShiftIdentity's own password change and the ready-made endpoints both run it. Adding a first
/// authenticator takes the current password with it too.
/// </summary>
/// <remarks>
/// Where the change stands between two requests is the host's to keep, in its database or in a handle the client holds. The
/// slow hash runs before the host's lock (<see cref="AuthPasswordSignIn.Check"/>, <see cref="AuthPasswords.Prepare"/>). The
/// rest is called on the locked account and state, in the host's own transaction, and the host saves both whatever the answer
/// is. A host with more to do derives from it and overrides a step.
/// </remarks>
public class AuthPasswordChangeFlow
{
    private readonly AuthPasswordSignIn signIn;
    private readonly AuthPasswords passwords;
    private readonly AuthProofBudget budget;

    public AuthPasswordChangeFlow(AuthPasswordSignIn signIn, AuthPasswords passwords, AuthProofBudget budget)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(passwords);
        ArgumentNullException.ThrowIfNull(budget);

        this.signIn = signIn;
        this.passwords = passwords;
        this.budget = budget;
    }

    /// <summary>
    /// The step a password change waits for next, or null when the new password is set now. A code of the account's
    /// authenticator comes as soon as it is owed. A new authenticator comes last, and the new password is set with its first
    /// code.
    /// </summary>
    /// <param name="owesCode">Whether the account still gives a code of its authenticator.</param>
    /// <param name="owesNewAuthenticator">Whether the account must add an authenticator, as the host asks everyone to have one.</param>
    /// <param name="hasNewPassword">Whether the new password was given and passed the rules.</param>
    public static AuthOperationStep? NextStep(bool owesCode, bool owesNewAuthenticator, bool hasNewPassword)
    {
        if (owesCode)
            return AuthOperationStep.ExistingMfa;

        if (!hasNewPassword)
            return AuthOperationStep.PasswordChange;

        return owesNewAuthenticator ? AuthOperationStep.NewMfa : null;
    }

    /// <summary>Takes the current password. A right one replaces a hash of an older form; a wrong one is counted.</summary>
    /// <param name="check">The check made outside the lock.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    public AuthPasswordAdmission AcceptPassword(AuthPasswordCheck check, IPasswordAuthAccount account, IAuthSecurityState state)
    {
        var admission = signIn.Admit(check, account, state, IsLocked(account));

        if (admission == AuthPasswordAdmission.WrongPassword)
            OnWrongPassword(account);

        if (admission == AuthPasswordAdmission.Proven)
            Upgrade(check, account);

        return admission;
    }

    /// <summary>
    /// Sets the new password and raises the security version, which signs the account out everywhere. The host then gives the
    /// device that asked a new session. False, and nothing changed, when the account's password or security version changed
    /// since it was read.
    /// </summary>
    /// <param name="prepared">The password <see cref="AuthPasswords.Prepare"/> accepted.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    public bool Set(AuthNewPassword prepared, IPasswordAuthAccount account, IAuthSecurityState state)
    {
        if (!passwords.Set(prepared, account, state))
            return false;

        ClearAttempts(state);

        return true;
    }

    /// <summary>
    /// Sets a new password the host kept while a further step was owed (<see cref="AuthNewPassword.Password"/>). The host has
    /// checked that the account did not change since.
    /// </summary>
    /// <param name="password">The hash and salt to set.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    public void Set(AuthHashedPassword password, IPasswordAuthAccount account, IAuthSecurityState state)
    {
        passwords.Set(password, account, state);

        ClearAttempts(state);
    }

    /// <summary>A lock of the host's own on the account, besides the count of wrong proofs.</summary>
    protected virtual bool IsLocked(IPasswordAuthAccount account) => false;

    /// <summary>The host's own record of a wrong password, which is counted already.</summary>
    protected virtual void OnWrongPassword(IPasswordAuthAccount account)
    {
    }

    /// <summary>Replaces a hash of an older form after a right password.</summary>
    protected virtual void Upgrade(AuthPasswordCheck check, IPasswordAuthAccount account) => signIn.Upgrade(check, account);

    /// <summary>Clears the count of wrong proofs with the new password. A host that clears it with the new session does nothing here.</summary>
    protected virtual void ClearAttempts(IAuthSecurityState state) => budget.Clear(state);
}
