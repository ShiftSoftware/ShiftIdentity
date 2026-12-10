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
    /// True: every refresh returns a new refresh token, and the replaced one used again after
    /// <see cref="ReuseGraceWindow"/> ends the session. False: the same refresh token keeps working. Either way each
    /// session holds the hash of the token its device holds, so turning rotation on later signs nobody out.
    /// </summary>
    public bool RotateRefreshTokens { get; set; } = true;

    /// <summary>
    /// The secret a new refresh token is derived from the one it replaces with (HMAC-SHA256), at least 32 bytes; needed
    /// with rotation and to adopt old tokens (<see cref="AuthSessions{TSession, TAccount}.AdoptAsync"/>). Two refreshes of
    /// one token at once (two tabs of one browser) then get the same new token, so whichever answer the device keeps is
    /// the session's token.
    /// </summary>
    public byte[]? RefreshTokenKey { get; set; }

    /// <summary>
    /// True: the host opens the transaction around every call that changes sessions, after its own locks, and commits,
    /// rolls back and retries it; the package takes its account lock inside it, saves the context (the host's pending
    /// changes with it) and leaves what it tracked tracked. A call outside a transaction is refused. False: each call runs
    /// in a transaction of its own, on a context with no pending changes.
    /// </summary>
    public bool HostTransactions { get; set; }

    /// <summary>
    /// How long the refresh token a rotation replaced still refreshes, for a client that sent two refreshes at once.
    /// </summary>
    public TimeSpan ReuseGraceWindow { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the refresh token a re-key replaced still refreshes, whatever <see cref="RotateRefreshTokens"/> says: a
    /// device that signed out the others and lost the response keeps its session. A copy of the device (an app restored
    /// from a backup) still holding the old token after the window is signed out.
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

        if (RefreshTokenKey is { Length: < 32 })
            throw new InvalidOperationException("The refresh token key has at least 32 bytes.");

        if (RotateRefreshTokens && RefreshTokenKey is null)
            throw new InvalidOperationException("Rotating refresh tokens needs a refresh token key.");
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
