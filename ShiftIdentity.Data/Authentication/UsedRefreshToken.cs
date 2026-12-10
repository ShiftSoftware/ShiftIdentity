namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

/// <summary>
/// A refresh token issued without a session (before refresh token rotation was turned on, or while it was off) that has
/// been used once with rotation on. Each such token starts one session and is never used again. The row is kept apart from
/// the session, so the token stays used when its session ends, and is removed once the token has expired.
/// </summary>
public sealed class UsedRefreshToken
{
    public long ID { get; set; }

    /// <summary>The user the token belongs to.</summary>
    public long UserID { get; set; }

    /// <summary>HMAC-SHA256 of the token with the operation key: 32 bytes. The token itself is never stored.</summary>
    public byte[] TokenDigest { get; set; } = [];

    /// <summary>The session the token started; null when it was used to log out.</summary>
    public long? SessionID { get; set; }

    /// <summary>When the token was used.</summary>
    public DateTimeOffset UsedAt { get; set; }

    /// <summary>When the token expires: the row is not needed after it.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
