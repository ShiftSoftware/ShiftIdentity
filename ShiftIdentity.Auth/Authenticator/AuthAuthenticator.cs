using System.Security.Cryptography;
using Net.Codecrete.QrCodeGenerator;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Authenticator;

/// <summary>
/// An account's authenticator, on its security state. The host's state type implements it, by explicit implementation
/// where its names differ.
/// </summary>
public interface IAuthenticatorState : IAuthSecurityState
{
    /// <summary>The account the state belongs to; the active secret is bound to it.</summary>
    long AccountID { get; }

    /// <summary>Raised when an authenticator is added or removed; the active secret is bound to it.</summary>
    long FactorGeneration { get; set; }

    /// <summary>The active authenticator's secret, protected; null when the account has none.</summary>
    byte[]? ProtectedTotpSecret { get; set; }

    /// <summary>The protection's format: 1 for the <see cref="AuthMaterialProtector"/> envelope, 0 for none.</summary>
    int TotpProtectionVersion { get; set; }

    /// <summary>The time step of the last code accepted, so each code is accepted once.</summary>
    long? LastAcceptedTotpStep { get; set; }
}

/// <summary>How codes are made and how far from now one is accepted.</summary>
/// <param name="Digits">The digits of a code.</param>
/// <param name="PeriodSeconds">How long a code lasts.</param>
/// <param name="WindowPast">Earlier periods accepted.</param>
/// <param name="WindowFuture">Later periods accepted.</param>
public sealed record AuthTotpPolicy(int Digits = 6, int PeriodSeconds = 30, int WindowPast = 1, int WindowFuture = 1);

/// <summary>A new authenticator's secret, protected for the host to keep with its pending step, and how to add it to an app.</summary>
/// <param name="ProtectedSecret">The secret, protected under the pending purpose.</param>
/// <param name="ManualKey">The secret in Base32, to type into an app.</param>
/// <param name="Uri">The <c>otpauth://</c> URI.</param>
/// <param name="QrCodeSvg">The URI as a QR code, in SVG.</param>
public sealed record AuthAuthenticatorSetup(byte[] ProtectedSecret, string ManualKey, string Uri, string QrCodeSvg);

/// <summary>
/// Authenticator codes (TOTP, SHA-1): a new secret prepared under a purpose of the host's own (its pending step), a code
/// checked against it, the secret activated on the account's state, a code of the active authenticator accepted once, and
/// the authenticator removed. The host keeps its policy, its steps and its transaction around these calls and saves the
/// state.
/// </summary>
public sealed class AuthAuthenticator
{
    private readonly AuthMaterialProtector protector;
    private readonly string issuer;

    /// <param name="protector">The host's configured keys.</param>
    /// <param name="issuer">The name an authenticator app shows for the account.</param>
    public AuthAuthenticator(AuthMaterialProtector protector, string issuer)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentException.ThrowIfNullOrEmpty(issuer);

