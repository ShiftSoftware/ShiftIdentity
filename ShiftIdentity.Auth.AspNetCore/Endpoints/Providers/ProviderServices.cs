using Microsoft.Extensions.Logging;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Checks the providers' ID tokens. One for the host, so a provider's signing keys are read once and kept. Registered only
/// while a provider is on.
/// </summary>
internal sealed class ProviderServices
{
    private readonly GoogleTokenClient? google;
    private readonly MicrosoftTokenClient? microsoft;
    private readonly ILogger<ProviderServices> logger;
    private readonly AuthAnswers answers;

    public ProviderServices(ShiftAuthProviderOptions options, IHttpClientFactory http, ILogger<ProviderServices> logger, AuthAnswers answers)
    {
        this.logger = logger;
        this.answers = answers;

        if (options.Google.Enabled)
            google = new(ClientOf(options.Google, "Google"), http.CreateClient(ShiftAuthProviderOptions.HttpClientName));

        if (options.Microsoft.Enabled)
            microsoft = new(ClientOf(options.Microsoft, "Microsoft"), http.CreateClient(ShiftAuthProviderOptions.HttpClientName));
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

    // A client secret is for redeeming a code on a server. An ID token that an app got needs none.
    private static ProviderClient ClientOf(ShiftAuthProviderClientOptions options, string name)
    {
        if (string.IsNullOrWhiteSpace(options.ClientId))
            throw new InvalidOperationException($"Sign-in with {name} is on but has no ClientId: set it on Providers.{name}.");

        return new(options.ClientId, "") { AppClientIds = [.. options.AppClientIds] };
    }
}
