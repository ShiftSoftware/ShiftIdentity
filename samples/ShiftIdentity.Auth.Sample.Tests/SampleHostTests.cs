using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OtpNet;
using ShiftIdentity.Auth.Sample.Codes;
using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ShiftIdentity.Auth.Sample.Tests;

/// <summary>
/// The sample as a host runs it, over HTTP: a customer from register to sign-out, with the sample's own fields, and the
/// refusals. SQLite stands in for SQL Server Express.
/// </summary>
public sealed class SampleHostTests : IAsyncLifetime
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string database = Path.Combine(Path.GetTempPath(), $"auth-sample-{Guid.NewGuid():N}.db");

    private readonly CodeLog codes = new();

    private WebApplicationFactory<Program> factory = default!;
    private HttpClient client = default!;

    public ValueTask InitializeAsync()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(x => x.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<SampleDb>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SampleDb>>();

            services.AddDbContext<SampleDb>(o => o.UseSqlite($"Data Source={database};Pooling=False"));
            services.AddSingleton<ILoggerProvider>(codes);
        }));

        client = factory.CreateClient();

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();

        await factory.DisposeAsync();

        File.Delete(database);
    }

    [Fact]
    public async Task A_customer_registers_signs_in_refreshes_changes_their_profile_and_signs_out()
    {
        // Register, with the sample's own fields and the code that proves the phone.
        var code = await SendCodeAsync();
        var registered = await SendAsync(
            HttpMethod.Post,
            "register",
            new { Phone, Password, Code = code, City = "Erbil", PreferredLanguage = "ku" });

        Assert.Equal(200, registered.Status);
        Assert.Equal((Phone, "Erbil", "ku"), Profile(Member(registered.Entity, "Account")));

        // Sign in, with another spelling of the same phone.
        var signedIn = await SendAsync(HttpMethod.Post, "login", new { Identifier = "+9647501234567", Password });

        Assert.Equal(200, signedIn.Status);
        Assert.Equal("Welcome back.", Text(Member(signedIn.Body, "Message"), "Title"));

        // Refresh: the old token is replaced.
        var refreshed = await SendAsync(HttpMethod.Post, "token/refresh", new { RefreshToken = Text(Member(signedIn.Entity, "Session"), "RefreshToken") });

        Assert.Equal(200, refreshed.Status);

        var accessToken = Text(refreshed.Entity, "AccessToken");
        var refreshToken = Text(refreshed.Entity, "RefreshToken");

        // Read and change the profile. Neither the phone nor the credit limit is the customer's to change.
        Assert.Equal((Phone, "Erbil", "ku"), Profile((await SendAsync(HttpMethod.Get, "me", null, accessToken)).Entity));

        var changed = await SendAsync(
            HttpMethod.Put,
            "me",
            new { City = "Duhok", PreferredLanguage = "en", Phone = "+9647501234568", CreditLimit = 9000 },
            accessToken);

        Assert.Equal(200, changed.Status);
        Assert.Equal((Phone, "Duhok", "en"), Profile(changed.Entity));

        var customer = await CustomerAsync();

        Assert.Equal((Phone, "Duhok", 0), (customer.Phone, customer.City, customer.CreditLimit));
        Assert.Equal(customer.ID, customer.LastSavedByUserID);

        // Sign out: the session is over for both tokens.
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "sign-out", new { RefreshToken = refreshToken })).Status);
        Assert.Equal((401, "SessionEnded"), (await SendAsync(HttpMethod.Post, "token/refresh", new { RefreshToken = refreshToken })).Refusal);
        Assert.Equal((401, "SessionEnded"), (await SendAsync(HttpMethod.Get, "me", null, accessToken)).Refusal);
    }

    [Fact]
    public async Task A_customer_adds_an_authenticator_signs_in_with_its_code_and_turns_it_off()
    {
        var registered = await RegisterAsync();
        var accessToken = Text(Member(registered.Entity, "Session"), "AccessToken");

        // Set up: the password again, then the first code.
        Assert.Equal((400, "PasswordWrong"), (await SendAsync(HttpMethod.Post, "mfa/setup", new { Password = "another long password" }, accessToken)).Refusal);

        var setup = (await SendAsync(HttpMethod.Post, "mfa/setup", new { Password }, accessToken)).Entity;
        var app = new Totp(Base32Encoding.ToBytes(Text(setup, "ManualKey")));
        var first = app.ComputeTotp();

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "mfa/activate", new { Pending = Text(setup, "Pending"), Code = first }, accessToken)).Status);

        // Sign in: the password answers a step, and the code finishes it. The first code is used.
        var step = (await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Entity;

        Assert.Equal((2, JsonValueKind.Null), (Member(step, "Step").GetInt32(), Member(step, "Session").ValueKind));

        var pending = Text(step, "Pending");

        Assert.Equal((400, "CodeWrong"), (await SendAsync(HttpMethod.Post, "login/mfa", new { Pending = pending, Code = first })).Refusal);

        var next = app.ComputeTotp(DateTime.UtcNow.AddSeconds(30));
        var signedIn = await SendAsync(HttpMethod.Post, "login/mfa", new { Pending = pending, Code = next });

        Assert.Equal(200, signedIn.Status);

        accessToken = Text(Member(signedIn.Entity, "Session"), "AccessToken");

        Assert.True(Member((await SendAsync(HttpMethod.Get, "mfa", null, accessToken)).Entity, "Enabled").GetBoolean());

        // Turn it off. The test does not wait for a code of a later period: it forgets that the last one was used.
        await ForgetLastCodeAsync();

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "mfa/turn-off", new { Code = app.ComputeTotp() }, accessToken)).Status);
        Assert.Equal(1, Member((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Entity, "Step").GetInt32());
    }

    [Fact]
    public async Task A_customer_without_a_code_signs_in_once_the_phone_is_proven()
    {
        var registered = await SendAsync(HttpMethod.Post, "register", new { Phone, Password });

        Assert.Equal((200, JsonValueKind.Null), (registered.Status, Member(registered.Entity, "Session").ValueKind));
        Assert.Equal((401, "InvalidCredentials"), (await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Refusal);

        await SendAsync(HttpMethod.Post, "codes/send", new { Purpose = 1, Phone });

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "login/code", new { Phone, Code = codes.Last })).Status);
    }

    [Fact]
    public async Task A_customer_forgets_the_password_and_sees_and_ends_their_devices()
    {
        const string newPassword = "a short swim in the lake";

        await RegisterAsync();

        // A forgotten password, set with a code.
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "password/forgot", new { Phone })).Status);
        Assert.Equal(
            200,
            (await SendAsync(HttpMethod.Post, "password/reset", new { Phone, Code = codes.Last, NewPassword = newPassword })).Status);

        Assert.Equal((401, "InvalidCredentials"), (await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Refusal);

        // Two devices: the list says which one asks, and one signs the other out.
        var first = Member((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password = newPassword })).Entity, "Session");
        var second = Member((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password = newPassword })).Entity, "Session");

        var devices = (await SendAsync(HttpMethod.Get, "sessions", null, Text(first, "AccessToken"))).Entity.EnumerateArray().ToList();
        var other = Assert.Single(devices, x => !Member(x, "Current").GetBoolean());

        Assert.Equal(2, devices.Count);
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "sessions/sign-out", new { ID = Text(other, "ID") }, Text(first, "AccessToken"))).Status);
        Assert.Equal(401, (await SendAsync(HttpMethod.Get, "me", null, Text(second, "AccessToken"))).Status);

        // The password, changed by someone who knows it.
        Assert.Equal(
            200,
            (await SendAsync(HttpMethod.Post, "password/change", new { CurrentPassword = newPassword, NewPassword = Password }, Text(first, "AccessToken"))).Status);

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Status);
    }

    [Fact]
    public async Task The_endpoints_are_where_the_sample_puts_them()
    {
        async Task<int> StatusOf(string url)
        {
            using var response = await client.PostAsync(url, JsonContent.Create(new { RefreshToken = "nobody's" }), Ct);

            return (int)response.StatusCode;
        }

        Assert.Equal(401, await StatusOf("api/account/token/refresh"));
        Assert.Equal(200, await StatusOf("api/account/sign-out"));

        Assert.Equal(404, await StatusOf("api/account/refresh"));
        Assert.Equal(404, await StatusOf("api/account/logout"));
        Assert.Equal(404, await StatusOf("api/auth/refresh"));
    }

    [Fact]
    public async Task Register_writes_the_fields_of_the_request_and_no_others()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        var registered = await SendAsync(HttpMethod.Post, "register", new
        {
            Phone,
            Password,
            City = "Erbil",

            // Columns of a customer that the request does not have.
            ID = 42,
            CreditLimit = 9000,
            PasswordHash = "AQID",
            RequireChangePassword = true,
            IsDeleted = true,
        });

        Assert.Equal(200, registered.Status);

        var customer = await CustomerAsync();

        Assert.Equal(
            (1L, "Erbil", 0, false, false),
            (customer.ID, customer.City, customer.CreditLimit, customer.RequireChangePassword, customer.IsDeleted));

        Assert.True(customer.PasswordHash.Length > 3);

        // The field with another name than the customer's, from the sample's mapper class.
        Assert.InRange(Member(Member(registered.Entity, "Account"), "MemberSince").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData(null, "fr, ar;q=0.5, ku-IQ;q=0.9", "ku")]
    [InlineData("en", "ku", "en")]
    [InlineData(null, "fr", "en")]
    [InlineData(null, null, "en")]
    public async Task The_language_comes_from_the_request_or_else_from_the_device(string? chosen, string? device, string expected)
    {
        if (device is not null)
            client.DefaultRequestHeaders.Add("Accept-Language", device);

        var registered = await SendAsync(HttpMethod.Post, "register", new { Phone, Password, PreferredLanguage = chosen });

        Assert.Equal(expected, Text(Member(registered.Entity, "Account"), "PreferredLanguage"));
    }

    [Fact]
    public async Task Closed_registration_leaves_no_account_and_the_code_unused()
    {
        var settings = factory.Services.GetRequiredService<IConfiguration>();
        var code = await SendCodeAsync();

        settings["Sample:RegistrationOpen"] = "false";

        Assert.Equal((403, "RegistrationClosed"), (await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = code })).Refusal);

        settings["Sample:RegistrationOpen"] = "true";

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = code })).Status);
        Assert.Equal(1, (await CustomerAsync()).ID);
    }

    [Fact]
    public async Task The_overridden_sign_in_logs_a_refusal_and_answers_it_unchanged()
    {
        await RegisterAsync();

        var refused = await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password = "another long password" });

        Assert.Equal((401, "InvalidCredentials"), refused.Refusal);

        var line = Assert.Single(codes.Lines, x => x.StartsWith("A sign-in was refused"));

        Assert.Equal("A sign-in was refused: InvalidCredentials.", line);
    }

    [Fact]
    public async Task The_sample_s_own_endpoint_signs_every_device_out()
    {
        var first = Member((await RegisterAsync()).Entity, "Session");
        var second = Member((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Entity, "Session");

        Assert.Equal(401, (await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null)).Status);
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null, Text(first, "AccessToken"))).Status);

        Assert.Equal(401, (await SendAsync(HttpMethod.Get, "me", null, Text(first, "AccessToken"))).Status);
        Assert.Equal(401, (await SendAsync(HttpMethod.Post, "token/refresh", new { RefreshToken = Text(second, "RefreshToken") })).Status);

        // A device that was signed out does not act on the others with the access token it still has.
        var third = Member((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password })).Entity, "Session");

        Assert.Equal(401, (await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null, Text(first, "AccessToken"))).Status);
        Assert.Equal(200, (await SendAsync(HttpMethod.Get, "me", null, Text(third, "AccessToken"))).Status);
    }

    [Fact]
    public async Task The_group_s_filter_holds_for_every_endpoint()
    {
        Assert.True((await RegisterAsync()).NoStore);
        Assert.True((await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password = "another long password" })).NoStore);
    }

    [Fact]
    public async Task A_refusal_has_its_status_and_code()
    {
        await RegisterAsync();

        Assert.Equal((409, "IdentifierInUse"), (await SendAsync(HttpMethod.Post, "register", new { Phone, Password })).Refusal);
        Assert.Equal((400, "IdentifierInvalid"), (await SendAsync(HttpMethod.Post, "register", new { Phone = "12", Password })).Refusal);
        Assert.Equal((400, "PasswordTooShort"), (await SendAsync(HttpMethod.Post, "register", new { Phone = "+9647501234568", Password = "short" })).Refusal);

        Assert.Equal((401, "InvalidCredentials"), (await SendAsync(HttpMethod.Post, "login", new { Identifier = Phone, Password = "another long password" })).Refusal);
        Assert.Equal((401, "InvalidCredentials"), (await SendAsync(HttpMethod.Post, "login", new { Identifier = "+9647501234569", Password })).Refusal);

        Assert.Equal(401, (await SendAsync(HttpMethod.Get, "me", null)).Status);

        // The sample's own rule on its own field.
        Assert.Equal(400, (await SendAsync(HttpMethod.Post, "register", new { Phone = "+9647501234568", Password, City = new string('x', 101) })).Status);
    }

    [Fact]
    public async Task The_API_description_has_the_endpoints_with_the_sample_fields()
    {
        var document = JsonDocument.Parse(await client.GetStringAsync("openapi/v1.json", Ct)).RootElement;

        Assert.StartsWith("3.", document.GetProperty("openapi").GetString());

        var paths = document.GetProperty("paths").EnumerateObject().Select(x => x.Name).ToList();

        Assert.All(
            [
                "/api/account/register", "/api/account/login", "/api/account/token/refresh", "/api/account/sign-out", "/api/account/me",
                "/api/account/login/mfa", "/api/account/mfa", "/api/account/mfa/setup", "/api/account/mfa/activate", "/api/account/mfa/turn-off",
                "/api/account/codes/send", "/api/account/login/code", "/api/account/login/password",
                "/api/account/password/forgot", "/api/account/password/reset", "/api/account/password/change",
                "/api/account/sessions", "/api/account/sessions/sign-out", "/api/account/sessions/sign-out-others",
                "/api/account/providers/google", "/api/account/providers/microsoft",
                "/api/account/sessions/sign-out-all",
            ],
            (string x) => Assert.Contains(x, paths));

        string[] FieldsOf(string schema)
        {
            var properties = document.GetProperty("components").GetProperty("schemas").GetProperty(schema).GetProperty("properties");

            return [.. properties.EnumerateObject().Select(x => x.Name.ToLowerInvariant()).Order()];
        }

        Assert.Equal(["city", "preferredlanguage"], FieldsOf("CustomerUpdateRequest"));
        Assert.Equal(["city", "code", "deviceid", "email", "password", "phone", "preferredlanguage"], FieldsOf("CustomerRegisterRequest"));
        Assert.Equal(["city", "email", "id", "membersince", "phone", "preferredlanguage"], FieldsOf("CustomerProfile"));

        var register = document.GetProperty("paths").GetProperty("/api/account/register").GetProperty("post");

        Assert.Equal("Registers a customer, with their city and language.", register.GetProperty("summary").GetString());
        Assert.Equal("Account", register.GetProperty("tags")[0].GetString());
    }

    [Fact]
    public void The_migrations_match_the_model()
    {
        var services = new ServiceCollection();

        // Never opened: only the model is compared.
        services.AddDbContext<SampleDb>(x => x.UseSqlServer("Server=none;Database=none").EnableServiceProviderCaching(false));
        services.AddShiftAuthEndpoints<SampleDb, Customer, CustomerSession>(o => o.Providers.Google.Enabled = true);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.False(scope.ServiceProvider.GetRequiredService<SampleDb>().Database.HasPendingModelChanges());
    }

    private async Task<string> SendCodeAsync()
    {
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "codes/send", new { Purpose = 2, Phone })).Status);

        return codes.Last;
    }

    private async Task<Answer> RegisterAsync()
    {
        var registered = await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = await SendCodeAsync() });

        Assert.Equal(200, registered.Status);

        return registered;
    }

    private async Task<Customer> CustomerAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<SampleDb>().Customers.SingleAsync(Ct);
    }

    private async Task ForgetLastCodeAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<SampleDb>()
            .Set<AuthSecurityState>()
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.LastAcceptedTotpStep, (long?)null), Ct);
    }

    private async Task<Answer> SendAsync(HttpMethod method, string route, object? body, string? accessToken = null)
    {
        using var request = new HttpRequestMessage(method, "api/account/" + route);

        if (body is not null)
            request.Content = JsonContent.Create(body);

        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);

        return new((int)response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement)
        {
            NoStore = response.Headers.CacheControl?.NoStore == true,
        };
    }

    // By name, whatever the host's naming policy.
    private static JsonElement Member(JsonElement element, string name)
    {
        return element.EnumerateObject().Single(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static string? Text(JsonElement element, string name) => Member(element, name).GetString();

    private static (string?, string?, string?) Profile(JsonElement account)
    {
        return (Text(account, "Phone"), Text(account, "City"), Text(account, "PreferredLanguage"));
    }

    /// <summary>The sample's log. A developer reads the codes there, and so do the tests.</summary>
    private sealed class CodeLog : ILoggerProvider, ILogger
    {
        public string Last { get; private set; } = "";

        public ConcurrentQueue<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Enqueue(formatter(state, exception));

            if (id == LogCodeSender.CodeSent && state is IEnumerable<KeyValuePair<string, object?>> values)
                Last = (string)values.Single(x => x.Key == "Code").Value!;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Every answer has the same shape: an entity, or a message with a code.</summary>
    private sealed record Answer(int Status, JsonElement Body)
    {
        public bool NoStore { get; init; }

        public JsonElement Entity => Member(Body, "Entity");

        public (int, string?) Refusal => (Status, Text(Member(Body, "Additional"), "Code"));
    }
}
