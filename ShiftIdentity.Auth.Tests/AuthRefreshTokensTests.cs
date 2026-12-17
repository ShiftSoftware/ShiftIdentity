using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>The refresh token itself: the package's own format, one a host describes, and what is refused in both.</summary>
public sealed class AuthRefreshTokensTests
{
    private const string TokenID = "pZ4Yb0n3Uq7kXw1sVd9eRt5gHj2mLc8oAf6iKx0yBzE";

    // Signed before hosts could describe a format, with Key and the table "Devices": with an expiry, and without one.
    private const string Frozen = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiI0MiIsInNpZCI6IjciLCJqdGkiOiJwWjRZYjBuM1VxN2tYdzFzVmQ5ZVJ0NWdIajJtTGM4b0FmNmlLeDB5QnpFIiwiaWF0IjoxNzk3NTAxNjAwLCJleHAiOjE4MDAwOTM2MDB9.AvUMYO_bWAl0lk-QbBoU4H1tpf5Jp_LJpfpa2FWuOCk";
    private const string FrozenWithoutExpiry = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiI0MiIsInNpZCI6IjciLCJqdGkiOiJwWjRZYjBuM1VxN2tYdzFzVmQ5ZVJ0NWdIajJtTGM4b0FmNmlLeDB5QnpFIiwiaWF0IjoxNzk3NTAxNjAwfQ.PizmJiy9acEDcQ_oVGCpuvMn4B62H9zJXi-SA_ia3rE";

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();
    private static readonly byte[] HostKey = Enumerable.Range(1, 64).Select(x => (byte)x).ToArray();

    private static readonly AuthRefreshTokenFormat HostFormat = new()
    {
        SigningKey = HostKey,
        Algorithm = SecurityAlgorithms.HmacSha512,
        Issuer = "https://host.example",
        Audience = "host-refresh",
        AccountClaim = "account",
        NotBefore = true,
    };

    private static AuthRefreshTokens Own => AuthRefreshTokens.ForSessions(new(), Key, "Devices");

    private static AuthRefreshTokens Host => new(HostFormat);

    private static AuthRefreshToken Token => new(42, 7, TokenID, Now.AddDays(30));

    [Fact]
    public void The_packages_own_format_has_not_changed()
    {
        Assert.Equal(Frozen, Own.Write(Token, Now), ignoreCase: false);
        Assert.Equal(FrozenWithoutExpiry, Own.Write(Token with { ExpiresAt = null }, Now), ignoreCase: false);

        var read = Own.Read(Frozen, Now)!;

        Assert.Equal((42, 7L, TokenID, Now.AddDays(30)), (read.AccountID, read.SessionID, read.TokenID, read.ExpiresAt));
        Assert.Empty(read.Claims);
        Assert.Null(Own.Read(FrozenWithoutExpiry, Now.AddYears(50))!.ExpiresAt);
    }

    [Fact]
    public void A_hosts_format_and_values_are_written_and_read_back()
    {
        var token = Token with { Claims = [new("sub", "encoded"), new("tenant", "one"), new("group", "a"), new("group", "b")] };
        var written = Host.Write(token, Now);

        Assert.Equal("""{"alg":"HS512","typ":"JWT"}""", Base64UrlEncoder.Decode(written.Split('.')[0]));

        var values = Values(written);

        Assert.Equal(("\"42\"", "\"7\"", "\"https://host.example\"", "\"host-refresh\""), (values["account"], values["sid"], values["iss"], values["aud"]));
        Assert.Equal(Now.ToUnixTimeSeconds().ToString(), values["nbf"]);

        var read = Host.Read(written, Now)!;

        Assert.Equal((42, 7L, TokenID, Now.AddDays(30)), (read.AccountID, read.SessionID, read.TokenID, read.ExpiresAt));
        Assert.Equal(["sub:encoded", "tenant:one", "group:a", "group:b"], read.Claims.Select(x => $"{x.Type}:{x.Value}"));
    }

    [Fact]
    public void A_token_without_a_session_is_written_and_read()
    {
        var read = Host.Read(Host.Write(Token with { SessionID = null }, Now), Now)!;

        Assert.Equal((42, null, TokenID), (read.AccountID, read.SessionID, read.TokenID));
    }

