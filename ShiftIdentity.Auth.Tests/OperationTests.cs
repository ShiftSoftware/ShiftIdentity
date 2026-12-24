using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The handle a client holds between two steps: it reads back whole, one that was changed or is not the host's reads as
/// nothing, and it continues only with the verifier of the app that started.
/// </summary>
public sealed class OperationTests
{
    private const string Verifier = "a-verifier-of-the-app-that-is-43-characters";

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private static readonly AuthOperation Operation = new()
    {
        Purpose = AuthOperationPurpose.PasswordChange,
        Step = AuthOperationStep.ExistingMfa,
        AccountID = 42,
        SecurityVersion = 7,
        FactorGeneration = 3,
        CodeChallenge = ChallengeOf(Verifier),
        ExpiresAt = Now.AddMinutes(5),
        DeviceID = "phone-1",
        Provider = AuthProvider.Google,
        SessionID = 5,
        MfaProven = true,
    };

    private readonly TestClock clock = new(Now);

    private AuthOperations Operations(string key = "one")
    {
        return new(ProtectorOf(key))
        {
            Clock = clock,
        };
    }

    private static AuthMaterialProtector ProtectorOf(string key)
    {
        return new(key, new Dictionary<string, string>
        {
            [key] = Convert.ToBase64String([.. Enumerable.Range(0, 32).Select(x => (byte)x)]),
        });
    }

    private static string ChallengeOf(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    [Fact]
    public void An_operation_reads_back_as_it_was_written()
    {
        Assert.Equal(Operation, Operations().Read(Operations().Write(Operation)));

        var withMaterial = Operation with
        {
            NewPasswordHash = [1, 2],
            NewPasswordSalt = [3],
            NewSecret = [4, 5, 6],
        };

        var read = Operations().Read(Operations().Write(withMaterial))!;

        Assert.Equal([1, 2, 3, 4, 5, 6], (byte[])[.. read.NewPasswordHash!, .. read.NewPasswordSalt!, .. read.NewSecret!]);
    }

    [Fact]
    public void A_handle_says_nothing_of_what_it_holds()
    {
        var operations = Operations();
        var handle = operations.Write(Operation);

        Assert.DoesNotContain("phone-1", Encoding.UTF8.GetString(Base64Url.DecodeFromChars(handle)));
        Assert.NotEqual(handle, operations.Write(Operation));
    }

    [Fact]
    public void A_handle_that_was_changed_or_is_not_ours_reads_as_nothing()
    {
        var operations = Operations();
        var bytes = Base64Url.DecodeFromChars(operations.Write(Operation));

        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= 1;

            Assert.Null(operations.Read(Base64Url.EncodeToString(bytes)));

            bytes[i] ^= 1;
        }

        Assert.NotNull(operations.Read(Base64Url.EncodeToString(bytes)));

        Assert.All([null, "", "a", "not base64!", "AAAAAAAAAAA", new string('f', 5000)], x => Assert.Null(operations.Read(x)));

        Assert.Null(Operations("two").Read(operations.Write(Operation)));
    }

    [Fact]
    public void It_expires_at_its_time_and_still_says_whose_it_was()
    {
        var operations = Operations();
        var handle = operations.Write(Operation);

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.False(operations.IsExpired(operations.Read(handle)!));

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(operations.IsExpired(operations.Read(handle)!));
    }

    [Fact]
    public void Only_the_verifier_of_its_challenge_proves_it()
    {
        Assert.True(AuthOperations.IsProvenBy(Operation, Verifier));

        Assert.All(
            [null, "", Verifier[..^1], Verifier + "x", ChallengeOf(Verifier), new string('a', 129), Verifier[..^1] + "é"],
            x => Assert.False(AuthOperations.IsProvenBy(Operation, x)));

        // One of a length the standard does not allow proves nothing, its hash right or not.
        Assert.False(AuthOperations.IsProvenBy(Operation with { CodeChallenge = ChallengeOf("short") }, "short"));
    }

    [Fact]
    public void The_package_state_keeps_an_authenticator()
    {
        var state = new AuthSecurityState { AccountID = 42 };

        Assert.False(state.HasAuthenticator);

        new AuthAuthenticator(ProtectorOf("one"), "Example").Activate(state, new byte[20], step: 9);

        Assert.Equal((true, 1L, 9L), (state.HasAuthenticator, state.FactorGeneration, state.LastAcceptedTotpStep));

        AuthAuthenticator.Remove(state);

        Assert.Equal((false, 2L, null), (state.HasAuthenticator, state.FactorGeneration, state.LastAcceptedTotpStep));
    }
}
