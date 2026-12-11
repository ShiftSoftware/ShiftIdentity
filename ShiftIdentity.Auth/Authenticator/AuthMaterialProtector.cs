using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.Authenticator;

/// <summary>
/// Protects secrets a host stores (an authenticator's secret) with AES-GCM under keys the host configures. The envelope
/// is <c>SIM1</c>, the key ID's length and the key ID, a 12-byte nonce, a 16-byte tag and the ciphertext; the purposes
/// (this protector's chain, from <see cref="CreateProtector"/>) and that header are the associated data, so an envelope
/// opens only under the key it names and the purposes it was made for. A key that is no longer active still opens what
/// it protected.
/// </summary>
public sealed class AuthMaterialProtector
{
    /// <summary>The first purpose of every chain: ShiftIdentity's, so the secrets it stored before the package still open.</summary>
    public const string RootPurpose = "ShiftIdentity.Material.v1";

    private const int NonceLength = 12;
    private const int TagLength = 16;

    private readonly string activeKeyId;
    private readonly IReadOnlyDictionary<string, byte[]> keys;
    private readonly string[] purposes;

    /// <param name="activeKeyId">The key new envelopes are made with: 1–64 letters, digits, <c>-</c> or <c>_</c>.</param>
    /// <param name="keys">Every key that may open an envelope, by ID: Base64 of 32 random bytes each.</param>
    public AuthMaterialProtector(string activeKeyId, IReadOnlyDictionary<string, string>? keys)
    {
        if (!ValidId(activeKeyId) || keys is null || !keys.Keys.Contains(activeKeyId, StringComparer.Ordinal))
            throw new InvalidOperationException("Identity factor protection requires an active configured key.");

        var loaded = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var entry in keys)
            loaded.Add(entry.Key, Key(entry.Key, entry.Value));

        this.activeKeyId = activeKeyId;
        this.keys = loaded;

        purposes = [RootPurpose];
    }

    private AuthMaterialProtector(AuthMaterialProtector parent, string purpose)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);

        activeKeyId = parent.activeKeyId;
        keys = parent.keys;
        purposes = [.. parent.purposes, purpose];
    }

    /// <summary>A protector whose envelopes open only under this chain of purposes followed by <paramref name="purpose"/>.</summary>
    public AuthMaterialProtector CreateProtector(string purpose) => new(this, purpose);

    /// <summary>An envelope of <paramref name="plaintext"/> under the active key, with a new random nonce.</summary>
    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var id = Encoding.ASCII.GetBytes(activeKeyId);
        var headerLength = 5 + id.Length;
        var result = new byte[headerLength + NonceLength + TagLength + plaintext.Length];

        "SIM1"u8.CopyTo(result);
        result[4] = (byte)id.Length;
        id.CopyTo(result, 5);

        var nonce = result.AsSpan(headerLength, NonceLength);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(keys[activeKeyId], TagLength);

        aes.Encrypt(
            nonce,
            plaintext,
            result.AsSpan(headerLength + NonceLength + TagLength),
            result.AsSpan(headerLength + NonceLength, TagLength),
            AssociatedData(result.AsSpan(0, headerLength)));

        return result;
    }

    /// <summary>The plaintext of an envelope this chain of purposes made.</summary>
    /// <exception cref="CryptographicException">The envelope is malformed, names an unknown key, or was made for other purposes.</exception>
    public byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        if (ciphertext.Length < 5 + 1 + NonceLength + TagLength ||
            !ciphertext.AsSpan(0, 4).SequenceEqual("SIM1"u8) ||
            ciphertext[4] is < 1 or > 64)
            throw new CryptographicException("Invalid identity material envelope.");

        var headerLength = 5 + ciphertext[4];

        if (ciphertext.Length < headerLength + NonceLength + TagLength ||
            !keys.TryGetValue(Encoding.ASCII.GetString(ciphertext, 5, ciphertext[4]), out var key))
            throw new CryptographicException("Identity material key is unavailable or the envelope is invalid.");

        var plaintext = new byte[ciphertext.Length - headerLength - NonceLength - TagLength];

        using var aes = new AesGcm(key, TagLength);

        try
        {
            aes.Decrypt(
                ciphertext.AsSpan(headerLength, NonceLength),
                ciphertext.AsSpan(headerLength + NonceLength + TagLength),
                ciphertext.AsSpan(headerLength + NonceLength, TagLength),
                plaintext,
                AssociatedData(ciphertext.AsSpan(0, headerLength)));

            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);

            throw;
        }
    }

    private byte[] AssociatedData(ReadOnlySpan<byte> header)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        // Length-prefixed purposes cannot be confused with a different nesting of the same text.
        writer.Write(purposes.Length);

        foreach (var purpose in purposes)
            writer.Write(purpose);

        writer.Write(header);

        return stream.ToArray();
    }

    private static byte[] Key(string id, string? value)
    {
        if (!ValidId(id))
            throw new InvalidOperationException("Invalid identity factor key identifier.");

        byte[] key;

        try
        {
            key = Convert.FromBase64String(value!);
        }
        catch (Exception e) when (e is FormatException or ArgumentNullException)
        {
            throw new InvalidOperationException("Identity factor keys must be Base64-encoded 32-byte keys.");
        }

        if (key.Length != 32)
            throw new InvalidOperationException("Identity factor keys must contain 32 bytes.");

        return key;
    }

    private static bool ValidId(string? id) =>
        id is { Length: >= 1 and <= 64 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
