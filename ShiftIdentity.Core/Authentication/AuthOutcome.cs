using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ShiftSoftware.ShiftIdentity.Core.DTOs;

namespace ShiftSoftware.ShiftIdentity.Core.Authentication;

/// <summary>A session and a restricted operation are deliberately different wire types.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SessionIssued), "session")]
[JsonDerivedType(typeof(ChallengeRequired), "challenge")]
[JsonDerivedType(typeof(AuthenticationRefused), "refused")]
[JsonDerivedType(typeof(PasswordChanged), "passwordChanged")]
[JsonDerivedType(typeof(OperationCancelled), "cancelled")]
[JsonDerivedType(typeof(MfaChanged), "mfaChanged")]
[JsonDerivedType(typeof(ReturnToLogin), "returnToLogin")]
[JsonDerivedType(typeof(MfaRecoveryCodeIssued), "mfaRecoveryCodeIssued")]
[JsonDerivedType(typeof(SecurityDeliveryRequested), "deliveryRequested")]
[JsonDerivedType(typeof(SecurityLinkOpened), "securityLinkOpened")]
[JsonDerivedType(typeof(ManualPasswordResetIssued), "manualPasswordResetIssued")]
[JsonDerivedType(typeof(EmailVerificationCompleted), "emailVerificationCompleted")]
[JsonDerivedType(typeof(AdminAccountChanged), "adminAccountChanged")]
[JsonDerivedType(typeof(AuthenticatorStatus), "authenticatorStatus")]
[JsonDerivedType(typeof(ProviderRedirect), "providerRedirect")]
[JsonDerivedType(typeof(ProviderLinksRead), "providerLinks")]
[JsonDerivedType(typeof(DeviceAuthorizationStarted), "deviceAuthorizationStarted")]
[JsonDerivedType(typeof(DeviceAuthorizationView), "deviceAuthorization")]
[JsonDerivedType(typeof(AppCodeIssued), "appCode")]
[TypeScriptModel]
public abstract record AuthOutcome;

public sealed record SessionIssued(TokenDTO Session) : AuthOutcome;
public sealed record ChallengeRequired(AuthenticationChallenge Challenge) : AuthOutcome;
/// <summary>
/// A refusal. <see cref="Error"/> is set only on the device token route (<c>device/token</c>): it carries the OAuth error
/// code of RFC 8628 and RFC 6749 (<c>authorization_pending</c>, <c>slow_down</c>, <c>access_denied</c>,
/// <c>expired_token</c>, <c>invalid_grant</c> and so on), which tells the device what to do next.
/// </summary>
public sealed record AuthenticationRefused(AuthenticationFailure Code, PasswordPolicyFailure? PasswordFailure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null) : AuthOutcome
{
    /// <summary>
    /// Set only with <see cref="AuthenticationFailure.AccessNotCovered"/>: what the target holds that the operator
    /// doesn't, per action, worded as the access tree assignment check words it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UncoveredAccess>? Uncovered { get; init; }
}
/// <summary>An action the target holds and what of it the operator doesn't hold.</summary>
public sealed record UncoveredAccess(string Action, string Access);
public sealed record PasswordChanged(AuthOutcome Continuation) : AuthOutcome;
public sealed record OperationCancelled : AuthOutcome;
public sealed record MfaChanged(AuthOutcome Continuation, bool PasswordAlsoChanged = false) : AuthOutcome;
public sealed record ReturnToLogin : AuthOutcome;
public sealed record MfaRecoveryCodeIssued(string Code, DateTimeOffset ExpiresAt) : AuthOutcome;
public sealed record SecurityDeliveryRequested : AuthOutcome;
public sealed record SecurityLinkOpened(string PageHandle, string MaskedTarget, AuthenticationOperationPurpose Purpose, DateTimeOffset ExpiresAt) : AuthOutcome;
public sealed record ManualPasswordResetIssued(string Grant, string MaskedTarget, DateTimeOffset ExpiresAt) : AuthOutcome;
public sealed record EmailVerificationCompleted(string? RedirectUrl = null) : AuthOutcome;
/// <summary>An administrator mutation committed, or was already in effect. It never carries a session.</summary>
public sealed record AdminAccountChanged(AdminAccountChange Change, bool Applied, long SecurityVersion, AuthOutcome? Delivery = null) : AuthOutcome;
public enum AdminAccountChange { Password = 1, Username = 2, Email = 3, Active = 4, Mfa = 5 }
/// <summary>
/// The signed-in account's own authenticator state, read from the authoritative security state. It is a read for
/// the account screens: it proves nothing, issues nothing and never carries a session. <see cref="Mandatory"/> is
/// the host's policy: every account must have an authenticator, so no screen offers to turn one off.
/// </summary>
/// <remarks><see cref="MicrosoftOnly"/>: the account signs in only with Microsoft through a trusted tenant, so it has no
/// password or Shift authenticator to manage and the screens offer neither.</remarks>
public sealed record AuthenticatorStatus(bool Enrolled, bool RecoveryRequired, bool Mandatory = false, bool MicrosoftOnly = false) : AuthOutcome;
/// <summary>The browser continues at the sign-in provider. It carries no credential; the session comes after the provider returns.</summary>
public sealed record ProviderRedirect(string Url) : AuthOutcome;
/// <summary>The provider accounts that can sign in to an account. A read for the account screens: it proves and issues nothing.</summary>
public sealed record ProviderLinksRead(IReadOnlyList<ProviderLinkView> Links) : AuthOutcome;
/// <summary>A provider account that can sign in: the email it had when linked, and whether it is a personal account rather than a work or school one.</summary>
public sealed record ProviderLinkView(SignInProvider Provider, string Email, bool PersonalAccount, DateTimeOffset LinkedAt, DateTimeOffset LastUsedAt);

