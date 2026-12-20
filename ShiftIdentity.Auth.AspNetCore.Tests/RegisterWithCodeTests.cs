using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Registering with a code that proves the phone or the email, on a host with passwords and on one without: what makes an
/// account, what leaves none, and what is proven after it.
/// </summary>
public sealed class RegisterWithCodeTests
{
    private const string Phone = Flow.Phone;
    private const string Email = Flow.Email;
    private const string Password = Flow.Password;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Outbox outbox = new();

    // ── With passwords ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_a_password_a_right_code_verifies_the_phone_and_signs_in()
    {
        await using var host = await Flow.StartAsync(outbox);

        var session = await host.RegisterAsync(outbox);

        Assert.Equal(200, (await host.GetAsync("me", session.AccessToken)).Status);
        Assert.Equal([(Phone, true)], await host.IdentifiersAsync());

        var signedIn = await host.SignInAsync();

        Assert.Equal((200, 1), (signedIn.Status, signedIn.Step));
    }

    [Fact]
    public async Task With_a_password_and_no_code_the_account_is_there_and_cannot_sign_in_yet()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterUnprovenAsync();

        Assert.Equal([(Phone, false)], await host.IdentifiersAsync());
        Assert.Equal((401, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
    }

    [Fact]
    public async Task The_password_is_required_while_the_host_takes_one_and_the_code_is_not_used_up()
    {
        await using var host = await Flow.StartAsync(outbox);

        var code = await host.SendCodeAsync(outbox, purpose: 2);

        Assert.Equal((400, "InvalidRequest", "Password"), (await host.PostAsync("register", new { Phone, Code = code })).FieldRefusal);
        Assert.Equal(200, (await host.PostAsync("register", new { Phone, Password, Code = code })).Status);
    }

    // ── Without passwords ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Without_passwords_a_right_code_gives_an_account_with_no_password_and_a_session()
    {
        await using var host = await StartWithoutPasswordsAsync();

        var code = await host.SendCodeAsync(outbox, purpose: 2);
        var answer = await host.PostAsync("register", new { Phone, Code = code, DeviceID = "phone-1" });

        Assert.Equal(200, answer.Status);
        Assert.Equal(200, (await host.GetAsync("me", answer.Session.AccessToken)).Status);

        var customer = Assert.Single(await host.CustomersAsync());

        Assert.Equal((Phone, 0, 0), (customer.Phone, customer.PasswordHash.Length, customer.Salt.Length));
        Assert.Equal([(Phone, true)], await host.IdentifiersAsync());

        // There is no endpoint that takes a password.
        Assert.Equal(404, (await host.SignInAsync()).Status);

        // It comes back with another code.
        var again = await host.PostAsync("login/code", new { Phone, Code = await host.SendCodeAsync(outbox) });

        Assert.Equal((200, 1, true), (again.Status, again.Step, again.HasSession));
    }

    [Fact]
    public async Task Without_passwords_an_account_type_that_has_none_registers_too()
    {
        await using var host = await TestHost.StartAsync<VisitorDb, Visitor, VisitorSession>(
            services: x => x.AddSingleton(outbox),
            options: o =>
            {
                o.Password.Enabled = false;
                o.Codes.UsePhone<TestSender>();
            });

        var code = await host.SendCodeAsync(outbox, purpose: 2);
        var answer = await host.PostAsync("register", new { Phone, Code = code });

        Assert.Equal((200, true), (answer.Status, answer.HasSession));

        // Its account has no email and the host sends none.
        Assert.Equal((400, "IdentifierInvalid", "Email"), (await host.PostAsync("codes/send", new { Purpose = 2, Email })).FieldRefusal);
    }

    [Fact]
    public async Task Without_passwords_every_other_code_leaves_no_account()
    {
        await using var host = await StartWithoutPasswordsAsync();

        // None given, and none sent.
        Assert.Equal((400, "InvalidRequest", "Code"), (await host.PostAsync("register", new { Phone })).FieldRefusal);
        Assert.Equal((400, "CodeNotSent", "Code"), (await host.PostAsync("register", new { Phone, Code = "123456" })).FieldRefusal);

        // Sent for another number.
        await host.SendCodeAsync(outbox, purpose: 2, phone: Flow.OtherPhone);

        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("register", new { Phone, Code = outbox.LastCode })).Refusal);

