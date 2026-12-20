using System.Buffers.Text;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>The values a client holds between two steps: each opens only as what it was written for, unchanged and in time.</summary>
public sealed class PendingStepTests
{
    private static readonly AuthTotpPolicy Policy = new();
    private static readonly AuthPendingSignIn SignIn = new(42, 7, 3, "phone-1");
    private static readonly AuthPendingSetupOwner Owner = new(42, 5, 7, 3);

    private readonly TestClock clock = new(new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly AuthPendingSteps steps;

    public PendingStepTests()
    {
        steps = Steps("one");
    }

    private AuthPendingSteps Steps(string key)
    {
        var keys = new Dictionary<string, string>
        {
            [key] = Convert.ToBase64String([.. Enumerable.Range(0, 32).Select(x => (byte)x)]),
        };

        var protector = new AuthMaterialProtector(key, keys);

        return new(protector, new(protector, "Example"), TimeSpan.FromMinutes(5))
        {
            Clock = clock,
        };
    }

    [Fact]
    public void A_sign_in_reads_back_until_it_expires()
    {
        var pending = steps.WriteSignIn(SignIn);

        Assert.Equal(SignIn, steps.ReadSignIn(pending));

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.Equal(SignIn, steps.ReadSignIn(pending));

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(steps.ReadSignIn(pending));
    }

    [Fact]
    public void A_value_that_was_changed_or_is_not_ours_reads_as_nothing()
    {
        var bytes = Base64Url.DecodeFromChars(steps.WriteSignIn(SignIn));

        // Every byte counts, the expiry in front included.
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= 1;

            Assert.Null(steps.ReadSignIn(Base64Url.EncodeToString(bytes)));

            bytes[i] ^= 1;
        }

        Assert.NotNull(steps.ReadSignIn(Base64Url.EncodeToString(bytes)));

        Assert.All([null, "", "a", "not base64!", "AAAAAAAAAAA", new string('f', 400)], x => Assert.Null(steps.ReadSignIn(x)));
    }

    [Fact]
    public void A_sign_in_that_waits_for_a_code_does_not_read_as_one_that_waits_for_a_password()
    {
        var waitsForCode = steps.WriteSignIn(SignIn);
        var waitsForPassword = steps.WriteNewPassword(SignIn);

        Assert.Equal(SignIn, steps.ReadNewPassword(waitsForPassword));

        // Otherwise the password alone would skip the code.
        Assert.Null(steps.ReadNewPassword(waitsForCode));
        Assert.Null(steps.ReadSignIn(waitsForPassword));

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(steps.ReadNewPassword(waitsForPassword));
    }

    [Fact]
    public void Steps_made_without_an_authenticator_prepare_no_setup()
    {
        var keys = new Dictionary<string, string> { ["one"] = Convert.ToBase64String(new byte[32]) };
        var alone = new AuthPendingSteps(new AuthMaterialProtector("one", keys), TimeSpan.FromMinutes(5));

        Assert.Equal(SignIn, alone.ReadNewPassword(alone.WriteNewPassword(SignIn)));
        Assert.Throws<InvalidOperationException>(() => alone.PrepareSetup(Owner, "someone@example.com", Policy));
    }

    [Fact]
    public void A_setup_opens_only_for_its_owner()
    {
        var setup = steps.PrepareSetup(Owner, "someone@example.com", Policy);

        Assert.Equal(setup.ManualKey, OtpNet.Base32Encoding.ToString(steps.ReadSetup(setup.Pending, Owner)));

        Assert.Null(steps.ReadSetup(setup.Pending, Owner with { AccountID = 43 }));
        Assert.Null(steps.ReadSetup(setup.Pending, Owner with { SessionID = 6 }));
        Assert.Null(steps.ReadSetup(setup.Pending, Owner with { SecurityVersion = 8 }));
        Assert.Null(steps.ReadSetup(setup.Pending, Owner with { FactorGeneration = 4 }));

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(steps.ReadSetup(setup.Pending, Owner));
    }

    [Fact]
    public void One_kind_of_value_is_not_the_other_and_a_removed_key_opens_neither()
    {
        var signIn = steps.WriteSignIn(SignIn);
        var setup = steps.PrepareSetup(Owner, "someone@example.com", Policy).Pending;

        Assert.Null(steps.ReadSignIn(setup));
        Assert.Null(steps.ReadSetup(signIn, Owner));

        Assert.Null(Steps("two").ReadSignIn(signIn));
        Assert.Null(Steps("two").ReadSetup(setup, Owner));
    }

    [Fact]
    public void The_package_state_keeps_an_authenticator()
    {
        var state = new AuthSecurityState { AccountID = 42 };
        var protector = new AuthMaterialProtector("one", new Dictionary<string, string> { ["one"] = Convert.ToBase64String(new byte[32]) });

        Assert.False(state.HasAuthenticator);

        new AuthAuthenticator(protector, "Example").Activate(state, new byte[20], step: 9);

        Assert.Equal((true, 1L, 9L), (state.HasAuthenticator, state.FactorGeneration, state.LastAcceptedTotpStep));

        AuthAuthenticator.Remove(state);

        Assert.Equal((false, 2L, null), (state.HasAuthenticator, state.FactorGeneration, state.LastAcceptedTotpStep));
    }
}
