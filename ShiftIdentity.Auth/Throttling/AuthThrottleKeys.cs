using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>Makes throttle bucket keys, so no address or identifier is stored in clear.</summary>
public static class AuthThrottleKeys
{
    /// <summary>
    /// The key of the bucket for <paramref name="value"/> in <paramref name="scope"/>: the HMAC-SHA256 of
    /// <c>"{scope}:{value}"</c> under <paramref name="secret"/>, as 64 upper-case hex characters.
    /// </summary>
    /// <param name="secret">A key of the host's that no client knows, so a key cannot be guessed from a value.</param>
    /// <param name="scope">What is being counted, for example <c>link</c> or <c>sign-in</c>: the same value counts separately in each scope.</param>
    /// <param name="value">What is counted, already normalised by the caller: an address, an account ID, an identifier.
    /// Two spellings of one value that the caller does not normalise to one string count separately.</param>
    public static string For(ReadOnlySpan<byte> secret, string scope, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(scope);
        ArgumentNullException.ThrowIfNull(value);

        if (secret.IsEmpty)
            throw new ArgumentException("The secret is empty.", nameof(secret));

        return Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(scope + ":" + value)));
    }
}
