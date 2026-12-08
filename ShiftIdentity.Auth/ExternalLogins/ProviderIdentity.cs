namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>An external sign-in provider. The values are stored in the provider link table: never renumber them.</summary>
public enum AuthProvider
{
    Microsoft = 1,
    Google = 2,
}

/// <summary>
/// What a validated provider ID token says about the person: the provider's directory and its stable identifier of
/// the person there, the email and whether the provider vouches for it, and whether the account is a personal one.
/// It authorizes nothing by itself: which account it reaches is the host's decision.
/// </summary>
/// <param name="Directory">The Microsoft tenant ID (<c>tid</c>), or Google's issuer.</param>
/// <param name="Subject">The provider's stable identifier of the person in that directory: Microsoft's <c>oid</c>, Google's <c>sub</c>.</param>
/// <param name="Email">The token's email when it is a plain, well-formed address; null otherwise.</param>
/// <param name="EmailVerified">The provider vouches that the person holds <paramref name="Email"/>.</param>
/// <param name="PersonalAccount">A personal account (a personal Microsoft account, or a Google account outside Workspace) rather than a work or school one.</param>
public sealed record ProviderIdentity(string Directory, string Subject, string? Email, bool EmailVerified, bool PersonalAccount)
{
    /// <summary>When the person last authenticated at the provider (<c>auth_time</c>), when the token says.</summary>
    public DateTimeOffset? AuthenticatedAt { get; init; }

    /// <summary>
    /// A guest in the issuing directory (Microsoft: <c>idp</c> names another provider). Its session carries no tenant, so
    /// trusted-tenant rules never count it as that tenant's user.
    /// </summary>
    public bool Guest { get; init; }

    /// <summary>The tenant a Microsoft session carries: the issuing tenant, unless the account is a guest there.</summary>
    public string? SessionTenant(AuthProvider provider) => provider == AuthProvider.Microsoft && !Guest ? Directory : null;
}

/// <summary>The protocol boundary: redeems an authorization code and returns the validated identity, or null.</summary>
public interface IProviderTokenClient
{
    /// <summary>
    /// Redeems <paramref name="code"/> with the PKCE <paramref name="codeVerifier"/> and validates the ID token, which must
    /// carry <paramref name="nonce"/>. Null when the provider refuses the code or the token does not validate.
    /// </summary>
    Task<ProviderIdentity?> RedeemAsync(string code, string codeVerifier, string redirectUri, string nonce, CancellationToken cancellationToken);
}

/// <summary>The host's OAuth client at a provider.</summary>
/// <param name="ClientId">The client (application) ID. Surrounding spaces are ignored; a blank ID is refused.</param>
/// <param name="ClientSecret">The client secret.</param>
public sealed record ProviderClient(string ClientId, string ClientSecret)
{
    /// <summary>The client ID as the provider knows it.</summary>
    public string ClientId { get; } = Required(ClientId);

    /// <summary>
    /// The client IDs of the host's native apps at the same provider (an Android and an iOS client at Google), whose ID
    /// tokens the host also accepts. A native app's token names the app as its authorized party (<c>azp</c>) and, when the
    /// app asks for a token for the server, the server's <see cref="ClientId"/> as its audience. Surrounding spaces are
    /// ignored.
    /// </summary>
    public IReadOnlyList<string> AppClientIds { get; init; } = [];

    /// <summary>Every client ID whose tokens are accepted: the server's, then the apps'.</summary>
    internal IReadOnlyList<string> AcceptedClientIds => [ClientId, .. AppClientIds.Select(x => x.Trim()).Where(x => x.Length > 0)];

    // No token names a blank client as its audience, so a blank ID would refuse every sign-in without saying why.
    private static string Required(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId, nameof(ClientId));

        return clientId.Trim();
    }
}
