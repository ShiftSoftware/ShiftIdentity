using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>The codes a host sent, and how its sender behaves.</summary>
public sealed class Outbox
{
    public List<SentCode> Sent { get; } = [];

    public bool Delivers { get; set; } = true;

    public bool Throws { get; set; }

    public string LastCode => Sent[^1].Code!;

    /// <summary>A code that is not the last one sent.</summary>
    public string WrongCode => LastCode == "000000" ? "111111" : "000000";

    internal Task<bool> Send(SentCode code)
    {
        if (Throws)
            throw new HttpRequestException("The sender is down.");

        if (Delivers)
            Sent.Add(code);

        return Task.FromResult(Delivers);
    }
}

public sealed record SentCode(string Purpose, string To, string? Code, object? Context);

/// <summary>A host's sender, created for each request with what it asks for.</summary>
public sealed class TestSender(Outbox outbox) : IPhoneCodeProvider, IEmailCodeProvider
{
    public bool ChecksCodes => false;

    public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken)
    {
        return outbox.Send(new(message.Purpose, message.Phone, message.Code, message.Context));
    }

    public Task<bool> SendAsync(EmailCodeMessage message, CancellationToken cancellationToken)
    {
        return outbox.Send(new(message.Purpose, message.Email, message.Code, message.Context));
    }

    Task<bool> IPhoneCodeProvider.CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }
}

/// <summary>The verifier an app keeps while a sign-in or a change goes on, and the challenge it starts with.</summary>
internal static class Proof
{
    public const string Verifier = "a-verifier-of-the-app-that-is-43-characters";

    public static readonly string Challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
}

/// <summary>What the tests of the code, password, session and provider endpoints share.</summary>
internal static class Flow
{
    public const string Phone = "+964 750 123 4567";
    public const string OtherPhone = "+964 750 765 4321";
    public const string Email = "person@example.com";
    public const string Password = "a long walk by the river";
    public const string NewPassword = "a short swim in the lake";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A host that sends codes by phone and email, with no wait between two of them.</summary>
    public static Task<TestHost> StartAsync(
        Outbox outbox,
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<IServiceCollection>? services = null)
    {
        return TestHost.StartAsync(
            endpoints,
            services: x =>
            {
                x.AddSingleton(outbox);

                services?.Invoke(x);
            },
            options: o =>
            {
                WithCodes(o);

                options?.Invoke(o);
            });
    }

