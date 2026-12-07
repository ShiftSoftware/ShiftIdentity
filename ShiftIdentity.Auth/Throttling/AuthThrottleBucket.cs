namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>
/// A request budget in a fixed window, shared by every instance of a host through its database. The key is a digest
/// (<see cref="AuthThrottleKeys"/>): the table never holds an address or an identifier in clear.
/// </summary>
public sealed class AuthThrottleBucket
{
    /// <summary>The bucket's key, at most <see cref="AuthThrottle.MaxKeyLength"/> characters.</summary>
    public string Key { get; set; } = "";

    /// <summary>When the current window started.</summary>
    public DateTimeOffset WindowStart { get; set; }

    /// <summary>The requests counted in the current window; one past the limit once a refusal has been recorded.</summary>
    public int Count { get; set; }

    /// <summary>The row's version, which refuses a lost update where the database has no lock for the bucket.</summary>
    public byte[] RowVersion { get; set; } = [];
}
