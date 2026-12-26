using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>
/// Makes and reads the two codes of a device sign-in, under a key of the host's: the secret one only the device holds, which
/// collects the session, and the public one it shows. Whoever photographs the screen has only the public one.
/// </summary>
internal sealed class AuthDeviceCodes(byte[] key)
{
    /// <summary>A new device code for a row, and its digest.</summary>
    public (string Code, byte[] Digest) CreateDeviceCode(Guid id) => AuthSecretHandle.Create(id, key);

    /// <summary>The row a device code names, and its digest; false when it is not written as one, as a user code is not.</summary>
    public bool TryReadDeviceCode(string? code, out Guid id, out byte[] digest) => AuthSecretHandle.TryRead(code, key, out id, out digest);

    /// <summary>The digest of a user code in its stored form.</summary>
    public byte[] DigestOf(string userCode) => HMACSHA256.HashData(key, Encoding.ASCII.GetBytes("device-user-code:" + userCode));

    /// <summary>Whether a stored digest is this one. A row whose codes are gone has none.</summary>
    public static bool Matches(byte[]? stored, byte[] digest) => stored is not null && CryptographicOperations.FixedTimeEquals(stored, digest);
}