/// <summary>
/// The step an operation waits for. <see cref="ProviderConfirmation"/>: an administrator confirmation for an account
/// that signs in only with Microsoft, proved by a fresh Microsoft sign-in in a popup instead of the password.
/// </summary>
public enum AuthenticationStep { ExistingMfa, PasswordChange, MfaRecovery, NewMfa, EmailVerification, Password, ProviderConfirmation }
public enum AuthenticationFailure
{
    InvalidRequest, InvalidProof, InvalidGrant, StaleOperation, Expired, AttemptsExhausted,
    AccountUnavailable, ClientDenied, Unavailable, InvalidNewPassword, DuplicateIdentifier, ReauthenticationRequired,
    /// <summary>No active account has the email address the sign-in provider vouched for.</summary>
    ProviderAccountNotFound,
    /// <summary>The sign-in provider did not vouch for an email address, so no account can be matched.</summary>
    ProviderEmailUnverified,
    /// <summary>Device sign-in: nobody has approved the code yet. The device keeps polling at its interval.</summary>
    AuthorizationPending,
    /// <summary>Device sign-in: the device polled before its interval passed. It adds 5 seconds to its interval.</summary>
    SlowDown,
    /// <summary>Device sign-in: the code was denied, or the approving account can no longer sign in. The device stops.</summary>
    AccessDenied,
    /// <summary>Device sign-in: the code expired before it delivered a session. The device asks for a new code.</summary>
    ExpiredToken,
    /// <summary>
    /// Device sign-in: the account does not allow device sign-in, so no device can be signed in as it. Only an
    /// administrator can allow it. Given only after a correct password, so it never says which accounts allow it.
    /// </summary>
    DeviceSignInNotAllowed,
    /// <summary>
    /// An administrator asked to make an account change its password at next sign-in, but the account allows device
    /// sign-in. Such an account never owes a password change, so the request is refused and nothing changes. The
    /// request is never dropped silently. It can be made again after device sign-in is turned off.
    /// </summary>
    RequiredPasswordChangeNotAllowed,
    /// <summary>
    /// The target holds accesses the operator doesn't, so the operator can't change its username, password, sign-in,
    /// email or status: they could then sign in as the target, or lock it out. <see cref="AuthenticationRefused.Uncovered"/> lists them. Nothing
    /// changes.
    /// </summary>
    AccessNotCovered,
    /// <summary>
    /// The account's email is on a trusted Microsoft tenant's domain, so it signs in only with Microsoft through that
    /// tenant: no password sign-in, password reset, password change or device sign-in. Given after a correct password
    /// only, so it never says which usernames belong to such accounts.
    /// </summary>
    PasswordSignInDisabled,
    /// <summary>
    /// The account's email is on a trusted Microsoft tenant's domain, and this sign-in came from another provider,
    /// another tenant or a personal Microsoft account. Only a Microsoft account of that tenant signs in to it.
    /// </summary>
    ProviderNotAllowedForAccount
}
public enum AuthenticationOperationPurpose { Login = 1, ContactChange = 2, MfaEnrollment = 3, PasswordChange = 4, MfaReplacement = 5, MfaRecovery = 6, PasswordResetEmail = 7, PasswordResetManual = 8, EmailVerify = 9, AppExchange = 10, LegacyRefreshExchange = 11, LegacyMfaExchange = 12, AdministratorConfirmation = 13, ProviderLogin = 14 }

