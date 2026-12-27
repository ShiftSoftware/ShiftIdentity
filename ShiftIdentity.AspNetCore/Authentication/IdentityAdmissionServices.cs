using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// Dependencies of the authority's flows. Registered by <c>AddShiftIdentityAuthority</c> when a host enables the
/// authority and absent otherwise, which is what the deployed routes test to keep their previous behaviour.
/// </summary>
internal sealed record IdentityAdmissionServices(
    IIdentitySecurityStore Store,
    AuthenticationClient Client,
    IdentityAdmissionOptions Options,
    TimeProvider Clock,
    ShiftSoftware.ShiftEntity.Core.IHashIdService HashIds,
    IdentityMaterialProtector FactorProtector,
    AdmissionTokenCodec Tokens,
    Action<string>? Observe = null)
{
    internal AuthPasswordPolicy PasswordPolicy { get; init; } = new();

    /// <summary>How many wrong passwords and codes an account takes, and for how long: the host's lockout settings.</summary>
    internal AuthProofBudgetOptions ProofLimit { get; init; } = new();

    /// <summary>The account's budget of wrong passwords and codes, under <see cref="ProofLimit"/> on the services' clock.</summary>
    internal AuthProofBudget ProofBudget => field ??= new(ProofLimit) { Clock = Clock };

    /// <summary>How many passwords one network address may try; null when the host turned the limit off.</summary>
    internal SignInLimit? SignInLimit { get; init; }

    /// <summary>Password sign-in: a username found as sign-in has always found it. <see cref="SignInLimit"/> counts the tries.</summary>
    internal AuthPasswordSignIn PasswordSignIn => field ??= new(Store.Identifiers, ProofBudget);

    /// <summary>The authenticator on the configured keys and the services' clock.</summary>
    internal AuthAuthenticator Authenticator => field ??= new(FactorProtector.Material, MfaMaterial.Issuer) { Clock = Clock };

    /// <summary>Setting a password (a reset, a change, an administrator's), under <see cref="PasswordPolicy"/>.</summary>
    internal AuthPasswords Passwords => field ??= new(PasswordPolicy);

    /// <summary>
    /// The new-password rule's verdict as the failure the routes answer with; null when the password is allowed.
    /// </summary>
    internal Core.Authentication.PasswordPolicyFailure? CheckNewPassword(string? password, string username) =>
        PasswordPolicy.Validate(password, username) is { } failure ? PolicyFailure(failure) : null;

    /// <summary>The package's reason for refusing a new password as the failure the routes answer with.</summary>
    internal static Core.Authentication.PasswordPolicyFailure PolicyFailure(AuthPasswordFailure failure) => failure switch
    {
        AuthPasswordFailure.TooShort => Core.Authentication.PasswordPolicyFailure.TooShort,
        AuthPasswordFailure.TooLong => Core.Authentication.PasswordPolicyFailure.TooLong,
        AuthPasswordFailure.InvalidText => Core.Authentication.PasswordPolicyFailure.InvalidText,
        AuthPasswordFailure.Blocked => Core.Authentication.PasswordPolicyFailure.Blocked,
        AuthPasswordFailure.SameAsCurrent => Core.Authentication.PasswordPolicyFailure.SameAsCurrent,
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, "Unknown password failure."),
    };

    /// <summary>
    /// Every action tree the host registered with TypeAuth. An operator's rights are built over all of them when they
    /// must cover what a target holds, so an access in any tree counts.
    /// </summary>
    internal Type[] ActionTrees { get; init; } = [typeof(Core.ShiftIdentityActions)];
    internal SecurityDeliveryLimits DeliveryLimits { get; init; } = new();
    internal ISecurityEmailSink? EmailSink { get; init; }
    internal string? EmailVerificationRedirectUrl { get; init; }
    internal LegacyRefreshTokenCodec? LegacyRefreshTokens { get; init; }
    /// <summary>Sign in with Microsoft, when the host turned it on; null otherwise.</summary>
    internal MicrosoftSignIn? Microsoft { get; init; }
    /// <summary>Sign in with Google, when the host turned it on; null otherwise.</summary>
    internal GoogleSignIn? Google { get; init; }
    /// <summary>Device sign-in, when the host configured device clients; null otherwise.</summary>
    internal DeviceGrantOptions? Device { get; init; }
    /// <summary>The trusted Microsoft tenants and the email domains held to them; none unless configured.</summary>
    internal TrustedMicrosoftTenants TrustedTenants { get; init; } = TrustedMicrosoftTenants.None;
    /// <summary>The provider's sign-in when the host turned it on; null otherwise.</summary>
    internal ProviderSignIn? Provider(Core.Authentication.SignInProvider provider) => provider switch
    {
        Core.Authentication.SignInProvider.Microsoft => Microsoft,
        Core.Authentication.SignInProvider.Google => Google,
        _ => null
    };
    internal IdentityMaterialProtector LinkProtector => FactorProtector.CreateProtector("SecurityLinks.v1");

    /// <summary>The request's User-Agent, kept on a new session to name the device; at most 512 characters, none when blank.</summary>
    internal string? UserAgent
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) ? null : value.Length > 512 ? value[..512] : value;
    }

    /// <summary>The users' signed-in devices, on the store's context, issuing inside its admissions.</summary>
    internal AuthSessions<UserSession, User> Sessions => field ??= Store.Sessions(Tokens.AccessKeys, SessionOptions(Options), Clock);

    /// <summary>
    /// The session settings: the refresh lifetime is the idle timeout (each refresh gives it again, as the signed refresh
    /// token did), with no absolute lifetime beyond a converted legacy session's deadline. A session that ends is deleted
    /// at once. The derivation key comes from the refresh key, so the host needs no new secret.
    /// </summary>
    internal static AuthSessionOptions<User> SessionOptions(IdentityAdmissionOptions options)
    {
        var sessions = new AuthSessionOptions<User>
        {
            Issuer = options.Issuer,
            AccessTokenLifetime = TimeSpan.FromSeconds(options.AccessLifetimeSeconds),
            RotateRefreshTokens = options.RotateRefreshTokens,
            RefreshTokenKey = HMACSHA256.HashData(options.RefreshKey, "ShiftIdentity refresh token derivation v1"u8),
            RefreshTokenFormat = AdmissionTokenCodec.RefreshTokenFormat(options),
            HostTransactions = true,
            ReuseGraceWindow = TimeSpan.FromSeconds(options.RefreshReuseGraceSeconds),
            RefreshTokenLifetime = null,
            IdleTimeout = TimeSpan.FromSeconds(options.RefreshLifetimeSeconds),
            AbsoluteLifetime = null,
            DeleteEndedSessions = true,
        };

        return sessions.UseSecurityState<UserSecurityState>();
    }
}

