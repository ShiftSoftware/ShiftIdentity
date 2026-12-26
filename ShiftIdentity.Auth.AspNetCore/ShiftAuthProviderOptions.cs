namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>
/// Sign-in with Google and Microsoft. Off until the host turns a provider on. An app that has the provider's own SDK sends the ID
/// token it got; an app in the browser goes to the provider and comes back, where the host turns that on too
/// (<see cref="ShiftAuthProviderClientOptions.Redirect"/>).
/// </summary>
public sealed class ShiftAuthProviderOptions
{
    /// <summary>The name of the HTTP client that calls the providers, for a host that needs a proxy.</summary>
    public const string HttpClientName = "ShiftAuth.Providers";

    internal bool Enabled => Google.Enabled || Microsoft.Enabled;

    /// <summary>Sign in with Google.</summary>
    public ShiftAuthProviderClientOptions Google { get; } = new();

    /// <summary>Sign in with Microsoft: personal, work and school accounts.</summary>
    public ShiftAuthProviderClientOptions Microsoft { get; } = new();

    /// <summary>
    /// The page of the app that the browser goes to after a sign-in by redirect, with the handle that completes it in the fragment.
    /// Required while a provider has <see cref="ShiftAuthProviderClientOptions.Redirect"/> on. It is one fixed address, so nobody can
    /// have a handle sent to a page of their own.
    /// </summary>
    public string ReturnUri { get; set; } = "";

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

    // Stops with a message when a setting of the sign-in by redirect cannot work.
    internal void RequireRedirectSettings()
    {
        Require(Google, "Google");
        Require(Microsoft, "Microsoft");

        void Require(ShiftAuthProviderClientOptions client, string name)
        {
            if (client is not { Enabled: true, Redirect: true })
                return;

            if (string.IsNullOrWhiteSpace(client.ClientSecret))
                throw new InvalidOperationException($"Sign-in with {name} has Redirect on but no ClientSecret: set it on Providers.{name}.");

            if (client.RedirectUri.Length > 0 && !IsPage(client.RedirectUri, query: false))
            {
                throw new InvalidOperationException(
                    $"The RedirectUri of Providers.{name} is not one a provider takes: use an absolute address without a query or a fragment.");
            }

            if (!IsPage(ReturnUri, query: true))
            {
                throw new InvalidOperationException(
                    $"Sign-in with {name} has Redirect on, and needs Providers.ReturnUri: the absolute address of the app's page, without a fragment.");
            }
        }

        static bool IsPage(string address, bool query) =>
            Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http"
            && uri.Fragment.Length == 0
            && (query || uri.Query.Length == 0);
    }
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

    /// <summary>
    /// Whether a browser may sign in by going to the provider and coming back: the app starts it, the provider sends the browser to
    /// this host, which sends it on to <see cref="ShiftAuthProviderOptions.ReturnUri"/>, and the app completes it. Needs
    /// <see cref="ClientSecret"/>.
    /// </summary>
    public bool Redirect { get; set; }

    /// <summary>
    /// The secret of the client, which redeems the provider's code. Only a sign-in by redirect needs it. Keep it out of the source,
    /// as the host's own keys.
    /// </summary>
    public string ClientSecret { get; set; } = "";

    /// <summary>
    /// The address registered at the provider, which it sends the browser back to. Empty, it is the one of the callback endpoint as
    /// the request reached the host, always HTTPS except on localhost. Set it when a proxy makes that address another one.
    /// </summary>
    public string RedirectUri { get; set; } = "";

    /// <summary>The client IDs of the host's own apps, when their tokens name them (an iOS and an Android client at Google).</summary>
    public IList<string> AppClientIds { get; } = [];
}
