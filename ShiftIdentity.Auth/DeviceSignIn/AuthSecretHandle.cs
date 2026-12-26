using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>
/// A secret that names a stored row, <c>{id}.{32 random bytes}</c>. The row keeps only its digest under the host's key, so a
/// copy of the table gives nobody a working one.
/// </summary>
internal static class AuthSecretHandle
{
    private const int SecretLength = 32;
    private const int Length = 32 + 1 + 43;

    public static (string Handle, byte[] Digest) Create(Guid id, byte[] key)
    {
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretLength));

        return ($"{id:N}.{secret}", DigestOf(key, id, secret));
    }

    /// <summary>The row a handle names and the digest to compare with the row's; false when it is not written as one.</summary>
    public static bool TryRead(string? handle, byte[] key, out Guid id, out byte[] digest)
    {
        id = default;
        digest = [];

        if (handle is not { Length: Length } || handle[32] != '.' || !Guid.TryParseExact(handle[..32], "N", out id))
            return false;

        var secret = handle[33..];

        try
        {
            var bytes = Base64Url.DecodeFromChars(secret);

            // One spelling for each secret.
            if (bytes.Length != SecretLength || Base64Url.EncodeToString(bytes) != secret)
                return false;
        }
        catch (FormatException)
        {
            return false;
        }

        digest = DigestOf(key, id, secret);

        return true;
    }

    private static byte[] DigestOf(byte[] key, Guid id, string secret) =>
        HMACSHA256.HashData(key, Encoding.ASCII.GetBytes($"{id:N}.{secret}"));
}
