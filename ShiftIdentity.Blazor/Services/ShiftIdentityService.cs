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

    /// <summary>
    /// Finishes the return from Identity's page. Returns the message to show when the code gave no session. The start
    /// page would only send the user to Identity's page again, and so round and round.
    /// </summary>
    internal async Task<string?> GetTokenAsync()
    {
        const string notCompleted = "Sign-in could not be completed. Try again.";
        Redirect result;
        try { result = await session.ShiftAuthAsync<Redirect>("handleRedirect"); }
        catch (JSException) { return notCompleted; } // Login JS did not load, or the browser refused to save the session.
        if (result.Kind == "signedIn")
        {
            navManager.NavigateTo(result.ReturnUrl ?? "/", true);
            return null;
        }
        // No code was sent to Identity. The address was opened by hand or again, or another tab's sign-in ended this one.
        if (result.Reason is "noCode" or "noPendingSignIn")
        {
            navManager.NavigateTo("/");
            return null;
        }
        return result.Kind == "temporarilyUnavailable"
            ? "We couldn't reach the sign-in service. Try again."
            : notCompleted;
    }

    private sealed record Redirect(string Kind, string? ReturnUrl, string? Reason);
}
