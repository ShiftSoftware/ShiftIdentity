namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// The one-time code last sent to one destination for one purpose (<see cref="PhoneCodes"/>, <see cref="EmailCodes"/>): when it was sent, until when
/// it is accepted, how many checks it has had and whether it was used. One row per destination and purpose: a new code
/// replaces the last one in place, so the table stays as small as the number of destinations recently sent to.
/// </summary>
/// <remarks>
/// Neither the destination nor the code is stored in clear: the key is a digest of the purpose and the destination, and the
/// code a digest under the host's secret. A copy of the table gives no phone number, no email address and no usable code.
/// </remarks>
public sealed class AuthChallenge
{
    /// <summary>The digest of the purpose and the destination (<see cref="Throttling.AuthThrottleKeys"/>, 64 characters).</summary>
    public string Key { get; set; } = "";

    /// <summary>
    /// The digest of the code, when the package made it. Null when the provider makes and checks its own codes
    /// (<see cref="IPhoneCodeProvider.ChecksCodes"/>). Random bytes, which no code matches, after a send that delivered nothing
    /// (<see cref="PhoneCodeRequest.Deliver"/>).
    /// </summary>
    public byte[]? CodeHash { get; set; }

    /// <summary>When the current code was sent.</summary>
    public DateTimeOffset SentAt { get; set; }

    /// <summary>The earliest time a new code may be sent, unless the current one has been used.</summary>
    public DateTimeOffset ResendAfter { get; set; }

    /// <summary>When the current code stops being accepted.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The checks of the current code so far, the right one included.</summary>
    public int Attempts { get; set; }

    /// <summary>When the current code was accepted; null while it is unused.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>The row's version, which refuses a lost update where the database has no lock for the row.</summary>
    public byte[] RowVersion { get; set; } = [];
}