        // Sent to sign in: that one belongs to the account of the other number, and does not register a second.
        Assert.Equal(200, (await host.PostAsync("register", new { Phone = Flow.OtherPhone, Code = outbox.LastCode })).Status);

        var signInCode = await host.SendCodeAsync(outbox, purpose: 1, phone: Flow.OtherPhone);

        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("register", new { Phone = Flow.OtherPhone, Code = signInCode })).Refusal);

        // A wrong one stays counted, though the registration is refused: after five, the right one is refused too.
        var code = await host.SendCodeAsync(outbox, purpose: 2);

        for (var i = 1; i <= 5; i++)
            Assert.Equal((400, "CodeWrong", "Code"), (await host.PostAsync("register", new { Phone, Code = outbox.WrongCode })).FieldRefusal);

        Assert.Equal((400, "CodeTooManyAttempts"), (await host.PostAsync("register", new { Phone, Code = code })).Refusal);
        Assert.DoesNotContain(await host.CustomersAsync(), x => x.Phone == Phone);

        // One that was used.
        code = await host.SendCodeAsync(outbox, purpose: 2);

        Assert.Equal(200, (await host.PostAsync("register", new { Phone, Code = code })).Status);
        Assert.Equal((400, "CodeNotSent"), (await host.PostAsync("register", new { Phone, Code = code })).Refusal);
        Assert.Single(await host.CustomersAsync(), x => x.Phone == Phone);
    }

    [Fact]
    public async Task Without_passwords_a_password_is_refused_and_not_dropped()
    {
        await using var host = await StartWithoutPasswordsAsync();

        var code = await host.SendCodeAsync(outbox, purpose: 2);

        Assert.Equal(
            (400, "InvalidRequest", "Password"),
            (await host.PostAsync("register", new { Phone, Password, Code = code })).FieldRefusal);

        Assert.Empty(await host.CustomersAsync());
    }

    // ── A phone and an email ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_both_only_the_one_the_code_was_sent_to_is_proven()
    {
        await using var host = await StartWithoutPasswordsAsync();

        await host.PostAsync("codes/send", new { Purpose = 2, Email });

        Assert.Equal(("register", Email), (outbox.Sent[^1].Purpose, outbox.Sent[^1].To));
        Assert.Equal(200, (await host.PostAsync("register", new { Phone, Email, Code = outbox.LastCode })).Status);
        Assert.Equal([(Phone, false), (Email.ToUpperInvariant(), true)], await host.IdentifiersAsync());
    }

    [Fact]
    public async Task With_both_a_wrong_code_for_the_phone_is_not_tried_on_the_email()
    {
        await using var host = await StartWithoutPasswordsAsync();

        await host.PostAsync("codes/send", new { Purpose = 2, Email });

        var emailCode = outbox.LastCode;

        // Two random codes are equal once in a million.
        do
        {
            await host.SendCodeAsync(outbox, purpose: 2);
        }
        while (outbox.LastCode == emailCode);

        Assert.Equal((400, "CodeWrong"), (await host.PostAsync("register", new { Phone, Email, Code = emailCode })).Refusal);
        Assert.Empty(await host.CustomersAsync());
    }

    [Fact]
    public async Task A_code_is_refused_by_a_host_that_sends_none()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(
            (400, "InvalidRequest", "Code"),
            (await host.PostAsync("register", new { Phone, Password, Code = "123456" })).FieldRefusal);

        Assert.Equal(404, (await host.PostAsync("codes/send", new { Purpose = 2, Phone })).Status);
    }

    [Fact]
    public async Task A_proven_phone_that_another_account_has_is_refused()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);

        var code = await host.SendCodeAsync(outbox, purpose: 2);

        Assert.Equal(
            (409, "IdentifierInUse", "Phone"),
            (await host.PostAsync("register", new { Phone, Password, Code = code })).FieldRefusal);

        Assert.Single(await host.CustomersAsync());
        Assert.Equal(1, await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>().CountAsync(Ct)));
    }

    private Task<TestHost> StartWithoutPasswordsAsync() => Flow.StartAsync(outbox, o => o.Password.Enabled = false);
}
