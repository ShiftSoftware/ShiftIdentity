using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ApproveDeviceRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.ApproveDeviceRequest;
using CancelOperationRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.CancelOperationRequest;
using CompleteMfaRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.CompleteMfaRequest;
using CompleteProviderSignInRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.CompleteProviderSignInRequest;
using CompletePasswordChangeRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.CompletePasswordChangeRequest;
using DeviceTokenRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.DeviceTokenRequest;
using DeviceUserCodeRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.DeviceUserCodeRequest;
using PasswordChangeProofRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.PasswordChangeProofRequest;
using PasswordLoginRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.PasswordLoginRequest;
using StartDeviceAuthorizationRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.StartDeviceAuthorizationRequest;
using StartMfaRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.StartMfaRequest;
using StartPasswordChangeRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.StartPasswordChangeRequest;
using StartProviderSignInRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.StartProviderSignInRequest;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// What the ready-made endpoints ask of the authority: its access tokens, its devices with their apps, its session answer
/// and its refusals. The checks of the user run inside the user's admission, in the flows. One is made for each request, and
/// it carries what the endpoint and the flows share.
/// </summary>
internal sealed class IdentityEndpointHost(IdentityAdmissionServices services) : AuthEndpointHost<User, UserSession>
{
    private SignedInContext? signedIn;
    private AuthCaller<User>? caller;
    private IReadOnlyDictionary<string, string> apps = new Dictionary<string, string>();

    /// <summary>The access token of the request, once it was read.</summary>
    internal SignedInContext SignedIn => signedIn ?? throw new InvalidOperationException("The access token was not read.");

    /// <summary>The session an admission issued, for the answer.</summary>
    internal SessionIssued? Issued { get; private set; }

    /// <summary>Keeps the signed-in user as the admission locked it.</summary>
    internal void Admitted(User user) => caller!.Account = user;

    /// <summary>
    /// Keeps the session an admission issued, for the answer. What else it answered, a refusal or a step that is owed, ends
    /// the endpoint.
    /// </summary>
    internal void Answered(AuthOutcome answer) => Issued = answer as SessionIssued ?? throw new AuthorityAnswerException(answer);

    /// <summary>Reads the access token alone: the admission of the step checks the user, under its lock.</summary>
    public override Task<AuthCaller<User>> SignedInAsync(AuthEndpointContext context)
    {
        signedIn = AdmissionRules.ReadSignedIn(services, context.HttpContext.Request.Headers.Authorization);

        if (signedIn is null || signedIn.Proof.External)
            throw new AuthorityAnswerException(AdmissionRules.Refuse(AuthenticationFailure.InvalidGrant));

        caller = new(new(signedIn.Proof.UserID, signedIn.SessionID));

        return Task.FromResult(caller);
    }

    public override async Task<IReadOnlyList<UserSession>> DevicesAsync(AuthCaller<User> caller, CancellationToken cancellationToken)
    {
        var read = await AccountSecurityService.DevicesOfAsync(services, SignedIn, caller.Device.AccountID, cancellationToken);

        if (read.Refusal is { } refusal)
            throw new AuthorityAnswerException(refusal);

        apps = read.Apps;

        return read.Devices;
    }

    public override void Describe(UserSession session, SessionView view)
    {
        var device = AccountSecurityService.DescribeDevice(services, session, apps);

        view.App = device.App;
        view.Provider = (int?)session.Provider;
        view.Browser = device.Browser;
        view.OperatingSystem = device.OperatingSystem;
    }

    // The admission makes them: they need the user as it locked it.
    public override AuthSessionHooks<UserSession, User> HooksFor(string refreshToken, Action<User>? found = null) => new();

    public override Task<SignInAnswer> SessionAnswerAsync(User? account, AuthTokens? tokens, CancellationToken cancellationToken) =>
        Task.FromResult<SignInAnswer>(new AuthoritySessionAnswer { Session = Issued!.Session });

    // The flow answers it from the admission, which knows what the user owes.
    public override SignInAnswer HeldAnswer() => throw Refuse(AuthResultCode.SessionHeld);

