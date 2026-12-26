using Microsoft.Extensions.Logging;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Checks the providers' ID tokens, and redeems the codes of a sign-in by redirect. One for the host, so a provider's signing keys
/// are read once and kept. Registered only while a provider is on.
/// </summary>
internal sealed class ProviderServices
{
    private const string ProofPurpose = "ProviderProof.v1";
    private const int LongestHandle = 2048;

    private readonly ProviderClient? googleClient;
    private readonly ProviderClient? microsoftClient;
    private readonly GoogleTokenClient? google;
    private readonly MicrosoftTokenClient? microsoft;
    private readonly ShiftAuthProviderOptions options;
    private readonly AuthMaterialProtector proofs;
    private readonly ILogger<ProviderServices> logger;
    private readonly AuthAnswers answers;

    public ProviderServices(
        ShiftAuthProviderOptions options,
        string issuer,
        AuthMaterialProtector protector,
        IHttpClientFactory http,
        ILogger<ProviderServices> logger,
        AuthAnswers answers)
    {
        this.options = options;
        this.logger = logger;
        this.answers = answers;

        Issuer = issuer;
        Protector = protector;
        proofs = protector.CreateProtector(ProofPurpose);

        if (options.Google.Enabled)
        {
            googleClient = ClientOf(options.Google, "Google");
            google = new(googleClient, http.CreateClient(ShiftAuthProviderOptions.HttpClientName));
        }

        if (options.Microsoft.Enabled)
        {
            microsoftClient = ClientOf(options.Microsoft, "Microsoft");
            microsoft = new(microsoftClient, http.CreateClient(ShiftAuthProviderOptions.HttpClientName));
        }

        options.RequireRedirectSettings();
    }

    /// <summary>The host's issuer, which a sign-in by redirect is bound to.</summary>
    public string Issuer { get; }

    /// <summary>The key of what a browser or an app carries.</summary>
    public AuthMaterialProtector Protector { get; }

    /// <summary>The app's page the browser goes to after the provider.</summary>
    public string ReturnUri => options.ReturnUri;

    /// <summary>Whether a browser may sign in at the provider and come back.</summary>
    public bool Redirects(AuthProvider provider) => OptionsOf(provider) is { Enabled: true, Redirect: true };

    /// <summary>The address registered at the provider, when the host set it.</summary>
    public string? RedirectUriOf(AuthProvider provider) => OptionsOf(provider).RedirectUri is { Length: > 0 } uri ? uri : null;

    /// <summary>The host's client at a provider that is on.</summary>
    public ProviderClient ClientOf(AuthProvider provider) => provider == AuthProvider.Google ? googleClient! : microsoftClient!;

    /// <summary>The token endpoint of a provider that is on.</summary>
    public IProviderTokenClient TokensOf(AuthProvider provider) => provider == AuthProvider.Google ? google! : microsoft!;

    /// <summary>The handle that completes a sign-in by redirect.</summary>
    public string Write(ProviderProof proof) => AuthSealedJson.Write(proofs, proof);

    /// <summary>What a handle says; null when it is none of this host's.</summary>
    public ProviderProof? Read(string handle) => AuthSealedJson.Read<ProviderProof>(proofs, handle, LongestHandle);

    /// <summary>Logs why a code could not be redeemed: the person only hears to try again.</summary>
    public void LogUnavailable(AuthProvider provider, Exception fault)
    {
        logger.LogError(fault, "The sign-in with {Provider} could not be completed, as it was out of reach.", provider);
    }

    /// <summary>Who the token is for, or a refusal.</summary>
    public async Task<ProviderIdentity> ReadAsync(AuthProvider provider, ProviderSignInRequest request, CancellationToken cancellationToken)
    {
        ProviderIdentity? identity;

        try
        {
            identity = provider == AuthProvider.Google
                ? await google!.ValidateAsync(request.IdToken, request.Nonce, cancellationToken)
                : await microsoft!.ValidateAsync(request.IdToken, request.Nonce, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A wrong token is an answer and not an exception: what is left is the provider's keys out of reach.
            logger.LogError(exception, "The signing keys of {Provider} could not be read.", provider);

            throw answers.Refuse(AuthResultCode.Unavailable);
        }

        return identity ?? throw answers.Refuse(AuthResultCode.ProviderTokenRefused);
    }

    private ShiftAuthProviderClientOptions OptionsOf(AuthProvider provider) => provider == AuthProvider.Google ? options.Google : options.Microsoft;

    // The secret is for redeeming a code, so only a sign-in by redirect needs one.
    private static ProviderClient ClientOf(ShiftAuthProviderClientOptions options, string name)
    {
        if (string.IsNullOrWhiteSpace(options.ClientId))
            throw new InvalidOperationException($"Sign-in with {name} is on but has no ClientId: set it on Providers.{name}.");

        return new(options.ClientId, options.ClientSecret) { AppClientIds = [.. options.AppClientIds] };
    }
}