        this.protector = protector;
        this.issuer = issuer;
    }

    /// <summary>
    /// Where the time comes from: the system clock, unless a test sets its own or ShiftIdentity passes on its clock.
    /// </summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>A new random secret, protected under <paramref name="pendingPurpose"/>, and the app setup for it.</summary>
    /// <param name="accountName">The account's name in the app.</param>
    /// <param name="pendingPurpose">The host's purpose for its pending step, binding the secret to that step.</param>
    /// <param name="policy">The code's digits and period.</param>
    public AuthAuthenticatorSetup Prepare(string accountName, string pendingPurpose, AuthTotpPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(accountName);
        ArgumentNullException.ThrowIfNull(policy);

        var secret = RandomNumberGenerator.GetBytes(20);

        try
        {
            var protectedSecret = protector.CreateProtector(pendingPurpose).Protect(secret);

            var uri = new OtpUri(
                OtpType.Totp,
                secret,
                accountName,
                issuer,
                OtpHashMode.Sha1,
                digits: policy.Digits,
                period: policy.PeriodSeconds).ToString();

            return new(
                protectedSecret,
                Base32Encoding.ToString(secret),
                uri,
                QrCode.EncodeText(uri, QrCode.Ecc.Medium).ToSvgString(4));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>The pending secret. The caller zeroes it when done.</summary>
    /// <exception cref="CryptographicException">Missing, or not made for that purpose.</exception>
    public byte[] ReadPending(byte[]? protectedSecret, string pendingPurpose) =>
        protector
            .CreateProtector(pendingPurpose)
            .Unprotect(protectedSecret ?? throw new CryptographicException("Missing pending factor."));

    /// <summary>Whether a code of a pending secret is within the window now; <paramref name="step"/> is the code's time step.</summary>
    public bool VerifyPending(byte[] secret, string? code, AuthTotpPolicy policy, out long step)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(policy);

        return Verify(secret, code, policy, out step);
    }

    /// <summary>
    /// Makes <paramref name="secret"/> the account's authenticator: the factor generation is raised, the secret protected
    /// for the account and that generation, and <paramref name="step"/> (the code that proved it) recorded as used.
    /// </summary>
    public void Activate(IAuthenticatorState state, byte[] secret, long step)
    {
        ArgumentNullException.ThrowIfNull(state);

        state.FactorGeneration = checked(state.FactorGeneration + 1);

        ProtectActive(state, secret);

        state.LastAcceptedTotpStep = step;
    }

    /// <summary>
    /// Accepts a code of the active authenticator: within the window now and newer than the last code accepted, which it
    /// then becomes. False, and nothing recorded, otherwise; the host counts the failure.
    /// </summary>
    /// <exception cref="CryptographicException">The account has no active secret, or it cannot be opened.</exception>
    public bool Accept(IAuthenticatorState state, string? code, AuthTotpPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(policy);

        var secret = ReadActive(state);

        try
        {
            if (!Verify(secret, code, policy, out var step) || step <= (state.LastAcceptedTotpStep ?? -1))
                return false;

            state.LastAcceptedTotpStep = step;

            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>Removes the authenticator: the factor generation is raised and the secret and its last code cleared.</summary>
    public static void Remove(IAuthenticatorState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        state.FactorGeneration = checked(state.FactorGeneration + 1);
        state.ProtectedTotpSecret = null;
        state.LastAcceptedTotpStep = null;
        state.TotpProtectionVersion = 0;
    }

    /// <summary>The active secret. The caller zeroes it when done.</summary>
    /// <exception cref="CryptographicException">Missing, of an unknown format, or not this account's and generation's.</exception>
    public byte[] ReadActive(IAuthenticatorState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.TotpProtectionVersion != 1)
            throw new CryptographicException("Unknown factor protection format.");

        return ActiveProtector(state)
            .Unprotect(state.ProtectedTotpSecret ?? throw new CryptographicException("Missing active factor."));
    }

    /// <summary>
    /// Stores <paramref name="secret"/> as the active one for the account and its current generation, without raising the
    /// generation: for a secret the host already held (a copy from an older column).
    /// </summary>
    public void ProtectActive(IAuthenticatorState state, byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(secret);

        state.ProtectedTotpSecret = ActiveProtector(state).Protect(secret);
        state.TotpProtectionVersion = 1;
    }

    private bool Verify(byte[] secret, string? code, AuthTotpPolicy policy, out long step)
    {
        step = 0;

        if (code is null)
            return false;

        var totp = new Totp(secret, policy.PeriodSeconds, totpSize: policy.Digits);

        return totp.VerifyTotp(
            Clock.GetUtcNow().UtcDateTime,
            code,
            out step,
            new VerificationWindow(policy.WindowPast, policy.WindowFuture));
    }

    private AuthMaterialProtector ActiveProtector(IAuthenticatorState state) =>
        protector.CreateProtector(FormattableString.Invariant($"Active.v1:{state.AccountID}:{state.FactorGeneration}"));
}
