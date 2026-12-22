using System.Security.Cryptography;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Core.Enums;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public class ShiftIdentityService
{
    private readonly NavigationManager navManager;
    private readonly IdentitySession session;
    private readonly ShiftIdentityBlazorOptions options;

    internal ShiftIdentityService(NavigationManager navManager, IdentitySession session, ShiftIdentityBlazorOptions options)
    {
        this.navManager = navManager;
        this.session = session;
        this.options = options;
    }

    public async Task<bool> SignedInAsync()
    {
        try { return await session.GetTokenAsync() is { Flow: AuthPurpose.None }; }
        catch (JSException) { return false; }
    }

    public async Task LoginAsync(string returnUrl = "")
    {
        if (!options.NoNeedAuthCode)
        {
            await session.ShiftAuthAsync<object?>("signInWithPage", new { returnUrl = "/" + returnUrl.TrimStart('/') });
            return;
        }

        var query = new Dictionary<string, object?>
        {
            ["AppId"] = options.AppId,
            ["CodeChallenge"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(64)),
            ["NoNeedAuthCode"] = true
        };
        if (!string.IsNullOrWhiteSpace(returnUrl)) query["ReturnUrl"] = returnUrl;
        var page = options.FrontEndBaseUrl.TrimEnd('/') + "/" + Core.Constants.IdentityRoutePreifix + "/Auth/AuthCode";
        navManager.NavigateTo(navManager.GetUriWithQueryParameters(page, query), true);
    }

    internal async Task GetTokenAsync()
    {
        var result = await session.ShiftAuthAsync<Redirect>("handleRedirect");
        var signedIn = result.Kind == "signedIn";
        navManager.NavigateTo(signedIn ? result.ReturnUrl ?? "/" : "/", signedIn);
    }

    private sealed record Redirect(string Kind, string? ReturnUrl);
}
