using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

/// <summary>
/// One signed-in device of a user: the package's session row, with what the sign-in proved, so that a refresh checks the
/// same things the signed refresh token carried before (the client, the app, the provider, MFA, the factor and the
/// policy). <see cref="AuthSession{T}.AccountID"/> is the user, <see cref="AuthSession{T}.SecurityVersion"/> the user's
/// security version at sign-in. Not temporal, and not part of CRUD DTOs or replication.
/// </summary>
public sealed class UserSession : AuthSession<UserSession>
{
    /// <summary>The client the session was issued to: the authority's own, or an app's ID.</summary>
    public string ClientID { get; set; } = "";

    /// <summary>The access token's audience.</summary>
    public string Audience { get; set; } = "";

    /// <summary>A session of an external app, which signed in through an app code.</summary>
    public bool External { get; set; }

    /// <summary>The app's binding (its ID, AppId and return address) when the session is an app's.</summary>
    public string? AppBinding { get; set; }

    /// <summary>The provider the user signed in with; null for a password sign-in.</summary>
    public SignInProvider? Provider { get; set; }

    /// <summary>The Microsoft tenant (<c>tid</c>) of a Microsoft sign-in held to a trusted tenant.</summary>
    public string? Tenant { get; set; }

    /// <summary>The provider authenticated the person again, for an administrator confirmation.</summary>
    public bool ProviderConfirmed { get; set; }

    /// <summary>The sign-in satisfied MFA.</summary>
    public bool MfaSatisfied { get; set; }

    /// <summary>The user's factor generation at sign-in: a new factor ends the session.</summary>
    public long FactorGeneration { get; set; }

    /// <summary>The authentication policy's revision at sign-in: a new revision ends the session.</summary>
    public long PolicyRevision { get; set; }

    /// <summary>When the person proved who they are (the access token's <c>auth_time</c>).</summary>
    public DateTimeOffset AuthenticatedAt { get; set; }

    /// <summary>The deadline of a session exchanged from a refresh token of the old format, as before.</summary>
    public DateTimeOffset? LegacyCompatibilityExpiresAt { get; set; }

    /// <summary>The browser or app that signed in (its User-Agent, at most 512 characters), to name the device in the list.</summary>
    public string? UserAgent { get; set; }
}

/// <summary>
/// Why ShiftIdentity ended a session, beyond the package's reasons: a refresh ran the admission checks and one no longer
/// holds.
/// </summary>
public static class UserSessionEnds
{
    /// <summary>The authentication policy has a new revision.</summary>
    public const SessionRevokeReason PolicyChanged = SessionRevokeReason.HostReasons;

    /// <summary>The user's MFA factor changed.</summary>
    public const SessionRevokeReason FactorChanged = SessionRevokeReason.HostReasons + 1;

    /// <summary>The app the session belongs to changed or was removed.</summary>
    public const SessionRevokeReason AppChanged = SessionRevokeReason.HostReasons + 2;

    /// <summary>The user may no longer sign in the way the session did (held to a trusted Microsoft tenant).</summary>
    public const SessionRevokeReason SignInMethodRefused = SessionRevokeReason.HostReasons + 3;
}