    public static void WithCodes<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        options.Password.VerifiedOnly = true;
        options.Codes.UsePhone<TestSender>().UseEmail<TestSender>();
        options.Codes.Phone.ResendWait = TimeSpan.Zero;
        options.Codes.Email.ResendWait = TimeSpan.Zero;
        options.Codes.Phone.SendsPerPhone = 50;
        options.Codes.Email.SendsPerEmail = 50;
        options.Codes.Phone.SendsPerAddress = 50;
        options.Codes.Email.SendsPerAddress = 50;
    }

    public static async Task<Answer> PostAsync(this TestHost host, string route, object body, string? token = null)
    {
        var (status, json) = await host.Client.SendJsonAsync(HttpMethod.Post, "api/auth/" + route, body, token);

        return new(status, json);
    }

    /// <summary>Continues what <paramref name="step"/> asked for, with its handle and the app's verifier.</summary>
    public static Task<Answer> ContinueAsync(this TestHost host, string route, Answer step, object? body = null)
    {
        return host.ContinueAsync(route, step.Handle!, body);
    }

    public static async Task<Answer> ContinueAsync(
        this TestHost host,
        string route,
        string handle,
        object? body = null,
        string verifier = Proof.Verifier)
    {
        var fields = JsonSerializer.SerializeToNode(body ?? new { })!.AsObject();

        fields["CodeVerifier"] = verifier;

        var (status, json) = await host.Client.SendJsonAsync(HttpMethod.Post, "api/auth/" + route, fields, handle, "Operation");

        return new(status, json);
    }

    public static async Task<Answer> GetAsync(this TestHost host, string route, string? token = null)
    {
        var (status, json) = await host.Client.GetJsonAsync("api/auth/" + route, token);

        return new(status, json);
    }

    /// <summary>Registers with a password and a code that proves the phone, and answers the session.</summary>
    public static async Task<Tokens> RegisterAsync(this TestHost host, Outbox outbox, string phone = Phone, string? email = null)
    {
        var code = await host.SendCodeAsync(outbox, purpose: 2, phone);
        var answer = await host.PostAsync("register", new { Phone = phone, Email = email, Password, Code = code });

        Assert.Equal(200, answer.Status);

        return answer.Session;
    }

    /// <summary>Registers with a password alone, so nothing proves the phone or the email.</summary>
    public static async Task RegisterUnprovenAsync(this TestHost host, string? phone = Phone, string? email = null)
    {
        var answer = await host.PostAsync("register", new { Phone = phone, Email = email, Password });

        Assert.Equal((200, false), (answer.Status, answer.HasSession));
    }

    public static Task<Answer> SignInAsync(this TestHost host, string password = Password, string identifier = Phone)
    {
        return host.PostAsync("login", new { Username = identifier, Password = password, CodeChallenge = Proof.Challenge });
    }

    /// <summary>Sends a code to a phone, 1 to sign in and 2 to register, and answers it.</summary>
    public static async Task<string> SendCodeAsync(this TestHost host, Outbox outbox, int purpose = 1, string phone = Phone)
    {
        var answer = await host.PostAsync("codes/send", new { Purpose = purpose, Phone = phone });

        Assert.Equal(202, answer.Status);

        return outbox.LastCode;
    }

    /// <summary>Signs in with a code that was sent to a phone.</summary>
    public static Task<Answer> CodeSignInAsync(this TestHost host, string code, string phone = Phone, string? deviceID = null)
    {
        return host.PostAsync("login/code", new { Phone = phone, Code = code, CodeChallenge = Proof.Challenge, DeviceID = deviceID });
    }

    /// <summary>Changes the password in its two steps, and answers the last one or the first that was refused.</summary>
    public static async Task<Answer> ChangePasswordAsync(this TestHost host, string token, string current, string next)
    {
        var step = await host.PostAsync("password-change", new { CodeChallenge = Proof.Challenge }, token);

        if (step.Status == 200)
            step = await host.ContinueAsync("password-change/password", step, new { CurrentPassword = current });

        if (step.Status == 200)
            step = await host.ContinueAsync("password-change/complete", step, new { NewPassword = next });

        return step;
    }

    public static Task<Answer> StartMfaAsync(this TestHost host, string token, bool replace = false)
    {
        return host.PostAsync("mfa/start", new { CodeChallenge = Proof.Challenge, Replace = replace }, token);
    }

    /// <summary>Gives the password for a first authenticator, and answers the step with its secret.</summary>
    public static async Task<Answer> NewMfaAsync(this TestHost host, string token)
    {
        return await host.ContinueAsync("mfa/password", await host.StartMfaAsync(token), new { CurrentPassword = Password });
    }

    /// <summary>Adds an authenticator, and answers its secret and the session that replaced the one asking.</summary>
    public static async Task<(byte[] Secret, Tokens Session)> EnableMfaAsync(this TestHost host, string token, DateTimeOffset? now = null)
    {
        var step = await host.NewMfaAsync(token);
        var code = new Totp(step.Secret).ComputeTotp((now ?? DateTimeOffset.UtcNow).UtcDateTime);
        var confirmed = await host.ContinueAsync("mfa/confirm", step, new { Code = code });

        Assert.Equal((200, "mfaChanged"), (confirmed.Status, confirmed.Kind));

        return (step.Secret, confirmed.Session);
    }

    public static Task<List<Customer>> CustomersAsync(this TestHost host)
    {
        return host.WithAsync((TestDb db) => db.Customers.AsNoTracking().OrderBy(x => x.ID).ToListAsync(Ct));
    }

    public static Task<List<(string Key, bool Verified)>> IdentifiersAsync(this TestHost host)
    {
        return host.WithAsync(async (TestDb db) =>
        {
            var rows = await db.Set<AuthIdentifier>().AsNoTracking().OrderBy(x => x.ID).ToListAsync(Ct);

            return rows.Select(x => (x.Key, x.Verified)).ToList();
        });
    }

    public static Task<AuthSecurityState> StateAsync(this TestHost host, long accountID = 1)
    {
        return host.WithAsync((TestDb db) => db.Set<AuthSecurityState>().AsNoTracking().SingleAsync(x => x.AccountID == accountID, Ct));
    }

    /// <summary>Changes the one account as the host's staff would.</summary>
    public static Task<int> ChangeAccountAsync(this TestHost host, Action<Customer> change)
    {
        return host.WithAsync(async (TestDb db) =>
        {
            change(await db.Customers.SingleAsync(Ct));

            return await db.SaveChangesAsync(Ct);
        });
    }
}

internal sealed record Tokens(string AccessToken, string RefreshToken);

internal sealed record Answer(int Status, JsonElement Body)
{
    public string? Kind => Body.Get("kind").GetString();

    /// <summary>The status and which refusal it is, in the package's own words.</summary>
    public (int Status, string? Reason) Refusal => (Status, Body.Code());

    /// <summary>The status and the refusal's code, as ShiftIdentity numbers them.</summary>
    public (int Status, AuthFailureCode Code) Failure => (Status, (AuthFailureCode)Body.Get("Code").GetInt32());

    /// <summary>A refusal with the request's field it is about.</summary>
    public (int Status, string? Reason, string? Field) FieldRefusal => (
        Status,
        Body.Code(),
        Body.Get("Message").Get("SubMessages")[0].Get("For").GetString());

    /// <summary>The step that is still needed; null when the answer is another one.</summary>
    public AuthOperationStep? Step => Kind == "challenge" ? (AuthOperationStep)Body.Get("Challenge").Get("Step").GetInt32() : null;

    public string? Handle => Body.Get("Challenge").Get("Handle").GetString();

    /// <summary>The secret of a new authenticator.</summary>
    public byte[] Secret => Base32Encoding.ToBytes(Body.Get("Challenge").Get("NewAuthenticator").Get("Secret").GetString());

    public bool HasSession => SessionOf(Body) is { ValueKind: JsonValueKind.Object };

    /// <summary>The tokens of a sign-in, or of the change it ended.</summary>
    public Tokens Session
    {
        get
        {
            var session = SessionOf(Body)!.Value;

            return new(session.Get("Token").GetString()!, session.Get("RefreshToken").GetString()!);
        }
    }

    private static JsonElement? SessionOf(JsonElement body)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (property.Name.Equals("Session", StringComparison.OrdinalIgnoreCase))
                return property.Value;

            if (property.Name.Equals("Continuation", StringComparison.OrdinalIgnoreCase))
                return SessionOf(property.Value);
        }

        return null;
    }
}
