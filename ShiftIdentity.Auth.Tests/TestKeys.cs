using System.Security.Cryptography;

namespace ShiftIdentity.Auth.Tests;

/// <summary>RSA keys in the Base64 PKCS#1 form ShiftIdentity's settings use. Generated once per test run.</summary>
internal static class TestKeys
{
    public static readonly KeyPair First = KeyPair.Create();
    public static readonly KeyPair Second = KeyPair.Create();
    public static readonly KeyPair Stranger = KeyPair.Create();

    internal sealed record KeyPair(string PrivateBase64, string PublicBase64)
    {
        public static KeyPair Create()
        {
            using var rsa = RSA.Create(2048);
            return new(Convert.ToBase64String(rsa.ExportRSAPrivateKey()), Convert.ToBase64String(rsa.ExportRSAPublicKey()));
        }
    }
}