    public override async Task<AuthSignInResult<User, UserSession>> SignInAsync(PasswordLoginRequest request,
        Func<User, Task<bool>> canSignIn, AuthEndpointContext context)
    {
        var answer = await AuthService.BeginLoginAsync(
            services,
            request.Username,
            request.Password,
            request.CodeChallenge,
            AddressOf(context),
            canSignIn,
            context.CancellationToken);

        return new(SignInAnswerOf(answer));
    }

    public override async Task<AuthSignInResult<User, UserSession>> SignInWithCodeAsync(CompleteMfaRequest request,
        Func<User, Task<bool>> canSignIn, AuthEndpointContext context)
    {
        var answer = await AuthService.CompleteLoginMfaAsync(
            services,
            HandleOf(context),
            request.Code,
            request.CodeVerifier,
            canSignIn,
            context.CancellationToken);

        return new(SignInAnswerOf(answer));
    }

    public override async Task<User> CancelAsync(CancelOperationRequest request, AuthEndpointContext context)
    {
        User? user = null;

        var answer = await AccountSecurityService.CancelAsync(
            services,
            HandleOf(context),
            request.CodeVerifier,
            cancelled => user = cancelled,
            context.CancellationToken);

        return answer is OperationCancelled ? user! : throw new AuthorityAnswerException(answer);
    }

    public override async Task<MfaStatusAnswer> MfaStatusAsync(AuthCaller<User> caller, CancellationToken cancellationToken)
    {
        var answer = await AccountSecurityService.ReadAuthenticatorAsync(services, SignedIn, cancellationToken);

        if (answer is not AuthenticatorStatus status)
            throw new AuthorityAnswerException(answer);

        return new()
        {
            Enrolled = status.Enrolled,
            RecoveryRequired = status.RecoveryRequired,
            Mandatory = status.Mandatory,
            MicrosoftOnly = status.MicrosoftOnly,
        };
    }

    public override async Task<MfaChangeAnswer> TurnOffMfaAsync(AuthCaller<User> caller, string code, CancellationToken cancellationToken)
    {
        var answer = await AccountSecurityService.TurnOffOwnMfaAsync(services, this, code, cancellationToken);

        return MfaAnswerOf(answer);
    }

    public override async Task<PasswordChangeAnswer> StartPasswordChangeAsync(AuthCaller<User> caller,
        StartPasswordChangeRequest request, AuthEndpointContext context)
    {
        var answer = await AccountSecurityService.BeginPasswordChangeAsync(
            services,
            SignedIn,
            request.CodeChallenge,
            context.CancellationToken);

        return PasswordAnswerOf(answer);
    }

    public override async Task<PasswordChangeAnswer> ProvePasswordAsync(PasswordChangeProofRequest request, AuthEndpointContext context)
    {
        var answer = await AccountSecurityService.ProvePasswordAsync(
            services,
            HandleOf(context),
            request.CurrentPassword,
            request.CodeVerifier,
            context.CancellationToken);

        return PasswordAnswerOf(answer);
    }

    public override async Task<AuthPasswordChangeResult<User, UserSession>> CompletePasswordChangeAsync(
        CompletePasswordChangeRequest request, Func<User, Task<bool>> canSignIn, AuthEndpointContext context)
    {
        User? user = null;

        var answer = await AccountSecurityService.CompletePasswordChangeAsync(
            services,
            HandleOf(context),
            request.NewPassword,
            request.CodeVerifier,
            canSignIn,
            changed => user = changed,
            context.CancellationToken);

        return new(PasswordAnswerOf(answer), user);
    }

    public override async Task<AuthPasswordChangeResult<User, UserSession>> TakePasswordChangeCodeAsync(
        CompleteMfaRequest request, Func<User, Task<bool>> canSignIn, AuthEndpointContext context)
    {
        User? user = null;

        var answer = await AccountSecurityService.CompleteMfaAsync(
            services,
            HandleOf(context),
            request.Code,
            request.CodeVerifier,
            canSignIn,
            changed => user = changed,
            context.CancellationToken);

        return new(PasswordAnswerOf(answer), user);
    }

