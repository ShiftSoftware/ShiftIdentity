namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>How a host's phone codes behave. Every value has a default except <see cref="Secret"/>.</summary>
public sealed class PhoneCodeOptions
{
    /// <summary>
    /// A key of the host's that no client knows, at least 32 bytes: the table keys and the code digests are made with it,
    /// so neither a number nor a code can be read or guessed from a copy of the database.
    /// </summary>
    public byte[] Secret { get; set; } = [];

    /// <summary>The digits of a code the package makes. 4 to 10; 6 by default.</summary>
    public int CodeLength { get; set; } = 6;

    /// <summary>How long a code is accepted. 5 minutes by default.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long after a send a new code may be sent to the same number for the same purpose. 1 minute by default.</summary>
    public TimeSpan ResendWait { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The checks one code allows, the right one included. 5 by default; a new code starts again.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>The window the send limits count in. 1 hour by default.</summary>
    public TimeSpan SendWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The codes one number may be sent in a <see cref="SendWindow"/>, all purposes together. 5 by default.</summary>
    public int SendsPerPhone { get; set; } = 5;

    /// <summary>
    /// The codes one caller address (an IP address) may ask for in a <see cref="SendWindow"/>, to any numbers. 20 by
    /// default. Counted only when the request names the address.
    /// </summary>
    public int SendsPerAddress { get; set; } = 20;

    /// <exception cref="InvalidOperationException">A value is out of range.</exception>
    internal void Validate()
    {
        if (Secret is null || Secret.Length < 32)
            throw new InvalidOperationException("Phone codes need a secret of at least 32 bytes.");

        if (CodeLength is < 4 or > 10)
            throw new InvalidOperationException("A phone code has 4 to 10 digits.");

        if (Lifetime <= TimeSpan.Zero || ResendWait < TimeSpan.Zero || SendWindow <= TimeSpan.Zero)
            throw new InvalidOperationException("The code lifetime and the send window must be longer than zero, and the resend wait not negative.");

        if (MaxAttempts < 1 || SendsPerPhone < 1 || SendsPerAddress < 1)
            throw new InvalidOperationException("The attempt and send limits must be at least 1.");
    }
}
