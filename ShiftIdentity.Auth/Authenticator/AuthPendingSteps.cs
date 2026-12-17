using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShiftSoftware.ShiftIdentity.Auth.Authenticator;

/// <summary>A sign-in whose proofs so far were right and that waits for one more step: the authenticator's code, or a new password.</summary>
/// <param name="AccountID">The account.</param>
/// <param name="SecurityVersion">The account's security version when the proofs were right.</param>
/// <param name="FactorGeneration">The generation of the account's authenticator then.</param>
/// <param name="DeviceID">The device's own ID, for the session the sign-in ends with.</param>
public sealed record AuthPendingSignIn(long AccountID, long SecurityVersion, long FactorGeneration, string? DeviceID);

/// <summary>
/// What the setup of an authenticator belongs to: only this session of the account, with the account's security as it was,
/// can finish it.
/// </summary>
/// <param name="AccountID">The account.</param>
/// <param name="SessionID">The session that asked.</param>
/// <param name="SecurityVersion">The account's security version then.</param>
/// <param name="FactorGeneration">The generation of the account's authenticator then.</param>
public sealed record AuthPendingSetupOwner(long AccountID, long SessionID, long SecurityVersion, long FactorGeneration);

/// <summary>A new authenticator to add to an app, and the value that finishes it together with a code.</summary>
/// <param name="Pending">What the client sends back with the first code.</param>
/// <param name="ManualKey">The secret in Base32, to type into an app.</param>
/// <param name="Uri">The <c>otpauth://</c> URI.</param>
/// <param name="QrCodeSvg">The URI as a QR code, in SVG.</param>
public sealed record AuthPendingSetup(string Pending, string ManualKey, string Uri, string QrCodeSvg);

/// <summary>
/// The steps between two requests (a sign-in waiting for its code, an authenticator not yet proven) as values the client
/// holds and sends back. They are encrypted under the host's keys and expire, so the host stores nothing for a step that
/// is never finished.
/// </summary>
/// <remarks>
/// A value is not used up by reading it: it stops working when it expires or when the account's security version or
/// factor generation moves on, which the host compares under its lock.
/// </remarks>
public sealed class AuthPendingSteps
{
    private const string SignInPurpose = "PendingSignIn.v1";
    private const string NewPasswordPurpose = "PendingNewPassword.v1";
    private const int ExpiryLength = sizeof(long);

    private readonly AuthMaterialProtector protector;
    private readonly AuthAuthenticator? authenticator;
    private readonly TimeSpan lifetime;

    /// <param name="protector">The host's configured keys.</param>
    /// <param name="authenticator">Makes the new secrets, under the same keys.</param>
    /// <param name="lifetime">How long a step may take.</param>
    public AuthPendingSteps(AuthMaterialProtector protector, AuthAuthenticator authenticator, TimeSpan lifetime)
        : this(protector, lifetime)
    {
        ArgumentNullException.ThrowIfNull(authenticator);

        this.authenticator = authenticator;
    }

    /// <summary>The steps of a sign-in alone, for a host without authenticators: <see cref="PrepareSetup"/> is refused.</summary>
    /// <param name="protector">The host's configured keys.</param>
    /// <param name="lifetime">How long a step may take.</param>
    public AuthPendingSteps(AuthMaterialProtector protector, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);

        this.protector = protector;
        this.lifetime = lifetime;
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets its own.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>The value for a sign-in that waits for a code.</summary>
    public string WriteSignIn(AuthPendingSignIn step) => WriteStep(step, SignInPurpose);

    /// <summary>The sign-in a value stands for; null when it has expired or is not one the host wrote.</summary>
    public AuthPendingSignIn? ReadSignIn(string? pending) => ReadStep(pending, SignInPurpose);

    /// <summary>
    /// The value for a sign-in whose every proof was right and that waits for a new password. It is written only then: whoever
    /// holds it sets the password.
    /// </summary>
    public string WriteNewPassword(AuthPendingSignIn step) => WriteStep(step, NewPasswordPurpose);