    public override async Task<MfaChangeAnswer> StartMfaAsync(AuthCaller<User> caller, StartMfaRequest request, AuthEndpointContext context)
    {
        var answer = await AccountSecurityService.BeginMfaAsync(
            services,
            SignedIn,
            request.CodeChallenge,
            request.Replace,
            context.CancellationToken);

        return MfaAnswerOf(answer);
    }

    // The name in the authenticator app is the username, which the admission has.
    public override async Task<MfaChangeAnswer> ProveMfaPasswordAsync(PasswordChangeProofRequest request,
        Func<User, string> nameOf, AuthEndpointContext context)
    {
        var answer = await AccountSecurityService.ProveMfaPasswordAsync(
            services,
            HandleOf(context),
            request.CurrentPassword,
            request.CodeVerifier,
            context.CancellationToken);

        return MfaAnswerOf(answer);
    }

    public override async Task<MfaChangeAnswer> ProveExistingMfaAsync(CompleteMfaRequest request,
        Func<User, string> nameOf, AuthEndpointContext context)
    {
        var answer = await AccountSecurityService.ProveExistingFactorAsync(
            services,
            HandleOf(context),
            request.Code,
            request.CodeVerifier,
            context.CancellationToken);

        return MfaAnswerOf(answer);
    }

    public override async Task<(MfaChangeAnswer Answer, User Account)> ConfirmMfaAsync(CompleteMfaRequest request, AuthEndpointContext context)
    {
        User? user = null;

        var answer = await AccountSecurityService.ConfirmNewFactorAsync(
            services,
            HandleOf(context),
            request.Code,
            request.CodeVerifier,
            confirmed => user = confirmed,
            context.CancellationToken);

        return (MfaAnswerOf(answer), user!);
    }

    public override async Task<DeviceAuthorizationStartedAnswer> StartDeviceAsync(StartDeviceAuthorizationRequest request, AuthEndpointContext context)
    {
        var flow = new IdentityDeviceSignInFlow(services);
        var start = await flow.StartAsync(request.ClientId, AddressOf(context), context.CancellationToken);

        return start.Status == AuthDeviceSignInStatus.Done
            ? DeviceAnswers.Of(start, flow.Options!)
            : throw new AuthorityAnswerException(IdentityDeviceSignInFlow.RefusalOf(start.Status));
    }

    public override async Task<AuthSignInResult<User, UserSession>> PollDeviceAsync(DeviceTokenRequest request,
        Func<User, Task<bool>> canSignIn, AuthEndpointContext context)
    {
        var answer = await AuthService.PollDeviceAuthorizationAsync(
            services,
            request.DeviceCode,
            AddressOf(context),
            canSignIn,
            context.CancellationToken);

        return new(SignInAnswerOf(answer));
    }

    public override async Task<DeviceAuthorizationAnswer> LookUpDeviceAsync(string userCode, AuthEndpointContext context) =>
        DeviceAnswerOf(await new IdentityDeviceSignInFlow(services).LookUpAsync(userCode, AddressOf(context), context.CancellationToken));

    public override async Task<DeviceAuthorizationAnswer> DenyDeviceAsync(DeviceUserCodeRequest request, AuthEndpointContext context) =>
        DeviceAnswerOf(await new IdentityDeviceSignInFlow(services).DenyAsync(request.UserCode, AddressOf(context), context.CancellationToken));

    public override async Task<AuthDeviceApprovalResult<User>> ApproveDeviceAsync(ApproveDeviceRequest request,
        Func<User, Task<bool>> canApprove, AuthEndpointContext context)
    {
        var answer = await AuthService.ApproveDeviceAuthorizationAsync(
            services,
            request.UserCode,
            request.Username,
            request.Password,
            AddressOf(context),
            canApprove,
            context.CancellationToken);

        return answer is AuthService.DeviceApproved { Device: var device, User: var user }
            ? new(DeviceAnswers.Of(device, user.FullName), user)
            : new(SignInAnswerOf(answer));
    }

