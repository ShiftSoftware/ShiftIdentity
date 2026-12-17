using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// How a host's sessions behave. Every limit is the host's to set: a host keeping its existing behaviour turns rotation
/// and each lifetime off.
/// </summary>
public sealed class AuthSessionOptions<TAccount> where TAccount : class, IAuthAccount
{
    /// <summary>The access token's issuer (<c>iss</c>).</summary>
    public string Issuer { get; set; } = "";

    /// <summary>The access token's audience (<c>aud</c>), or null for none; a blank value (an empty setting) counts as none.</summary>
    public string? Audience { get; set => field = string.IsNullOrWhiteSpace(value) ? null : value; }

    /// <summary>How long an access token lasts.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// True: every refresh returns a new refresh token, and an old one used again ends the session. The one just replaced
    /// still works for <see cref="ReuseGraceWindow"/>, and once after it while the new one has not been used, so a device
    /// that lost an answer stays signed in. Two lost answers in a row sign it out. False: the same refresh token keeps
    /// working. Either way the refresh token names its session and its own ID, whose hash the session holds, so turning
    /// rotation on or off signs nobody out.
    /// </summary>
    public bool RotateRefreshTokens { get; set; } = true;

    /// <summary>
    /// The secret that signs refresh tokens, at least 32 bytes; required. Keep it the same on every instance: changing it
    /// signs every device out, and so does renaming the session table or its schema, as the signature covers the name. A
    /// <see cref="RefreshTokenFormat"/> with a signing key of its own signs them instead. With rotation this secret also makes
    /// a new token's ID from the one it replaces (HMAC-SHA256), so two refreshes of one token at once (two tabs of one
    /// browser) get the same new token, and whichever answer the device keeps is the session's token.
    /// </summary>
    public byte[]? RefreshTokenKey { get; set; }

    /// <summary>
    /// How refresh tokens look: the signature, the issuer and audience, and the claim of the account. The default is the
    /// package's own format. Changing it signs every device out, as the tokens they hold are no longer accepted.
    /// </summary>
    public AuthRefreshTokenFormat RefreshTokenFormat { get; set; } = new();

    /// <summary>
    /// True: the host opens the transaction around every call that changes sessions, after its own locks, and commits,
    /// rolls back and retries it. It commits a refused refresh too: the refusal may have ended the session. The package takes
    /// its account lock inside it, saves the context (the host's pending changes with it) and leaves what it tracked tracked.
    /// A call outside a transaction is refused. False: each call runs in a transaction of its own, on a context with no
    /// pending changes.
    /// </summary>
    public bool HostTransactions { get; set; }

    /// <summary>
    /// How long the refresh token a rotation replaced refreshes any number of times, for a client that sent several
    /// refreshes at once. After it, the replaced token refreshes once more, if the new one has not been used and the refresh
    /// before did not need that too. With zero, two tabs that refresh at once count as a lost answer, so an app with several
    /// tabs signs out.
    /// </summary>
    public TimeSpan ReuseGraceWindow { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// With <see cref="RotateRefreshTokens"/> off, how long the refresh token still works that signing out the other devices
    /// replaced: a device that lost the answer gets the same new token again. A copy of the device (an app restored from a
    /// backup) still holding the old token after the window is signed out. With rotation on it is not used: the replaced
    /// token follows the rules of any refresh.
    /// </summary>
    public TimeSpan ReissueGraceWindow { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// True: a session's row is deleted when the session ends (a sign-out, a security change, a lifetime passed at its
    /// refresh), so the table holds only the devices still signed in, and a later refresh with its token finds no session.
    /// False: the row stays, marked ended with its reason, for a list of recent sign-outs, until the host removes it.
    /// </summary>
    public bool DeleteEndedSessions { get; set; }

    /// <summary>How long a refresh token lasts from its issue; null: it does not expire.</summary>
    public TimeSpan? RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How long a session lasts without a refresh; null: no idle limit.</summary>
    public TimeSpan? IdleTimeout { get; set; } = TimeSpan.FromDays(14);

    /// <summary>How long a session lasts from its sign-in whatever it does; null: no absolute limit.</summary>
    public TimeSpan? AbsoluteLifetime { get; set; } = TimeSpan.FromDays(90);

    /// <summary>The host's own claims for the access token.</summary>
    public IAuthClaims<TAccount>? Claims { get; set; }

    /// <summary>Reads the refresh tokens the host issued before it used the package.</summary>
    public ILegacyRefreshTokens? LegacyRefreshTokens { get; set; }

    internal Func<DbContext, long, CancellationToken, Task<long?>>? ReadSecurityVersion { get; private set; }

    /// <summary>
    /// Ends a session at its next refresh when the account's <see cref="IAuthSecurityState.SecurityVersion"/> has been
    /// raised since its sign-in. <typeparamref name="TState"/> is keyed by the account ID.
    /// </summary>
    public AuthSessionOptions<TAccount> UseSecurityState<TState>() where TState : class, IAuthSecurityState
    {
        ReadSecurityVersion = AuthSecurityStates.VersionReader<TState>();

        return this;
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Issuer))
            throw new InvalidOperationException("The session options need an issuer.");

        if (AccessTokenLifetime <= TimeSpan.Zero)
            throw new InvalidOperationException("The access token lifetime must be longer than zero.");

        if (ReuseGraceWindow < TimeSpan.Zero || ReissueGraceWindow < TimeSpan.Zero)
            throw new InvalidOperationException("A grace window cannot be negative.");

        if (RefreshTokenLifetime <= TimeSpan.Zero || IdleTimeout <= TimeSpan.Zero || AbsoluteLifetime <= TimeSpan.Zero)
            throw new InvalidOperationException("A session lifetime is either null (off) or longer than zero.");

        if (RefreshTokenKey is not { Length: >= 32 })
            throw new InvalidOperationException("The sessions need a refresh token key of at least 32 bytes.");

        if (RefreshTokenFormat is null)
            throw new InvalidOperationException("The sessions need a refresh token format.");

        RefreshTokenFormat.Validate();
    }
}

/// <summary>The host's claims for an access token, beyond the package's own.</summary>
public interface IAuthClaims<in TAccount> where TAccount : class, IAuthAccount
{
    /// <summary>
    /// The claims to add. A claim of a type the package writes itself (<c>sub</c>, <c>sid</c>, <c>jti</c>, <c>iat</c>,
    /// <c>nbf</c>, <c>exp</c>, <c>iss</c>, <c>aud</c>) is refused.
    /// </summary>
    ValueTask<IEnumerable<Claim>> GetClaimsAsync(TAccount account, long sessionID, CancellationToken cancellationToken);
}

/// <summary>
/// Reads a refresh token in the format the host issued before it used the package, so the tokens its clients hold keep
/// working.
/// </summary>
public interface ILegacyRefreshTokens
{
    /// <summary>The ID of the session the token belongs to, or null when it is not a valid token of the old format.</summary>
    ValueTask<long?> FindSessionAsync(string refreshToken, CancellationToken cancellationToken);
}
