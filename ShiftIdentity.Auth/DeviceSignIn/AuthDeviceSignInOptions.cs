namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>Which devices may ask, what they are told, and how many requests one address may send.</summary>
public sealed class AuthDeviceSignInOptions
{
    /// <summary>
    /// The kinds of devices that may ask for a code, by the ID they send, with the name the phone shows for them, such as
    /// <c>lobby-screen</c> and <c>Lobby screen</c>. The ID is no secret.
    /// </summary>
    public required IReadOnlyDictionary<string, string> Clients { get; init; }

    /// <summary>The address of the page that takes the code. The device shows it, and a QR code of it with the code.</summary>
    public required string VerificationUri { get; init; }

    /// <summary>How long a code works, for approving and collecting together.</summary>
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How many seconds a device waits between two polls.</summary>
    public int Interval { get; init; } = 5;

    /// <summary>The window of the limits below.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How many codes one address may ask for.</summary>
    public int StartsPerAddress { get; init; } = 60;

    /// <summary>How often one address may look a code up, approve one or deny one.</summary>
    public int LookupsPerAddress { get; init; } = 60;

    /// <summary>
    /// How many codes that match nothing one address may type. The codes are short, so guessing is limited more than looking up.
    /// </summary>
    public int UnknownUserCodesPerAddress { get; init; } = 10;

    /// <summary>How many polls with an unknown device code one address may send. A device with its own code is never limited by it.</summary>
    public int UnknownDeviceCodesPerAddress { get; init; } = 30;
}