/// <summary>An external sign-in provider. A provider sign-in reaches only an existing account with the same verified email.</summary>
public enum SignInProvider { Microsoft = 1, Google = 2 }

/// <summary>
/// The sign-in providers this host has turned on, for the login screen. An older API's answer has no Google.
/// <see cref="MicrosoftDomains"/> are the email domains of the host's trusted Microsoft tenants: an account whose email
/// is on one signs in only with Microsoft, so the screens can say so before a password is typed. Empty or missing: none.
/// </summary>
[TypeScriptModel]
public sealed record SignInProviders(bool Microsoft, bool Google = false, IReadOnlyList<string>? MicrosoftDomains = null)
{
    /// <summary>Whether <paramref name="email"/> is on one of <see cref="MicrosoftDomains"/>: exact domain, any case.</summary>
    public bool RequiresMicrosoft(string? email)
    {
        if (MicrosoftDomains is not { Count: > 0 } domains || email is null) return false;
        var at = email.Trim().LastIndexOf('@');
        if (at <= 0) return false;
        var domain = email.Trim()[(at + 1)..];
        foreach (var candidate in domains)
            if (string.Equals(candidate, domain, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The enabled providers in the order the login screen shows them.</summary>
    [JsonIgnore]
    public IReadOnlyList<SignInProvider> Enabled
    {
        get
        {
            var enabled = new List<SignInProvider>(2);
            if (Microsoft) enabled.Add(SignInProvider.Microsoft);
            if (Google) enabled.Add(SignInProvider.Google);
            return enabled;
        }
    }
}

[TypeScriptModel]
public sealed record StartProviderSignInRequest(
    [property: Required, StringLength(43, MinimumLength = 43)] string CodeChallenge,
    // The culture of the app that asks. A notice about this sign-in is written in it. A malformed value is ignored.
    string? Language = null,
    // An app's page that the provider's return goes to instead of Identity's login page, on the origin of the app's
    // configured redirect. Both or neither.
    [property: MaxLength(255)] string? AppId = null,
    [property: MaxLength(1000)] string? CallbackUrl = null);

/// <summary>Completes a provider sign-in with the handle the provider's return carried and this browser's verifier.</summary>
[TypeScriptModel]
public sealed record CompleteProviderSignInRequest(
    [property: Required, MaxLength(2048)] string Handle,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);

/// <summary>A definitive refusal before an administrator mutation. Other errors never authorize a replay.</summary>
public static class AdministratorAuthentication
{
    public const string RequiredMessage = "IdentityReauthenticationRequired";
    public const int DefaultGracePeriodSeconds = 20 * 60 * 60;
}

public sealed record AdministratorPasswordProofRequest(
    [property: Required, MaxLength(2048)] string Handle,
    [property: Required, MaxLength(1024)] string CurrentPassword,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);
/// <summary>
/// Starts or completes an administrator confirmation through Microsoft, for the operation's handle and this page's
/// verifier. Starting answers with the popup's <see cref="ProviderRedirect"/>; completing answers with the confirmed
/// session, the MFA step, or a refusal while Microsoft has not returned yet.
/// </summary>
public sealed record AdministratorProviderConfirmationRequest(
    [property: Required, MaxLength(2048)] string Handle,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);
public sealed record AdministratorMfaProofRequest(
    [property: Required, MaxLength(2048)] string Handle,
    [property: Required, RegularExpression(@"^[0-9]{6,8}$")] string Code,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);

/// <remarks>
/// <see cref="Provider"/>: on an administrator confirmation, the sign-in provider that can confirm it with a fresh
/// sign-in in a popup: the provider of the session being confirmed, or Microsoft for an account held to a trusted
/// tenant. Null when only the password confirms.
/// </remarks>
public sealed record AuthenticationChallenge(
    AuthenticationStep Step, string? Handle, DateTimeOffset ExpiresAt,
    AuthenticationOperationPurpose Purpose = AuthenticationOperationPurpose.Login,
    NewAuthenticatorSetup? NewAuthenticator = null, SignInProvider? Provider = null);

// Sent only after the required proof, over the protected response, and held in component memory.
public sealed record NewAuthenticatorSetup(string Secret, string Uri, string Svg);

public sealed record StartMfaRequest(
    [property: Required, StringLength(43, MinimumLength = 43)] string CodeChallenge,
    bool Replace = false);
/// <summary>
/// The signed-in account turns off its own authenticator, where MFA is optional, with a current code from it. The
/// answer carries a fresh session for this device; every other session of the account ends.
/// </summary>
public sealed record TurnOffMfaRequest(
    [property: Required, RegularExpression(@"^[0-9]{6,8}$")] string Code);
[TypeScriptModel]
public sealed record RecoverMfaRequest(
    [property: Required, MaxLength(255)] string Username,
    [property: Required, MaxLength(1024)] string CurrentPassword,
    [property: Required, MaxLength(64)] string RecoveryCode,
    [property: Required, StringLength(43, MinimumLength = 43)] string CodeChallenge);
/// <summary>
/// Names the target by its numeric ID or by the encoded key a dashboard form holds, not both. The endpoint decodes
/// the key before the request is validated, so a request that names neither, or both, is refused.
/// </summary>
public sealed record IssueMfaRecoveryRequest(
    [property: Range(1, long.MaxValue)] long UserID,
    [property: Required, StringLength(200, MinimumLength = 3)] string VerificationReference,
    string? UserKey = null);

[TypeScriptModel]
public sealed record PasswordLoginRequest(
    [property: Required, MaxLength(255)] string Username,
    [property: Required, MaxLength(1024)] string Password,
    [property: Required, StringLength(43, MinimumLength = 43)] string CodeChallenge);

[TypeScriptModel]
public sealed record CompleteMfaRequest(
    [property: Required, RegularExpression(@"^[0-9]{6,8}$")] string Code,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);

[TypeScriptModel]
public sealed record RenewSessionRequest(
    [property: Required, MaxLength(16384)] string RefreshToken);

/// <summary>
/// A one-time code that moves the signed-in Identity session to an app (the redirect sign-in). The app exchanges it at
/// <c>v2/app-code/token</c> before <see cref="ExpiresAt"/> (five minutes at most), with the verifier whose SHA-512 hash
/// created it. <see cref="RedirectUri"/> is the app's registered address, and <see cref="ReturnUrl"/> is the relative
/// address the request gave, or null.
/// </summary>
public sealed record AppCodeIssued(
    Guid Code,
    DateTimeOffset ExpiresAt,
    string AppId,
    string AppDisplayName,
    string RedirectUri,
    string? ReturnUrl) : AuthOutcome;

/// <summary>
/// Asks for a redirect code for an app, with Identity's own access token as the Bearer. <see cref="CodeChallenge"/> is
/// the SHA-512 hex of the app's verifier, a Guid in text form. <see cref="ReturnUrl"/>, when given, must be relative.
/// </summary>
[TypeScriptModel]
public sealed record CreateAppCodeRequest(
    [property: Required, MaxLength(255)] string AppId,
    [property: Required, StringLength(128, MinimumLength = 128)] string CodeChallenge,
    [property: MaxLength(4000)] string? ReturnUrl = null);

/// <summary>Exchanges a redirect code for a session of the app, with the verifier whose hash created the code.</summary>
[TypeScriptModel]
public sealed record ExchangeAppCodeRequest(
    [property: Required, MaxLength(255)] string AppId,
    Guid Code,
    [property: Required, MaxLength(128)] string CodeVerifier);

public sealed record StartPasswordChangeRequest(
    [property: Required, StringLength(43, MinimumLength = 43)] string CodeChallenge);
[TypeScriptModel]
public sealed record PasswordChangeProofRequest(
    [property: Required, MaxLength(1024)] string CurrentPassword,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);
[TypeScriptModel]
public sealed record CompletePasswordChangeRequest(
    [property: Required, MaxLength(512)] string NewPassword,
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);
[TypeScriptModel]
public sealed record CancelOperationRequest(
    [property: Required, StringLength(128, MinimumLength = 43)] string CodeVerifier);
