namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// The host's service that emails codes. It works in one of two modes, as <see cref="IPhoneCodeProvider"/> does: it only
/// delivers the code the package made, and the package checks it; or it makes and checks its own codes, and the package
/// keeps the rest (resend wait, attempt limit, expiry, single use, send limits).
/// </summary>
public interface IEmailCodeProvider
{
    /// <summary>
    /// True when the provider makes and checks its own codes: <see cref="SendAsync"/> gets no code and
    /// <see cref="CheckAsync"/> answers. False when it only delivers the code in <see cref="EmailCodeMessage.Code"/>.
    /// </summary>
    bool ChecksCodes => false;

    /// <summary>
    /// Emails a code to <see cref="EmailCodeMessage.Email"/>. False when it could not be sent; the caller may then ask for
    /// a new code at once.
    /// </summary>
    Task<bool> SendAsync(EmailCodeMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="code"/> is the code the provider sent to <paramref name="email"/> for
    /// <paramref name="purpose"/>. Called only when <see cref="ChecksCodes"/> is true.
    /// </summary>
    Task<bool> CheckAsync(string purpose, string email, string code, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This provider only delivers codes; the package checks them.");
}

/// <summary>One code to email.</summary>
/// <param name="Purpose">What the code is for, as the host named it (for example <c>sign-in</c>), for the message's text.</param>
/// <param name="Email">The address to send to.</param>
/// <param name="Code">The code to deliver; null when the provider makes its own (<see cref="IEmailCodeProvider.ChecksCodes"/>).</param>
/// <param name="ExpiresAt">When the code stops being accepted, for the message's text.</param>
public sealed record EmailCodeMessage(string Purpose, string Email, string? Code, DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// What the host passed with the request (<see cref="EmailCodeRequest.Context"/>), untouched: the message's language,
    /// or anything else its provider needs.
    /// </summary>
    public object? Context { get; init; }
}