internal sealed record SecurityDeliveryLimits(int CooldownSeconds = 60, int PerUserPerHour = 5, int PublicPerIpPer15Minutes = 20,
    int LinkRequestsPerIpPer15Minutes = 60, int HandoffTimeoutMilliseconds = 3000,
    int ResultPersistenceTimeoutMilliseconds = 2000, int PublicPaddingMilliseconds = 300,
    int DeviceAuthorizationsPerIpPer15Minutes = 60, int DeviceLookupsPerIpPer15Minutes = 60,
    int DeviceLookupFailuresPerIpPer15Minutes = 10, int DeviceUnknownCodesPerIpPer15Minutes = 30);

/// <summary>
/// Device sign-in as the host configured it: the device clients (client ID to the name the phone shows), the phone
/// page the screen shows, how long a code lives and how often a screen may poll.
/// </summary>
internal sealed record DeviceGrantOptions(IReadOnlyDictionary<string, string> Clients, string VerificationUri,
    int LifetimeSeconds = 600, int IntervalSeconds = 5);

internal sealed record IdentityAdmissionOptions(
    string Issuer, string RefreshAudience, byte[] AccessPrivateKey, byte[] RefreshKey,
    byte[] OperationKey, long PolicyRevision = 1, int AccessLifetimeSeconds = 900,
    int RefreshLifetimeSeconds = 2592000,
    int AdministratorAuthenticationGraceSeconds = Core.Authentication.AdministratorAuthentication.DefaultGracePeriodSeconds,
    // Public keys (Base64 PKCS#1) whose access tokens stay accepted besides AccessPrivateKey's, during a key rotation.
    IReadOnlyList<string>? AcceptedAccessPublicKeys = null,
    // Off: signed refresh tokens without a session, as before sessions, and no rows. On: every sign-in is a session row,
    // its refresh token names it, and each refresh answers with a new one. The replaced one works inside the reuse window,
    // and once after it while the new one has not been used (not on two refreshes in a row); any other use of an old one ends the device's session.
    bool RotateRefreshTokens = false,
    int RefreshReuseGraceSeconds = 10);

internal sealed record SessionProof(
    long UserID, long SecurityVersion, long PolicyRevision, long FactorGeneration,
    bool MfaSatisfied, DateTimeOffset AuthenticatedAt, string ClientID, string Audience, bool External, string Subject,
    string? AppBinding = null, DateTimeOffset? LegacyCompatibilityExpiresAt = null,
    Core.Authentication.SignInProvider? Provider = null, string? Tenant = null, bool ProviderConfirmed = false)
{
    // ProviderConfirmed: the provider authenticated the person again (prompt=login) for an administrator confirmation,
    // so AuthenticatedAt is that fresh proof. An ordinary provider sign-in may reuse the provider's own session.
}

/// <summary>
/// A validated token: its proof, its expiry and, for a token issued with rotation on, its device's session (<c>sid</c>);
/// a refresh token of a session also has the session's token ID (its <c>jti</c>).
/// </summary>
internal sealed record SignedInContext(SessionProof Proof, DateTimeOffset ExpiresAt, long? SessionID = null, string? TokenID = null);

/// <summary>Only the admission coordinator creates this after evaluating current state.</summary>
internal sealed record IssuanceDecision(
    SessionProof Proof, string Username, string FullName,
    IReadOnlyList<System.Security.Claims.Claim> Claims, DateTimeOffset AdmittedAt,
    string? Email = null, string? Phone = null, string? Signature = null,
    ShiftSoftware.ShiftEntity.Model.Enums.CompanyTypes? CompanyType = null);
