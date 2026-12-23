using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using System.Text.Json;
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
        return host.PostAsync("login", new { Identifier = identifier, Password = password });
    }

    /// <summary>Sends a code to a phone, 1 to sign in and 2 to register, and answers it.</summary>
    public static async Task<string> SendCodeAsync(this TestHost host, Outbox outbox, int purpose = 1, string phone = Phone)
    {
        var answer = await host.PostAsync("codes/send", new { Purpose = purpose, Phone = phone });

        Assert.Equal(202, answer.Status);

        return outbox.LastCode;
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
    public JsonElement Entity => Body.Get("Entity");

    public (int Status, string? Code) Refusal => (Status, Body.Code());

    /// <summary>A refusal with the request's field it is about.</summary>
    public (int Status, string? Code, string? Field) FieldRefusal => (
        Status,
        Body.Code(),
        Body.Get("Message").Get("SubMessages")[0].Get("For").GetString());

    public int Step => Entity.Get("Step").GetInt32();

    public string Pending => Entity.Get("Pending").GetString()!;

    public bool HasSession => Entity.Get("Session").ValueKind == JsonValueKind.Object;

    public Tokens Session => new(
        Entity.Get("Session").Get("AccessToken").GetString()!,
        Entity.Get("Session").Get("RefreshToken").GetString()!);
}
