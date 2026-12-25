using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Http.Json;
using System.Resources;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// The answers in the request's language: the package's texts in every language it has, the host's resource before them,
/// and the field errors of the request checks.
/// </summary>
public sealed class LocalizationTests
{
    private static readonly string[] Cultures = ["ar-IQ", "ku", "ru"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Status, JsonElement Body)> PostAsync(TestHost host, string url, object body, string? language)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body, body.GetType()),
        };

        if (language is not null)
            request.Headers.AcceptLanguage.ParseAdd(language);

        using var response = await host.Client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);

        return ((int)response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Task<(int Status, JsonElement Body)> RefreshAsync(TestHost host, string? language)
    {
        return PostAsync(host, "api/auth/refresh", new { RefreshToken = "not a refresh token" }, language);
    }

    private static string Title(JsonElement body) => body.Get("Message").Get("Title").GetString()!;

    // ── The package's texts ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_refusal_is_in_the_language_the_request_asks_for_and_its_code_stays_the_same()
    {
        await using var host = await TestHost.StartAsync();

        var english = await RefreshAsync(host, null);
        var arabic = await RefreshAsync(host, "ar-IQ");
        var kurdish = await RefreshAsync(host, "ku-IQ");
        var russian = await RefreshAsync(host, "ru");

        Assert.Equal((400, "Sign in again."), (english.Status, Title(english.Body)));
        Assert.Equal("سجّل الدخول مرة أخرى.", Title(arabic.Body));
        Assert.Equal("دووبارە بچۆ ژوورەوە.", Title(kurdish.Body));
        Assert.Equal("Войдите снова.", Title(russian.Body));

        Assert.All([english, arabic, kurdish, russian], x => Assert.Equal("SessionUnknown", x.Body.Code()));
    }

    [Fact]
    public async Task A_field_error_names_the_field_and_says_its_text_in_the_request_language()
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await PostAsync(host, "api/auth/login", new { Username = "", Password = "" }, "ru");

        Assert.Equal(400, status);
        Assert.Equal("Ошибка проверки данных", Title(body));

        var password = body.Get("Message").Get("SubMessages").EnumerateArray().Single(x => x.Get("For").GetString() == "Password");

        Assert.Equal("Пароль", password.Get("Title").GetString());
        Assert.Equal("Поле «Пароль» обязательно.", password.Get("SubMessages")[0].Get("Title").GetString());
    }

    [Fact]
    public async Task In_English_a_field_error_reads_as_a_sentence_and_keeps_the_field_name_in_For()
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await PostAsync(host, "api/auth/refresh", new { RefreshToken = new string('x', 16385) }, null);

        var field = body.Get("Message").Get("SubMessages")[0];

        Assert.Equal((400, "Model Validation Error"), (status, Title(body)));
        Assert.Equal(("RefreshToken", "Refresh token"), (field.Get("For").GetString(), field.Get("Title").GetString()));
        Assert.Equal("Refresh token can be at most 16384 characters long.", field.Get("SubMessages")[0].Get("Title").GetString());
    }

    [Fact]
    public void Every_refusal_and_every_text_of_the_package_is_in_every_language()
    {
        var resources = ShiftSoftwareLocalization.Auth.Resource.ResourceManager;
        var neutral = Keys(resources, CultureInfo.InvariantCulture);

        // Outside a request the texts are in the thread's language: the neutral texts here, which are the keys.
        var answers = new AuthAnswers(new ShiftAuthLocalizer());
        var codes = Enum.GetValues<AuthResultCode>().Where(HasAnswer).ToList();

        var english = WithCulture("", () => codes.ToDictionary(code => code, code => answers.Refuse(code).Message!.Title));

        foreach (var title in english.Values)
            Assert.Contains(title, neutral);

        Assert.Contains(AuthValidationEndpointFilter.Title, neutral);

        foreach (var culture in Cultures)
        {
            Assert.Equal(neutral.Order(), Keys(resources, new CultureInfo(culture)).Order());

            // Each refusal is said through the localizer: in this language it is the translation of its English text.
            foreach (var code in codes)
            {
                var expected = resources.GetString(english[code], new CultureInfo(culture));

                Assert.Equal((code, expected), (code, WithCulture(culture, () => answers.Refuse(code).Message!.Title)));
                Assert.NotEqual(english[code], expected);
            }
        }
    }

    // ── The host's texts ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_host_changes_an_English_text_and_the_package_keeps_its_Arabic_for_it()
    {
        await using var host = await TestHost.StartAsync(options: o => o.LocalizationResource = typeof(HostTexts));

        Assert.Equal("Your session is over. Please sign in again.", Title((await RefreshAsync(host, null)).Body));
        Assert.Equal("سجّل الدخول مرة أخرى.", Title((await RefreshAsync(host, "ar-IQ")).Body));
    }

    [Fact]
    public async Task The_host_adds_a_language_and_a_text_it_leaves_out_is_the_package_s()
    {
        await using var host = await TestHost.StartAsync(options: o => o.LocalizationResource = typeof(HostTexts));

        Assert.Equal("Reconnectez-vous.", Title((await RefreshAsync(host, "fr")).Body));

        var (_, body) = await PostAsync(host, "api/auth/refresh", new { RefreshToken = "" }, "fr");
        var field = body.Get("Message").Get("SubMessages")[0];

        Assert.Equal("Model Validation Error", Title(body));
        Assert.Equal("Jeton de renouvellement est obligatoire.", field.Get("SubMessages")[0].Get("Title").GetString());
    }

    [Fact]
    public async Task A_resource_class_with_no_texts_stops_the_host_at_startup()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync(options: o => o.LocalizationResource = typeof(LocalizationTests)));

        Assert.Contains(typeof(LocalizationTests).FullName!, error.Message);
    }

    // ── Said through the localizer where they are made ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_override_that_catches_a_refusal_already_has_it_in_the_request_language()
    {
        await using var host = await TestHost.StartAsync(endpoints: x => x.Replace<SeeingRefresh>());

        Assert.Equal("Seen: سجّل الدخول مرة أخرى.", Title((await RefreshAsync(host, "ar-IQ")).Body));
    }

    [Fact]
    public async Task A_host_endpoint_says_its_own_refusal_through_the_localizer_with_its_texts_and_the_package_s()
    {
        await using var host = await TestHost.StartAsync(
            options: o => o.LocalizationResource = typeof(HostTexts),
            group: x => x.MapPost("own", (ShiftAuthLocalizer localizer) => Results.Json(new[]
            {
                AuthFailure.Exception(401, AuthResultCode.SessionUnknown, localizer["Sign in again."]).Message!.Title,
                AuthEndpointResult<object>.Failed(401, AuthResultCode.SessionEnded, localizer["The session has ended. Sign in again."]).Refusal!.Message!.Title,
            })));

        Assert.Equal(["Reconnectez-vous.", "The session has ended. Sign in again."], await TextsAsync(host, "api/auth/own", "fr"));
        Assert.Equal(["سجّل الدخول مرة أخرى.", "انتهت الجلسة. سجّل الدخول مرة أخرى."], await TextsAsync(host, "api/auth/own", "ar-IQ"));
    }

    [Fact]
    public async Task A_text_the_host_writes_without_the_localizer_is_answered_as_written()
    {
        await using var host = await TestHost.StartAsync(
            options: o => o.LocalizationResource = typeof(HostTexts),
            endpoints: x => x.Replace<PlainRefresh>());

        Assert.Equal("Sign in again.", Title((await RefreshAsync(host, "fr")).Body));
    }

    private static async Task<string[]> TextsAsync(TestHost host, string url, string? language)
    {
        var (status, body) = await PostAsync(host, url, new { }, language);

        Assert.Equal(200, status);

        return body.EnumerateArray().Select(x => x.GetString()!).ToArray();
    }

    /// <summary>Answers what the base's refusal said when the override caught it.</summary>
    public sealed class SeeingRefresh : RefreshEndpoint<Customer, CustomerSession>
    {
        public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(RenewSessionRequest request, AuthEndpointContext context)
        {
            try
            {
                return await base.HandleAsync(request, context);
            }
            catch (ShiftEntityException refusal)
            {
                throw new ShiftEntityException(new Message("Seen: " + refusal.Message!.Title), refusal.HttpStatusCode, refusal.AdditionalData);
            }
        }
    }

    /// <summary>Refuses every refresh with a text it writes itself, in English.</summary>
    public sealed class PlainRefresh : RefreshEndpoint<Customer, CustomerSession>
    {
        public override Task<AuthEndpointResult<SignInAnswer>> HandleAsync(RenewSessionRequest request, AuthEndpointContext context)
        {
            throw AuthFailure.Exception(401, AuthResultCode.SessionUnknown, "Sign in again.");
        }
    }

    // ── The checks ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_text_the_host_wrote_on_an_attribute_is_looked_up_as_written()
    {
        var texts = new ShiftAuthLocalizer(typeof(HostTexts));

        var errors = WithCulture("fr", () => AuthValidationEndpointFilter.Check(new CityRequest(), new EmptyServices(), texts));

        Assert.Equal([("City", "Ville", "Tell us your city.")], errors);
    }

    [Fact]
    public void Each_field_is_checked_and_a_missing_value_is_the_only_error_of_its_field()
    {
        var texts = new ShiftAuthLocalizer();

        var errors = AuthValidationEndpointFilter.Check(new NameRequest { Name = "", Note = "abc" }, new EmptyServices(), texts);

        Assert.Equal(["Name is required.", "Note can be at most 2 characters long."], errors.Select(x => x.Text));
    }

    private sealed record NameRequest
    {
        [Required, MinLength(3)]
        public string Name { get; init; } = "";

        [MaxLength(2)]
        public string? Note { get; init; }
    }

    private sealed record CityRequest
    {
        [Required(ErrorMessage = "Tell us your city.")]
        public string? City { get; init; }
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private static T WithCulture<T>(string culture, Func<T> work)
    {
        var before = CultureInfo.CurrentUICulture;

        CultureInfo.CurrentUICulture = new CultureInfo(culture);

        try
        {
            return work();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    private static bool HasAnswer(AuthResultCode code)
    {
        try
        {
            new AuthAnswers(new ShiftAuthLocalizer()).Refuse(code);

            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static List<string> Keys(ResourceManager resources, CultureInfo culture)
    {
        return resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<System.Collections.DictionaryEntry>()
            .Select(x => (string)x.Key)
            .ToList();
    }
}
