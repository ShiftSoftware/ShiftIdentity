using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Core.Models;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// The configured keys (<see cref="FactorProtectionSettings"/>) as the package's <see cref="AuthMaterialProtector"/>, with
/// the text form the security links and the provider state use.
/// </summary>
internal sealed class IdentityMaterialProtector
{
    internal IdentityMaterialProtector(FactorProtectionSettings settings)
        : this(new AuthMaterialProtector(settings?.ActiveKeyId!, settings?.Keys))
    {
    }

    private IdentityMaterialProtector(AuthMaterialProtector material)
    {
        Material = material;
    }

    /// <summary>The package's protector for this chain of purposes.</summary>
    internal AuthMaterialProtector Material { get; }

    internal IdentityMaterialProtector CreateProtector(string purpose) => new(Material.CreateProtector(purpose));

    internal byte[] Protect(byte[] plaintext) => Material.Protect(plaintext);

    internal byte[] Unprotect(byte[] ciphertext) => Material.Unprotect(ciphertext);

    internal string Protect(string plaintext)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);

        try
        {
            return WebEncoders.Base64UrlEncode(Protect(bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal string Unprotect(string ciphertext)
    {
        var bytes = Unprotect(WebEncoders.Base64UrlDecode(ciphertext));

        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
