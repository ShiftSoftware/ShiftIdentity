using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using Xunit;

namespace ShiftIdentity.Auth.Tests;

public sealed class PasswordTests
{
    [Fact]
    public void A_new_hash_is_salted_versioned_and_verifies_the_normalized_password()
    {
        const string password = "a long café password";

        var first = AuthPasswordHash.Create(password);
        var second = AuthPasswordHash.Create(password);

        Assert.NotEqual(first.Salt, second.Salt);
        Assert.NotEqual(first.Hash, second.Hash);
        Assert.Equal(16, first.Salt.Length);
        Assert.Equal(41, first.Hash.Length);
        Assert.Equal("SI2P"u8.ToArray(), first.Hash[..4]);
        Assert.Equal(1, first.Hash[4]);
        Assert.Equal(AuthPasswordHash.Iterations, BinaryPrimitives.ReadInt32BigEndian(first.Hash.AsSpan(5, 4)));

        Assert.False(AuthPasswordHash.NeedsUpgrade(first.Hash));
        Assert.True(AuthPasswordHash.Verify(password, first.Salt, first.Hash));
        Assert.True(AuthPasswordHash.Verify(password.Normalize(NormalizationForm.FormC), first.Salt, first.Hash));
        Assert.False(AuthPasswordHash.Verify("a wrong long password", first.Salt, first.Hash));
    }

    [Fact]
    public void A_legacy_hash_verifies_on_the_exact_bytes_and_needs_an_upgrade()
    {
        const string password = "a long café password";

        var salt = RandomNumberGenerator.GetBytes(128);
        var hash = HMACSHA512.HashData(salt, Encoding.UTF8.GetBytes(password));

        Assert.True(AuthPasswordHash.NeedsUpgrade(hash));
        Assert.True(AuthPasswordHash.Verify(password, salt, hash));
        Assert.False(AuthPasswordHash.Verify(password.Normalize(NormalizationForm.FormC), salt, hash));
    }

    [Fact]
    public void A_version_1_hash_with_fewer_iterations_verifies_and_needs_an_upgrade()
    {
        const string password = "a long valid password";

        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = new byte[41];

        "SI2P"u8.CopyTo(hash);
        hash[4] = 1;
        BinaryPrimitives.WriteInt32BigEndian(hash.AsSpan(5, 4), 100_000);
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32).CopyTo(hash, 9);

        Assert.True(AuthPasswordHash.NeedsUpgrade(hash));
        Assert.True(AuthPasswordHash.Verify(password, salt, hash));
    }

    [Fact]
    public void Unknown_malformed_and_excessive_cost_hashes_fail_closed()
    {
        const string password = "a long valid password";

        var created = AuthPasswordHash.Create(password);

        created.Hash[4] = 99;
        Assert.False(AuthPasswordHash.Verify(password, created.Salt, created.Hash));

        created.Hash[4] = 1;
        BinaryPrimitives.WriteInt32BigEndian(created.Hash.AsSpan(5, 4), int.MaxValue);
        Assert.False(AuthPasswordHash.Verify(password, created.Salt, created.Hash));

        Assert.False(AuthPasswordHash.Verify(password, [], []));
        Assert.False(AuthPasswordHash.Verify(password, null, created.Hash));
        Assert.False(AuthPasswordHash.Verify(null, created.Salt, created.Hash));
        Assert.False(AuthPasswordHash.Verify(new string('a', 1025), created.Salt, created.Hash));
    }

    [Fact]
    public void A_legacy_length_value_carrying_the_marker_is_refused()
    {
        const string password = "a long valid password";

        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = HMACSHA512.HashData(salt, Encoding.UTF8.GetBytes(password));

        "SI2P"u8.CopyTo(hash);

        Assert.False(AuthPasswordHash.Verify(password, salt, hash));
    }

    [Theory]
    [InlineData("short", AuthPasswordFailure.TooShort)]
    [InlineData(null, AuthPasswordFailure.TooShort)]
    [InlineData("passwordpassword", AuthPasswordFailure.Blocked)]
    [InlineData("synthetic-person123!", AuthPasswordFailure.Blocked)]
    [InlineData("aaaaaaaaaaaaaaaa", AuthPasswordFailure.Blocked)]
    [InlineData("a long password\nwith newline", AuthPasswordFailure.InvalidText)]
    [InlineData("a sensible phrase in Unicode 茶", null)]
    [InlineData("password inside a unique longer sentence", null)]
    public void The_policy_checks_length_text_and_whole_value_blocking(string? password, AuthPasswordFailure? expected)
    {
        var policy = new AuthPasswordPolicy();

        Assert.Equal(expected, policy.Validate(password, "synthetic-person"));
    }

    [Fact]
    public void The_policy_counts_normalized_code_points_and_takes_the_hosts_blocked_passwords()
    {
        var policy = new AuthPasswordPolicy(["a newly blocked long password"]);

        Assert.Null(policy.Validate(string.Concat(Enumerable.Repeat("茶😀", 64)), "user"));
        Assert.Equal(AuthPasswordFailure.TooLong, policy.Validate(string.Concat(Enumerable.Repeat("茶😀", 65)), "user"));
        Assert.Equal(AuthPasswordFailure.TooShort, policy.Validate(string.Concat(Enumerable.Repeat("é", 14)), "user"));
        Assert.Equal(AuthPasswordFailure.Blocked, policy.Validate("a newly blocked long password", "user"));
        Assert.Equal(AuthPasswordFailure.InvalidText, policy.Validate("long password with \ud800", "user"));
        Assert.Null(new AuthPasswordPolicy().Validate("a newly blocked long password", "user"));
    }
}
