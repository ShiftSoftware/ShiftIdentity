using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>What <c>AddShiftAuthEndpoints</c> is told: set in its callback.</summary>
/// <remarks>
/// A host sets at least <see cref="AuthSessionOptions{TAccount}.Issuer"/> and
/// <see cref="AuthSessionOptions{TAccount}.RefreshTokenKey"/> on <see cref="Sessions"/>, and the private key on
/// <see cref="SigningKeys"/>. A missing one does not stop the registration, so design-time tools can run it; mapping the
/// endpoints stops with a message.
/// </remarks>
public sealed class ShiftAuthOptions<TAccount>
    where TAccount : class, IAuthAccount
{
    /// <summary>The scheme name the access tokens are checked under, unless the host sets its own.</summary>
    public const string DefaultScheme = "ShiftAuth";

    internal Type? AccountStoreType { get; private set; }

    /// <summary>The sessions and their tokens: issuer, refresh token key, lifetimes, rotation, the host's own claims.</summary>
    public AuthSessionOptions<TAccount> Sessions { get; } = new();

    /// <summary>The key that signs access tokens, and the older ones still accepted.</summary>
    public SigningKeyRingOptions SigningKeys { get; } = new();

    /// <summary>Sign-in with a password: on, unless the host turns it off.</summary>
    public ShiftAuthPasswordOptions Password { get; } = new();

    /// <summary>A second step after the password, with an authenticator app: off, unless the host turns it on.</summary>
    public ShiftAuthMfaOptions Mfa { get; } = new();

    /// <summary>One-time codes by phone or email: off, unless the host names the service that sends them.</summary>
    public ShiftAuthCodeOptions Codes { get; } = new();

    /// <summary>Sign-in with Google and Microsoft: off, unless the host turns one on.</summary>
    public ShiftAuthProviderOptions Providers { get; } = new();

    /// <summary>Signing in a device without a keyboard, with a code a phone approves: off, unless the host turns it on.</summary>
    public ShiftAuthDeviceSignInOptions<TAccount> DeviceSignIn { get; } = new();

    /// <summary>How often sign-in and register may be tried.</summary>
    public ShiftAuthThrottleOptions Throttle { get; } = new();

    /// <summary>The names of the package's tables.</summary>
    public ShiftAuthTables Tables { get; } = new();

    /// <summary>
    /// Fills the account that every new session's answer carries for a screen (<c>UserData</c>): it gets the account and
    /// what the package read off it (the ID, the username, the emails and the phones), and answers what to send. A host
    /// sets the person's name here, and adds fields of its own under <see cref="SessionUser.Additional"/>.
    /// </summary>
    public Func<TAccount, SessionUser, SessionUser>? UserData { get; set; }

    /// <summary>
    /// The authentication scheme the registration adds for its access tokens, and the one the endpoints of a signed-in
    /// account ask for. <see cref="DefaultScheme"/> unless set, so it never clashes with a scheme the host already has.
    /// </summary>
    public string Scheme { get; set; } = DefaultScheme;

    /// <summary>
    /// The host's own texts for the answers, looked up before the package's: a class with a resx of the same name and
    /// namespace beside it (<c>AuthTexts.cs</c> and <c>AuthTexts.resx</c>, <c>AuthTexts.ar-IQ.resx</c>, ...), or the class
    /// Visual Studio writes for a resx. The keys are the package's English texts and the fields' names; a text the host
    /// leaves out is the package's, in the request's language. Null uses the package's texts alone.
    /// </summary>
    public Type? LocalizationResource { get; set; }

    /// <summary>
    /// The account store the endpoints use, in place of the one chosen for the account: the host's repository for it,
    /// a plain ShiftRepository, or the EF store. Derive from
    /// <see cref="Accounts.ShiftRepositoryAccountStore{TAccount, TListDTO, TViewDTO}"/> to keep the repository and change one
    /// step. The class is created for each request from the request's services.
    /// </summary>
    public ShiftAuthOptions<TAccount> UseAccountStore<TStore>()
        where TStore : class, IAuthAccountStore<TAccount>
    {
        AccountStoreType = typeof(TStore);

        return this;
    }
}

/// <summary>Sign-in with a password.</summary>
public sealed class ShiftAuthPasswordOptions
{
    /// <summary>
    /// Whether accounts register and sign in with a password. Off: the endpoints that take one are not mapped, and an
    /// account registers with a code. On needs an account that implements <see cref="IPasswordAuthAccount"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// True: an email or a phone signs in only once the account has proven it holds it, so registering with one that is
    /// not proven answers without a session. False: it signs in right after registering; for a host that accepts that
    /// anyone can register someone else's phone or email.
    /// </summary>
    public bool VerifiedOnly { get; set; } = true;

