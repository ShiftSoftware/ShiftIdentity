using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftIdentity.Auth.Sample.Data;
using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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

    // What an app keeps while a sign-in or a change goes on, and the hash it starts with.
    private const string Verifier = "a-verifier-of-the-app-that-is-43-characters";
    private static readonly string Challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SampleHost host = new();

    private HttpClient client = default!;

    public ValueTask InitializeAsync()
    {
        client = host.CreateClient();

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        client.Dispose();

        return host.DisposeAsync();
    }

    [Fact]
    public async Task The_answers_are_in_the_customer_s_language_with_the_sample_s_texts_first()
    {
        // A field of the sample's, named in Arabic by the sample's texts, in the package's sentence.
        var tooLong = await SendAsync(HttpMethod.Post, "register", new { Phone, Password, City = new string('x', 101) }, language: "ar-IQ");
        var city = Member(Member(tooLong.Body, "Message"), "SubMessages")[0];

        Assert.Equal(400, tooLong.Status);
        Assert.Equal(("City", "المدينة"), (Text(city, "For"), Text(city, "Title")));
        Assert.Equal("يجب ألا يتجاوز المدينة 100 حرفاً.", Text(Member(city, "SubMessages")[0], "Title"));

        var code = await SendCodeAsync();

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = code })).Status);

        // The sample's welcome, in Arabic.
        var signedIn = await SignInAsync(language: "ar-IQ");

        Assert.Equal("أهلاً بعودتك.", Text(signedIn.Body, "Greeting"));

        // The sample changes one English text; in Arabic and Kurdish it is still the package's.
        const string wrong = "another long password";

        Assert.Equal("The phone, the email or the password is wrong.", Text(Member((await SignInAsync(wrong)).Body, "Message"), "Title"));
        Assert.Equal("اسم تسجيل الدخول أو كلمة المرور غير صحيحة.", Text(Member((await SignInAsync(wrong, language: "ar-IQ")).Body, "Message"), "Title"));
        Assert.Equal("ناوی چوونەژوورەوە یان وشەی نهێنی هەڵەیە.", Text(Member((await SignInAsync(wrong, language: "ku-IQ")).Body, "Message"), "Title"));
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
        Assert.Equal((Phone, "Erbil", "ku"), Profile(Member(registered.Body, "Account")));

        // Sign in, with another spelling of the same phone.
        var signedIn = await SignInAsync(username: "+9647501234567");

        Assert.Equal((200, "session"), (signedIn.Status, signedIn.Kind));
        Assert.Equal("Welcome back.", Text(signedIn.Body, "Greeting"));

        // Refresh: the old token is replaced.
        var refreshed = await SendAsync(HttpMethod.Post, "token/refresh", new { signedIn.Session.RefreshToken });

        Assert.Equal((200, "session"), (refreshed.Status, refreshed.Kind));

        var (accessToken, refreshToken) = refreshed.Session;

        // Read and change the profile. Neither the phone nor the credit limit is the customer's to change.
        Assert.Equal((Phone, "Erbil", "ku"), Profile(Member((await SendAsync(HttpMethod.Get, "me", null, accessToken)).Body, "Account")));

        var changed = await SendAsync(
            HttpMethod.Put,
            "me",
            new { City = "Duhok", PreferredLanguage = "en", Phone = "+9647501234568", CreditLimit = 9000 },
            accessToken);

        Assert.Equal(200, changed.Status);
        Assert.Equal((Phone, "Duhok", "en"), Profile(Member(changed.Body, "Account")));

        var customer = await host.CustomerAsync();

        Assert.Equal((Phone, "Duhok", 0), (customer.Phone, customer.City, customer.CreditLimit));
        Assert.Equal(customer.ID, customer.LastSavedByUserID);

        // Sign out: the session is over for both tokens.
        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "sign-out", new { RefreshToken = refreshToken })).Status);
        Assert.Equal((400, "SessionEnded"), (await SendAsync(HttpMethod.Post, "token/refresh", new { RefreshToken = refreshToken })).Refusal);
        Assert.Equal((400, "SessionEnded"), (await SendAsync(HttpMethod.Get, "me", null, accessToken)).Refusal);
    }

    [Fact]
    public async Task A_customer_adds_an_authenticator_signs_in_with_its_code_and_turns_it_off()
    {
        var accessToken = (await RegisterAsync()).Session.AccessToken;

        // Set up: the password again, then the first code.
        var start = await SendAsync(HttpMethod.Post, "mfa/start", new { CodeChallenge = Challenge }, accessToken);

        Assert.Equal((400, "PasswordWrong"), (await ContinueAsync("mfa/password", start, new { CurrentPassword = "another long password" })).Refusal);

        var setup = await ContinueAsync("mfa/password", start, new { CurrentPassword = Password });
        var app = new Totp(Base32Encoding.ToBytes(Text(Member(Member(setup.Body, "Challenge"), "NewAuthenticator"), "Secret")));
        var first = app.ComputeTotp();

        Assert.Equal((200, "mfaChanged"), (await ContinueAsync("mfa/confirm", setup, new { Code = first })).Outcome);

        // Sign in: the password answers a step, and the code finishes it. The first code is used.
        var step = await SignInAsync();

        Assert.Equal((200, "challenge"), step.Outcome);
        Assert.Equal(0, Member(Member(step.Body, "Challenge"), "Step").GetInt32());
        Assert.Equal((400, "CodeWrong"), (await ContinueAsync("login/mfa", step, new { Code = first })).Refusal);

        var next = app.ComputeTotp(DateTime.UtcNow.AddSeconds(30));
        var signedIn = await ContinueAsync("login/mfa", step, new { Code = next });

        Assert.Equal((200, "session"), signedIn.Outcome);

        accessToken = signedIn.Session.AccessToken;

        Assert.True(Member((await SendAsync(HttpMethod.Get, "mfa", null, accessToken)).Body, "Enrolled").GetBoolean());

        // Turn it off. The test does not wait for a code of a later period: it forgets that the last one was used.
        await host.ForgetLastMfaCodeAsync();

        var wrong = app.ComputeTotp(DateTime.UtcNow.AddMinutes(10));

        Assert.Equal((400, "CodeWrong"), (await SendAsync(HttpMethod.Post, "mfa/turn-off", new { Code = wrong }, accessToken)).Refusal);
        Assert.Equal((200, "mfaChanged"), (await SendAsync(HttpMethod.Post, "mfa/turn-off", new { Code = app.ComputeTotp() }, accessToken)).Outcome);

        // The sample's own step of the flow ran on both endpoints.
        var id = (await host.CustomerAsync()).ID;

        Assert.Equal(
            Enumerable.Repeat($"Customer {id} gave a wrong authenticator code.", 2),
            host.Codes.Lines.Where(x => x.Contains("wrong authenticator code")));
        Assert.Equal((200, "session"), (await SignInAsync()).Outcome);
    }

    [Fact]
    public async Task A_customer_without_a_code_signs_in_once_the_phone_is_proven()
    {
        var registered = await SendAsync(HttpMethod.Post, "register", new { Phone, Password });

        Assert.Equal((200, JsonValueKind.Null), (registered.Status, Member(registered.Body, "Session").ValueKind));
        Assert.Equal((400, "InvalidCredentials"), (await SignInAsync()).Refusal);

        await SendAsync(HttpMethod.Post, "codes/send", new { Purpose = 1, Phone });

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "login/code", new { Phone, Code = host.Codes.Last, CodeChallenge = Challenge })).Status);
    }

    [Fact]
    public async Task A_customer_forgets_the_password_and_sees_and_ends_their_devices()
    {
        const string newPassword = "a short swim in the lake";

        await RegisterAsync();

        // A forgotten password, set with a code.
        Assert.Equal(202, (await SendAsync(HttpMethod.Post, "password/forgot", new { Phone })).Status);
        Assert.Equal(
            200,
            (await SendAsync(HttpMethod.Post, "password/reset", new { Phone, Code = host.Codes.Last, NewPassword = newPassword })).Status);

        Assert.Equal((400, "InvalidCredentials"), (await SignInAsync()).Refusal);

        // Two devices: the list says which one asks, and one signs the other out.
        var first = (await SignInAsync(newPassword)).Session;
        var second = (await SignInAsync(newPassword)).Session;

        var devices = Member((await SendAsync(HttpMethod.Get, "sessions", null, first.AccessToken)).Body, "Devices").EnumerateArray().ToList();
        var other = Assert.Single(devices, x => !Member(x, "Current").GetBoolean());

        Assert.Equal(2, devices.Count);
        Assert.Equal(
            (200, "devicesSignedOut"),
            (await SendAsync(HttpMethod.Post, "sessions/sign-out", new { SessionID = Member(other, "ID").GetInt64() }, first.AccessToken)).Outcome);

        Assert.Equal(400, (await SendAsync(HttpMethod.Get, "me", null, second.AccessToken)).Status);

        // The password, changed by someone who knows it.
        var change = await SendAsync(HttpMethod.Post, "password-change", new { CodeChallenge = Challenge }, first.AccessToken);

        change = await ContinueAsync("password-change/password", change, new { CurrentPassword = newPassword });
        change = await ContinueAsync("password-change/complete", change, new { NewPassword = Password });

        Assert.Equal((200, "passwordChanged"), change.Outcome);

        Assert.Equal(200, (await SignInAsync()).Status);
    }

    [Fact]
    public async Task The_endpoints_are_where_the_sample_puts_them()
    {
        async Task<int> StatusOf(string url)
        {
            using var response = await client.PostAsync(url, JsonContent.Create(new { RefreshToken = "nobody's" }), Ct);

            return (int)response.StatusCode;
        }

        Assert.Equal(400, await StatusOf("api/account/token/refresh"));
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

        var customer = await host.CustomerAsync();

        Assert.Equal(
            (1L, "Erbil", 0, false, false),
            (customer.ID, customer.City, customer.CreditLimit, customer.RequireChangePassword, customer.IsDeleted));

        Assert.True(customer.PasswordHash.Length > 3);

        // The field with another name than the customer's, from the sample's mapper class.
        Assert.InRange(Member(Member(registered.Body, "Account"), "MemberSince").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);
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

        Assert.Equal(expected, Text(Member(registered.Body, "Account"), "PreferredLanguage"));
    }

    [Fact]
    public async Task Closed_registration_leaves_no_account_and_the_code_unused()
    {
        var settings = host.Services.GetRequiredService<IConfiguration>();
        var code = await SendCodeAsync();

        settings["Sample:RegistrationOpen"] = "false";

        Assert.Equal((403, "RegistrationClosed"), (await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = code })).Refusal);

        settings["Sample:RegistrationOpen"] = "true";

        Assert.Equal(200, (await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = code })).Status);
        Assert.Equal(1, (await host.CustomerAsync()).ID);
    }

    [Fact]
    public async Task The_overridden_sign_in_logs_a_refusal_and_answers_it_unchanged()
    {
        await RegisterAsync();

        var refused = await SignInAsync("another long password");

        Assert.Equal((400, "InvalidCredentials"), refused.Refusal);

        var line = Assert.Single(host.Codes.Lines, x => x.StartsWith("A sign-in was refused"));

        Assert.Equal("A sign-in was refused: InvalidCredentials.", line);
    }

    [Fact]
    public async Task The_sample_s_own_endpoint_signs_every_device_out()
    {
        var first = (await RegisterAsync()).Session;
        var second = (await SignInAsync()).Session;

        Assert.Equal((400, "SessionUnknown"), (await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null)).Refusal);
        var ended = await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null, first.AccessToken);

        Assert.Equal((200, "devicesSignedOut"), ended.Outcome);
        Assert.Equal(2, Member(ended.Body, "Count").GetInt32());

        Assert.Equal(400, (await SendAsync(HttpMethod.Get, "me", null, first.AccessToken)).Status);
        Assert.Equal(400, (await SendAsync(HttpMethod.Post, "token/refresh", new { second.RefreshToken })).Status);

        // A device that was signed out does not act on the others with the access token it still has.
        var third = (await SignInAsync()).Session;

        Assert.Equal((400, "SessionEnded"), (await SendAsync(HttpMethod.Post, "sessions/sign-out-all", null, first.AccessToken)).Refusal);
        Assert.Equal(200, (await SendAsync(HttpMethod.Get, "me", null, third.AccessToken)).Status);
    }

    [Fact]
    public async Task No_answer_is_stored_by_a_browser_or_proxy()
    {
        Assert.True((await RegisterAsync()).NoStore);
        Assert.True((await SignInAsync("another long password")).NoStore);
    }

    [Fact]
    public async Task A_refusal_has_its_status_and_code()
    {
        await RegisterAsync();

        Assert.Equal((400, "IdentifierInUse"), (await SendAsync(HttpMethod.Post, "register", new { Phone, Password })).Refusal);
        Assert.Equal((400, "IdentifierInvalid"), (await SendAsync(HttpMethod.Post, "register", new { Phone = "12", Password })).Refusal);
        Assert.Equal((400, "PasswordTooShort"), (await SendAsync(HttpMethod.Post, "register", new { Phone = "+9647501234568", Password = "short" })).Refusal);

        Assert.Equal((400, "InvalidCredentials"), (await SignInAsync("another long password")).Refusal);
        Assert.Equal((400, "InvalidCredentials"), (await SignInAsync(username: "+9647501234569")).Refusal);

        Assert.Equal(400, (await SendAsync(HttpMethod.Get, "me", null)).Status);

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
                "/api/account/login/mfa", "/api/account/operations/cancel", "/api/account/mfa", "/api/account/mfa/start", "/api/account/mfa/password",
                "/api/account/mfa/existing", "/api/account/mfa/confirm", "/api/account/mfa/turn-off",
                "/api/account/codes/send", "/api/account/login/code", "/api/account/password/forgot", "/api/account/password/reset",
                "/api/account/password-change", "/api/account/password-change/password", "/api/account/password-change/mfa",
                "/api/account/password-change/complete",
                "/api/account/sessions", "/api/account/sessions/sign-out", "/api/account/sessions/sign-out-others",
                "/api/account/providers/google", "/api/account/providers/microsoft",
                "/api/account/providers/{provider}/start", "/api/account/providers/{provider}/callback", "/api/account/providers/{provider}/complete",
                "/api/account/sessions/sign-out-all",
                "/api/account/device/authorize", "/api/account/device/token", "/api/account/device/{userCode}", "/api/account/device/approve",
                "/api/account/device/approve-signed-in", "/api/account/device/deny",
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

        // Sending a code answers 202, and the others 200.
        string SuccessOf(string path)
        {
            var responses = document.GetProperty("paths").GetProperty(path).GetProperty("post").GetProperty("responses");

            return Assert.Single(responses.EnumerateObject(), x => x.Name.StartsWith('2')).Name;
        }

        Assert.Equal("200", SuccessOf("/api/account/login"));
        Assert.Equal("202", SuccessOf("/api/account/codes/send"));
        Assert.Equal("202", SuccessOf("/api/account/password/forgot"));
    }

    [Fact]
    public void The_migrations_match_the_model()
    {
        var services = new ServiceCollection();

        // Never opened: only the model is compared.
        services.AddDbContext<SampleDb>(x => x.UseSqlServer("Server=none;Database=none").EnableServiceProviderCaching(false));
        services.AddShiftAuthEndpoints<SampleDb, Customer, CustomerSession>(o => (o.Providers.Google.Enabled, o.DeviceSignIn.Enabled) = (true, true));

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.False(scope.ServiceProvider.GetRequiredService<SampleDb>().Database.HasPendingModelChanges());
    }

    private async Task<string> SendCodeAsync()
    {
        Assert.Equal(202, (await SendAsync(HttpMethod.Post, "codes/send", new { Purpose = 2, Phone })).Status);

        return host.Codes.Last;
    }

    private async Task<Answer> RegisterAsync()
    {
        var registered = await SendAsync(HttpMethod.Post, "register", new { Phone, Password, Code = await SendCodeAsync() });

        Assert.Equal(200, registered.Status);

        return registered;
    }

    private Task<Answer> SignInAsync(string password = Password, string username = Phone, string? language = null)
    {
        return SendAsync(HttpMethod.Post, "login", new { Username = username, Password = password, CodeChallenge = Challenge }, language: language);
    }

    // The next request of a sign-in or a change: the handle of the last answer in the header, and the verifier in the body.
    private Task<Answer> ContinueAsync(string route, Answer step, object body)
    {
        var fields = JsonSerializer.SerializeToNode(body)!.AsObject();

        fields["CodeVerifier"] = Verifier;

        return SendAsync(HttpMethod.Post, route, fields, Text(Member(step.Body, "Challenge"), "Handle"), scheme: "Operation");
    }

    private async Task<Answer> SendAsync(
        HttpMethod method,
        string route,
        object? body,
        string? accessToken = null,
        string? language = null,
        string scheme = "Bearer")
    {
        using var request = new HttpRequestMessage(method, "api/account/" + route);

        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);

        if (body is not null)
            request.Content = JsonContent.Create(body);

        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue(scheme, accessToken);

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

    /// <summary>Every answer says its kind, and a refusal its reason.</summary>
    private sealed record Answer(int Status, JsonElement Body)
    {
        public bool NoStore { get; init; }

        public string? Kind => Text(Body, "kind");

        public (int, string?) Outcome => (Status, Kind);

        public (int, string?) Refusal => (Status, Text(Body, "Reason"));

        /// <summary>The tokens of a sign-in.</summary>
        public (string AccessToken, string RefreshToken) Session
        {
            get
            {
                var session = Member(Body, "Session");

                return (Text(session, "Token")!, Text(session, "RefreshToken")!);
            }
        }
    }
}
