using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>What the browser carries to the provider and back, with what only the authority needs.</summary>
internal sealed record IdentityProviderState(string Challenge, string Nonce, string Verifier, long ExpiresAt, string Client, AuthProvider Provider)
    : AuthProviderState(Challenge, Nonce, Verifier, ExpiresAt, Client, Provider)
{
    /// <summary>The administrator confirmation a popup proves, instead of a sign-in of the login screen.</summary>
    public Guid? Confirmation { get; init; }

    /// <summary>The culture of the login screen, for the notice sent when this sign-in links a new provider account.</summary>
    public string? Language { get; init; }
}

/// <summary>
/// The shared sign-in by redirect with what is the authority's own: a return also proves an administrator to a popup, and only an
/// email the provider verified counts. One is made for each request.
/// </summary>
/// <param name="services">The authority's services.</param>
internal sealed class IdentityProviderRedirectFlow(IdentityAdmissionServices services)
    : AuthProviderRedirectFlow<IdentityProviderState>(services.FactorProtector.Material)
{
    protected override DateTimeOffset Now => services.Clock.GetUtcNow();

    protected override string Client => services.Client.ID;

    /// <summary>The provider's address for a sign-in of the login screen.</summary>
    internal string Start(ProviderSignIn signIn, string challenge, string? language, string redirectUri)
    {
        var secrets = ProviderAuthorization.Create();
        var state = StateOf(signIn, challenge, secrets, Now + Lifetime) with { Language = language };

        return signIn.AuthorizeUrl(Write(state), secrets.Nonce, secrets.Challenge, redirectUri);
    }

    /// <summary>The provider's address for the popup of an administrator confirmation, where the person signs in again.</summary>
    internal string StartConfirmation(ProviderSignIn signIn, Guid confirmation, string challenge, DateTimeOffset deadline, string redirectUri,
        string? loginHint, string? domainHint)
    {
        var secrets = ProviderAuthorization.Create();
        var state = StateOf(signIn, challenge, secrets, deadline) with { Confirmation = confirmation };

        return signIn.ConfirmationUrl(Write(state), secrets.Nonce, secrets.Challenge, redirectUri, loginHint, domainHint);
    }

    /// <summary>The person, with an email the provider verified; or the failure.</summary>
    internal async Task<(ProviderIdentity? Identity, AuthenticationFailure Failure)> ProveAsync(ProviderSignIn signIn, IdentityProviderState state,
        string? code, string? error, string redirectUri, CancellationToken cancellationToken)
    {
        var result = await RedeemAsync(signIn.Tokens, state, code, error, redirectUri, cancellationToken);

        return result switch
        {
            { Identity: { EmailVerified: true, Email: not null } identity } => (identity, default),
            { Identity: not null } => (null, AuthenticationFailure.ProviderEmailUnverified),
            { Status: AuthProviderReturnStatus.Expired } => (null, AuthenticationFailure.Expired),
            { Status: AuthProviderReturnStatus.Unavailable } => (null, AuthenticationFailure.Unavailable),
            _ => (null, AuthenticationFailure.InvalidGrant),
        };
    }

    private IdentityProviderState StateOf(ProviderSignIn signIn, string challenge, ProviderAuthorization secrets, DateTimeOffset expiresAt) => new(
        challenge,
        secrets.Nonce,
        secrets.Verifier,
        expiresAt.ToUnixTimeSeconds(),
        Client,
        (AuthProvider)signIn.Provider);
}
