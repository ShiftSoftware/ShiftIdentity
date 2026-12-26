using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>
/// Signing in a device without a keyboard, such as a TV or a screen on a wall, with a code that a person approves on a phone
/// (the OAuth 2.0 device authorization grant, RFC 8628). Off until the host turns it on.
/// </summary>
/// <remarks>
/// The device gets a full session of the account, which it keeps refreshing: use <see cref="Allows"/> to say which accounts
/// may be on one.
/// </remarks>
public sealed class ShiftAuthDeviceSignInOptions<TAccount>
    where TAccount : class, IAuthAccount
{
    /// <summary>
    /// Whether devices can be signed in. Its table is in the host's model while it is on, so set it in code and not from a
    /// setting that differs between environments. On needs <see cref="Clients"/> and <see cref="VerificationUri"/>.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The kinds of devices that may ask for a code, by the ID they send, with the name the phone shows for them:
    /// <c>o.DeviceSignIn.Clients["lobby-screen"] = "Lobby screen"</c>. An ID is 1 to 64 letters, digits, <c>.</c>, <c>-</c> or
    /// <c>_</c>. It is no secret.
    /// </summary>
    public IDictionary<string, string> Clients { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The address of the app's page that takes the code. The device shows it, and a QR code of it with <c>?code=</c> and the
    /// code.
    /// </summary>
    public string VerificationUri { get; set; } = "";

    /// <summary>
    /// Which accounts may be signed in on a device; null for every account that can sign in. Asked at the approval, after the
    /// account was proven, and again when the device collects its session.
    /// </summary>
    public Func<TAccount, bool>? Allows { get; set; }

    /// <summary>
    /// Whether a phone that is signed in may approve a device for its own account, without the password. It is the easy way,
    /// and the only one for an account that signs in with a code, a provider or an authenticator. False, unless the host sets
    /// it: a person approves with one tap, so a stranger who sends them a code gets their account easier than with a password
    /// to type, and a shared device gets the account of whoever holds the phone.
    /// </summary>
    /// <remarks>
    /// The page must show the device's name and the code, ask the person to compare it with the one on the device, and say that
    /// the device gets the whole account.
    /// </remarks>
    public bool SignedInApproval { get; set; }

    /// <summary>How long a code works, for approving and collecting together: 1 to 30 minutes.</summary>
    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How many seconds a device waits between two polls: 1 to 60.</summary>
    public int PollingInterval { get; set; } = 5;

    /// <summary>How many codes one address may ask for in a window of <see cref="ShiftAuthThrottleOptions.Window"/>.</summary>
    public int StartsPerAddress { get; set; } = 60;

    /// <summary>How often one address may look a code up, approve one or deny one in a window.</summary>
    public int LookupsPerAddress { get; set; } = 60;

    /// <summary>How many codes that match nothing one address may type in a window. The codes are short, so keep it low.</summary>
    public int UnknownCodesPerAddress { get; set; } = 10;

    /// <summary>
    /// How many polls with an unknown device code one address may send in a window. A device with its own code is never limited
    /// by it.
    /// </summary>
    public int UnknownPollsPerAddress { get; set; } = 30;

    // Stops with a message when a setting cannot work.
    internal AuthDeviceSignInOptions Build(TimeSpan window)
    {
        if (Clients.Count == 0)
            throw Invalid("has no Clients: name the kinds of devices that may ask for a code.");

        foreach (var (id, name) in Clients)
        {
            if (id.Length is 0 or > 64 || !id.All(x => char.IsAsciiLetterOrDigit(x) || x is '.' or '-' or '_'))
                throw Invalid($"has the client ID '{id}': use 1 to 64 letters, digits, dots, dashes or underscores.");

            if (string.IsNullOrWhiteSpace(name))
                throw Invalid($"has no name for the client '{id}'. The phone shows it.");
        }

        if (!Uri.TryCreate(VerificationUri, UriKind.Absolute, out var page) || page.Scheme is not ("https" or "http") || page.Query.Length + page.Fragment.Length > 0)
            throw Invalid("needs a VerificationUri: the absolute address of the page that takes the code, without a query or a fragment.");

        if (CodeLifetime < TimeSpan.FromMinutes(1) || CodeLifetime > TimeSpan.FromMinutes(30))
            throw Invalid("needs a CodeLifetime between 1 and 30 minutes.");

        if (PollingInterval is < 1 or > 60)
            throw Invalid("needs a PollingInterval between 1 and 60 seconds.");

        return new()
        {
            Clients = Clients.AsReadOnly(),
            VerificationUri = VerificationUri,
            Lifetime = CodeLifetime,
            Interval = PollingInterval,
            Window = window,
            StartsPerAddress = StartsPerAddress,
            LookupsPerAddress = LookupsPerAddress,
            UnknownUserCodesPerAddress = UnknownCodesPerAddress,
            UnknownDeviceCodesPerAddress = UnknownPollsPerAddress,
        };
    }

    private static InvalidOperationException Invalid(string problem) => new("DeviceSignIn is on but " + problem);
}
