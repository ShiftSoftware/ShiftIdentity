namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>How a host's one-time codes behave, however they are sent. Every value has a default except <see cref="Secret"/>.</summary>
public abstract class AuthCodeOptions
{
    private protected AuthCodeOptions()
    {
    }

    /// <summary>
    /// A key of the host's that no client knows, at least 32 bytes: the table keys and the code digests are made with it,
    /// so neither a number, an address nor a code can be read or guessed from a copy of the database.
    /// </summary>
    public byte[] Secret { get; set; } = [];

    /// <summary>The digits of a code the package makes. 4 to 10; 6 by default.</summary>
    public int CodeLength { get; set; } = 6;

    /// <summary>How long a code is accepted.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long after a send a new code may be sent to the same place for the same purpose. 1 minute by default.</summary>
    public TimeSpan ResendWait { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The checks one code allows, the right one included. 5 by default; a new code starts again.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>The window the send limits count in. 1 hour by default.</summary>
    public TimeSpan SendWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// The codes one caller address (an IP address) may ask for in a <see cref="SendWindow"/>, to anyone. 20 by default.
    /// Counted only when the request names the address.
    /// </summary>
    public int SendsPerAddress { get; set; } = 20;

    /// <summary>The stored names and the messages of this kind of code.</summary>
    internal abstract OneTimeCodeNames Names { get; }

    /// <exception cref="InvalidOperationException">A value is out of range.</exception>
    internal void Validate(OneTimeCodeNames names)
    {
        if (Secret is null || Secret.Length < 32)
            throw new InvalidOperationException($"{names.Title} need a secret of at least 32 bytes.");

        if (CodeLength is < 4 or > 10)
            throw new InvalidOperationException($"{names.Title} have 4 to 10 digits.");

        if (Lifetime <= TimeSpan.Zero || ResendWait < TimeSpan.Zero || SendWindow <= TimeSpan.Zero)
            throw new InvalidOperationException($"{names.Title}: the lifetime and the send window must be longer than zero, and the resend wait not negative.");

        if (MaxAttempts < 1 || names.SendsPerDestination < 1 || SendsPerAddress < 1)
            throw new InvalidOperationException($"{names.Title}: the attempt and send limits must be at least 1.");
    }
}

/// <summary>How a host's phone codes behave: 5 minutes a code, unless the host says otherwise.</summary>
public sealed class PhoneCodeOptions : AuthCodeOptions
{
    /// <summary>
    /// The codes one number may be sent in a <see cref="AuthCodeOptions.SendWindow"/>, all purposes together. 5 by default.
    /// </summary>
    public int SendsPerPhone { get; set; } = 5;

    internal override OneTimeCodeNames Names => new(
        "Phone codes",
        "phone-code:",
        "phone-code-send",
        "phone-code-send-address",
        SendsPerPhone,
        e => new PhoneCodeUnavailableException("Phone codes unavailable.", e));
}
