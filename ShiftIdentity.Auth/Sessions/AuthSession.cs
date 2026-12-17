using ShiftSoftware.ShiftEntity.Core;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// One signed-in device of an account. A host derives its session entity from it and adds its own fields (push token,
/// platform, app version); it lists and signs out sessions through its normal CRUD.
/// </summary>
/// <remarks>
/// The refresh token is never stored, only the SHA-256 hash of its ID, so a copy of the database gives no token anyone can
/// use.
/// </remarks>
public abstract class AuthSession<T> : ShiftEntity<T> where T : AuthSession<T>
{
    /// <summary>The account the session belongs to.</summary>
    public long AccountID { get; set; }

    /// <summary>The device's own ID, as its app sends it; a new sign-in of the same device ends the old session.</summary>
    public string? DeviceID { get; set; }

    /// <summary>The hash of the current refresh token's ID. Null on a host's existing row until its first refresh.</summary>
    public byte[]? RefreshTokenHash { get; set; }

    /// <summary>The hash of the ID of the refresh token that was last replaced.</summary>
    public byte[]? PreviousRefreshTokenHash { get; set; }

    /// <summary>
    /// Until when the replaced token still refreshes, after signing out the other devices with rotation off, after the one
    /// retry of a lost answer, or after a refresh with a token that the current one was not made from. Null after a rotation: the replaced token then refreshes for a short window from
    /// <see cref="RotatedAt"/>, and once more after it while the new token has not been used. The rotation right after a
    /// retry sets it to the end of that window, as two lost answers in a row are not allowed.
    /// </summary>
    public DateTimeOffset? PreviousRefreshTokenValidUntil { get; set; }

    /// <summary>
    /// The SHA-256 hash of the host's key of a sign-in made before the host used the package, when the session adopted it
    /// (<see cref="AuthSessions{TSession, TAccount}.AdoptAsync"/>): every old token of that sign-in reaches this session.
    /// </summary>
    public byte[]? AdoptionKey { get; set; }

    /// <summary>When the session signed in.</summary>
    public DateTimeOffset SignedInAt { get; set; }

    /// <summary>When the refresh token was last replaced; null while the session has its first one.</summary>
    public DateTimeOffset? RotatedAt { get; set; }

    /// <summary>When the session last signed in or refreshed.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>When the session ends whatever it does; null when the host sets no absolute lifetime.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>The account's security version at sign-in; null when the host keeps no security state.</summary>
    public long? SecurityVersion { get; set; }

    /// <summary>When the session ended; null while it is live.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Why the session ended; set together with <see cref="RevokedAt"/>.</summary>
    public SessionRevokeReason? RevokeReason { get; set; }

    /// <summary>Guards every change of the row, so two changes at once cannot both win.</summary>
    public byte[] RowVersion { get; set; } = [];
}
