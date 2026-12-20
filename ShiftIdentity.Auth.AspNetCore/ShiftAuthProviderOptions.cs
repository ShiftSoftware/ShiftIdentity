namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>Sign-in with an ID token an app got from Google or Microsoft. Off until the host turns a provider on.</summary>
public sealed class ShiftAuthProviderOptions
{
    /// <summary>The name of the HTTP client that reads the providers' signing keys, for a host that needs a proxy.</summary>
    public const string HttpClientName = "ShiftAuth.Providers";

    internal bool Enabled => Google.Enabled || Microsoft.Enabled;

    /// <summary>Sign in with Google.</summary>
    public ShiftAuthProviderClientOptions Google { get; } = new();

    /// <summary>Sign in with Microsoft: personal, work and school accounts.</summary>
    public ShiftAuthProviderClientOptions Microsoft { get; } = new();

    /// <summary>
    /// Whether a person no account is linked to, and whose verified email no account has, gets a new account. False refuses
    /// them, for a host whose accounts need more than the provider knows.
    /// </summary>
    public bool CreateAccounts { get; set; } = true;

    /// <summary>
    /// Whether an account with an authenticator also gives its code after the provider's sign-in. False trusts the
    /// provider's own second step.
    /// </summary>
    public bool RequireMfa { get; set; } = true;
}

/// <summary>The host's clients at one provider.</summary>
public sealed class ShiftAuthProviderClientOptions
{
    /// <summary>
    /// Whether the provider's endpoint is mapped. The table of linked accounts is in the host's model while either provider
    /// is on, so set it in code and not from a setting that differs between environments.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>The client (application) ID the apps ask the provider for a token for. Required while the provider is on.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>The client IDs of the host's own apps, when their tokens name them (an iOS and an Android client at Google).</summary>
    public IList<string> AppClientIds { get; } = [];
}