    // The filter of these routes says that a provider is off, before the endpoint runs.
    public override string StartProvider(AuthProvider provider, StartProviderSignInRequest request, AuthEndpointContext context)
    {
        var signIn = services.Provider((SignInProvider)provider)!;

        return new IdentityProviderRedirectFlow(services).Start(
            signIn,
            request.CodeChallenge,
            SecurityEmailTemplate.WellFormedLanguage(request.Language),
            signIn.CallbackUri(context.HttpContext.Request));
    }

    public override async Task<string> ReturnFromProviderAsync(AuthProvider provider, AuthProviderCallback returned, AuthEndpointContext context)
    {
        var signIn = services.Provider((SignInProvider)provider)!;

        var answer = await AuthService.ProviderCallbackAsync(
            services,
            signIn,
            returned.Code,
            returned.State,
            returned.Error,
            signIn.CallbackUri(context.HttpContext.Request),
            context.CancellationToken);

        return answer switch
        {
            // The popup of a confirmation goes back to its own page, which tells the dashboard that opened it, and closes.
            ProviderConfirmationReturned confirmation => signIn.ConfirmationReturnUrl(confirmation.Failure),
            ProviderProven proven => signIn.ReturnUrl(proven.Handle, null),
            _ => signIn.ReturnUrl(null, (answer as AuthenticationRefused)?.Code),
        };
    }

    // The user was found and linked when the provider sent the browser back, and none is ever made here.
    public override async Task<AuthSignInResult<User, UserSession>> CompleteProviderAsync(CompleteProviderSignInRequest request,
        AuthProviderSteps<User> steps, AuthEndpointContext context)
    {
        var answer = await AuthService.CompleteProviderSignInAsync(
            services,
            request.Handle,
            request.CodeVerifier,
            steps.CanSignIn,
            context.CancellationToken);

        return new(SignInAnswerOf(answer));
    }

    public override Exception Refuse(AuthResultCode code) =>
        new AuthorityAnswerException(AdmissionRules.Refuse((AuthenticationFailure)AuthFailureCodes.Of(code)));

    // The flows answer it from the admission, which knows the user.
    public override Task<Exception> RefuseEndedAsync(long accountID, SessionRevokeReason? reason, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse(AuthResultCode.SessionEnded));

    // The route's policy let the request through, so the header is "Operation " and the handle.
    private static string HandleOf(AuthEndpointContext context) => context.HttpContext.Request.Headers.Authorization.ToString()[10..];

    private static string AddressOf(AuthEndpointContext context) => context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static DeviceAuthorizationAnswer DeviceAnswerOf(AuthDeviceSignInLookup<DeviceAuthorization> found) =>
        found.Status == AuthDeviceSignInStatus.Done
            ? DeviceAnswers.Of(found)
            : throw new AuthorityAnswerException(IdentityDeviceSignInFlow.RefusalOf(found.Status));

    private static SignInAnswer SignInAnswerOf(AuthOutcome answer) => answer switch
    {
        SessionIssued issued => new AuthoritySessionAnswer { Session = issued.Session },
        ChallengeRequired owed => new AuthorityChallengeAnswer { Challenge = owed.Challenge },
        _ => throw new AuthorityAnswerException(answer),
    };

    private static PasswordChangeAnswer PasswordAnswerOf(AuthOutcome answer) => answer switch
    {
        PasswordChanged changed => new AuthorityPasswordChangedAnswer { Continuation = changed.Continuation },
        ChallengeRequired owed => new AuthorityPasswordStepAnswer { Challenge = owed.Challenge },
        _ => throw new AuthorityAnswerException(answer),
    };

    private static MfaChangeAnswer MfaAnswerOf(AuthOutcome answer) => answer switch
    {
        MfaChanged changed => new AuthorityMfaChangedAnswer
        {
            Continuation = changed.Continuation,
            PasswordAlsoChanged = changed.PasswordAlsoChanged,
        },
        ChallengeRequired owed => new AuthorityMfaStepAnswer { Challenge = owed.Challenge },
        _ => throw new AuthorityAnswerException(answer),
    };
}
