using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>The shared sign-in by redirect, for the package's own accounts.</summary>
/// <param name="providers">The host's providers.</param>
/// <param name="operations">The clock.</param>
internal sealed class AccountProviderRedirectFlow(ProviderServices providers, AuthOperations operations)
    : AuthProviderRedirectFlow<AuthProviderState>(providers.Protector)
{
    protected override DateTimeOffset Now => operations.Now;

    protected override string Client => providers.Issuer;

    /// <summary>The provider's address for a sign-in that the challenge's verifier completes.</summary>
    public string Start(AuthProvider provider, string challenge, string redirectUri)
    {
        var secrets = ProviderAuthorization.Create();

        var state = Write(new(
            challenge,
            secrets.Nonce,
            secrets.Verifier,
            (Now + Lifetime).ToUnixTimeSeconds(),
            Client,
            provider));

        var clientID = providers.ClientOf(provider).ClientId;

        return provider == AuthProvider.Google
            ? GoogleLogin.AuthorizeUrl(clientID, state, secrets.Nonce, secrets.Challenge, redirectUri)
            : MicrosoftLogin.AuthorizeUrl(clientID, state, secrets.Nonce, secrets.Challenge, redirectUri);
    }
}

/// <summary>
/// Who the provider said the person is, between the browser's return and the completion. The app holds it encrypted, so the host
/// stores nothing for a sign-in that nobody completes.
/// </summary>
/// <param name="Provider">The provider.</param>
/// <param name="Directory">Its directory of the person.</param>
/// <param name="Subject">Its identifier of the person there.</param>
/// <param name="Email">Its email of the person.</param>
/// <param name="EmailVerified">Whether it vouches for the email.</param>
/// <param name="PersonalAccount">Whether the account there is a personal one.</param>
/// <param name="CodeChallenge">The challenge whose verifier completes the sign-in.</param>
/// <param name="ExpiresAt">When it stops working.</param>
internal sealed record ProviderProof(
    AuthProvider Provider,
    string Directory,
    string Subject,
    string? Email,
    bool EmailVerified,
    bool PersonalAccount,
    string CodeChallenge,
    DateTimeOffset ExpiresAt)
{
    /// <summary>How long the app has to complete the sign-in.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public ProviderIdentity Identity => new(Directory, Subject, Email, EmailVerified, PersonalAccount);
}
