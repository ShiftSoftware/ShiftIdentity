using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;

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

        return answer is MfaChanged changed
            ? new AuthorityMfaChangeAnswer { Continuation = changed.Continuation, PasswordAlsoChanged = changed.PasswordAlsoChanged }
            : throw new AuthorityAnswerException(answer);
    }

    public override Exception Refuse(AuthResultCode code) =>
        new AuthorityAnswerException(AdmissionRules.Refuse((AuthenticationFailure)AuthFailureCodes.Of(code)));

    // The flows answer it from the admission, which knows the user.
    public override Task<Exception> RefuseEndedAsync(long accountID, SessionRevokeReason? reason, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse(AuthResultCode.SessionEnded));
}

/// <summary>A session of the authority: its tokens say more of the user than the package's.</summary>
internal sealed record AuthoritySessionAnswer : SignInAnswer
{
    protected override string GetKind() => "session";

    public new required TokenDTO Session { get; init; }
}

/// <summary>
/// A change of the authenticator of a user of the authority. What comes after it is an outcome of the authority: a session with
/// its tokens, or a step that is still owed.
/// </summary>
internal sealed record AuthorityMfaChangeAnswer : MfaChangeAnswer
{
    protected override string GetKind() => "mfaChanged";

    public new required AuthOutcome Continuation { get; init; }

    public new bool PasswordAlsoChanged { get; init; }
}
