using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

internal static class OperationCredential
{
    public static (Guid ID, string Handle, byte[] Digest) Create(byte[] key)
    {
        var id = Guid.NewGuid();
        var credential = Rotate(id, key);
        return (id, credential.Handle, credential.Digest);
    }

    internal static (string Handle, byte[] Digest) Rotate(Guid id, byte[] key) => AuthSecretHandle.Create(id, key);

    public static bool TryRead(string? handle, byte[] key, out Guid id, out byte[] digest) => AuthSecretHandle.TryRead(handle, key, out id, out digest);

    public static bool IsChallenge(string? challenge)
    {
        if (challenge is null || challenge.Length != 43) return false;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(challenge);
            return bytes.Length == 32 && WebEncoders.Base64UrlEncode(bytes) == challenge;
        }
        catch (FormatException) { return false; }
    }

    public static bool VerifyChallenge(string challenge, string verifier)
    {
        if (verifier.Length is < 43 or > 128 ||
            verifier.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.' and not '~')) return false;
        var actual = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(challenge));
    }
}
