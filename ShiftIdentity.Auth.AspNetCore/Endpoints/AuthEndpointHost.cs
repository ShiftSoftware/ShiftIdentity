using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// What a ready-made endpoint asks of the host it runs on: who calls, what the host adds to an answer, and how it says a
/// refusal. The accounts of <c>AddShiftAuthEndpoints</c> have one, and ShiftIdentity has its own, so both run the same
/// endpoint classes. The steps of the sign-in logic are in the flows. One for each request.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
internal abstract class AuthEndpointHost<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <summary>
    /// The signed-in caller of the request, or a refusal. A host whose flows check the account in their own transaction reads
    /// only the access token here.
    /// </summary>
    public abstract Task<AuthCaller<TAccount>> SignedInAsync(AuthEndpointContext context);

    /// <summary>The sessions of the caller's devices, the most recently used first.</summary>
    public abstract Task<IReadOnlyList<TSession>> DevicesAsync(AuthCaller<TAccount> caller, CancellationToken cancellationToken);

    /// <summary>Fills what the host knows of a device and the package does not, such as its app and browser.</summary>
    public virtual void Describe(TSession session, SessionView view)
    {
    }

    /// <summary>What the session methods get for a refresh token.</summary>
    /// <param name="refreshToken">The token.</param>
    /// <param name="found">Gets the account, as the check of the session read it.</param>
    public abstract AuthSessionHooks<TSession, TAccount> HooksFor(string refreshToken, Action<TAccount>? found = null);

    /// <summary>The answer that gives a device its new tokens.</summary>
    /// <param name="account">The account; null from a host whose flow kept what it issued.</param>
    /// <param name="tokens">The tokens; null as the account.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public abstract Task<SignInAnswer> SessionAnswerAsync(TAccount? account, AuthTokens? tokens, CancellationToken cancellationToken);

    /// <summary>The answer of a session that goes on but gets no tokens now, as its account owes a step first.</summary>
    public abstract SignInAnswer HeldAnswer();

    /// <summary>
    /// Signs in with a password: the shared <see cref="AuthPasswordLoginFlow{TAccount}"/>, then the step the account owes next
    /// or its session. A refusal is thrown after what it counted was saved.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canSignIn">The endpoint's own rule for an account whose password was right, asked before any step or session.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthSignInResult<TAccount, TSession>> SignInAsync(
        PasswordLoginRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context);

    /// <summary>
    /// Finishes a sign-in with a code: the step the request continues, the shared <see cref="AuthAuthenticatorFlow"/> for the
    /// code, then what the account owes since or its session. A refusal is thrown after what it counted was saved.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canSignIn">The endpoint's own rule for an account whose code was right, asked before the session.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthSignInResult<TAccount, TSession>> SignInWithCodeAsync(
        CompleteMfaRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context);

    /// <summary>
    /// Gives up the step the request continues, and answers its account. A host that stores its steps ends it; with a handle
    /// that holds the step itself, there is nothing to end.
    /// </summary>
    public abstract Task<TAccount> CancelAsync(CancelOperationRequest request, AuthEndpointContext context);

    /// <summary>
    /// The step the caller owes before anything of its authenticator changes, or null. A host whose flows check the account in
    /// their own transaction answers it there.
    /// </summary>
    public virtual AuthChallengeStep? OwedStep(AuthCaller<TAccount> caller) => null;

    /// <summary>Whether the caller has an authenticator, and what the host asks of it.</summary>
    public abstract Task<MfaStatusAnswer> MfaStatusAsync(AuthCaller<TAccount> caller, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <see cref="AuthAuthenticatorFlow.TurnOff"/> on the caller's locked state, saves it, and answers the new session of
    /// the device that asks. A refusal is thrown after what it counted was saved.
    /// </summary>
    public abstract Task<MfaChangeAnswer> TurnOffMfaAsync(AuthCaller<TAccount> caller, string code, CancellationToken cancellationToken);

    /// <summary>Starts a password change of the caller. The next step is its current password.</summary>
    public abstract Task<PasswordChangeAnswer> StartPasswordChangeAsync(
        AuthCaller<TAccount> caller,
        StartPasswordChangeRequest request,
        AuthEndpointContext context);

    /// <summary>
    /// Takes the current password in a password change, with <see cref="AuthPasswordChangeFlow.AcceptPassword"/>, and answers the
    /// step that comes next.
    /// </summary>
    public abstract Task<PasswordChangeAnswer> ProvePasswordAsync(PasswordChangeProofRequest request, AuthEndpointContext context);

    /// <summary>
    /// Takes the new password. It is saved, with <c>Set</c> of <see cref="AuthPasswordChangeFlow"/>, unless the account owes a step
    /// first; the host keeps it until then.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canSignIn">The endpoint's own rule for the account of a sign-in that owed the new password.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthPasswordChangeResult<TAccount, TSession>> CompletePasswordChangeAsync(
        CompletePasswordChangeRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context);

    /// <summary>
    /// Takes a code in a password change, with <see cref="AuthAuthenticatorFlow.AcceptCode"/>. The new password is saved with it
    /// when it was given before.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canSignIn">The endpoint's own rule for the account of a sign-in that owed the new password.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthPasswordChangeResult<TAccount, TSession>> TakePasswordChangeCodeAsync(
        CompleteMfaRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context);

    /// <summary>
    /// Starts adding an authenticator to the caller, or replacing the one it has. <see cref="AuthAuthenticatorFlow.FirstStep"/>
    /// says what proves who asks.
    /// </summary>
    public abstract Task<MfaChangeAnswer> StartMfaAsync(AuthCaller<TAccount> caller, StartMfaRequest request, AuthEndpointContext context);

    /// <summary>Takes the password in adding a first authenticator, and answers the new secret.</summary>
    /// <param name="request">The request.</param>
    /// <param name="nameOf">The endpoint's name of the account in the authenticator app. ShiftIdentity's is always the username.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<MfaChangeAnswer> ProveMfaPasswordAsync(
        PasswordChangeProofRequest request,
        Func<TAccount, string> nameOf,
        AuthEndpointContext context);

    /// <summary>Takes a code of the authenticator that is replaced, and answers the new secret.</summary>
    /// <param name="request">The request.</param>
    /// <param name="nameOf">The endpoint's name of the account in the authenticator app. ShiftIdentity's is always the username.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<MfaChangeAnswer> ProveExistingMfaAsync(
        CompleteMfaRequest request,
        Func<TAccount, string> nameOf,
        AuthEndpointContext context);

    /// <summary>
    /// Makes the new authenticator the account's with its first code, with <see cref="AuthAuthenticatorFlow.Activate"/>, and
    /// answers the new session of this device. In ShiftIdentity it also ends a password change and a recovery.
    /// </summary>
    public abstract Task<(MfaChangeAnswer Answer, TAccount Account)> ConfirmMfaAsync(CompleteMfaRequest request, AuthEndpointContext context);

    /// <summary>Gives a device its codes, with <see cref="AuthDeviceSignInFlow{TRow}.StartAsync"/>.</summary>
    public abstract Task<DeviceAuthorizationStartedAnswer> StartDeviceAsync(StartDeviceAuthorizationRequest request, AuthEndpointContext context);

    /// <summary>
    /// A device's poll, with <see cref="AuthDeviceSignInFlow{TRow}.PollAsync"/>: the session of the account that approved it, or a
    /// refusal, which says what the device does next.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canSignIn">The endpoint's own rule for the account, asked before the session.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthSignInResult<TAccount, TSession>> PollDeviceAsync(
        DeviceTokenRequest request,
        Func<TAccount, Task<bool>> canSignIn,
        AuthEndpointContext context);

    /// <summary>What a phone shows of a code, with <see cref="AuthDeviceSignInFlow{TRow}.LookUpAsync"/>.</summary>
    public abstract Task<DeviceAuthorizationAnswer> LookUpDeviceAsync(string userCode, AuthEndpointContext context);

    /// <summary>Refuses a code, with <see cref="AuthDeviceSignInFlow{TRow}.DenyAsync"/>.</summary>
    public abstract Task<DeviceAuthorizationAnswer> DenyDeviceAsync(DeviceUserCodeRequest request, AuthEndpointContext context);

    /// <summary>
    /// Gives a device the account of a password, checked with the shared <see cref="AuthPasswordLoginFlow{TAccount}"/>, with
    /// <see cref="AuthDeviceSignInFlow{TRow}.ApproveAsync"/>. Nobody is signed in on the phone.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="canApprove">The endpoint's own rule for an account whose password was right.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthDeviceApprovalResult<TAccount>> ApproveDeviceAsync(
        ApproveDeviceRequest request,
        Func<TAccount, Task<bool>> canApprove,
        AuthEndpointContext context);

    /// <summary>
    /// Gives a device the account that is signed in on the phone. ShiftIdentity has no such route: there the account's password is
    /// typed every time.
    /// </summary>
    /// <param name="caller">The signed-in caller.</param>
    /// <param name="request">The request.</param>
    /// <param name="canApprove">The endpoint's own rule for the account.</param>
    /// <param name="context">The endpoint's context.</param>
    public virtual Task<AuthDeviceApprovalResult<TAccount>> ApproveDeviceAsync(
        AuthCaller<TAccount> caller,
        DeviceUserCodeRequest request,
        Func<TAccount, Task<bool>> canApprove,
        AuthEndpointContext context) => throw new NotSupportedException("This host takes the password for every device.");

    /// <summary>
    /// The provider's address for a sign-in by redirect, with the state of <see cref="AuthProviderRedirectFlow{TState}"/> in it.
    /// </summary>
    public abstract string StartProvider(AuthProvider provider, StartProviderSignInRequest request, AuthEndpointContext context);

    /// <summary>
    /// The browser's return from a provider, with <see cref="AuthProviderRedirectFlow{TState}.RedeemAsync"/>, and the page it goes on
    /// to, with a handle or the failure in the fragment. ShiftIdentity finds and links the user here; the package keeps who the
    /// person is in the handle. A return can also prove an administrator to ShiftIdentity, and then goes to a page of its own.
    /// </summary>
    public abstract Task<string> ReturnFromProviderAsync(AuthProvider provider, AuthProviderCallback returned, AuthEndpointContext context);

    /// <summary>Completes a sign-in by redirect: the step the account owes next, or its session.</summary>
    /// <param name="request">The request.</param>
    /// <param name="steps">The endpoint's own steps. ShiftIdentity makes no accounts, so only the rule for one runs there.</param>
    /// <param name="context">The endpoint's context.</param>
    public abstract Task<AuthSignInResult<TAccount, TSession>> CompleteProviderAsync(
        CompleteProviderSignInRequest request,
        AuthProviderSteps<TAccount> steps,
        AuthEndpointContext context);

    /// <summary>A refusal to throw.</summary>
    public abstract Exception Refuse(AuthResultCode code);

    /// <summary>The refusal of a session that ended for <paramref name="reason"/>, to throw.</summary>
    public abstract Task<Exception> RefuseEndedAsync(long accountID, SessionRevokeReason? reason, CancellationToken cancellationToken);
}