    /// <summary>
    /// The sign-in waiting for a new password that a value stands for; null when it has expired or is not one the host wrote
    /// for that, a sign-in still waiting for a code included.
    /// </summary>
    public AuthPendingSignIn? ReadNewPassword(string? pending) => ReadStep(pending, NewPasswordPurpose);

    /// <summary>A new random secret for <paramref name="owner"/>, and the value that carries it until it is proven.</summary>
    /// <param name="owner">What the setup belongs to.</param>
    /// <param name="accountName">The account's name in the app.</param>
    /// <param name="policy">The code's digits and period.</param>
    public AuthPendingSetup PrepareSetup(AuthPendingSetupOwner owner, string accountName, AuthTotpPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(owner);

        if (authenticator is null)
            throw new InvalidOperationException("These pending steps were made without an authenticator.");

        var expiry = NewExpiry();
        var setup = authenticator.Prepare(accountName, PurposeOf(owner, expiry), policy);

        return new(Write(expiry, setup.ProtectedSecret), setup.ManualKey, setup.Uri, setup.QrCodeSvg);
    }

    /// <summary>
    /// The secret a value carries, which the caller zeroes when done; null when it has expired, is not one the host wrote,
    /// or was made for another <paramref name="owner"/>.
    /// </summary>
    public byte[]? ReadSetup(string? pending, AuthPendingSetupOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        return Read(pending) is var (expiry, envelope)
            ? Open(envelope, PurposeOf(owner, expiry))
            : null;
    }

    private string WriteStep(AuthPendingSignIn step, string purpose)
    {
        ArgumentNullException.ThrowIfNull(step);

        var expiry = NewExpiry();
        var content = JsonSerializer.SerializeToUtf8Bytes(step);

        return Write(expiry, protector.CreateProtector(PurposeOf(purpose, expiry)).Protect(content));
    }

    private AuthPendingSignIn? ReadStep(string? pending, string purpose)
    {
        if (Read(pending) is not var (expiry, envelope))
            return null;

        return Open(envelope, PurposeOf(purpose, expiry)) is { } content
            ? JsonSerializer.Deserialize<AuthPendingSignIn>(content)
            : null;
    }

    private long NewExpiry() => (Clock.GetUtcNow() + lifetime).UtcTicks;

    // The expiry travels in clear and is part of the purpose, so a changed one opens nothing.
    private static string PurposeOf(string purpose, long expiry) => FormattableString.Invariant($"{purpose}:{expiry}");

    private static string PurposeOf(AuthPendingSetupOwner owner, long expiry)
    {
        return FormattableString.Invariant(
            $"PendingSetup.v1:{owner.AccountID}:{owner.SessionID}:{owner.SecurityVersion}:{owner.FactorGeneration}:{expiry}");
    }

    private static string Write(long expiry, byte[] envelope)
    {
        var bytes = new byte[ExpiryLength + envelope.Length];

        BinaryPrimitives.WriteInt64BigEndian(bytes, expiry);
        envelope.CopyTo(bytes, ExpiryLength);

        return Base64Url.EncodeToString(bytes);
    }

    private (long Expiry, byte[] Envelope)? Read(string? pending)
    {
        if (string.IsNullOrEmpty(pending) || !Base64Url.IsValid(pending))
            return null;

        var bytes = Base64Url.DecodeFromChars(pending);

        if (bytes.Length <= ExpiryLength)
            return null;

        var expiry = BinaryPrimitives.ReadInt64BigEndian(bytes);

        return Clock.GetUtcNow().UtcTicks < expiry
            ? (expiry, bytes[ExpiryLength..])
            : null;
    }

    // Changed, made for something else, or under a key the host has removed: all are a step to start again.
    private byte[]? Open(byte[] envelope, string purpose)
    {
        try
        {
            return protector.CreateProtector(purpose).Unprotect(envelope);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
