using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// Allow on the sign-in page sends the browser to the app's RedirectUri followed by the client's /Auth/Token route.
/// A RedirectUri registered with a trailing slash must still give exactly one slash before Auth/Token
/// (FE-2026-09-25-02). The stored RedirectUri is not changed, only the built address.
/// </summary>
[Trait("Category", "Ui")]
public sealed class AuthCodeCallbackTests
{
    [Theory]
    [InlineData("https://app.invalid", "https://app.invalid/Auth/Token")]
    [InlineData("https://app.invalid/", "https://app.invalid/Auth/Token")]
    [InlineData("http://localhost:5015/", "http://localhost:5015/Auth/Token")]
    [InlineData("https://app.invalid/hub/", "https://app.invalid/hub/Auth/Token")]
    public async Task Allow_puts_exactly_one_slash_between_the_redirect_uri_and_Auth_Token(string redirectUri, string callback)
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Issued(redirectUri));
        await host.Identity.Session.StoreTokenAsync(IdentitySessionTests.Token("identity"));
        var navigation = host.Context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(navigation.GetUriWithQueryParameters("/Identity/Auth/AuthCode", new Dictionary<string, object?>
        {
            ["AppId"] = "consumer", ["CodeChallenge"] = new string('a', 128), ["ReturnUrl"] = "/orders"
        }));
        var cut = host.Context.Render<AuthCode>();
        // The card actions are Allow, then Deny.
        var allow = cut.WaitForElement(".mud-card-actions button");
        await cut.InvokeAsync(() => allow.Click());

        var uri = new Uri(navigation.Uri);
        Assert.Equal(callback, uri.GetLeftPart(UriPartial.Path));
        Assert.Contains($"AuthCode={AuthCodePageHost.Code}", uri.Query);
    }

    [Fact]
    public async Task The_page_asks_the_v2_code_address_with_identitys_own_access_token()
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Issued());
        var identity = IdentitySessionTests.Token("identity");
        await host.Identity.Session.StoreTokenAsync(identity);
        var navigation = host.Context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(navigation.GetUriWithQueryParameters("/Identity/Auth/AuthCode", new Dictionary<string, object?>
        {
            ["AppId"] = "consumer", ["CodeChallenge"] = new string('a', 128), ["ReturnUrl"] = "/orders"
        }));

        var cut = host.Context.Render<AuthCode>();
        cut.WaitForElement(".mud-card-actions button");

        var request = Assert.Single(host.Codes.Requests);
        Assert.Equal("https://identity.invalid/api/identity/v2/app-code", request.Address);
        Assert.Equal("Bearer", request.Scheme);
        Assert.Equal(identity.Token, request.Credential);
        Assert.Equal("consumer", request.Body.GetProperty("appId").GetString());
        Assert.Equal(new string('a', 128), request.Body.GetProperty("codeChallenge").GetString());
        Assert.Equal("/orders", request.Body.GetProperty("returnUrl").GetString());
        // A current v2 session is used as it is: nothing is renewed first.
        Assert.Equal(0, host.Renewals.Calls);
    }

    // A browser whose clock runs fast sees a new code as already expired. The Identity host checks the expiry at the
    // exchange, so the page offers the code and keeps the session.
    [Fact]
    public async Task A_code_that_looks_expired_to_the_browser_is_still_offered()
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Issued(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-10)));
        var identity = IdentitySessionTests.Token("identity");
        await host.Identity.Session.StoreTokenAsync(identity);
        var navigation = host.Context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(navigation.GetUriWithQueryParameters("/Identity/Auth/AuthCode", new Dictionary<string, object?>
        {
            ["AppId"] = "consumer", ["CodeChallenge"] = new string('a', 128)
        }));

        var cut = host.Context.Render<AuthCode>();
        var allow = cut.WaitForElement(".mud-card-actions button");
        await cut.InvokeAsync(() => allow.Click());

        Assert.Contains($"AuthCode={AuthCodePageHost.Code}", new Uri(navigation.Uri).Query);
        Assert.Equal(identity.Token, host.Identity.Storage.Read()?.Token);
    }
}
