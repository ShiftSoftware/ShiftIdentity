using System.Security.Cryptography;
using System.Text;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed partial class AuthenticatorTests
{
    private const string KeyID = "key-2026";

    // Key bytes 0 to 31, and a secret of bytes 1 to 20.
    private const string Key = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    // Made by ShiftIdentity's protector before it moved into the package (ShiftIdentity 69e578f), so a secret stored
    // then still opens: an active secret of account 42 at factor generation 3, a pending one, and a security-link page.
    private const string GoldenActive =
        "53494D31086B65792D32303236FCF2B263C61D7EA3772EDB3EC6D8CD09297DFD9D4A068A23768DAC19C15C2E6F03222FFE1CCD0834AD93072CF8524A55";

    private const string GoldenPending =
        "53494D31086B65792D323032362506F4251A15395347EC1D731356FC00794DAF58A18E711D587E68E4F3261061EC9E2F11345DFC3C3E672445C58BD8F7";

    private const string GoldenPendingPurpose = "Pending.v1:0123456789abcdef0123456789abcdef:42:7:3:1:2";

    private const string GoldenPage = "U0lNMQhrZXktMjAyNriALGJ7eFWoQRZhjb5eXZqC5xh2Ij-GcLj-9p-d-FdDaYhZU7E6WNzHaI_k2GU-";

    private static readonly byte[] Secret = [.. Enumerable.Range(1, 20).Select(x => (byte)x)];

    private static readonly AuthTotpPolicy Policy = new();

    private static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private readonly TestClock clock = new(Start);

    private static AuthMaterialProtector Protector(string active = KeyID, params (string ID, string Key)[] more)
    {
        var keys = new Dictionary<string, string>
        {
            [KeyID] = Key,
        };

        foreach (var (id, key) in more)
            keys[id] = key;

        return new(active, keys);
    }

    private AuthAuthenticator Authenticator(AuthMaterialProtector? protector = null) =>
        new(protector ?? Protector(), "Example Issuer")
        {
            Clock = clock,
        };

    private string Code(byte[] secret, TimeSpan? offset = null) =>
        new Totp(secret, Policy.PeriodSeconds, totpSize: Policy.Digits).ComputeTotp((clock.Now + (offset ?? TimeSpan.Zero)).UtcDateTime);

    [Fact]
    public void Secrets_ShiftIdentity_protected_before_the_move_still_open()
    {
        var state = new State
        {
            AccountID = 42,
            FactorGeneration = 3,
            TotpProtectionVersion = 1,
            ProtectedTotpSecret = Convert.FromHexString(GoldenActive),
        };

        Assert.Equal(Secret, Authenticator().ReadActive(state));
        Assert.Equal(Secret, Authenticator().ReadPending(Convert.FromHexString(GoldenPending), GoldenPendingPurpose));

        var page = Protector()
            .CreateProtector("SecurityLinks.v1")
            .CreateProtector("Page")
            .Unprotect(FromBase64Url(GoldenPage));

        Assert.Equal("synthetic-link-page", Encoding.UTF8.GetString(page));
    }

    [Fact]
    public void An_active_secret_opens_only_for_its_account_and_generation()
    {
        var state = new State
        {
            AccountID = 42,
            FactorGeneration = 3,
            TotpProtectionVersion = 1,
            ProtectedTotpSecret = Convert.FromHexString(GoldenActive),
        };

        var authenticator = Authenticator();

        state.AccountID = 43;
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadActive(state));

        state.AccountID = 42;
        state.FactorGeneration = 4;
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadActive(state));

        state.FactorGeneration = 3;
        state.TotpProtectionVersion = 0;
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadActive(state));

        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadPending(Convert.FromHexString(GoldenPending), "Pending.v1:another"));
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadPending(null, GoldenPendingPurpose));
    }

    [Fact]
    public void A_retired_key_still_opens_what_it_protected_and_an_unknown_one_does_not()
    {
        var next = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var rotated = Protector("key-2027", ("key-2027", next));

        var old = Protector().CreateProtector("purpose").Protect(Secret);
        var made = rotated.CreateProtector("purpose").Protect(Secret);

        Assert.Equal(Secret, rotated.CreateProtector("purpose").Unprotect(old));
        Assert.Contains("key-2027", Encoding.ASCII.GetString(made));
        Assert.ThrowsAny<CryptographicException>(() => Protector().CreateProtector("purpose").Unprotect(made));
    }

    [Fact]
    public void The_keys_are_checked_when_the_protector_is_made()
    {
        Assert.Throws<InvalidOperationException>(() => new AuthMaterialProtector("missing", new Dictionary<string, string> { [KeyID] = Key }));
        Assert.Throws<InvalidOperationException>(() => new AuthMaterialProtector(KeyID, null));
        Assert.Throws<InvalidOperationException>(() => new AuthMaterialProtector(KeyID, new Dictionary<string, string> { [KeyID] = "not base64" }));
        Assert.Throws<InvalidOperationException>(() => new AuthMaterialProtector(KeyID, new Dictionary<string, string> { [KeyID] = Convert.ToBase64String(new byte[16]) }));
        Assert.Throws<InvalidOperationException>(() => new AuthMaterialProtector("bad id!", new Dictionary<string, string> { ["bad id!"] = Key }));
    }

    [Fact]
    public void A_prepared_secret_is_protected_for_its_step_and_described_for_an_app()
    {
        var authenticator = Authenticator();

        var setup = authenticator.Prepare("alice", "Pending.v1:step-1", Policy);
        var secret = authenticator.ReadPending(setup.ProtectedSecret, "Pending.v1:step-1");

        Assert.Equal(20, secret.Length);
        Assert.Equal(secret, Base32Encoding.ToBytes(setup.ManualKey));
        Assert.StartsWith("otpauth://totp/", setup.Uri);
        Assert.Contains("Example%20Issuer", setup.Uri);
        Assert.Contains("alice", setup.Uri);
        Assert.StartsWith("<?xml", setup.QrCodeSvg);
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadPending(setup.ProtectedSecret, "Pending.v1:step-2"));
    }

    [Fact]
    public void A_pending_code_is_checked_within_the_window()
    {
        var authenticator = Authenticator();

        Assert.True(authenticator.VerifyPending(Secret, Code(Secret), Policy, out var step));
        Assert.Equal(Start.ToUnixTimeSeconds() / 30, step);

        Assert.True(authenticator.VerifyPending(Secret, Code(Secret, TimeSpan.FromSeconds(-30)), Policy, out _));
        Assert.False(authenticator.VerifyPending(Secret, Code(Secret, TimeSpan.FromSeconds(-90)), Policy, out _));
        Assert.False(authenticator.VerifyPending(Secret, null, Policy, out _));
    }

    [Fact]
    public void An_activated_authenticator_accepts_each_code_once_and_removing_it_clears_it()
    {
        var authenticator = Authenticator();

        var state = new State
        {
            AccountID = 7,
            FactorGeneration = 1,
        };

        var code = Code(Secret);

        authenticator.VerifyPending(Secret, code, Policy, out var step);
        authenticator.Activate(state, Secret, step);

        Assert.Equal(2, state.FactorGeneration);
        Assert.Equal(1, state.TotpProtectionVersion);
        Assert.Equal(step, state.LastAcceptedTotpStep);
        Assert.Equal(Secret, authenticator.ReadActive(state));

        // The code that activated it is used; so is an older one.
        Assert.False(authenticator.Accept(state, code, Policy));
        Assert.False(authenticator.Accept(state, Code(Secret, TimeSpan.FromSeconds(-30)), Policy));

        clock.Advance(TimeSpan.FromSeconds(30));

        var next = Code(Secret);

        Assert.True(authenticator.Accept(state, next, Policy));
        Assert.Equal(step + 1, state.LastAcceptedTotpStep);
        Assert.False(authenticator.Accept(state, next, Policy));
        Assert.False(authenticator.Accept(state, "000000", Policy));

        AuthAuthenticator.Remove(state);

        Assert.Equal(3, state.FactorGeneration);
        Assert.Null(state.ProtectedTotpSecret);
        Assert.Null(state.LastAcceptedTotpStep);
        Assert.Equal(0, state.TotpProtectionVersion);
        Assert.ThrowsAny<CryptographicException>(() => authenticator.ReadActive(state));
    }

    [Fact]
    public void A_secret_stored_again_keeps_the_generation()
    {
        var authenticator = Authenticator();

        var state = new State
        {
            AccountID = 7,
            FactorGeneration = 5,
        };

        authenticator.ProtectActive(state, Secret);

        Assert.Equal(5, state.FactorGeneration);
        Assert.Null(state.LastAcceptedTotpStep);
        Assert.Equal(Secret, authenticator.ReadActive(state));
    }

    private static byte[] FromBase64Url(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');

        return Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    }

    private sealed class State : IAuthenticatorState
    {
        public long AccountID { get; set; }

        public long SecurityVersion { get; set; } = 1;

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }

        public long FactorGeneration { get; set; }

        public byte[]? ProtectedTotpSecret { get; set; }

        public int TotpProtectionVersion { get; set; }

        public long? LastAcceptedTotpStep { get; set; }
    }
}
