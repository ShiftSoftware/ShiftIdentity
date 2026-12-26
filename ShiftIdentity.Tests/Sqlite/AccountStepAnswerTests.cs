using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// The exact answers of the steps of a password change, and of adding or replacing an authenticator. What the steps do is in
/// <see cref="AccountStepTests"/>.
/// </summary>
[Trait("Category", "Http")]
public sealed class AccountStepAnswerTests(SqliteIdentityFixture fixture) : ExactAnswers(fixture), IClassFixture<SqliteIdentityFixture>
{
    private const string NewPassword = "A new synthetic phrase 42!";

    private readonly SqliteIdentityFixture fixture = fixture;

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task A_password_change_answers_each_step_and_a_session(bool code, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code);

        var answer = await StartPasswordAsync(host, user);

        Assert.Equal(Step(5, "09:05:00", 4, handle: true), Hidden(answer));

        var first = HandleOf(answer);

        Assert.Equal(InvalidProof, await ProvePasswordAsync(host, first, "not the password"));

        answer = await ProvePasswordAsync(host, first);

        if (code)
        {
            Assert.Equal(Step(0, "09:05:00", 4, handle: true), Hidden(answer));
            Assert.Equal(InvalidProof, await PasswordCodeAsync(host, HandleOf(answer), "000000"));

            answer = await PasswordCodeAsync(host, HandleOf(answer), Code());
        }

        Assert.Equal(Step(1, "09:05:00", 4, handle: true), Hidden(answer));
        Assert.Equal(UnknownHandle, await ProvePasswordAsync(host, first));

        AssertPasswordChanged(user, await CompleteAsync(host, HandleOf(answer)));

