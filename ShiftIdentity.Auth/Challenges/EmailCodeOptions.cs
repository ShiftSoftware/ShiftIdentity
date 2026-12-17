namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>How a host's email codes behave: 10 minutes a code, as an email may take longer to arrive than an SMS.</summary>
public sealed class EmailCodeOptions : AuthCodeOptions
{
    public EmailCodeOptions()
    {
        Lifetime = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// The codes one email address may be sent in a <see cref="AuthCodeOptions.SendWindow"/>, all purposes together. 5 by
    /// default.
    /// </summary>
    public int SendsPerEmail { get; set; } = 5;

    internal override OneTimeCodeNames Names => new(
        "Email codes",
        "email-code:",
        "email-code-send",
        "email-code-send-address",
        SendsPerEmail,
        e => new EmailCodeUnavailableException("Email codes unavailable.", e));
}