    [Theory]
    [InlineData("sid")]
    [InlineData("jti")]
    [InlineData("iat")]
    [InlineData("nbf")]
    [InlineData("exp")]
    [InlineData("iss")]
    [InlineData("aud")]
    [InlineData("account")]
    public void A_value_of_the_hosts_cannot_use_a_name_of_the_packages(string name)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Host.Write(Token with { Claims = [new(name, "1")] }, Now));

        Assert.Contains($"'{name}'", refused.Message);
    }

    [Fact]
    public void In_the_packages_own_format_the_subject_is_the_account()
    {
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { Claims = [new("sub", "1")] }, Now));
    }

    [Fact]
    public void A_token_that_could_not_be_read_again_is_not_written()
    {
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { TokenID = null }, Now));
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { TokenID = new string('x', 129) }, Now));
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { Claims = [new("big", new string('x', 16384))] }, Now));
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { AccountID = -1 }, Now));
        Assert.Throws<InvalidOperationException>(() => Own.Write(Token with { SessionID = -1 }, Now));
        Assert.Throws<InvalidOperationException>(() => Host.Write(Token with { ExpiresAt = Now }, Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_token_that_ends_at_the_end_of_the_calendar_is_read(bool own)
    {
        var tokens = own ? Own : Host;
        var read = tokens.Read(tokens.Write(Token with { ExpiresAt = DateTimeOffset.MaxValue }, Now), Now);

        Assert.Equal(DateTimeOffset.MaxValue, read?.ExpiresAt);
        Assert.False(read!.IsExpired(Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_expired_token_is_read_and_says_so(bool own)
    {
        var tokens = own ? Own : Host;
        var read = tokens.Read(tokens.Write(Token, Now), Now.AddDays(30))!;

        Assert.True(read.IsExpired(Now.AddDays(30)));
        Assert.False(read.IsExpired(Now.AddDays(30).AddSeconds(-1)));
        Assert.False((read with { ExpiresAt = null }).IsExpired(Now.AddYears(50)));
    }

    public static TheoryData<bool, string, string?> ChangedValues
    {
        get
        {
            var cases = new TheoryData<bool, string, string?>();

            foreach (var own in new[] { true, false })
            {
                var account = own ? "sub" : "account";

                foreach (var name in new[] { account, "sid" })
                {
                    foreach (var value in new[] { "\"text\"", "\"-1\"", "\"\"", "\" 7\"", "\"99999999999999999999\"", "[\"7\",\"8\"]", "{}" })
                        cases.Add(own, name, value);
                }

                cases.Add(own, account, null);
                cases.Add(own, "jti", null);
                cases.Add(own, "jti", "\"\"");
                cases.Add(own, "jti", "[\"a\",\"b\"]");
                cases.Add(own, "jti", $"\"{new string('x', 129)}\"");
                cases.Add(own, "exp", "\"text\"");
                cases.Add(own, "exp", "9223372036854775807");
                cases.Add(own, "exp", "99999999999999999999");
                cases.Add(own, "nbf", Now.AddSeconds(1).ToUnixTimeSeconds().ToString());
                cases.Add(own, "nbf", "\"text\"");
            }

            cases.Add(false, "nbf", null);
            cases.Add(false, "iss", null);
            cases.Add(false, "iss", "\"https://other.example\"");
            cases.Add(false, "aud", null);
            cases.Add(false, "aud", "\"other\"");

            return cases;
        }
    }

    // Signed with the right key, so only the value refuses it.
    [Theory]
    [MemberData(nameof(ChangedValues))]
    public void A_missing_or_impossible_value_refuses_the_token(bool own, string name, string? value)
    {
        var tokens = own ? Own : Host;
        var values = Values(tokens.Write(Token, Now));

        Assert.NotNull(tokens.Read(Sign(values, own), Now));

        if (value is null)
            values.Remove(name);
        else
            values[name] = value;

        Assert.Null(tokens.Read(Sign(values, own), Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_repeated_name_refuses_the_token(bool own)
    {
        var tokens = own ? Own : Host;
        var payload = Payload(tokens.Write(Token with { Claims = [new("tenant", "one")] }, Now));

        Assert.NotNull(tokens.Read(Sign(payload, own), Now));
        Assert.Null(tokens.Read(Sign(payload.Replace("\"sid\":\"7\"", "\"sid\":\"7\",\"sid\":\"8\""), own), Now));
        Assert.Null(tokens.Read(Sign(payload.Replace("\"tenant\":\"one\"", "\"tenant\":\"one\",\"tenant\":\"two\""), own), Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_key_algorithm_or_format_refuses_the_token(bool own)
    {
        var tokens = own ? Own : Host;
        var good = tokens.Write(Token, Now);
        var parts = good.Split('.');
        var values = Values(good);

        Assert.NotNull(tokens.Read(good, Now));
        Assert.Null((own ? Host : Own).Read(good, Now));

        // The same payload under another algorithm with the right key, unsigned, and with the signature cut off.
        Assert.Null(tokens.Read(Sign(values, own, "HS384"), Now));
        Assert.Null(tokens.Read($"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""")}.{parts[1]}.", Now));
        Assert.Null(tokens.Read($"{parts[0]}.{parts[1]}.", Now));

        values["sid"] = "\"8\"";
        Assert.Null(tokens.Read($"{parts[0]}.{Base64UrlEncoder.Encode(Join(values))}.{parts[2]}", Now));

        Assert.Null(AuthRefreshTokens.ForSessions(new(), RandomNumberGenerator.GetBytes(32), "Devices").Read(good, Now));
        Assert.Null(AuthRefreshTokens.ForSessions(new(), Key, "Staff").Read(good, Now));
        Assert.Null(new AuthRefreshTokens(HostFormat with { SigningKey = RandomNumberGenerator.GetBytes(64) }).Read(good, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("a.b")]
    [InlineData("a.b.c.d")]
    [InlineData("e30.%.x")]
    [InlineData("e30.e30.x")]
    [InlineData("e30.W10.x")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJcdWQ4MDAiOjF9.AAAA")] // {"\ud800":1}: a name that is no text.
    public void Text_that_is_no_token_is_refused_without_an_exception(string? text)
    {
        Assert.Null(Own.Read(text, Now));
        Assert.Null(Own.Read(Frozen + new string('x', 16384), Now));
    }

    public static TheoryData<AuthRefreshTokenFormat> BadFormats =>
    [
        new AuthRefreshTokenFormat { Algorithm = SecurityAlgorithms.RsaSha256 },
        new AuthRefreshTokenFormat { Algorithm = "none" },
        new AuthRefreshTokenFormat { Algorithm = SecurityAlgorithms.HmacSha512 },
        new AuthRefreshTokenFormat { SigningKey = new byte[31] },
        new AuthRefreshTokenFormat { SigningKey = new byte[63], Algorithm = SecurityAlgorithms.HmacSha512 },
        new AuthRefreshTokenFormat { Issuer = " " },
        new AuthRefreshTokenFormat { Audience = "" },
        new AuthRefreshTokenFormat { AccountClaim = "" },
        new AuthRefreshTokenFormat { AccountClaim = "jti" },
    ];

    [Theory]
    [MemberData(nameof(BadFormats))]
    public void A_format_that_is_weak_or_unclear_is_refused(AuthRefreshTokenFormat format)
    {
        Assert.Throws<InvalidOperationException>(() => AuthRefreshTokens.ForSessions(format, Key, "Devices"));
    }

    [Fact]
    public void A_host_that_uses_the_class_itself_brings_a_key()
    {
        Assert.Throws<InvalidOperationException>(() => new AuthRefreshTokens(new()));
    }

    private static Dictionary<string, string> Values(string token) =>
        JsonDocument.Parse(Payload(token)).RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetRawText());

    private static string Payload(string token) => Base64UrlEncoder.Decode(token.Split('.')[1]);

    private static string Join(Dictionary<string, string> values) =>
        "{" + string.Join(',', values.Select(x => $"\"{x.Key}\":{x.Value}")) + "}";

    private static string Sign(Dictionary<string, string> values, bool own, string? algorithm = null) => Sign(Join(values), own, algorithm);

    private static string Sign(string payload, bool own, string? algorithm = null)
    {
        algorithm ??= own ? "HS256" : "HS512";

        var key = own ? HMACSHA256.HashData(Key, "ShiftIdentity.Auth refresh token signature v1:Devices"u8) : HostKey;
        var input = Base64UrlEncoder.Encode($$"""{"alg":"{{algorithm}}","typ":"JWT"}""") + "." + Base64UrlEncoder.Encode(payload);
        var bytes = Encoding.ASCII.GetBytes(input);

        var signature = algorithm switch
        {
            "HS256" => HMACSHA256.HashData(key, bytes),
            "HS384" => HMACSHA384.HashData(key, bytes),
            _ => HMACSHA512.HashData(key, bytes),
        };

        return input + "." + Base64UrlEncoder.Encode(signature);
    }
}
