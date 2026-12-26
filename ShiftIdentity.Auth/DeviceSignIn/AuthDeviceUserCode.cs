using System.Security.Cryptography;

namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>
/// The code a device shows: 8 letters from the alphabet RFC 8628 suggests, without vowels, so no words form, and without
/// digits, shown as <c>XXXX-XXXX</c>. That is about 2^34.6 codes. It is read without regard to case, dashes or spaces.
/// </summary>
public static class AuthDeviceUserCode
{
    public const string Alphabet = "BCDFGHJKLMNPQRSTVWXZ";

    public const int Length = 8;

    /// <summary>A new code, in its stored form.</summary>
    internal static string Create() => RandomNumberGenerator.GetString(Alphabet, Length);

    /// <summary>The code in its stored form, 8 capital letters; null when the input cannot be one.</summary>
    public static string? Normalize(string? value)
    {
        if (value is null || value.Length > 64)
            return null;

        var letters = string.Concat(value.Where(x => x != '-' && !char.IsWhiteSpace(x)).Select(char.ToUpperInvariant));

        return letters.Length == Length && letters.All(Alphabet.Contains) ? letters : null;
    }

    /// <summary>The code as the device and the phone show it.</summary>
    public static string Format(string normalized) => normalized[..4] + "-" + normalized[4..];
}
