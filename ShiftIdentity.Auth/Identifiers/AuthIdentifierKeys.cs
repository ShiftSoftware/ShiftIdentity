using ShiftSoftware.ShiftEntity.Core.Phones;

namespace ShiftSoftware.ShiftIdentity.Auth.Identifiers;

/// <summary>
/// Turns an identifier as typed into the key it is stored and found by. A username or an email is trimmed and upper-cased
/// in the invariant culture, as ShiftIdentity's lookup keys are; a phone goes through ShiftEntity's phone number service,
/// so two spellings of one number are one key. The host passes the same phone settings it validates and stores with.
/// </summary>
public sealed class AuthIdentifierKeys
{
    /// <summary>The longest key.</summary>
    public const int MaxKeyLength = 255;

    private readonly IPhoneNumberService? phones;

    /// <param name="phones">ShiftEntity's phone number service; needed only for phone identifiers.</param>
    public AuthIdentifierKeys(IPhoneNumberService? phones = null)
    {
        this.phones = phones;
    }

    /// <summary>The key of <paramref name="value"/>, or null when it is not an identifier of the kind.</summary>
    /// <exception cref="InvalidOperationException">A phone, without a phone number service.</exception>
    public string? Normalize(AuthIdentifierKind kind, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var key = kind switch
        {
            AuthIdentifierKind.Username or AuthIdentifierKind.Email => value.Trim().ToUpperInvariant(),
            AuthIdentifierKind.Phone => Phone(value),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown identifier kind."),
        };

        return key is { Length: > 0 and <= MaxKeyLength } ? key : null;
    }

    private string? Phone(string value)
    {
        if (phones is null)
            throw new InvalidOperationException("Phone identifiers need ShiftEntity's phone number service (AddShiftPhoneNumbers).");

        return phones.TryNormalize(value, out var normalized, out _) ? normalized : null;
    }
}
