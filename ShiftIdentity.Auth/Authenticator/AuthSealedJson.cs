using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShiftSoftware.ShiftIdentity.Auth.Authenticator;

/// <summary>
/// A value that a client holds and sends back, encrypted under the host's key: the host stores nothing for it, and the client
/// cannot read or change it.
/// </summary>
public static class AuthSealedJson
{
    /// <summary>The value as text for a header, a body or an address.</summary>
    /// <param name="protector">The host's key, for this kind of value alone.</param>
    /// <param name="value">The value.</param>
    public static string Write<T>(AuthMaterialProtector protector, T value)
    {
        ArgumentNullException.ThrowIfNull(protector);

        var plain = JsonSerializer.SerializeToUtf8Bytes(value);

        try
        {
            return Base64Url.EncodeToString(protector.Protect(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// The value of a text; null when it is longer than <paramref name="maxLength"/>, when the host did not write it, or when it
    /// wrote it under a key it has since changed.
    /// </summary>
    /// <param name="protector">The key it was written with.</param>
    /// <param name="text">The text as the client sent it.</param>
    /// <param name="maxLength">The longest text there can be.</param>
    public static T? Read<T>(AuthMaterialProtector protector, string? text, int maxLength)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(protector);

        if (string.IsNullOrEmpty(text) || text.Length > maxLength || !Base64Url.IsValid(text))
            return null;

        try
        {
            var plain = protector.Unprotect(Base64Url.DecodeFromChars(text));

            try
            {
                return JsonSerializer.Deserialize<T>(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            return null;
        }
    }
}
