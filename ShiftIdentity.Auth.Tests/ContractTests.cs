using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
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

        Assert.Equal([nameof(SignInRequest.Identifier), nameof(SignInRequest.Password)],
            results.SelectMany(x => x.MemberNames).Order());
    }

    [Fact]
    public void A_session_answer_carries_the_tokens_a_sign_in_issued()
    {
        var expires = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

        var session = SessionResponse.From(new AuthTokens("access", expires, "refresh", expires.AddDays(30)));

        Assert.Equal(("access", expires, "refresh", expires.AddDays(30)),
            (session.AccessToken, session.AccessTokenExpiresAt, session.RefreshToken, session.RefreshTokenExpiresAt));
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
            "25 StepExpired", "26 PasswordWrong", "27 ProviderTokenRefused",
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
        AssertCodes(AuthResultCodes.Of, AuthIdentifierSetResult.Set);

        Assert.All(Enum.GetValues<AuthPasswordFailure>(), x => Assert.True(Enum.IsDefined(AuthResultCodes.Of(x))));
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
