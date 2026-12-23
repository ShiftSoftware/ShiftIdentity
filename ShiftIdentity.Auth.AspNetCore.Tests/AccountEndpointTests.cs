using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// The account endpoints over HTTP, as a client sees them: register, sign in, refresh, the signed-in account, sign out,
/// and every refusal with its status and code.
/// </summary>
public sealed class AccountEndpointTests
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> RegisterAsync(TestHost host, string phone = Phone)
    {
        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone = phone, Password });

        Assert.Equal(200, status);

        return body.Get("Entity");
    }

    private static Task<(int Status, JsonElement Body)> SignInAsync(TestHost host, string identifier, string password = Password)
    {
        return host.Client.PostJsonAsync("api/auth/login", new { Identifier = identifier, Password = password });
    }

    [Fact]
    public async Task An_account_registers_signs_in_refreshes_reads_itself_and_signs_out()
    {
        await using var host = await TestHost.StartAsync();

        var registered = await RegisterAsync(host);

        Assert.Equal(Phone, registered.Get("Account").Get("Phone").GetString());
        Assert.NotEmpty(registered.Get("Session").Get("AccessToken").GetString()!);

        // Another spelling of the same number.
        var (signInStatus, signIn) = await SignInAsync(host, "+9647501234567");

        Assert.Equal(200, signInStatus);
        Assert.Equal(1, signIn.Get("Entity").Get("Step").GetInt32());

        var session = signIn.Get("Entity").Get("Session");
        var (refreshStatus, refreshed) = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = session.Get("RefreshToken").GetString() });

        Assert.Equal(200, refreshStatus);
        Assert.NotEqual(session.Get("RefreshToken").GetString(), refreshed.Get("Entity").Get("RefreshToken").GetString());

        var accessToken = refreshed.Get("Entity").Get("AccessToken").GetString();
        var (meStatus, me) = await host.Client.GetJsonAsync("api/auth/me", accessToken);

        Assert.Equal(200, meStatus);
        Assert.Equal(registered.Get("Account").Get("ID").GetString(), me.Get("Entity").Get("ID").GetString());

        var refreshToken = refreshed.Get("Entity").Get("RefreshToken").GetString();

        Assert.Equal(200, (await host.Client.PostJsonAsync("api/auth/logout", new { RefreshToken = refreshToken })).Status);

        // The refresh token and the access token both end with the session.
        var afterRefresh = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = refreshToken });
        var afterMe = await host.Client.GetJsonAsync("api/auth/me", accessToken);

        Assert.Equal((400, "SessionEnded"), (afterRefresh.Status, afterRefresh.Body.Code()));
        Assert.Equal((400, "SessionEnded"), (afterMe.Status, afterMe.Body.Code()));

        // Signing out again is not an error.
        Assert.Equal(200, (await host.Client.PostJsonAsync("api/auth/logout", new { RefreshToken = refreshToken })).Status);
    }

    [Fact]
    public async Task An_account_registers_with_an_email_and_signs_in_whatever_its_case()
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Email = "Sara@Example.com", Password });

        Assert.Equal((200, "Sara@Example.com"), (status, body.Get("Entity").Get("Account").Get("Email").GetString()));
        Assert.Equal(200, (await SignInAsync(host, "sara@example.COM")).Status);
    }

    [Theory]
    [InlineData(null, null, Password, 400, "InvalidRequest")]
    [InlineData("12", null, Password, 400, "IdentifierInvalid")]
    [InlineData(Phone, null, "short", 400, "PasswordTooShort")]
    [InlineData(null, "sara.ali@example.com", "sara.ali@example.com", 400, "PasswordBlocked")]
    public async Task Register_refuses_what_it_cannot_take(string? phone, string? email, string password, int expectedStatus, string expectedCode)
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone = phone, Email = email, Password = password });

        Assert.Equal((expectedStatus, expectedCode), (status, body.Code()));
        Assert.Equal(0, await host.WithAsync((TestDb db) => db.Customers.CountAsync(Ct)));
    }

    [Fact]
    public async Task A_refused_field_is_named_for_the_form()
    {
        await using var host = await TestHost.StartAsync();

        var (_, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone, Password = "short" });

        Assert.Equal("Password", body.Get("Message").Get("SubMessages")[0].Get("For").GetString());
    }

    [Fact]
    public async Task A_phone_another_account_has_leaves_no_account_and_the_attempt_counted()
    {
        await using var host = await TestHost.StartAsync(services: x => x
            .AddSingleton<CommitLog>()
            .AddSingleton<OtherConnection>()
            .AddSaveHandler<CommitHandler>());

        await RegisterAsync(host);

        var log = host.App.Services.GetRequiredService<CommitLog>();

        // Run once, after the identifier saved in the same transaction was committed too.
        Assert.Equal(["committed with its identifier"], log.Lines);

        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone, Email = "new@example.com", Password });

        Assert.Equal((400, "IdentifierInUse"), (status, body.Code()));
        Assert.Equal(1, await host.WithAsync((TestDb db) => db.Customers.CountAsync(Ct)));
        Assert.Equal(1, await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>().CountAsync(Ct)));
        Assert.Equal(1, await host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().CountAsync(Ct)));
        Assert.Equal(2, await host.WithAsync((TestDb db) => db.Set<AuthThrottleBucket>().Select(x => x.Count).SingleAsync(Ct)));
        Assert.Single(log.Lines);
    }

    [Fact]
    public async Task Registrations_from_one_address_are_limited()
    {
        await using var host = await TestHost.StartAsync(options: o => o.Throttle.RegistrationsPerAddress = 1);

        await RegisterAsync(host);

        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Phone = "+9647501234568", Password });

        Assert.Equal((400, "TooManyAttempts"), (status, body.Code()));
    }

    [Fact]
    public async Task With_proof_required_register_answers_without_a_session_and_the_sign_in_waits_for_the_proof()
    {
        await using var host = await TestHost.StartAsync(options: o => o.Password.VerifiedOnly = true);

        var registered = await RegisterAsync(host);

        Assert.Equal(JsonValueKind.Null, registered.Get("Session").ValueKind);

        var refused = await SignInAsync(host, Phone);

        Assert.Equal((400, "InvalidCredentials"), (refused.Status, refused.Body.Code()));

        await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>().ExecuteUpdateAsync(x => x.SetProperty(i => i.Verified, true), Ct));

        Assert.Equal(200, (await SignInAsync(host, Phone)).Status);
    }

    [Fact]
    public async Task A_wrong_password_an_unknown_phone_and_an_account_without_a_password_are_one_answer()
    {
        await using var host = await TestHost.StartAsync();

        await RegisterAsync(host);
        await RegisterAsync(host, "+9647501234568");

        await host.WithAsync((TestDb db) => db.Customers
            .Where(x => x.Phone!.EndsWith("8"))
            .ExecuteUpdateAsync(x => x.SetProperty(c => c.PasswordHash, Array.Empty<byte>()).SetProperty(c => c.Salt, Array.Empty<byte>()), Ct));

        var wrong = await SignInAsync(host, Phone, "another long password");
        var unknown = await SignInAsync(host, "+9647501234569");
        var withoutPassword = await SignInAsync(host, "+9647501234568");

        Assert.Equal((400, "InvalidCredentials"), (wrong.Status, wrong.Body.Code()));
        Assert.Equal(wrong.Body.ToString(), unknown.Body.ToString());
        Assert.Equal(wrong.Body.ToString(), withoutPassword.Body.ToString());
        Assert.Equal((400, 400), (unknown.Status, withoutPassword.Status));

        // The same hashing work too. Without it, the answer takes a quarter of the time.
        var wrongTime = await FastestAsync(() => SignInAsync(host, Phone, "another long password"));
        var unknownTime = await FastestAsync(() => SignInAsync(host, "+9647501234569", "another long password"));
        var withoutPasswordTime = await FastestAsync(() => SignInAsync(host, "+9647501234568", "another long password"));

        Assert.True(unknownTime > wrongTime / 2, $"{unknownTime} against {wrongTime}");
        Assert.True(withoutPasswordTime > wrongTime / 2, $"{withoutPasswordTime} against {wrongTime}");
    }

    private static async Task<TimeSpan> FastestAsync(Func<Task> work)
    {
        var fastest = TimeSpan.MaxValue;

        for (var i = 0; i < 3; i++)
        {
            var start = Stopwatch.GetTimestamp();

            await work();

            var elapsed = Stopwatch.GetElapsedTime(start);

            fastest = elapsed < fastest ? elapsed : fastest;
        }

        return fastest;
    }

    [Fact]
    public async Task Attempts_on_a_known_and_an_unknown_phone_are_refused_from_the_same_one_on()
    {
        await using var host = await TestHost.StartAsync(options: o =>
        {
            o.Throttle.SignInsPerIdentifier = 2;
            o.Password.Budget.MaximumFailures = 2;
        });

        await RegisterAsync(host);

        foreach (var phone in new[] { Phone, "+9647501234569" })
        {
            var codes = new List<string?>();

            for (var i = 0; i < 3; i++)
                codes.Add((await SignInAsync(host, phone, "another long password")).Body.Code());

            Assert.Equal(["InvalidCredentials", "InvalidCredentials", "TooManyAttempts"], codes);
        }

        // The right password too.
        Assert.Equal(400, (await SignInAsync(host, Phone)).Status);
    }

    [Fact]
    public async Task The_accounts_own_budget_holds_without_the_throttle_and_a_right_password_clears_it()
    {
        await using var host = await TestHost.StartAsync(options: o =>
        {
            o.Throttle.SignInsPerIdentifier = null;
            o.Password.Budget.MaximumFailures = 2;
        });

        await RegisterAsync(host);

        await SignInAsync(host, Phone, "another long password");

        Assert.Equal(200, (await SignInAsync(host, Phone)).Status);
        Assert.Equal(0, await host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().Select(x => x.FailedProofs).SingleAsync(Ct)));

        await SignInAsync(host, Phone, "another long password");
        await SignInAsync(host, Phone, "another long password");

        var refused = await SignInAsync(host, Phone);

        Assert.Equal((400, "TooManyAttempts"), (refused.Status, refused.Body.Code()));
    }

    [Fact]
    public async Task A_blocked_account_is_told_so_only_with_its_password_and_its_sessions_stop()
    {
        await using var host = await TestHost.StartAsync();

        var session = (await RegisterAsync(host)).Get("Session");

        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.Blocked, true), Ct));

        var right = await SignInAsync(host, Phone);
        var wrong = await SignInAsync(host, Phone, "another long password");
        var me = await host.Client.GetJsonAsync("api/auth/me", session.Get("AccessToken").GetString());
        var refresh = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = session.Get("RefreshToken").GetString() });

        Assert.Equal((400, "SignInNotAllowed"), (right.Status, right.Body.Code()));
        Assert.Equal((400, "InvalidCredentials"), (wrong.Status, wrong.Body.Code()));
        Assert.Equal((400, "SignInNotAllowed"), (me.Status, me.Body.Code()));
        Assert.Equal((400, "SessionEnded"), (refresh.Status, refresh.Body.Code()));
    }

    [Fact]
    public async Task An_account_that_owes_a_new_password_gets_that_step_and_no_tokens()
    {
        await using var host = await TestHost.StartAsync();

        await RegisterAsync(host);
        await host.WithAsync((TestDb db) => db.Customers.ExecuteUpdateAsync(x => x.SetProperty(c => c.RequireChangePassword, true), Ct));

        var (status, body) = await SignInAsync(host, Phone);

        Assert.Equal((200, 3), (status, body.Get("Entity").Get("Step").GetInt32()));
        Assert.Equal(JsonValueKind.Null, body.Get("Entity").Get("Session").ValueKind);
    }

    [Fact]
    public async Task The_signed_in_endpoints_refuse_a_caller_without_a_valid_token()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(400, (await host.Client.GetJsonAsync("api/auth/me")).Status);
        Assert.Equal(400, (await host.Client.GetJsonAsync("api/auth/me", "not.a.token")).Status);

        // Before the request is checked, so a caller without a token learns nothing else.
        var change = await host.Client.PostJsonAsync("api/auth/password/change", new { });

        Assert.Equal((400, "SessionUnknown"), (change.Status, change.Body.Code()));

        var refresh = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = "not.a.token" });

        Assert.Equal((400, "SessionUnknown"), (refresh.Status, refresh.Body.Code()));
    }

    [Fact]
    public async Task With_the_password_off_its_endpoints_are_not_there_and_the_rest_are()
    {
        await using var host = await TestHost.StartAsync(options: o => o.Password.Enabled = false);

        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/register", new { Phone, Password })).Status);
        Assert.Equal(404, (await SignInAsync(host, Phone)).Status);
        Assert.Equal(400, (await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = "x" })).Status);
        Assert.Equal(400, (await host.Client.GetJsonAsync("api/auth/me")).Status);
    }

    [Fact]
    public async Task An_account_on_the_interfaces_with_its_own_column_names_works_the_same()
    {
        await using var host = await TestHost.StartAsync<MemberDb, Member, MemberSession>();

        var registered = await RegisterAsync(host);
        var token = registered.Get("Session").Get("AccessToken").GetString();

        Assert.Equal(200, (await SignInAsync(host, Phone)).Status);
        Assert.Equal(Phone, (await host.Client.GetJsonAsync("api/auth/me", token)).Body.Get("Entity").Get("Phone").GetString());
        Assert.Equal(Phone, await host.WithAsync((MemberDb db) => db.Set<Member>().Select(x => x.Mobile).SingleAsync(Ct)));

        // It has no email column, so an email is refused, not lost.
        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new { Email = "a@example.com", Password });

        Assert.Equal((400, "IdentifierInvalid"), (status, body.Code()));
    }

    public sealed class CommitLog
    {
        public List<string> Lines { get; } = [];
    }

    /// <summary>The host's own after-commit work on an account. It sees what the whole registration saved.</summary>
    public sealed class CommitHandler(CommitLog log, OtherConnection other) : IAfterCommitHandler<Customer>
    {
        public async ValueTask AfterCommitAsync(SavedRows<Customer> rows, CancellationToken cancellationToken)
        {
            foreach (var row in rows)
            {
                var known = await other.HasIdentifierAsync(row.Entity.ID, cancellationToken);

                log.Lines.Add(known ? "committed with its identifier" : "too early");
            }
        }
    }

    /// <summary>Asks in a scope of its own.</summary>
    public sealed class OtherConnection(IServiceScopeFactory scopes)
    {
        public async Task<bool> HasIdentifierAsync(long accountID, CancellationToken cancellationToken)
        {
            await using var scope = scopes.CreateAsyncScope();

            return await scope.ServiceProvider.GetRequiredService<TestDb>()
                .Set<AuthIdentifier>()
                .AnyAsync(x => x.AccountID == accountID, cancellationToken);
        }
    }
}
