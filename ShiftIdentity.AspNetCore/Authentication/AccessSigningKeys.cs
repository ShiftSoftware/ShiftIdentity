using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// The key ring for the access-token key a host configured, built once per key set rather than on every request.
/// Both issuers (<see cref="Services.TokenService"/> and <see cref="AdmissionTokenCodec"/>) sign through it.
/// </summary>
internal static class AccessSigningKeys
{
    private static readonly ConcurrentDictionary<string, SigningKeyRing> Rings = new(StringComparer.Ordinal);

    /// <exception cref="InvalidOperationException">A key is missing or malformed.</exception>
    internal static SigningKeyRing For(string privateKeyBase64, IEnumerable<string>? acceptedPublicKeysBase64)
    {
        var accepted = acceptedPublicKeysBase64?
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToArray() ?? [];

        // Keyed by a hash, so the dictionary holds no second copy of the private key's text.
        var keySet = privateKeyBase64 + "\n" + string.Join("\n", accepted);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keySet)));

        return Rings.GetOrAdd(id, _ =>
        {
            var options = new SigningKeyRingOptions { PrivateKeyBase64 = privateKeyBase64 };

            foreach (var key in accepted)
                options.AcceptedPublicKeysBase64.Add(key);

            return new SigningKeyRing(options);
        });
    }

    internal static SigningKeyRing For(byte[] privateKey, IEnumerable<string>? acceptedPublicKeysBase64) =>
        For(Convert.ToBase64String(privateKey), acceptedPublicKeysBase64);
}
