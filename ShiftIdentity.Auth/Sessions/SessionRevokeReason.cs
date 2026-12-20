namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>
/// Why a session ended. A host may record reasons of its own as values from <see cref="HostReasons"/> up (an account
/// blocked, a deletion requested); the package stores and returns them unchanged.
/// </summary>
public enum SessionRevokeReason
{
    /// <summary>The device signed itself out.</summary>
    SignedOut = 1,

    /// <summary>The account signed this device out from another one.</summary>
    SignedOutByAccount = 2,

    /// <summary>The account signed out every device but the one it was using.</summary>
    SignedOutOthers = 3,

    /// <summary>The account signed out every device.</summary>
    SignedOutEverywhere = 4,

    /// <summary>
    /// A refresh token the session had replaced was used again, other than to ask for a lost answer: someone may hold a copy.
    /// </summary>
    RefreshTokenReused = 5,

    /// <summary>The same device signed in again, which started a new session.</summary>
    SignedInAgain = 6,

    /// <summary>The session or its refresh token reached the end of its lifetime.</summary>
    Expired = 7,

    /// <summary>The session was not used for longer than the idle timeout.</summary>
    Idle = 8,

    /// <summary>The account's security version was raised after the session signed in.</summary>
    SecurityVersionChanged = 9,

    /// <summary>An administrator signed the session out.</summary>
    Administrator = 10,

    /// <summary>The account can no longer sign in (blocked or deleted).</summary>
    AccountUnavailable = 11,

    /// <summary>The first value a host may use for a reason of its own.</summary>
    HostReasons = 100,
}
