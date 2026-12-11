using System.Globalization;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.Passwords;

/// <summary>Why a new password is refused.</summary>
public enum AuthPasswordFailure
{
    /// <summary>Shorter than <see cref="AuthPasswordPolicy.MinimumLength"/> characters, or missing.</summary>
    TooShort,

    /// <summary>Longer than <see cref="AuthPasswordPolicy.MaximumLength"/> characters.</summary>
    TooLong,

    /// <summary>Not valid Unicode text, or it contains a control character.</summary>
    InvalidText,

    /// <summary>A common password, one character repeated, or the username in a thin disguise.</summary>
    Blocked,

    /// <summary>The account's current password.</summary>
    SameAsCurrent,
}

/// <summary>
/// The rules for a new password; a sign-in still accepts a password set before them. Length counts Unicode characters after
/// normalisation to form C, so spaces and any script are allowed.
/// </summary>
/// <param name="additionalBlockedPasswords">The host's own passwords to refuse, besides the built-in list.</param>
public sealed class AuthPasswordPolicy(IEnumerable<string>? additionalBlockedPasswords = null)
{
    /// <summary>The fewest characters a new password has.</summary>
    public const int MinimumLength = 15;

    /// <summary>The most characters a new password has.</summary>
    public const int MaximumLength = 128;

    private readonly HashSet<string> blocked = new(
        BuiltInBlocked.Concat(additionalBlockedPasswords ?? []),
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] BuiltInBlocked =
    [
        "passwordpassword",
        "passwordpassword1",
        "passwordpassword123",
        "password12345678",
        "password123456789",
        "123456789012345",
        "1234567890123456",
        "12345678901234567890",
        "qwertyuiopasdfgh",
        "qwertyuiopasdfghjkl",
        "letmeinletmein123",
        "thisismypassword",
        "iloveyouiloveyou",
        "correct horse battery staple",
    ];

    /// <summary>
    /// Why <paramref name="password"/> may not become the password of the account named <paramref name="username"/>, or null
    /// when it may. Whether it is the current password is the caller's check (<see cref="AuthPasswordFailure.SameAsCurrent"/>).
    /// </summary>
    public AuthPasswordFailure? Validate(string? password, string username)
    {
        ArgumentNullException.ThrowIfNull(username);

        if (password is null)
            return AuthPasswordFailure.TooShort;

        // Cheap before normalising: no normalisation brings a text of twice the limit back within it.
        if (password.Length > MaximumLength * 2)
            return AuthPasswordFailure.TooLong;

        string normalized;

        try
        {
            normalized = password.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return AuthPasswordFailure.InvalidText;
        }

        var characters = normalized.EnumerateRunes().ToArray();

        if (characters.Length < MinimumLength)
            return AuthPasswordFailure.TooShort;

        if (characters.Length > MaximumLength)
            return AuthPasswordFailure.TooLong;

        if (characters.Any(x => Rune.GetUnicodeCategory(x) == UnicodeCategory.Control))
            return AuthPasswordFailure.InvalidText;

        return IsBlocked(normalized, characters, username.Normalize(NormalizationForm.FormC))
            ? AuthPasswordFailure.Blocked
            : null;
    }

    private bool IsBlocked(string normalized, Rune[] characters, string username)
    {
        string[] basedOnUsername =
        [
            username,
            username + "123",
            username + "123!",
            username + "password",
        ];

        return blocked.Contains(normalized)
            || characters.All(x => x == characters[0])
            || basedOnUsername.Contains(normalized, StringComparer.OrdinalIgnoreCase);
    }
}