/// <summary>What a sign-in came to.</summary>
/// <param name="Answer">The session's tokens, or the step that is still owed.</param>
/// <param name="Account">The account, with <paramref name="Session"/>.</param>
/// <param name="Session">The new session; null when a step is owed. ShiftIdentity gives none, as its admission keeps it.</param>
internal sealed record AuthSignInResult<TAccount, TSession>(SignInAnswer Answer, TAccount? Account = null, TSession? Session = null)
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>What a step of a password change came to.</summary>
/// <param name="Answer">The next step, or the change with the session that goes on.</param>
/// <param name="Changed">The account, once its new password is saved.</param>
/// <param name="SignedIn">
/// The session of a sign-in that owed the new password; null in the change of a signed-in account, and from ShiftIdentity, as
/// its admission keeps it.
/// </param>
internal sealed record AuthPasswordChangeResult<TAccount, TSession>(
    PasswordChangeAnswer Answer,
    TAccount? Changed = null,
    TSession? SignedIn = null)
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>What an approval of a device came to.</summary>
/// <param name="Answer">The device as it is now, or the step the account owes first.</param>
/// <param name="Approved">The account, once the device has it.</param>
internal sealed record AuthDeviceApprovalResult<TAccount>(AuthAnswer Answer, TAccount? Approved = null)
    where TAccount : class, IAuthAccount;

