using System.Collections.Generic;

namespace ShiftSoftware.ShiftIdentity.Core.Models;

public class TokenSettingsModel
{
    public string RSAPrivateKeyBase64 { get; set; } = default!;

    public string Issuer { get; set; } = default!;

    public string Audience { get; set; } = default!;

    public int ExpireSeconds { get; set; }

    /// <summary>
    /// Base64 PKCS#1 public keys whose access tokens stay accepted besides the signing key's, for rotating the key
    /// without signing anyone out. Empty unless a rotation is under way.
    /// </summary>
    public List<string> AcceptedRSAPublicKeysBase64 { get; set; } = new();
}
