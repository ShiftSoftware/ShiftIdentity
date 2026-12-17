using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ShiftSoftware.ShiftIdentity.Auth.Passwords;

/// <summary>A password's hash and its salt, as an account stores them (<see cref="Accounts.IPasswordAuthAccount"/>).</summary>
public sealed record AuthHashedPassword(byte[] Hash, byte[] Salt);

/// <summary>
/// Password hashes. Version 1: the password in Unicode normal form C, PBKDF2-HMAC-SHA256 with a 16-byte salt and a 32-byte
/// key, stored as 41 bytes: the marker <c>SI2P</c>, the version, the iteration count (big-endian) and the key. A 64-byte
/// HMAC-SHA512 hash from before version 1 is still accepted, and <see cref="NeedsUpgrade"/> says to replace it after a
/// correct password, as it does for a version 1 hash made with fewer iterations than today's.
/// </summary>
public static class AuthPasswordHash
{
    /// <summary>The iteration count of a new hash.</summary>
    public const int Iterations = 600_000;

    private const int LegacyLength = 64;
    private const int VersionedLength = 41;

    private static ReadOnlySpan<byte> Marker => "SI2P"u8;

    /// <summary>Hashes a password with a new random salt.</summary>
    public static AuthHashedPassword Create(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = new byte[VersionedLength];

        Marker.CopyTo(hash);
        hash[4] = 1;
        BinaryPrimitives.WriteInt32BigEndian(hash.AsSpan(5, 4), Iterations);

        var derived = Derive(password, salt, Iterations);

        try
        {
            derived.CopyTo(hash, 9);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derived);
        }

        return new(hash, salt);
    }

    /// <summary>
    /// Whether a stored hash should be replaced after a correct password: a hash from before version 1, or one made with
    /// fewer iterations than <see cref="Iterations"/>.
    /// </summary>
    public static bool NeedsUpgrade(byte[] hash)
    {
        ArgumentNullException.ThrowIfNull(hash);

        return hash.Length == LegacyLength
            || (IsVersioned(hash) && BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(5, 4)) < Iterations);
    }

    /// <summary>
    /// Whether a password matches a stored hash and salt. False for anything malformed: a password over 1 024 characters,
    /// a missing salt or hash, a hash of an unknown form, an iteration count out of range.
    /// </summary>
    public static bool Verify(string? password, byte[]? salt, byte[]? hash)
    {
        if (password is null || password.Length > 1024 || salt is null || hash is null)
            return false;

        if (!IsVersioned(hash))
            return VerifyLegacy(password, salt, hash);

        var iterations = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(5, 4));

        if (salt.Length != 16 || iterations is < 10_000 or > 2_000_000)
            return false;

        try
        {
            var actual = Derive(password, salt, iterations);

            try
            {
                return CryptographicOperations.FixedTimeEquals(actual, hash.AsSpan(9));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actual);
            }
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The work of a check that fails, for a sign-in with no hash to check (an unknown identifier, an account without a
    /// password), so the time it takes says nothing about the account.
    /// </summary>
    internal static void Spend(string? password)
    {
        if (password is null || password.Length > 1024)
            return;

        try
        {
            CryptographicOperations.ZeroMemory(Derive(password, new byte[16], Iterations));
        }
        catch (ArgumentException)
        {
            // Not valid Unicode: a check of a real hash stops here too.
        }
    }

    // A hash from before version 1 is checked on the exact UTF-8 bytes. A malformed versioned value never falls back to it.
    private static bool VerifyLegacy(string password, byte[] salt, byte[] hash)
    {
        if (hash.Length != LegacyLength || salt.Length is < 1 or > 128 || hash.AsSpan().StartsWith(Marker))
            return false;

        var bytes = Encoding.UTF8.GetBytes(password);
        var legacy = HMACSHA512.HashData(salt, bytes);

        try
        {
            return CryptographicOperations.FixedTimeEquals(legacy, hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(legacy);
        }
    }

    private static bool IsVersioned(byte[] hash) =>
        hash.Length == VersionedLength
        && hash.AsSpan(0, 4).SequenceEqual(Marker)
        && hash[4] == 1;

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            password.Normalize(NormalizationForm.FormC),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
}