    /// <summary>The rules for a new password.</summary>
    public AuthPasswordPolicy Policy { get; set; } = new();

    /// <summary>How many wrong passwords and codes an account takes before it refuses every one for a while.</summary>
    public AuthProofBudgetOptions Budget { get; } = new();

    /// <summary>
    /// How long a person has for the steps after the first request of a sign-in or of a password change, all of them
    /// together: the new password, the code of the authenticator.
    /// </summary>
    public TimeSpan StepLifetime { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// Sign-in with a code of an authenticator app after the password, for the accounts that set one up.
/// </summary>
public sealed class ShiftAuthMfaOptions
{
    /// <summary>
    /// Whether accounts can set up an authenticator and sign in with it. On needs sign-in with a password,
    /// <see cref="AppName"/> and a key. Turning it off later lets the accounts that have an authenticator sign in with the
    /// password alone.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>The name an authenticator app shows for the account: the host's product.</summary>
    public string AppName { get; set; } = "";

    /// <summary>
    /// The key in <see cref="Keys"/> that new secrets are encrypted with: up to 64 letters, digits, <c>-</c> or <c>_</c>.
    /// </summary>
    public string ActiveKeyId { get; set; } = "";

    /// <summary>
    /// The keys the accounts' secrets are encrypted with in the database, by ID: 32 random bytes each, in Base64. To change
    /// the key, add a new one, make it active, and keep the old one: an account whose key is gone can no longer sign in.
    /// </summary>
    public IDictionary<string, string> Keys { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The codes: six digits every 30 seconds, one earlier or later accepted. Apps expect these values.</summary>
    public AuthTotpPolicy Policy { get; set; } = new();

    /// <summary>How long a person has to add or replace an authenticator, all the steps together.</summary>
    public TimeSpan StepLifetime { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// How many attempts are taken in a window. The counts are kept in the host's database, so every instance counts
/// together. Null for a limit means none.
/// </summary>
/// <remarks>
/// Behind a proxy or a load balancer every caller has the proxy's address, and one limit for all of them: use ASP.NET
/// Core's forwarded headers there, or turn the address limits off.
/// </remarks>
public sealed class ShiftAuthThrottleOptions
{
    /// <summary>
    /// The key the counted values are hashed with, at least 32 bytes, so the table never holds a phone, an email or an
    /// address. Made from the refresh token key when null.
    /// </summary>
    public byte[]? Secret { get; set; }

    /// <summary>How long a window lasts, from its first attempt.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Sign-ins for one identifier, whoever tries. Ten, as many as the wrong passwords an account takes, so the two refuse
    /// at the same attempt and the refusal does not say whether the account exists.
    /// </summary>
    public int? SignInsPerIdentifier { get; set; } = 10;

    /// <summary>Sign-ins from one address, for any identifier.</summary>
    public int? SignInsPerAddress { get; set; } = 100;

    /// <summary>Registrations from one address.</summary>
    public int? RegistrationsPerAddress { get; set; } = 20;

    /// <summary>Returns from Google and Microsoft in a sign-in by redirect, from one address. Each one is a request to them.</summary>
    public int? ProviderReturnsPerAddress { get; set; } = 100;
}

/// <summary>
/// The package's tables in the host's database. The registration puts them into the host's model; a host changes a column
/// or an index in its own <c>OnModelCreating</c>, after the call to the base method.
/// </summary>
public sealed class ShiftAuthTables
{
    /// <summary>The schema of every table, or null for the database's default.</summary>
    public string? Schema { get; set; }

    /// <summary>The signed-in devices.</summary>
    public string Sessions { get; set; } = "AuthSessions";

    /// <summary>The phones, emails and usernames accounts sign in with.</summary>
    public string Identifiers { get; set; } = "AuthIdentifiers";

    /// <summary>The security version, the count of wrong passwords and codes, and the authenticator of each account.</summary>
    public string SecurityStates { get; set; } = "AuthSecurityStates";

    /// <summary>The one-time codes.</summary>
    public string Challenges { get; set; } = "AuthChallenges";

    /// <summary>The accounts at Google and Microsoft that sign in. In the model only while a provider is on.</summary>
    public string ProviderLinks { get; set; } = "AuthProviderLinks";

    /// <summary>The codes of devices that ask to be signed in. In the model only while <c>DeviceSignIn</c> is on.</summary>
    public string DeviceSignIns { get; set; } = "AuthDeviceSignIns";

    /// <summary>The attempt counts.</summary>
    public string Throttle { get; set; } = "AuthThrottleBuckets";
}
