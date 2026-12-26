using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The endpoints' requests, responses and result codes: a host's derived request binds with its own fields, the
/// requests validate with DataAnnotations, and every refusal of the package's services has a code whose name stays.
/// </summary>
public sealed class ContractTests
{
    [Fact]
    public void A_host_request_binds_its_own_fields_beside_the_package_ones()
    {
        var json = """{ "phone": "+15550100", "password": "secret-enough", "city": "Erbil" }""";

        var request = JsonSerializer.Deserialize<CustomerRegisterRequest>(json, JsonSerializerOptions.Web)!;

        Assert.Equal(("+15550100", "secret-enough", "Erbil"), (request.Phone, request.Password, request.City));
    }

    [Fact]
    public void A_request_without_its_required_values_is_refused_with_each_member_named()
    {
        var request = new SignInRequest();

        var results = new List<ValidationResult>();

        Assert.False(Validator.TryValidateObject(request, new(request), results, true));

        Assert.Equal([nameof(SignInRequest.CodeChallenge), nameof(SignInRequest.Password), nameof(SignInRequest.Username)],
            results.SelectMany(x => x.MemberNames).Order());
    }

    [Theory]
    [InlineData("  name ", "name")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void The_spaces_around_a_username_do_not_count(string? sent, string expected)
    {
        var json = JsonSerializer.Serialize(new { Username = sent });

        Assert.Equal(expected, JsonSerializer.Deserialize<SignInRequest>(json, JsonSerializerOptions.Web)!.Username);
    }

    [Fact]
    public void An_answer_says_its_kind_first_and_leaves_out_what_it_does_not_have()
    {
        var challenge = new AuthChallengeStep
        {
            Step = AuthOperationStep.ExistingMfa,
            Handle = "h",
            ExpiresAt = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
        };

        Assert.Equal(
            """{"kind":"challenge","Challenge":{"Step":0,"Handle":"h","ExpiresAt":"2026-12-14T10:00:00+00:00","Purpose":1,"NewAuthenticator":null,"Provider":null}}""",
            JsonSerializer.Serialize(new SignInAnswer { Challenge = challenge }));

        Assert.Equal(
            """{"kind":"refused","Code":9,"PasswordFailure":0,"Reason":"PasswordTooShort"}""",
            JsonSerializer.Serialize(new RefusedAnswer
            {
                Code = AuthFailureCode.InvalidNewPassword,
                PasswordFailure = AuthPasswordFailure.TooShort,
                Reason = nameof(AuthResultCode.PasswordTooShort),
            }));

        Assert.Equal("""{"kind":"refused","Code":2,"PasswordFailure":null}""", JsonSerializer.Serialize(new RefusedAnswer { Code = AuthFailureCode.InvalidGrant }));
        Assert.Equal("""{"kind":"returnToLogin"}""", JsonSerializer.Serialize(new ReturnToLoginAnswer()));
        Assert.Equal("""{"kind":"cancelled"}""", JsonSerializer.Serialize(new CancelledAnswer()));

        var session = new SignInAnswer { Session = new() };

        Assert.Equal("session", session.Kind);
        Assert.Equal("passwordChanged", new PasswordChangeAnswer { Continuation = session }.Kind);
        Assert.StartsWith("""{"kind":"mfaChanged",""", JsonSerializer.Serialize(new MfaChangeAnswer { Continuation = session }));
        Assert.EndsWith(",\"PasswordAlsoChanged\":false}", JsonSerializer.Serialize(new MfaChangeAnswer { Continuation = session }));
    }

    // The names are what clients read: renaming or renumbering one breaks them, so the list is pinned.
    [Fact]
    public void The_result_code_names_and_numbers_stay()
    {
        string[] pinned =
        [
            "1 InvalidRequest", "2 InvalidCredentials", "3 SignInNotAllowed", "4 TooManyAttempts", "5 Conflict",
            "6 PasswordTooShort", "7 PasswordTooLong", "8 PasswordInvalidText", "9 PasswordBlocked",
            "10 PasswordSameAsCurrent", "11 CodeWrong", "12 CodeNotSent", "13 CodeExpired", "14 CodeTooManyAttempts",
            "15 ResendTooSoon", "16 TooManySends", "17 SendFailed", "18 SessionUnknown", "19 SessionEnded",
            "20 SessionHeld", "21 IdentifierInvalid", "22 IdentifierInUse", "23 NotFound", "24 Unavailable",
            "25 StepExpired", "26 PasswordWrong", "27 ProviderTokenRefused", "28 StepUnknown", "29 SessionOutdated",
            "30 StepOutdated", "31 ReauthenticationRequired", "32 DeviceUnknown", "33 DeviceCodeUnknown",
            "34 DeviceCodeExpired", "35 DeviceCodeDecided", "36 DevicePending", "37 DeviceSlowDown", "38 DeviceDenied",
            "39 DeviceEnded", "40 DeviceSignInNotAllowed",
        ];

        Assert.Equal(pinned, Enum.GetValues<AuthResultCode>().Select(x => $"{(int)x} {x}"));
    }

    // A new status in a service must get its code here, or this fails: no refusal reaches a client without one.
    [Fact]
    public void Every_status_of_the_services_has_a_code_and_only_the_successes_have_none()
    {
        AssertCodes(AuthResultCodes.Of, AuthPasswordSignInStatus.Found);
        AssertCodes(AuthResultCodes.Of, AuthPasswordAdmission.Proven);
        AssertCodes(AuthResultCodes.Of, PhoneCodeSendStatus.Sent);
        AssertCodes(AuthResultCodes.Of, PhoneCodeCheckStatus.Accepted);
        AssertCodes(AuthResultCodes.Of, EmailCodeSendStatus.Sent);
        AssertCodes(AuthResultCodes.Of, EmailCodeCheckStatus.Accepted);
        AssertCodes(AuthResultCodes.Of, AuthSignInStatus.SignedIn);
        AssertCodes(AuthResultCodes.Of, AuthRefreshStatus.Refreshed);
        AssertCodes(AuthResultCodes.Of, AuthSignOutOthersStatus.SignedOutOthers);
        AssertCodes(AuthResultCodes.Of, AuthAuthenticatorStatus.Accepted);
        AssertCodes(AuthResultCodes.Of, AuthPasswordLoginStatus.Proven);
        AssertCodes(AuthResultCodes.Of, AuthIdentifierSetResult.Set);
        AssertCodes(AuthResultCodes.Of, AuthDeviceSignInStatus.Done);
        AssertCodes(AuthResultCodes.OfPoll, AuthDeviceSignInStatus.Done);

        Assert.All(Enum.GetValues<AuthPasswordFailure>(), x => Assert.True(Enum.IsDefined(AuthResultCodes.Of(x))));
    }

    // The numbers are ShiftIdentity's, which its client reads: a result code without one would leave the client with nothing.
    [Fact]
    public void Every_result_code_has_a_failure_code_and_the_numbers_stay()
    {
        string[] pinned =
        [
            "0 InvalidRequest", "1 InvalidProof", "2 InvalidGrant", "3 StaleOperation", "4 Expired", "5 AttemptsExhausted",
            "6 AccountUnavailable", "7 ClientDenied", "8 Unavailable", "9 InvalidNewPassword", "10 DuplicateIdentifier",
            "11 ReauthenticationRequired", "14 AuthorizationPending", "15 SlowDown", "16 AccessDenied", "17 ExpiredToken",
            "18 DeviceSignInNotAllowed",
        ];

        Assert.Equal(pinned, Enum.GetValues<AuthFailureCode>().Select(x => $"{(int)x} {x}"));

        foreach (var code in Enum.GetValues<AuthResultCode>())
        {
            var failure = AuthFailureCodes.Of(code);

            Assert.True(Enum.IsDefined(failure));
            Assert.Equal(failure == AuthFailureCode.InvalidNewPassword, AuthFailureCodes.PasswordFailureOf(code) is not null);
        }
    }

    [Fact]
    public void A_wrong_password_and_an_unknown_identifier_get_one_code()
    {
        Assert.Equal(AuthResultCodes.Of(AuthPasswordSignInStatus.NotFound), AuthResultCodes.Of(AuthPasswordAdmission.WrongPassword));
    }

    private static void AssertCodes<T>(Func<T, AuthResultCode?> code, T success) where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
        {
            var result = code(value);

            if (value.Equals(success))
                Assert.Null(result);
            else
                Assert.True(result is { } x && Enum.IsDefined(x), $"{typeof(T).Name}.{value} has no code.");
        }
    }

    private sealed record CustomerRegisterRequest : RegisterRequest
    {
        public string? City { get; init; }
    }
}
