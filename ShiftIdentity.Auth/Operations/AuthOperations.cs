using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShiftSoftware.ShiftIdentity.Auth.Operations;

/// <summary>What the steps of an operation are for. The names and the numbers are those of ShiftIdentity's own sign-in.</summary>
public enum AuthOperationPurpose
{
    /// <summary>A sign-in.</summary>
    Login = 1,

    /// <summary>A first authenticator.</summary>
    MfaEnrollment = 3,

    /// <summary>A new password: one the account asked to set, or one it owes at a sign-in.</summary>
    PasswordChange = 4,

    /// <summary>Another authenticator in place of the account's.</summary>
    MfaReplacement = 5,
}

/// <summary>What a step asks for. The names and the numbers are those of ShiftIdentity's own sign-in.</summary>
public enum AuthOperationStep
{
    /// <summary>A code of the account's authenticator.</summary>
    ExistingMfa = 0,

    /// <summary>A new password.</summary>
    PasswordChange = 1,

    /// <summary>The first code of the new authenticator.</summary>
    NewMfa = 3,

    /// <summary>The account's current password.</summary>
    Password = 5,
}

/// <summary>Something an account does in more than one request: where it stands between two of them.</summary>
public sealed record AuthOperation
{
    public required AuthOperationPurpose Purpose { get; init; }

    /// <summary>What the next request gives.</summary>
    public required AuthOperationStep Step { get; init; }

    public required long AccountID { get; init; }

    /// <summary>The account's security version when it started: another one now means the proofs no longer hold.</summary>
    public required long SecurityVersion { get; init; }

    /// <summary>The generation of the account's authenticator when it started.</summary>
    public required long FactorGeneration { get; init; }

    /// <summary>The challenge whose verifier every next request sends.</summary>
    public required string CodeChallenge { get; init; }

    /// <summary>When it stops working, whatever its step.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The device's own ID, for the session a sign-in ends with.</summary>
    public string? DeviceID { get; init; }

    /// <summary>The provider that proved the person in a sign-in, or null.</summary>
    public AuthProvider? Provider { get; init; }

    /// <summary>The session that asked, or null for a sign-in, which has none yet.</summary>
    public long? SessionID { get; init; }

    /// <summary>Whether the account's authenticator gave its code already.</summary>
    public bool MfaProven { get; init; }

    /// <summary>The new password's hash while a code of the authenticator is still needed, and its salt.</summary>
    public byte[]? NewPasswordHash { get; init; }

    public byte[]? NewPasswordSalt { get; init; }

    /// <summary>The new authenticator's secret, protected, until its first code.</summary>
    public byte[]? NewSecret { get; init; }
}

/// <summary>
/// The handles of the operations: an operation as a value the client holds and sends back. It is encrypted under the host's
/// key, so the host stores nothing for one that is never finished and the client cannot read or change it.
/// </summary>
/// <remarks>
/// A handle is not used up by reading it: it stops working when its time passes or when the account's security version or
/// factor generation moves on, which the host compares under its lock.
/// </remarks>
public sealed class AuthOperations
{
    private const string Purpose = "AuthOperation.v1";
    private const int MaxLength = 4096;

    private readonly AuthMaterialProtector protector;

    /// <param name="protector">The host's key.</param>
    public AuthOperations(AuthMaterialProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);

        this.protector = protector.CreateProtector(Purpose);
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets its own.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>The time now, which an operation's end is counted from.</summary>
    public DateTimeOffset Now => Clock.GetUtcNow();

    /// <summary>The handle of an operation.</summary>
    public string Write(AuthOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return Base64Url.EncodeToString(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(operation)));
    }

    /// <summary>
    /// The operation a handle stands for; null when the host did not write it, or wrote it under a key it has since changed.
    /// One whose time has passed is still answered: <see cref="IsExpired"/> says so.
    /// </summary>
    public AuthOperation? Read(string? handle)
    {
        if (string.IsNullOrEmpty(handle) || handle.Length > MaxLength || !Base64Url.IsValid(handle))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AuthOperation>(protector.Unprotect(Base64Url.DecodeFromChars(handle)));
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the operation's time has passed.</summary>
    public bool IsExpired(AuthOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return Now >= operation.ExpiresAt;
    }

    /// <summary>Whether <paramref name="verifier"/> is the one the operation was started with.</summary>
    public static bool IsProvenBy(AuthOperation operation, string? verifier)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (verifier is not { Length: >= 43 and <= 128 } || !verifier.All(IsVerifierCharacter))
            return false;

        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(challenge),
            Encoding.ASCII.GetBytes(operation.CodeChallenge));
    }

    private static bool IsVerifierCharacter(char x) => char.IsAsciiLetterOrDigit(x) || x is '-' or '_' or '.' or '~';
}
