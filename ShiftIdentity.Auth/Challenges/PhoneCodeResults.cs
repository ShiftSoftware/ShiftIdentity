namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>A request for a phone code.</summary>
/// <param name="Purpose">What the code is for, named by the host (for example <c>sign-in</c> or <c>add-phone</c>): a code
/// sent for one purpose is never accepted for another. At most 64 characters.</param>
/// <param name="Phone">The number, normalised by the caller (ShiftEntity's phone normalisation): two spellings of one
/// number that are not normalised to one string count as two numbers.</param>
public sealed record PhoneCodeRequest(string Purpose, string Phone)
{
    /// <summary>The caller's address (an IP address), to count sends per address; null or blank counts none.</summary>
    public string? Address { get; init => field = string.IsNullOrWhiteSpace(value) ? null : value; }

    /// <summary>Passed to the provider untouched (<see cref="PhoneCodeMessage.Context"/>): a language, a channel.</summary>
    public object? Context { get; init; }

    /// <summary>
    /// False counts and answers the send like any other and delivers nothing, and no code is accepted for it: for a number
    /// no account has, so that the answer does not say so.
    /// </summary>
    public bool Deliver { get; init; } = true;
}

/// <summary>What a send did.</summary>
public enum PhoneCodeSendStatus
{
    /// <summary>The code was sent.</summary>
    Sent = 1,

    /// <summary>A code was sent to this number for this purpose less than the resend wait ago; nothing was sent.</summary>
    ResendTooSoon = 2,

    /// <summary>The number or the address has had all the codes its window allows; nothing was sent.</summary>
    TooManySends = 3,

    /// <summary>The provider could not send it. A new code may be asked for at once.</summary>
    SendFailed = 4,
}

/// <summary>The outcome of a send.</summary>
/// <param name="Status">What the send did.</param>
/// <param name="ResendAfter">When a new code may be asked for; null when the limit of the window was reached.</param>
/// <param name="ExpiresAt">When the code sent stops being accepted; null when none was sent.</param>
public sealed record PhoneCodeSendResult(PhoneCodeSendStatus Status, DateTimeOffset? ResendAfter = null, DateTimeOffset? ExpiresAt = null);

/// <summary>What a check found.</summary>
public enum PhoneCodeCheckStatus
{
    /// <summary>The code is right. It is now used: it is never accepted again.</summary>
    Accepted = 1,

    /// <summary>The code is wrong. The attempt is counted.</summary>
    Wrong = 2,

    /// <summary>No unused code was sent to this number for this purpose (none, or the last one was used).</summary>
    NoCode = 3,

    /// <summary>The code's lifetime has passed; a new code is needed.</summary>
    Expired = 4,

    /// <summary>The code has had all its attempts; a new code is needed.</summary>
    TooManyAttempts = 5,
}

/// <summary>The outcome of a check.</summary>
/// <param name="Status">What the check found.</param>
/// <param name="AttemptsLeft">The checks the current code still allows, for a wrong code; null otherwise.</param>
public sealed record PhoneCodeCheckResult(PhoneCodeCheckStatus Status, int? AttemptsLeft = null)
{
    /// <summary>Whether the code was accepted.</summary>
    public bool Accepted => Status == PhoneCodeCheckStatus.Accepted;
}

/// <summary>
/// The code or send limits could not be read or written. A caller refuses the request rather than sending or accepting a
/// code unchecked.
/// </summary>
public sealed class PhoneCodeUnavailableException(string message, Exception innerException) : Exception(message, innerException);
