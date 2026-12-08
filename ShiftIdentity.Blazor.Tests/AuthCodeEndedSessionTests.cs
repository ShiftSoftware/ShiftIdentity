using System.Net;
using System.Net.Http.Json;
using System.Text;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Auth;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Services;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// An app sends the browser to the sign-in page while the session saved there has already ended. The v2 code address
/// refuses the request. The page must not crash on that answer: it forgets the saved session and loads the page again,
/// and the visitor then reaches the login screen. Other refusals keep the session, so that the page cannot send the
/// visitor round in a loop.
/// </summary>
[Trait("Category", "Ui")]
public sealed class AuthCodeEndedSessionTests
{
    private const string Address = "/Identity/Auth/AuthCode?AppId=consumer&CodeChallenge=challenge&ReturnUrl=orders";

    [Fact]
    public async Task A_refused_session_is_forgotten_and_the_same_page_is_loaded_again()
    {
        // A browser leaves the page on a forced load. bUnit stays, and sets the query parameters again, so the page asks
        // again. Only the first answer is the refusal, so that this does not repeat without end.
        await using var host = new AuthCodePageHost(asked => asked == 1
            ? AuthCodePageHost.Refused(AuthenticationFailure.InvalidGrant)
            : AuthCodePageHost.Refused(AuthenticationFailure.ClientDenied));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("ended"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.True(navigation.History.First().Options.ForceLoad));
        Assert.Equal("http://localhost" + Address, navigation.Uri);
        // The next load finds no session, so it goes to the login screen and cannot come back here in a loop.
        Assert.Null(host.Identity.Session.GetToken());
    }

    public static TheoryData<string> SignInAgain => new() { "invalid-grant", "account-unavailable", "challenge" };

    [Theory]
    [MemberData(nameof(SignInAgain))]
    public async Task Answers_that_need_a_new_sign_in_forget_the_session_and_reload(string answer)
    {
        await using var host = new AuthCodePageHost(asked => asked == 1 ? Answer(answer) : AuthCodePageHost.Refused(AuthenticationFailure.ClientDenied));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("current"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.True(navigation.History.First().Options.ForceLoad));
        Assert.Null(host.Identity.Session.GetToken());
    }

    // StaleOperation also answers an app that does not exist; ClientDenied an app that may not get codes. Signing in
    // again cannot change either answer, so the page keeps the session and stays.
    public static TheoryData<string> KeepTheSession => new() { "stale", "client-denied", "invalid-request", "unavailable", "gateway", "missing" };

