using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>Sending codes and signing in with one: what the answers give away, and what a code proves.</summary>
public sealed class CodeEndpointTests
{
    private const string Phone = Flow.Phone;
    private const string Email = Flow.Email;
    private const string Password = Flow.Password;
    private const string NewPassword = Flow.NewPassword;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Outbox outbox = new();

    [Fact]
    public async Task A_code_signs_in_once()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);

        var sent = await host.PostAsync("codes/send", new { Purpose = 1, Phone = "+9647501234567" });

        Assert.Equal(202, sent.Status);
        Assert.True(sent.Body.Get("ExpiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.Equal(("sign-in", Phone), (outbox.Sent[^1].Purpose, outbox.Sent[^1].To));

        var code = outbox.LastCode;

        Assert.Equal((400, "CodeWrong", "Code"), (await SignInAsync(host, new { Phone, Code = outbox.WrongCode })).FieldRefusal);

        var signedIn = await SignInAsync(host, new { Phone, Code = code });

        Assert.Equal((200, "session"), (signedIn.Status, signedIn.Kind));
        Assert.Equal(200, (await host.GetAsync("me", signedIn.Session.AccessToken)).Status);
        Assert.Equal((400, "CodeNotSent"), (await SignInAsync(host, new { Phone, Code = code })).Refusal);

        // The phone was proven at register, so nothing of the account changed: the password still signs in.
        Assert.Equal("session", (await host.SignInAsync()).Kind);
    }

    [Fact]
    public async Task An_email_code_signs_in_too()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.PostAsync("codes/send", new { Purpose = 2, Email });
        await host.PostAsync("register", new { Email, Password, Code = outbox.LastCode });
        await host.PostAsync("codes/send", new { Purpose = 1, Email = "Person@Example.com" });

        Assert.Equal("session", (await SignInAsync(host, new { Email, Code = outbox.LastCode })).Kind);
    }

    [Fact]
    public async Task The_answers_are_the_same_for_a_phone_no_account_has()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);

        outbox.Sent.Clear();

        var known = await host.PostAsync("codes/send", new { Purpose = 1, Phone });
        var unknown = await host.PostAsync("codes/send", new { Purpose = 1, Phone = Flow.OtherPhone });

        Assert.Equal((202, 202), (known.Status, unknown.Status));
        Assert.Equal(
            known.Body.EnumerateObject().Select(x => (x.Name, x.Value.ValueKind)),
            unknown.Body.EnumerateObject().Select(x => (x.Name, x.Value.ValueKind)));

        Assert.Equal(Phone, Assert.Single(outbox.Sent).To);

        // Guessing at the sign-in itself tells no more.
        for (var i = 1; i <= 6; i++)
        {
            var atKnown = await SignInAsync(host, new { Phone, Code = outbox.WrongCode });
            var atUnknown = await SignInAsync(host, new { Phone = Flow.OtherPhone, Code = outbox.WrongCode });

            Assert.Equal((400, i <= 5 ? "CodeWrong" : "CodeTooManyAttempts"), atKnown.Refusal);
            Assert.Equal(atKnown.Refusal, atUnknown.Refusal);
        }
    }

    [Fact]
    public async Task A_request_names_one_of_the_two_and_what_the_code_is_for()
    {
        await using var host = await Flow.StartAsync(outbox);

        Assert.Equal((400, "InvalidRequest"), (await host.PostAsync("codes/send", new { Purpose = 1 })).Refusal);
        Assert.Equal((400, "InvalidRequest"), (await host.PostAsync("codes/send", new { Purpose = 1, Phone, Email })).Refusal);
        Assert.Equal((400, "IdentifierInvalid", "Phone"), (await host.PostAsync("codes/send", new { Purpose = 1, Phone = "12" })).FieldRefusal);

        Assert.Equal(400, (await host.PostAsync("codes/send", new { Phone })).Status);
        Assert.Equal(400, (await host.PostAsync("codes/send", new { Purpose = 3, Phone })).Status);
        Assert.Empty(outbox.Sent);
    }

    [Fact]
    public async Task Limits_and_a_sender_that_fails_have_their_answers()
    {
        await using var host = await Flow.StartAsync(outbox, o =>
        {
            o.Codes.Phone.ResendWait = TimeSpan.FromMinutes(1);
            o.Codes.Email.SendsPerEmail = 1;
        });

        outbox.Throws = true;

        Assert.Equal((503, "SendFailed"), (await host.PostAsync("codes/send", new { Purpose = 2, Phone })).Refusal);

        outbox.Throws = false;
        outbox.Delivers = false;

        Assert.Equal((503, "SendFailed"), (await host.PostAsync("codes/send", new { Purpose = 2, Phone })).Refusal);

        outbox.Delivers = true;

        // A send that failed costs no wait.
        Assert.Equal(202, (await host.PostAsync("codes/send", new { Purpose = 2, Phone })).Status);

        var tooSoon = await host.PostAsync("codes/send", new { Purpose = 2, Phone });

        Assert.Equal((400, "ResendTooSoon"), tooSoon.Refusal);
        Assert.True(tooSoon.Body.Get("ResendAfter").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        Assert.Equal(202, (await host.PostAsync("codes/send", new { Purpose = 2, Email })).Status);
        Assert.Equal((400, "TooManySends"), (await host.PostAsync("codes/send", new { Purpose = 2, Email })).Refusal);
    }

    [Fact]
    public async Task A_first_proof_takes_the_account_from_whoever_registered_it_without_one()
    {
        // This host lets an account sign in unproven, so a stranger who typed this number holds a password and a session.
        await using var host = await Flow.StartAsync(outbox, o => o.Password.VerifiedOnly = false);

        var stranger = (await host.PostAsync("register", new { Phone, Password })).Session;

        Assert.Equal(200, (await host.GetAsync("me", stranger.AccessToken)).Status);

        var owner = await SignInAsync(host, new { Phone, Code = await host.SendCodeAsync(outbox) });

        Assert.Equal("session", owner.Kind);
        Assert.Equal(200, (await host.GetAsync("me", owner.Session.AccessToken)).Status);
        Assert.Equal([(Phone, true)], await host.IdentifiersAsync());

        Assert.Equal(409, (await host.GetAsync("me", stranger.AccessToken)).Status);
        Assert.Equal(400, (await host.PostAsync("refresh", new { stranger.RefreshToken })).Status);
        Assert.Equal((400, "InvalidCredentials"), (await host.SignInAsync()).Refusal);
        Assert.Empty((await host.CustomersAsync())[0].PasswordHash);
    }

    [Fact]
    public async Task An_email_typed_into_an_account_that_proved_its_phone_does_not_open_it()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox, email: Email);

        outbox.Sent.Clear();

        // The email was typed and never proven: its holder may be a stranger to this account.
        Assert.Equal(202, (await host.PostAsync("codes/send", new { Purpose = 1, Email })).Status);
        Assert.Equal(202, (await host.PostAsync("password/forgot", new { Email })).Status);
        Assert.Empty(outbox.Sent);

        // With nothing proven, the email reaches it.
        await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>()
            .Where(x => x.Kind == AuthIdentifierKind.Phone)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.Kind, AuthIdentifierKind.Username).SetProperty(i => i.Verified, false), Ct));

        await host.PostAsync("codes/send", new { Purpose = 1, Email });

        Assert.Equal(Email, Assert.Single(outbox.Sent).To);

        // A username the host gave counts as proof, as a phone does.
        await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>()
            .Where(x => x.Kind == AuthIdentifierKind.Username)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.Verified, true), Ct));

        await host.PostAsync("codes/send", new { Purpose = 1, Email });

        Assert.Single(outbox.Sent);

        // A code that was sent before does not open it either.
        Assert.Equal((409, "Conflict"), (await SignInAsync(host, new { Email, Code = await LastDeliveredAsync(host) })).Refusal);
    }

    [Fact]
    public async Task A_blocked_account_is_told_so_only_after_the_code()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => x.Blocked = true);

        var code = await host.SendCodeAsync(outbox);

        Assert.Equal((400, "CodeWrong"), (await SignInAsync(host, new { Phone, Code = outbox.WrongCode })).Refusal);
        Assert.Equal((400, "SignInNotAllowed"), (await SignInAsync(host, new { Phone, Code = code })).Refusal);
    }

    [Fact]
    public async Task An_account_that_owes_a_new_password_sets_it_after_the_code_and_is_signed_in()
    {
        await using var host = await Flow.StartAsync(outbox);

        await host.RegisterAsync(outbox);
        await host.ChangeAccountAsync(x => x.RequireChangePassword = true);

        var step = await SignInAsync(host, new { Phone, Code = await host.SendCodeAsync(outbox), DeviceID = "tablet" });

        Assert.Equal((200, AuthOperationStep.PasswordChange, false), (step.Status, step.Step, step.HasSession));

        var signedIn = await host.ContinueAsync("password-change/complete", step, new { NewPassword });

        Assert.Equal((200, "passwordChanged"), (signedIn.Status, signedIn.Kind));

        var devices = await host.GetAsync("sessions", signedIn.Session.AccessToken);

        Assert.Equal("tablet", devices.Body.Get("Devices")[0].Get("DeviceID").GetString());
    }

    [Fact]
    public async Task The_steps_of_both_endpoints_run_in_order_with_the_hosts_requests()
    {
        var log = new List<string>();

        await using var host = await Flow.StartAsync(
            outbox,
            endpoints: x => x.Replace<LoggedSend>().Replace<LoggedCodeSignIn>(),
            services: x => x.AddSingleton(log));

        await host.PostAsync("codes/send", new { Purpose = 2, Phone, Language = "ku" });

        Assert.Equal(["check", "context", "sent"], log);
        Assert.Equal("ku", outbox.Sent[0].Context);

        await host.PostAsync("register", new { Phone, Password, Code = outbox.LastCode });

        var code = await host.SendCodeAsync(outbox);

        // A refusal of the host's check does not use the code.
        Assert.Equal((403, "SignInNotAllowed"), (await SignInAsync(host, new { Phone, Code = code, AppVersion = "old" })).Refusal);

        log.Clear();

        Assert.Equal("session", (await SignInAsync(host, new { Phone, Code = code, AppVersion = "7" })).Kind);
        Assert.Equal(["check 7", "may sign in", "signed in"], log);
    }

    private static Task<Answer> SignInAsync(TestHost host, object body)
    {
        var fields = JsonSerializer.SerializeToNode(body)!.AsObject();

        fields["CodeChallenge"] = Proof.Challenge;

        return host.PostAsync("login/code", fields);
    }

    // The code that went out first, sent again to the row as it is: the last send delivered none and replaced it.
    private async Task<string> LastDeliveredAsync(TestHost host)
    {
        await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>()
            .Where(x => x.Kind == AuthIdentifierKind.Username)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.Verified, false), Ct));

        await host.PostAsync("codes/send", new { Purpose = 1, Email });

        await host.WithAsync((TestDb db) => db.Set<AuthIdentifier>()
            .Where(x => x.Kind == AuthIdentifierKind.Username)
            .ExecuteUpdateAsync(x => x.SetProperty(i => i.Verified, true), Ct));

        return outbox.LastCode;
    }

    public sealed record LanguageSendRequest : SendCodeRequest
    {
        public string? Language { get; init; }
    }

    public sealed class LoggedSend(List<string> log) : SendCodeEndpoint<Customer, CustomerSession, LanguageSendRequest>
    {
        protected override Task CheckAsync(LanguageSendRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override object? MessageContextOf(LanguageSendRequest request, AuthEndpointContext context)
        {
            log.Add("context");

            return request.Language;
        }

        protected override Task OnSentAsync(LanguageSendRequest request, AuthEndpointContext context)
        {
            log.Add("sent");

            return Task.CompletedTask;
        }
    }

    public sealed record VersionedCodeRequest : CodeSignInRequest
    {
        public string? AppVersion { get; init; }
    }

    public sealed class LoggedCodeSignIn(List<string> log) : CodeSignInEndpoint<Customer, CustomerSession, VersionedCodeRequest>
    {
        protected override Task CheckAsync(VersionedCodeRequest request, AuthEndpointContext context)
        {
            log.Add("check " + request.AppVersion);

            if (request.AppVersion == "old")
                throw AuthFailure.Exception(403, AuthResultCode.SignInNotAllowed, "Update the app.");

            return Task.CompletedTask;
        }

        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("may sign in");

            return Task.FromResult(true);
        }

        protected override Task OnSignedInAsync(VersionedCodeRequest request, Customer account, CustomerSession session, AuthEndpointContext context)
        {
            log.Add("signed in");

            return Task.CompletedTask;
        }
    }
}
