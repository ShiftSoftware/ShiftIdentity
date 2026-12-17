using Microsoft.EntityFrameworkCore;

namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// Emails one-time codes and checks them, by the same rules as <see cref="PhoneCodes"/> and in the same tables: a code per
/// address and purpose, accepted once, until it expires or has had its attempts; a resend wait; send limits per address
/// and per caller.
/// </summary>
/// <remarks>
/// Each call saves in transactions of its own, so the context must have no pending changes and no open transaction, and
/// nothing the call reads stays tracked.
/// </remarks>
public sealed class EmailCodes
{
    private readonly IEmailCodeProvider provider;
    private readonly OneTimeCodes codes;

    /// <param name="db">The host's context, whose model has the code table and the throttle table.</param>
    /// <param name="provider">Delivers the codes, and checks them when it makes its own.</param>
    /// <param name="options">The limits and the secret.</param>
    /// <exception cref="InvalidOperationException">An option is out of range, or the model lacks a table.</exception>
    public EmailCodes(DbContext db, IEmailCodeProvider provider, EmailCodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);

        this.provider = provider;

        codes = new(db, options.Names, options);
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets a clock of its own.</summary>
    internal TimeProvider Clock
    {
        get => codes.Clock;
        set => codes.Clock = value;
    }

    /// <summary>
    /// Emails a new code for <see cref="EmailCodeRequest.Purpose"/> to <see cref="EmailCodeRequest.Email"/>; the code sent
    /// before it for the same purpose stops being accepted.
    /// </summary>
    /// <exception cref="EmailCodeUnavailableException">The database could not be read or written.</exception>
    public async Task<EmailCodeSendResult> SendAsync(EmailCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Task<bool> Deliver(string? code, DateTimeOffset expiresAt)
        {
            var message = new EmailCodeMessage(request.Purpose, AddressOf(request.Email), code, expiresAt) { Context = request.Context };

            return provider.SendAsync(message, cancellationToken);
        }

        var sent = await codes.SendAsync(
            new(request.Purpose, KeyOf(request.Email), request.Address, provider.ChecksCodes, request.Deliver ? Deliver : null),
            cancellationToken);

        return new((EmailCodeSendStatus)sent.Status, sent.ResendAfter, sent.ExpiresAt);
    }

    /// <summary>
    /// Checks <paramref name="code"/> against the last code sent to <paramref name="email"/> for
    /// <paramref name="purpose"/>. Every check counts as an attempt, the right one included; an accepted code is used and
    /// never accepted again.
    /// </summary>
    /// <exception cref="EmailCodeUnavailableException">The database could not be read or written.</exception>
    public async Task<EmailCodeCheckResult> CheckAsync(string purpose, string email, string code, CancellationToken cancellationToken)
    {
        var result = await codes.CheckAsync(
            purpose,
            KeyOf(email),
            code,
            provider.ChecksCodes ? entered => provider.CheckAsync(purpose, AddressOf(email), entered, cancellationToken) : null,
            cancellationToken);

        return new((EmailCodeCheckStatus)result.Status, result.AttemptsLeft);
    }

    // As AuthIdentifierKeys makes an email's key, so one account's address is one destination however it is typed.
    private static string KeyOf(string email)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        return email.Trim().ToUpperInvariant();
    }

    // Upper-casing makes some other letters equal to plain ones ('ſ' becomes 'S'), so an address can match an account's and
    // still be someone else's mailbox. Such a code goes to the plain spelling.
    private static string AddressOf(string email)
    {
        var typed = email.Trim();
        var plain = KeyOf(email).ToLowerInvariant();

        return typed.ToLowerInvariant() == plain ? typed : plain;
    }
}
