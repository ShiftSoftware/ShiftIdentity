namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// The host's service that delivers phone codes (SMS, a messaging app, a voice call). It works in one of two modes:
/// it only delivers the code the package made, and the package checks it; or it makes and checks its own codes, as some
/// messaging services do, and the package keeps the rest (resend wait, attempt limit, expiry, single use, send limits).
/// </summary>
public interface IPhoneCodeProvider
{
    /// <summary>
    /// True when the provider makes and checks its own codes: <see cref="SendAsync"/> gets no code and
    /// <see cref="CheckAsync"/> answers. False when it only delivers the code in <see cref="PhoneCodeMessage.Code"/>.
    /// </summary>
    bool ChecksCodes { get; }

    /// <summary>
    /// Sends a code to <see cref="PhoneCodeMessage.Phone"/>. False when it could not be sent (the number cannot receive
    /// it, or the service refused); the caller may then ask for a new code at once.
    /// </summary>
    Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="code"/> is the code the provider sent to <paramref name="phone"/> for
    /// <paramref name="purpose"/>. Called only when <see cref="ChecksCodes"/> is true.
    /// </summary>
    Task<bool> CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This provider only delivers codes; the package checks them.");
}

/// <summary>One code to send.</summary>
/// <param name="Purpose">What the code is for, as the host named it (for example <c>sign-in</c>), for the message's text.</param>
/// <param name="Phone">The number to send to, as the caller normalised it.</param>
/// <param name="Code">The code to deliver; null when the provider makes its own (<see cref="IPhoneCodeProvider.ChecksCodes"/>).</param>
/// <param name="ExpiresAt">When the code stops being accepted, for the message's text.</param>
public sealed record PhoneCodeMessage(string Purpose, string Phone, string? Code, DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// What the host passed with the request (<see cref="PhoneCodeRequest.Context"/>), untouched: the message's language,
    /// the channel the person chose, or anything else its provider needs.
    /// </summary>
    public object? Context { get; init; }
}