        Assert.Equal(UnknownHandle, await CompleteAsync(host, HandleOf(answer)));
        Assert.Equal(Stale, await StartPasswordAsync(host, user));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("", false)]
    [InlineData("code", true)]
    [InlineData("mandatory", true)]
    [InlineData("mandatory", false)]
    [InlineData("email", true)]
    public async Task A_sign_in_that_owes_a_new_password_answers_each_step_and_a_session(string owed, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: false);

        await OweAsync(owed);
        await UpdateUserAsync(x => x.RequireChangePassword = true);

        var answer = await CompleteAsync(host, HandleOf(await LoginAsync(host)));

        switch (owed)
        {
            case "":
                AssertPasswordChanged(user, answer);

                break;

            case "code":
                Assert.Equal(Step(0, "09:05:00", 4, handle: true), Hidden(answer));
                AssertPasswordChanged(user, await PasswordCodeAsync(host, HandleOf(answer), Code()));

                break;

            case "mandatory":
                Assert.Equal(Step(3, "09:05:00", 4, handle: true, newAuthenticator: true), Hidden(answer));
                Assert.Equal(InvalidProof, await ConfirmAsync(host, HandleOf(answer), "000000"));
                AssertMfaChanged(user, await ConfirmAsync(host, HandleOf(answer), FirstCode(answer)), passwordAlsoChanged: true);

                break;

            case "email":
                Assert.Equal($$"""200 {"kind":"passwordChanged","continuation":{{Step(4, "09:05:00", 4)[4..]}}}""", answer);

                break;
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task An_authenticator_answers_each_step_and_a_session(bool replace, bool rotate)
    {
        fixture.RotateRefreshTokens(rotate);

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: replace);
        var purpose = replace ? 5 : 3;

        Assert.Equal(InvalidGrant, await StartMfaAsync(host, user, !replace));

        var answer = await StartMfaAsync(host, user, replace);

        Assert.Equal(Step(replace ? 0 : 5, "09:10:00", purpose, handle: true), Hidden(answer));

        var first = HandleOf(answer);

        if (replace)
        {
            Assert.Equal(InvalidProof, await ExistingAsync(host, first, "000000"));

            answer = await ExistingAsync(host, first, Code());

            Assert.Equal(UnknownHandle, await ExistingAsync(host, first, Code()));
        }
        else
        {
            Assert.Equal(InvalidProof, await MfaPasswordAsync(host, first, "not the password"));

            answer = await MfaPasswordAsync(host, first);

            Assert.Equal(UnknownHandle, await MfaPasswordAsync(host, first));
        }

        Assert.Equal(Step(3, "09:10:00", purpose, handle: true, newAuthenticator: true), Hidden(answer));
        Assert.Matches("(%3A|:)" + fixture.Username + "\\\\?", answer);
        Assert.Equal(InvalidProof, await ConfirmAsync(host, HandleOf(answer), "000000"));

        AssertMfaChanged(user, await ConfirmAsync(host, HandleOf(answer), FirstCode(answer)));

        Assert.Equal(UnknownHandle, await ConfirmAsync(host, HandleOf(answer), FirstCode(answer)));
        Assert.Equal(Stale, await StartMfaAsync(host, user, replace: true));
    }

    [Fact]
    public async Task A_verified_email_that_is_owed_is_the_answer_after_a_new_authenticator()
    {
        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: false);

        await OweAsync("email");

        var answer = await MfaPasswordAsync(host, HandleOf(await StartMfaAsync(host, user)));

        Assert.Equal(
            $$"""200 {"kind":"mfaChanged","continuation":{{Step(4, "09:05:00")[4..]}},"passwordAlsoChanged":false}""",
            await ConfirmAsync(host, HandleOf(answer), FirstCode(answer)));
    }

    [Fact]
    public async Task What_a_user_owes_comes_before_an_authenticator_and_stops_a_password_change()
    {
        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: false);

        await OweAsync("password");

        Assert.Equal(Step(1, "09:05:00"), await StartMfaAsync(host, user));
        Assert.Equal(Step(1, "09:05:00"), await StartMfaAsync(host, user, replace: true));
        Assert.Equal(Step(5, "09:05:00", 4, handle: true), Hidden(await StartPasswordAsync(host, user)));

        await OweAsync("recovery");

        Assert.Equal(Step(2, "09:05:00"), await StartMfaAsync(host, user));

        var answer = await StartPasswordAsync(host, user);

        Assert.Equal(Step(2, "09:05:00", 4), await ProvePasswordAsync(host, HandleOf(answer)));
        Assert.Equal(UnknownHandle, await ProvePasswordAsync(host, HandleOf(answer)));

        await OweAsync("");

        var ready = HandleOf(await ProvePasswordAsync(host, HandleOf(await StartPasswordAsync(host, user))));

        await OweAsync("recovery");

        Assert.Equal(Step(2, "09:05:00", 4), await CompleteAsync(host, ready));
    }

    [Theory]
    [InlineData("short", 0)]
    [InlineData("aaaaaaaaaaaaaaaaaaaa", 3)]
    [InlineData("current", 4)]
    [InlineData("long", 1)]
    [InlineData("\u0007 is not a text", 2)]
    public async Task A_new_password_that_breaks_a_rule_is_refused_with_the_rule_and_another_one_can_follow(string password, int failure)
    {
        await fixture.SetPasswordAsync(SqlIdentityFixture.PolicyValidPassword);

        using var host = new IdentityHttpHost(fixture);

        await UpdateUserAsync(x => x.RequireChangePassword = true);

        var handle = HandleOf(await SendAsync(host, "login", null,
            new PasswordLoginRequest(fixture.Username, SqlIdentityFixture.PolicyValidPassword, Proof.Challenge)));

        var sent = password switch
        {
            "current" => SqlIdentityFixture.PolicyValidPassword,
            "long" => string.Concat(Enumerable.Range(0, 100).Select(x => "word" + x % 10)),
            _ => password,
        };

        Assert.Equal($$"""400 {"kind":"refused","code":9,"passwordFailure":{{failure}}}""", await CompleteAsync(host, handle, sent));
        Assert.StartsWith("""200 {"kind":"passwordChanged",""", await CompleteAsync(host, handle));
    }

    [Theory]
    [InlineData("password-change")]
    [InlineData("mfa/start")]
    public async Task What_starts_no_step_is_refused(string route)
    {
        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: false);

        string?[] wrong = ["", null, Proof.Challenge + "A", Proof.Challenge[..42], Proof.Challenge[..42] + "B", new string('=', 43)];

        foreach (var token in new[] { null, "nonsense", user.Token })
        {
            foreach (var challenge in wrong)
                Assert.Equal(InvalidRequest, await SendAsync(host, route, token, new { CodeChallenge = challenge }));

            Assert.Equal(InvalidRequest, await SendAsync(host, route, token, new { }));
        }

        Assert.Equal(InvalidGrant, await SendAsync(host, route, null, new { CodeChallenge = Proof.Challenge }));
        Assert.Equal(InvalidGrant, await SendAsync(host, route, "nonsense", new { CodeChallenge = Proof.Challenge }));
        Assert.Equal(InvalidGrant, await SendAsync(host, route, user.RefreshToken, new { CodeChallenge = Proof.Challenge }));

        await AssertNoRequestsAsync(host, route, null, """{"codeChallenge":1}""");

        // A step never outlives the access token that started it.
        Clock.Advance(TimeSpan.FromMinutes(12));

        Assert.Contains("\"expiresAt\":\"2026-01-05T09:15:00+00:00\"", await SendAsync(host, route, user.Token, new { CodeChallenge = Proof.Challenge }));

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await SendAsync(host, route, user.Token, new { CodeChallenge = Proof.Challenge }));

        Clock.Advance(TimeSpan.FromMinutes(3));

        Assert.Equal(InvalidGrant, await SendAsync(host, route, user.Token, new { CodeChallenge = Proof.Challenge }));
    }

    [Fact]
    public async Task Each_route_takes_the_handles_of_its_own_operations()
    {
        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: false);
        var request = new { Code = "000000", fixture.Password, CurrentPassword = "x", NewPassword = "x", CodeVerifier = IdentityHttpHost.Pkce().Verifier };

        var handles = new Dictionary<string, string>
        {
            ["login"] = await LoginHandleAsync(host),
            ["password"] = HandleOf(await StartPasswordAsync(host, user)),
            ["enrollment"] = HandleOf(await StartMfaAsync(host, user)),
            ["confirmation"] = HandleOf(await SendAsync(host, "admin-confirmation", user.Token, new StartPasswordChangeRequest(Proof.Challenge))),
        };

        await UpdateStateAsync(x => fixture.SetSyntheticFactor(x, fixture.FactorSecret));

        handles["replacement"] = HandleOf(await StartMfaAsync(host, user, replace: true));

        var taken = new Dictionary<string, string[]>
        {
            ["login/mfa"] = ["login"],
            ["password-change/password"] = ["password"],
            ["password-change/mfa"] = ["password"],
            ["password-change/complete"] = ["password"],
            ["mfa/password"] = ["enrollment"],
            ["mfa/existing"] = ["replacement"],
            ["mfa/confirm"] = ["password", "enrollment", "replacement"],
            ["operations/cancel"] = ["login", "password", "enrollment", "confirmation", "replacement"],
        };

        // One that is let through is refused for its verifier.
        foreach (var (route, own) in taken)
        {
            foreach (var (name, handle) in handles)
                Assert.Equal((route, name, own.Contains(name) ? InvalidGrant : OtherPurpose), (route, name, await SendAsync(host, route, handle, request, "Operation")));
        }
    }

    [Theory]
    [InlineData("password-change/password")]
    [InlineData("password-change/mfa")]
    [InlineData("password-change/complete")]
    [InlineData("mfa/password")]
    [InlineData("mfa/existing")]
    [InlineData("mfa/confirm")]
    public async Task What_continues_no_step_is_refused(string route)
    {
        using var host = new IdentityHttpHost(fixture);

        var (user, handle, right) = await ReadyAsync(host, route);

        Assert.Equal(UnknownHandle, await SendAsync(host, route, null, right));
        Assert.Equal(UnknownHandle, await SendAsync(host, route, user.Token, right));
        Assert.Equal(UnknownHandle, await SendAsync(host, route, "nonsense", right, "Operation"));

        // The handle of a sign-in, whose verifier it is too.
        Assert.Equal(OtherPurpose, await SendAsync(host, route, await LoginHandleAsync(host), right, "Operation"));

        await AssertNoRequestsAsync(host, route, handle, """{"codeVerifier":1}""");

        foreach (var name in right.Keys)
        {
            var tooLong = new string(name == "code" ? '1' : 'x', name switch { "code" => 9, "codeVerifier" => 129, "newPassword" => 513, _ => 1025 });

            foreach (var value in new[] { null, "", "   ", tooLong })
                Assert.Equal(InvalidRequest, await SendAsync(host, route, handle, new Dictionary<string, string?>(right) { [name] = value }, "Operation"));
        }

        Assert.Equal(InvalidRequest, await SendAsync(host, route, handle, new { }, "Operation"));
        Assert.Equal(InvalidRequest, await SendAsync(host, route, handle, new Dictionary<string, string?>(right) { ["codeVerifier"] = "short" }, "Operation"));

        Assert.Equal(InvalidGrant, await SendAsync(host, route, handle,
            new Dictionary<string, string?>(right) { ["codeVerifier"] = IdentityHttpHost.Pkce().Verifier }, "Operation"));

        await UpdateUserAsync(x => x.IsActive = false);

        Assert.Equal(AccountUnavailable, await SendAsync(host, route, handle, right, "Operation"));

        await UpdateUserAsync(x => x.IsActive = true);
        await UpdateStateAsync(x => x.SecurityVersion++);

        Assert.Equal(Stale, await SendAsync(host, route, handle, right, "Operation"));

        await UpdateStateAsync(x => x.SecurityVersion--);
        await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (10, Clock.GetUtcNow()));

        Assert.Equal(AttemptsExhausted, await SendAsync(host, route, handle, right, "Operation"));

        await UpdateStateAsync(x => (x.FailedProofs, x.FailureWindowStart) = (0, null));

        Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Equal(Expired, await SendAsync(host, route, handle, right, "Operation"));
        Assert.Equal(UnknownHandle, await SendAsync(host, route, handle, right, "Operation"));
    }

    [Theory]
    [InlineData("password-change/password")]
    [InlineData("password-change/mfa")]
    [InlineData("password-change/complete")]
    [InlineData("mfa/password")]
    [InlineData("mfa/existing")]
    [InlineData("mfa/confirm")]
    public async Task A_database_that_fails_is_unavailable_and_a_change_at_the_same_time_is_stale(string route)
    {
        foreach (var conflict in new[] { false, true })
        {
            var expected = conflict ? Stale : Unavailable;
            var fault = new CommitFault(conflict);

            using var host = new IdentityHttpHost(fixture, null, null, fault);

            var (user, handle, right) = await ReadyAsync(host, route);

            fault.On = true;

            Assert.Equal(expected, await SendAsync(host, route, handle, right, "Operation"));
            Assert.Equal(expected, await SendAsync(host, "password-change", user.Token, new { CodeChallenge = Proof.Challenge }));
            Assert.Equal(expected, await SendAsync(host, "mfa/start", user.Token, new { CodeChallenge = Proof.Challenge }));

            fault.On = false;

            Assert.StartsWith("200 ", await SendAsync(host, route, handle, right, "Operation"));

            await fixture.ResetAsync();
        }
    }

    [Fact]
    public async Task A_rule_of_the_endpoint_is_asked_only_for_a_sign_in_that_owed_the_new_password()
    {
        var registrations = new ServiceCollection();

        IdentityHttpHost.AddAdmissionServices(registrations, fixture, new("test-client", "test-api"), null, runStartupMigration: false);

        await using var provider = registrations.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var services = scope.ServiceProvider.GetRequiredService<IdentityAdmissionServices>();
        var (asked, changed) = (0, new List<long>());

        using var host = new IdentityHttpHost(fixture);

        var user = await SignInAsync(host, code: true);

        // A sign-in that owes the new password is refused at both steps that can save it.
        await UpdateUserAsync(x => x.RequireChangePassword = true);

        var handle = HandleOf(await LoginAsync(host));

        Assert.Equal(AuthenticationFailure.AccountUnavailable, Assert.IsType<AuthenticationRefused>(await PasswordAsync(handle, may: false)).Code);

        handle = Assert.IsType<ChallengeRequired>(await PasswordAsync(handle, may: true)).Challenge.Handle!;

        Assert.Equal(AuthenticationFailure.AccountUnavailable, Assert.IsType<AuthenticationRefused>(await CodeAsync(handle, may: false)).Code);
        Assert.Equal((3, 0), (asked, changed.Count));

        // A signed-in user is not asked about.
        await UpdateUserAsync(x => x.RequireChangePassword = false);

        handle = HandleOf(await ProvePasswordAsync(host, HandleOf(await StartPasswordAsync(host, user))));
        handle = Assert.IsType<ChallengeRequired>(await CodeAsync(handle, may: false)).Challenge.Handle!;

        Assert.Empty(changed);
        Assert.IsType<PasswordChanged>(await PasswordAsync(handle, may: false));
        Assert.Equal(3, asked);
        Assert.Equal([fixture.UserID], changed);

        Task<AuthOutcome> PasswordAsync(string handle, bool may) => AccountSecurityService.CompletePasswordChangeAsync(
            services, handle, NewPassword, Proof.Verifier, _ => Answer(may), x => changed.Add(x.ID), Ct);

        Task<AuthOutcome> CodeAsync(string handle, bool may) => AccountSecurityService.CompleteMfaAsync(
            services, handle, Code(), Proof.Verifier, _ => Answer(may), x => changed.Add(x.ID), Ct);

        Task<bool> Answer(bool may)
        {
            asked++;

            return Task.FromResult(may);
        }
    }

    // The signed-in user, the handle that waits for the route, and the request that is right for it.
    private async Task<(TokenDTO User, string Handle, Dictionary<string, string?> Right)> ReadyAsync(IdentityHttpHost host, string route)
    {
        var user = await SignInAsync(host, code: route is "password-change/mfa" or "mfa/existing");

        var answer = route.StartsWith("mfa")
            ? await StartMfaAsync(host, user, route == "mfa/existing")
            : await StartPasswordAsync(host, user);

        if (route is "password-change/mfa" or "password-change/complete")
            answer = await ProvePasswordAsync(host, HandleOf(answer));

        if (route == "mfa/confirm")
            answer = await MfaPasswordAsync(host, HandleOf(answer));

        var (name, value) = route switch
        {
            "password-change/complete" => ("newPassword", NewPassword),
            "password-change/mfa" or "mfa/existing" => ("code", Code()),
            "mfa/confirm" => ("code", FirstCode(answer)),
            _ => ("currentPassword", fixture.Password),
        };

        return (user, HandleOf(answer), new() { [name] = value, ["codeVerifier"] = Proof.Verifier });
    }

    // Of a sign-in that waits for its code. The user is left as before.
    private async Task<string> LoginHandleAsync(IdentityHttpHost host)
    {
        byte[]? secret = null;
        var generation = 0L;

        await UpdateStateAsync(x =>
        {
            (secret, generation) = (x.ProtectedTotpSecret, x.FactorGeneration);

            if (secret is null)
                fixture.SetSyntheticFactor(x, fixture.FactorSecret);
        });

        var handle = HandleOf(await LoginAsync(host));

        if (secret is null)
            await UpdateStateAsync(x => fixture.SetSyntheticFactor(x, null));

        await UpdateStateAsync(x => x.FactorGeneration = generation);

        return handle;
    }

    private static async Task AssertNoRequestsAsync(IdentityHttpHost host, string route, string? handle, string wrongType)
    {
        Assert.Equal("400 [no-store]  ", await RawAsync(host, route, handle, "null"));
        Assert.Equal("400 [no-store]  ", await RawAsync(host, route, handle, ""));
        Assert.Equal("400 []  ", await RawAsync(host, route, handle, "{"));
        Assert.Equal("400 []  ", await RawAsync(host, route, handle, wrongType));
        Assert.Equal("415 []  ", await RawAsync(host, route, handle, "{}", "text/plain"));
    }

    /// <summary>Signs in, with a code of an authenticator when the user is to have one, and is ready for the next code.</summary>
    private async Task<TokenDTO> SignInAsync(IdentityHttpHost host, bool code)
    {
        if (!code)
            return await SignInAsync(host);

        // The user has it since before the sign-in, whose password alone is enough while the host has MFA off.
        await UpdatePolicyAsync(x => x.MfaEnabled = false);
        await UpdateStateAsync(x => fixture.SetSyntheticFactor(x, fixture.FactorSecret));

        var user = await SignInAsync(host);

        await UpdatePolicyAsync(x => x.MfaEnabled = true);

        return user;
    }

    private Task<string> LoginAsync(IdentityHttpHost host) =>
        SendAsync(host, "login", null, new PasswordLoginRequest(fixture.Username, fixture.Password, Proof.Challenge));

    private static Task<string> StartPasswordAsync(IdentityHttpHost host, TokenDTO user) =>
        SendAsync(host, "password-change", user.Token, new StartPasswordChangeRequest(Proof.Challenge));

    private Task<string> ProvePasswordAsync(IdentityHttpHost host, string handle, string? password = null) =>
        SendAsync(host, "password-change/password", handle, new PasswordChangeProofRequest(password ?? fixture.Password, Proof.Verifier), "Operation");

    private static Task<string> PasswordCodeAsync(IdentityHttpHost host, string handle, string code) =>
        SendAsync(host, "password-change/mfa", handle, new CompleteMfaRequest(code, Proof.Verifier), "Operation");

    private static Task<string> CompleteAsync(IdentityHttpHost host, string handle, string password = NewPassword) =>
        SendAsync(host, "password-change/complete", handle, new CompletePasswordChangeRequest(password, Proof.Verifier), "Operation");

    private static Task<string> StartMfaAsync(IdentityHttpHost host, TokenDTO user, bool replace = false) =>
        SendAsync(host, "mfa/start", user.Token, new StartMfaRequest(Proof.Challenge, replace));

    private Task<string> MfaPasswordAsync(IdentityHttpHost host, string handle, string? password = null) =>
        SendAsync(host, "mfa/password", handle, new PasswordChangeProofRequest(password ?? fixture.Password, Proof.Verifier), "Operation");

    private static Task<string> ExistingAsync(IdentityHttpHost host, string handle, string code) =>
        SendAsync(host, "mfa/existing", handle, new CompleteMfaRequest(code, Proof.Verifier), "Operation");

    private static Task<string> ConfirmAsync(IdentityHttpHost host, string handle, string code) =>
        SendAsync(host, "mfa/confirm", handle, new CompleteMfaRequest(code, Proof.Verifier), "Operation");

    // The first code of the authenticator an answer gives.
    private string FirstCode(string answer) =>
        new Totp(Base32Encoding.ToBytes(answer.Split("\"secret\":\"")[1].Split('"')[0].Replace(" ", ""))).ComputeTotp(Clock.GetUtcNow().UtcDateTime);
}
