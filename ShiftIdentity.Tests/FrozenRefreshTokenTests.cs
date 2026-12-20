using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The refresh token is what devices hold for weeks, so its format may not move: tokens the authority signed itself, before
/// ShiftIdentity.Auth wrote them, are still read, and a new token says the same, value for value. When one of these fails,
/// the release would sign people out. Do not make the frozen tokens again.
/// </summary>
[Trait("Category", "Policy")]
public sealed class FrozenRefreshTokenTests
{
    private const string TokenID = "pZ4Yb0n3Uq7kXw1sVd9eRt5gHj2mLc8oAf6iKx0yBzE";
    private const string RotationOff = "RotationOff";
    private const string OldFormatDeadlineRotationOff = "OldFormatDeadlineRotationOff";

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    // Signed with the key below. The old format's deadline is two days, every other lifetime thirty.
    private static readonly Dictionary<string, string> Frozen = new()
    {
        ["RotationOff"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6InRydWUiLCJzaGlmdF9yb3V0ZSI6ImxvY2FsIiwic2hpZnRfY2xpZW50IjoiaWRlbnRpdHktaG9zdCIsInNoaWZ0X3Jlc291cmNlIjoiaWRlbnRpdHktYXBpIiwic2hpZnRfZXh0ZXJuYWwiOiJmYWxzZSIsImF1dGhfdGltZSI6IjE3OTc1MDEzMDAiLCJzaGlmdF9wdXJwb3NlIjoicmVmcmVzaCIsImp0aSI6ImIxN2FhYjAwM2JjZDRjZDI4NDYxYjBiMzc0OGIxOWVlIiwiaWF0IjoxNzk3NTAxNjAwLCJuYmYiOjE3OTc1MDE2MDAsImV4cCI6MTgwMDA5MzYwMCwiaXNzIjoiaHR0cHM6Ly9pZGVudGl0eS5pbnZhbGlkIiwiYXVkIjoiaWRlbnRpdHktcmVmcmVzaCJ9.RHI5CeZIEnbW6tuh-9kf1N8EDj7RACZVOffYYgxMxNXayzSApaTFhoks3BJYYHxTc3Kz0uX3UgqMNLrjqSgxLQ",
        ["RotationOn"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6InRydWUiLCJzaGlmdF9yb3V0ZSI6ImxvY2FsIiwic2hpZnRfY2xpZW50IjoiaWRlbnRpdHktaG9zdCIsInNoaWZ0X3Jlc291cmNlIjoiaWRlbnRpdHktYXBpIiwic2hpZnRfZXh0ZXJuYWwiOiJmYWxzZSIsImF1dGhfdGltZSI6IjE3OTc1MDEzMDAiLCJzaGlmdF9wdXJwb3NlIjoicmVmcmVzaCIsInNpZCI6IjciLCJqdGkiOiJwWjRZYjBuM1VxN2tYdzFzVmQ5ZVJ0NWdIajJtTGM4b0FmNmlLeDB5QnpFIiwiaWF0IjoxNzk3NTAxNjAwLCJuYmYiOjE3OTc1MDE2MDAsImV4cCI6MTgwMDA5MzYwMCwiaXNzIjoiaHR0cHM6Ly9pZGVudGl0eS5pbnZhbGlkIiwiYXVkIjoiaWRlbnRpdHktcmVmcmVzaCJ9.YnJ5u2RM-2CCg1ZBQ1uBNijfg243n4YgZfODK7I1pQma4_fezw4p8BmYyUlOz0s2hK1eGipmkDGq7oyWhJRXZA",
        ["App"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6ImZhbHNlIiwic2hpZnRfcm91dGUiOiJsb2NhbCIsInNoaWZ0X2NsaWVudCI6Im9yZGVycyIsInNoaWZ0X3Jlc291cmNlIjoib3JkZXJzIiwic2hpZnRfZXh0ZXJuYWwiOiJ0cnVlIiwiYXV0aF90aW1lIjoiMTc5NzUwMTMwMCIsInNoaWZ0X2FwcCI6IkFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEiLCJzaGlmdF9wdXJwb3NlIjoicmVmcmVzaCIsInNpZCI6IjciLCJqdGkiOiJwWjRZYjBuM1VxN2tYdzFzVmQ5ZVJ0NWdIajJtTGM4b0FmNmlLeDB5QnpFIiwiaWF0IjoxNzk3NTAxNjAwLCJuYmYiOjE3OTc1MDE2MDAsImV4cCI6MTgwMDA5MzYwMCwiaXNzIjoiaHR0cHM6Ly9pZGVudGl0eS5pbnZhbGlkIiwiYXVkIjoiaWRlbnRpdHktcmVmcmVzaCJ9.1_xv9cIrN1-ISpiRRAKmPcemyo0KEhdBqXjANrXPh59qlBnEuVZV6sI7xtYOfEimo9DKAmn0KrcZUR6tB305Sg",
        ["Microsoft"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6InRydWUiLCJzaGlmdF9yb3V0ZSI6Im1pY3Jvc29mdCIsInNoaWZ0X2NsaWVudCI6ImlkZW50aXR5LWhvc3QiLCJzaGlmdF9yZXNvdXJjZSI6ImlkZW50aXR5LWFwaSIsInNoaWZ0X2V4dGVybmFsIjoiZmFsc2UiLCJhdXRoX3RpbWUiOiIxNzk3NTAxMzAwIiwic2hpZnRfdGVuYW50IjoiMGY4ZmFkNWItZDljYi00NjlmLWExNjUtNzA4Njc3Mjg5NTBlIiwic2hpZnRfY29uZmlybWVkIjoidHJ1ZSIsInNoaWZ0X3B1cnBvc2UiOiJyZWZyZXNoIiwic2lkIjoiNyIsImp0aSI6InBaNFliMG4zVXE3a1h3MXNWZDllUnQ1Z0hqMm1MYzhvQWY2aUt4MHlCekUiLCJpYXQiOjE3OTc1MDE2MDAsIm5iZiI6MTc5NzUwMTYwMCwiZXhwIjoxODAwMDkzNjAwLCJpc3MiOiJodHRwczovL2lkZW50aXR5LmludmFsaWQiLCJhdWQiOiJpZGVudGl0eS1yZWZyZXNoIn0.n-b3PlSTImwiOxMhTI-zf04W649AW5xvvDr97eUwd5fD7ulKW81aM-cIxZ4QJB8114fp07xbVFleg1IgWMORFQ",
        ["OldFormatDeadline"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6ImZhbHNlIiwic2hpZnRfcm91dGUiOiJsb2NhbCIsInNoaWZ0X2NsaWVudCI6ImlkZW50aXR5LWhvc3QiLCJzaGlmdF9yZXNvdXJjZSI6ImlkZW50aXR5LWFwaSIsInNoaWZ0X2V4dGVybmFsIjoiZmFsc2UiLCJhdXRoX3RpbWUiOiIxNzk3NTAxMzAwIiwic2hpZnRfbGVnYWN5X3VudGlsIjoiMTc5NzY3NDQwMCIsInNoaWZ0X3B1cnBvc2UiOiJyZWZyZXNoIiwic2lkIjoiNyIsImp0aSI6InBaNFliMG4zVXE3a1h3MXNWZDllUnQ1Z0hqMm1MYzhvQWY2aUt4MHlCekUiLCJpYXQiOjE3OTc1MDE2MDAsIm5iZiI6MTc5NzUwMTYwMCwiZXhwIjoxNzk3Njc0NDAwLCJpc3MiOiJodHRwczovL2lkZW50aXR5LmludmFsaWQiLCJhdWQiOiJpZGVudGl0eS1yZWZyZXNoIn0.-rvSh5jYNUFrFCNpb2cq8puhDWoFhROcv7mibQj8R_oiRq8Mffn2_KcFvKZj8M2wZeUZ6lYbTSrz6dqy4Kqo1Q",
        ["OldFormatDeadlineRotationOff"] = "eyJhbGciOiJIUzUxMiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJlbmNvZGVkLXVzZXIiLCJzaGlmdF91aWQiOiI0MiIsInNoaWZ0X3NjaGVtYSI6IjIiLCJzaGlmdF9zdiI6IjMiLCJzaGlmdF9wb2xpY3kiOiI0Iiwic2hpZnRfZmFjdG9yIjoiMiIsInNoaWZ0X21mYSI6ImZhbHNlIiwic2hpZnRfcm91dGUiOiJsb2NhbCIsInNoaWZ0X2NsaWVudCI6ImlkZW50aXR5LWhvc3QiLCJzaGlmdF9yZXNvdXJjZSI6ImlkZW50aXR5LWFwaSIsInNoaWZ0X2V4dGVybmFsIjoiZmFsc2UiLCJhdXRoX3RpbWUiOiIxNzk3NTAxMzAwIiwic2hpZnRfbGVnYWN5X3VudGlsIjoiMTc5NzY3NDQwMCIsInNoaWZ0X3B1cnBvc2UiOiJyZWZyZXNoIiwianRpIjoiNjIyZjhlYmFkZjFlNDIxNmFhN2ExMzU1MTdlM2YxMDAiLCJpYXQiOjE3OTc1MDE2MDAsIm5iZiI6MTc5NzUwMTYwMCwiZXhwIjoxNzk3Njc0NDAwLCJpc3MiOiJodHRwczovL2lkZW50aXR5LmludmFsaWQiLCJhdWQiOiJpZGVudGl0eS1yZWZyZXNoIn0.4MBUilJtkWcdX927WNPR-C-18IgQ7zHS8d8-7-RJPKHm_oftepV-Akg8V4SqZ45XhubEWVG0a5p0LiLphvHWtQ",
    };

    public static TheoryData<string> Kinds => new(Frozen.Keys);

    private readonly ControlledClock clock = new(Now);
    private readonly IdentityAdmissionOptions options;

    public FrozenRefreshTokenTests()
    {
        using var rsa = RSA.Create(2048);

        options = new(
            "https://identity.invalid",
            "identity-refresh",
            rsa.ExportRSAPrivateKey(),
            Enumerable.Range(1, 64).Select(x => (byte)x).ToArray(),
            new byte[32],
            PolicyRevision: 4);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_frozen_token_is_read_as_it_was(string kind)
    {
        var read = new AdmissionTokenCodec(options, clock).ReadRefresh(Frozen[kind]);

        Assert.Equal(Expected(kind), read);
        Assert.Equal(PreviousRefreshTokenReader.Read(Frozen[kind], options, clock), read);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_new_token_says_the_same_and_the_previous_version_reads_it(string kind)
    {
        var written = Write(kind);

        Assert.Equal(Part(Frozen[kind], 0), Part(written, 0));

        var (frozen, now) = (Values(Frozen[kind]), Values(written));

        // Without a session the token's ID is random.
        if (Expected(kind).SessionID is null)
        {
            Assert.Equal(frozen["jti"].Length, now["jti"].Length);

            now["jti"] = frozen["jti"];
        }

        Assert.Equal(frozen.OrderBy(x => x.Key), now.OrderBy(x => x.Key));
        Assert.Equal(Expected(kind), PreviousRefreshTokenReader.Read(written, options, clock));
        Assert.Equal(Expected(kind), PreviousRefreshTokenReader.Read(written, options, clock, allowExpired: false));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_frozen_token_past_its_expiry_is_read_and_renews_nothing(string kind)
    {
        clock.Advance(TimeSpan.FromDays(30));

        var codec = new AdmissionTokenCodec(options, clock);

        Assert.Equal(Expected(kind), codec.ReadRefresh(Frozen[kind]));
        Assert.Null(codec.ValidateRefresh(Frozen[kind]));
    }

    [Fact]
    public void A_frozen_token_is_refused_by_a_host_with_another_key_issuer_or_audience()
    {
        foreach (var token in Frozen.Values)
        {
            Assert.Null(Read(token, options with { RefreshKey = RandomNumberGenerator.GetBytes(64) }));
            Assert.Null(Read(token, options with { Issuer = "https://other.invalid" }));
            Assert.Null(Read(token, options with { RefreshAudience = "other-refresh" }));
        }

        SignedInContext? Read(string token, IdentityAdmissionOptions host) => new AdmissionTokenCodec(host, clock).ReadRefresh(token);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-7")]
    [InlineData("text")]
    [InlineData("99999999999999999999")]
    public void A_token_that_names_no_possible_session_is_refused(string sessionID)
    {
        var values = Values(Frozen["RotationOn"]);

        Assert.NotNull(new AdmissionTokenCodec(options, clock).ReadRefresh(Sign(values)));

        values["sid"] = JsonSerializer.Serialize(sessionID);

        Assert.Null(new AdmissionTokenCodec(options, clock).ReadRefresh(Sign(values)));
    }

    [Fact]
    public void A_token_that_names_a_session_but_has_no_ID_is_refused_and_one_without_a_session_is_read()
    {
        var withSession = Values(Frozen["RotationOn"]);
        var without = Values(Frozen[RotationOff]);

        withSession.Remove("jti");
        without.Remove("jti");

        Assert.Null(new AdmissionTokenCodec(options, clock).ReadRefresh(Sign(withSession)));
        Assert.Equal(Expected(RotationOff), new AdmissionTokenCodec(options, clock).ReadRefresh(Sign(without)));
    }

    // As a sign-in writes it: through the codec without a session, and through the sessions' format and values with one.
    private string Write(string kind)
    {
        var expected = Expected(kind);

        if (expected.SessionID is null)
        {
            return new AdmissionTokenCodec(options, clock)
                .Issue(new(expected.Proof, "synthetic", "Synthetic", [], Now))
                .RefreshToken;
        }

        return new AuthRefreshTokens(IdentityAdmissionServices.SessionOptions(options).RefreshTokenFormat).Write(
            new(expected.Proof.UserID, expected.SessionID, expected.TokenID, expected.ExpiresAt)
            {
                Claims = AdmissionTokenCodec.RefreshClaims(expected.Proof),
            },
            Now);
    }

    private static SignedInContext Expected(string kind)
    {
        var proof = new SessionProof(42, 3, 4, 2, true, Now.AddMinutes(-5), "identity-host", "identity-api", false, "encoded-user");
        var month = Now.AddDays(30);
        var old = proof with { MfaSatisfied = false, LegacyCompatibilityExpiresAt = Now.AddDays(2) };

        return kind switch
        {
            RotationOff => new(proof, month),
            "RotationOn" => new(proof, month, 7, TokenID),
            "App" => new(proof with
            {
                ClientID = "orders",
                Audience = "orders",
                External = true,
                AppBinding = new string('A', 64),
                MfaSatisfied = false,
            }, month, 7, TokenID),
            "Microsoft" => new(proof with
            {
                Provider = SignInProvider.Microsoft,
                Tenant = "0f8fad5b-d9cb-469f-a165-70867728950e",
                ProviderConfirmed = true,
            }, month, 7, TokenID),
            "OldFormatDeadline" => new(old, Now.AddDays(2), 7, TokenID),
            OldFormatDeadlineRotationOff => new(old, Now.AddDays(2)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static string Part(string token, int index) => Base64UrlEncoder.Decode(token.Split('.')[index]);

    // Each value as JSON, so a number and the same number as text differ.
    private static Dictionary<string, string> Values(string token) =>
        JsonDocument.Parse(Part(token, 1)).RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetRawText());

    private string Sign(Dictionary<string, string> values)
    {
        var payload = "{" + string.Join(',', values.Select(x => $"\"{x.Key}\":{x.Value}")) + "}";
        var input = Frozen[RotationOff].Split('.')[0] + "." + Base64UrlEncoder.Encode(payload);

        return input + "." + Base64UrlEncoder.Encode(HMACSHA512.HashData(options.RefreshKey, System.Text.Encoding.ASCII.GetBytes(input)));
    }
}
