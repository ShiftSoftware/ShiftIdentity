using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Security.Cryptography;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>What <see cref="AuthAuthenticatorFlow"/> did with a code.</summary>
public enum AuthAuthenticatorStatus
{
    /// <summary>The code is right and used up now, and what it was for is done.</summary>
    Accepted = 1,

    /// <summary>The account has no authenticator; another device may have turned it off already.</summary>
    NotEnrolled = 2,

    /// <summary>The account has used its attempts, so the code was not checked.</summary>
    TooManyAttempts = 3,

    /// <summary>The code is wrong, or was used before; it was counted.</summary>
    WrongCode = 4,
}

/// <summary>
/// The codes of an account's authenticator, for every kind of host: one taken at a sign-in or another step, one that turns the
/// authenticator off, and the first one of a new authenticator, which makes it the account's. ShiftIdentity's own sign-in and the ready-made endpoints both run it. Whether an account has one is on
/// its state (<see cref="IAuthenticatorState.ProtectedTotpSecret"/>).
/// </summary>
/// <remarks>
/// The host calls it on the locked state, in its own transaction, and saves the state whatever the answer is: a wrong code
/// is counted on it. A host with more to do derives from it and overrides a step. The order of the steps stays.
/// </remarks>
public class AuthAuthenticatorFlow
{
    private readonly AuthAuthenticator authenticator;
    private readonly AuthProofBudget budget;

    public AuthAuthenticatorFlow(AuthAuthenticator authenticator, AuthProofBudget budget)
    {
        ArgumentNullException.ThrowIfNull(authenticator);
        ArgumentNullException.ThrowIfNull(budget);

        this.authenticator = authenticator;
        this.budget = budget;
    }

    /// <summary>
    /// What proves who asks for a new authenticator: a code of the one it replaces, or the current password for a first one
    /// (<see cref="AuthPasswordChangeFlow.AcceptPassword"/>). Null when the account has one and did not ask to replace it, or
    /// has none to replace. An access token alone, which a thief may hold, changes no authenticator.
    /// </summary>
    /// <param name="state">The account's state.</param>
    /// <param name="replace">Whether another authenticator is asked for in place of the account's.</param>
    public static AuthOperationStep? FirstStep(IAuthenticatorState state, bool replace)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (replace != (state.ProtectedTotpSecret is not null))
            return null;

        return replace ? AuthOperationStep.ExistingMfa : AuthOperationStep.Password;
    }

    /// <summary>Takes a code. A right one works once; a wrong one is counted.</summary>
    /// <param name="state">The account's state, locked.</param>
    /// <param name="code">The code the person typed.</param>
    /// <param name="policy">How the host's codes are made.</param>
    /// <param name="completes">
    /// Whether the code completes what the account asked for, which clears the count of wrong proofs; false while a further
    /// step is owed.
    /// </param>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The account's secret cannot be opened.</exception>
    public AuthAuthenticatorStatus AcceptCode(IAuthenticatorState state, string? code, AuthTotpPolicy policy, bool completes)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(policy);

        if (state.ProtectedTotpSecret is null)
            return AuthAuthenticatorStatus.NotEnrolled;

        if (HasUsedAttempts(state))
            return AuthAuthenticatorStatus.TooManyAttempts;

        if (!authenticator.Accept(state, code, policy))
        {
            budget.Fail(state);

            OnWrongCode(state);

            return AuthAuthenticatorStatus.WrongCode;
        }

        if (completes)
            ClearAttempts(state);

        return AuthAuthenticatorStatus.Accepted;
    }

    /// <summary>
    /// Removes the authenticator for a right code and raises the security version, which signs the account out everywhere.
    /// The host then gives the device that asked a new session.
    /// </summary>
    /// <param name="state">The account's state, locked.</param>
    /// <param name="code">The code the person typed.</param>
    /// <param name="policy">How the host's codes are made.</param>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The account's secret cannot be opened.</exception>
    public AuthAuthenticatorStatus TurnOff(IAuthenticatorState state, string? code, AuthTotpPolicy policy)
    {
        var status = AcceptCode(state, code, policy, completes: true);

        if (status != AuthAuthenticatorStatus.Accepted)
            return status;

        Remove(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return status;
    }

    /// <summary>
    /// Takes the first code of a new authenticator, which makes it the account's in place of the one it had. The security
    /// version goes up, which signs the account out everywhere, and the host then gives the device that asked a new session.
    /// </summary>
    /// <param name="state">The account's state, locked.</param>
    /// <param name="protectedSecret">The new secret as <see cref="AuthAuthenticator.Prepare"/> protected it.</param>
    /// <param name="pendingPurpose">The purpose it was protected for.</param>
    /// <param name="code">The code the person typed.</param>
    /// <param name="policy">How the host's codes are made.</param>
    /// <param name="withNewPassword">
    /// Whether the host sets a new password in the same change (<see cref="AuthPasswordChangeFlow"/>). The password raises the
    /// version then, so that one change raises it once.
    /// </param>
    /// <exception cref="CryptographicException">The secret is missing, or was not protected for that purpose.</exception>
    public AuthAuthenticatorStatus Activate(IAuthenticatorState state, byte[]? protectedSecret, string pendingPurpose, string? code,
        AuthTotpPolicy policy, bool withNewPassword = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(pendingPurpose);
        ArgumentNullException.ThrowIfNull(policy);

        if (HasUsedAttempts(state))
            return AuthAuthenticatorStatus.TooManyAttempts;

        var secret = authenticator.ReadPending(protectedSecret, pendingPurpose);

        try
        {
            if (!authenticator.VerifyPending(secret, code, policy, out var step))
            {
                budget.Fail(state);

                OnWrongFirstCode(state);

                return AuthAuthenticatorStatus.WrongCode;
            }

            authenticator.Activate(state, secret, step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        ClearAttempts(state);

        if (!withNewPassword)
            state.SecurityVersion = checked(state.SecurityVersion + 1);

        return AuthAuthenticatorStatus.Accepted;
    }

    /// <summary>Whether the account has no attempt left, so its code is refused unchecked.</summary>
    protected virtual bool HasUsedAttempts(IAuthenticatorState state) => budget.IsExhausted(state);

    /// <summary>The host's own record of a wrong code, which is counted already.</summary>
    protected virtual void OnWrongCode(IAuthenticatorState state)
    {
    }

    /// <summary>The host's own record of a wrong first code of a new authenticator, which is counted already.</summary>
    protected virtual void OnWrongFirstCode(IAuthenticatorState state)
    {
    }

    /// <summary>Clears the count of wrong proofs after a code that completes. A host that clears it with the new session does nothing here.</summary>
    protected virtual void ClearAttempts(IAuthenticatorState state) => budget.Clear(state);

    /// <summary>Removes the authenticator, and whatever else the host keeps with it.</summary>
    protected virtual void Remove(IAuthenticatorState state) => AuthAuthenticator.Remove(state);
}
