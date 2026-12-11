using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The authority hashes and checks passwords with ShiftIdentity.Auth, while Core keeps its own copy for the browser and
/// for older callers. Both must make and accept the same bytes and give the same verdicts, so that a password set by one
/// signs in through the other and a refused password is refused for the same reason.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PasswordCompatibilityTests
{
    private const string Password = "a long café password";

    [Fact]
    public void A_hash_made_by_Core_verifies_in_the_package()
    {
        var core = HashService.GenerateVersionedHash(Password);

        Assert.True(AuthPasswordHash.Verify(Password, core.Salt, core.PasswordHash));
        Assert.False(AuthPasswordHash.Verify("a wrong long password", core.Salt, core.PasswordHash));
        Assert.Equal(VersionedPasswordHash.NeedsUpgrade(core.PasswordHash), AuthPasswordHash.NeedsUpgrade(core.PasswordHash));
    }

    [Fact]
    public void A_hash_made_by_the_package_verifies_in_Core()
    {
        var package = AuthPasswordHash.Create(Password);

        Assert.True(HashService.VerifyVersionedPassword(Password, package.Salt, package.Hash));
        Assert.False(HashService.VerifyVersionedPassword("a wrong long password", package.Salt, package.Hash));
        Assert.Equal(VersionedPasswordHash.NeedsUpgrade(package.Hash), AuthPasswordHash.NeedsUpgrade(package.Hash));
    }

    [Fact]
    public void A_legacy_hash_made_by_Core_verifies_in_the_package_and_needs_an_upgrade_in_both()
    {
        var legacy = HashService.GenerateHash(Password);

        Assert.True(AuthPasswordHash.Verify(Password, legacy.Salt, legacy.PasswordHash));
        Assert.True(AuthPasswordHash.NeedsUpgrade(legacy.PasswordHash));
        Assert.True(VersionedPasswordHash.NeedsUpgrade(legacy.PasswordHash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("passwordpassword")]
    [InlineData("synthetic-person123!")]
    [InlineData("aaaaaaaaaaaaaaaa")]
    [InlineData("a long password\nwith newline")]
    [InlineData("a sensible phrase in Unicode 茶")]
    [InlineData("a host's own blocked password")]
    public void The_package_policy_gives_Cores_verdict(string? password)
    {
        string[] blocked = ["a host's own blocked password"];

        var core = new NewPasswordPolicy(blocked).Validate(password, "synthetic-person");
        var package = new AuthPasswordPolicy(blocked).Validate(password, "synthetic-person");

        Assert.Equal(core?.ToString(), package?.ToString());
    }

    [Fact]
    public void The_package_policy_has_Cores_limits_and_failures()
    {
        Assert.Equal(NewPasswordPolicy.MinimumLength, AuthPasswordPolicy.MinimumLength);
        Assert.Equal(NewPasswordPolicy.MaximumLength, AuthPasswordPolicy.MaximumLength);
        Assert.Equal(Enum.GetNames<PasswordPolicyFailure>(), Enum.GetNames<AuthPasswordFailure>());

        const string unpaired = "long password with \ud800";

        Assert.Equal(PasswordPolicyFailure.InvalidText, new NewPasswordPolicy().Validate(unpaired, "user"));
        Assert.Equal(AuthPasswordFailure.InvalidText, new AuthPasswordPolicy().Validate(unpaired, "user"));
    }
}
