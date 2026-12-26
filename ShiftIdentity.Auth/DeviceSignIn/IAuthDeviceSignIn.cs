namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>Where a device sign-in stands.</summary>
public enum AuthDeviceSignInState
{
    /// <summary>The device shows its code, and nobody has decided yet.</summary>
    Pending = 1,

    /// <summary>An account was given to the device. The next poll gets its session.</summary>
    Approved = 2,

    /// <summary>Somebody who saw the code refused it.</summary>
    Denied = 3,

    /// <summary>The device has its session. Both codes are gone.</summary>
    Consumed = 4,

    /// <summary>The time passed first. Both codes are gone.</summary>
    Expired = 5,
}

/// <summary>
/// One device sign-in (the OAuth 2.0 device authorization grant, RFC 8628): a device without a keyboard asks for two codes,
/// a person approves the public one on a phone, and the device collects a session with the secret one. The host's own row
/// type implements it. The row is there before anyone approves it, so it has no account until then.
/// </summary>
/// <remarks>Both codes are stored only as keyed digests (<see cref="AuthDeviceCodes"/>).</remarks>
public interface IAuthDeviceSignIn
{
    Guid ID { get; set; }

    /// <summary>The digest of the secret device code. Null once the session was collected or the time passed, so it works once.</summary>
    byte[]? DeviceCodeDigest { get; set; }

    /// <summary>The digest of the code the device shows, unique among the rows that have one. Null as the other.</summary>
    byte[]? UserCodeDigest { get; set; }

    /// <summary>The kind of device that asked: a key of <see cref="AuthDeviceSignInOptions.Clients"/>.</summary>
    string ClientID { get; set; }

    AuthDeviceSignInState State { get; set; }

    /// <summary>The account the device signs in as; null until it is approved.</summary>
    long? AccountID { get; set; }

    /// <summary>The account's security version at the approval: another one now means its proof no longer holds.</summary>
    long? SecurityVersion { get; set; }

    /// <summary>The generation of the account's authenticator at the approval.</summary>
    long? FactorGeneration { get; set; }

    /// <summary>When the person who approved proved the account.</summary>
    DateTimeOffset? AuthenticatedAt { get; set; }

    DateTimeOffset CreatedAt { get; set; }

    /// <summary>When both codes stop working.</summary>
    DateTimeOffset ExpiresAt { get; set; }

    DateTimeOffset? ApprovedAt { get; set; }

    DateTimeOffset? LastPolledAt { get; set; }

    /// <summary>How many seconds the device waits between two polls. One that comes too early makes it longer.</summary>
    int Interval { get; set; }
}