/// <summary>What a provider sent the browser back with.</summary>
/// <param name="Code">Its code, or null.</param>
/// <param name="State">The state the browser carried there.</param>
/// <param name="Error">Its error, or null.</param>
internal sealed record AuthProviderCallback(string? Code, string? State, string? Error);

/// <summary>An endpoint's own steps in a sign-in with a provider.</summary>
/// <param name="Fill">Sets the host's own columns of a new account, before it is saved.</param>
/// <param name="Registered">Runs after a new account was saved.</param>
/// <param name="CanSignIn">The host's own rule for the account.</param>
internal sealed record AuthProviderSteps<TAccount>(
    Func<ProviderIdentity, TAccount, Task> Fill,
    Func<TAccount, Task> Registered,
    Func<TAccount, Task<bool>> CanSignIn)
    where TAccount : class, IAuthAccount;

/// <summary>A signed-in caller: the device that asks, and its account.</summary>
internal sealed class AuthCaller<TAccount>(AuthSignedInDevice device)
    where TAccount : class, IAuthAccount
{
    public AuthSignedInDevice Device { get; } = device;

    /// <summary>The account; set by the check of the caller, or by the flow of a host that reads it under its lock.</summary>
    public TAccount Account
    {
        get => field ?? throw new InvalidOperationException("The caller's account was not read.");
        set;
    }
}