    [Theory]
    [MemberData(nameof(KeepTheSession))]
    public async Task Other_answers_keep_the_session_and_do_not_reload(string answer)
    {
        await using var host = new AuthCodePageHost(_ => Answer(answer));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("current"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);
        var before = navigation.History.Count;

        var cut = host.Context.Render<AuthCode>();

        // The page says that the code could not be made. Before, it showed its loading bars without end.
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=auth-code-error]")));
        Assert.Single(host.Codes.Requests);
        Assert.Equal(before, navigation.History.Count);
        Assert.NotNull(host.Identity.Session.GetToken());
    }

    // The Identity host gives no answer to the renewal of Identity's own session, whose access token has run out. The
    // session is still good, so the page keeps it: it shows the error, asks for no code and does not reload.
    [Fact]
    public async Task An_unanswered_renewal_shows_the_error_and_keeps_the_session()
    {
        await using var host = new AuthCodePageHost(
            _ => throw new InvalidOperationException("Unexpected app code request"),
            () => throw new HttpRequestException("Synthetic failure"));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("current"));
        var expired = IdentitySessionTests.Token("expired", -60);
        await host.Identity.Storage.WriteAsync(expired);
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);
        var before = navigation.History.Count;

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=auth-code-error]")));
        Assert.Empty(host.Codes.Requests);
        Assert.Equal(before, navigation.History.Count);
        Assert.Same(expired, host.Identity.Storage.Read());
    }

    [Fact]
    public async Task Without_a_saved_session_the_page_reloads_without_asking()
    {
        await using var host = new AuthCodePageHost(_ => throw new InvalidOperationException("Unexpected app code request"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.True(navigation.History.First().Options.ForceLoad));
        Assert.Empty(host.Codes.Requests);
    }

    [Fact]
    public async Task A_page_that_skips_the_consent_step_does_not_crash_on_a_refusal()
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Refused(AuthenticationFailure.ClientDenied));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("current"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address + "&NoNeedAuthCode=true");
        var before = navigation.History.Count;

        host.Context.Render<AuthCode>();

        Assert.Equal(before, navigation.History.Count);
    }

    [Fact]
    public async Task A_page_that_skips_the_consent_step_returns_to_the_app()
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Issued("https://app.invalid/", "orders"));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("current"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address + "&NoNeedAuthCode=true");

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.Equal("https://app.invalid/orders", navigation.Uri));
    }

    private static HttpResponseMessage Answer(string answer) => answer switch
    {
        "invalid-grant" => AuthCodePageHost.Refused(AuthenticationFailure.InvalidGrant),
        "account-unavailable" => AuthCodePageHost.Refused(AuthenticationFailure.AccountUnavailable),
        "challenge" => AuthCodePageHost.Challenge(),
        "stale" => AuthCodePageHost.Refused(AuthenticationFailure.StaleOperation),
        "client-denied" => AuthCodePageHost.Refused(AuthenticationFailure.ClientDenied),
        "invalid-request" => AuthCodePageHost.Refused(AuthenticationFailure.InvalidRequest),
        "unavailable" => AuthCodePageHost.Refused(AuthenticationFailure.Unavailable),
        "gateway" => AuthCodePageHost.Gateway(),
        "missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, null),
    };

    public static TheoryData<Func<HttpResponseMessage>, HttpStatusCode, string?> Answers => new()
    {
        { () => new HttpResponseMessage(HttpStatusCode.Unauthorized), HttpStatusCode.Unauthorized, null },
        { () => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>gateway</html>", Encoding.UTF8, "text/html") }, HttpStatusCode.BadGateway, null },
        { () => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new ShiftEntityResponse<AuthCodeModel> { Message = new Message { Body = "Refused" } }) }, HttpStatusCode.BadRequest, "Refused" },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task Every_write_keeps_a_failed_answer_s_status_and_reads_its_message_only_when_it_has_one(
        Func<HttpResponseMessage> answer, HttpStatusCode status, string? message)
    {
        using var http = new HttpClient(new Answering(answer)) { BaseAddress = new("https://identity.invalid/api/") };
        var service = new HttpService(http);
        var dto = new GenerateAuthCodeDTO { AppId = "consumer", CodeChallenge = "challenge" };

        var post = await service.PostAsync<ShiftEntityResponse<AuthCodeModel>, GenerateAuthCodeDTO>("write", dto);
        var put = await service.PutAsync<ShiftEntityResponse<AuthCodeModel>, GenerateAuthCodeDTO>("write", dto);
        var delete = await service.DeleteAsync<ShiftEntityResponse<AuthCodeModel>>("write");

        foreach (var result in new[] { post, put, delete })
        {
            Assert.Equal(status, result.StatusCode);
            Assert.False(result.IsSuccess);
            Assert.Equal(message, result.Data?.Message?.Body);
        }
    }

    [Fact]
    public async Task A_successful_write_still_reads_its_answer()
    {
        using var http = new HttpClient(new Answering(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new ShiftEntityResponse<AuthCodeModel>(new() { AppId = "consumer" }))
        })) { BaseAddress = new("https://identity.invalid/api/") };

        var result = await new HttpService(http).PostAsync<ShiftEntityResponse<AuthCodeModel>, GenerateAuthCodeDTO>("write", new());

        Assert.True(result.IsSuccess);
        Assert.Equal("consumer", result.Data!.Entity!.AppId);
    }

    private sealed class Answering(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer());
    }
}
