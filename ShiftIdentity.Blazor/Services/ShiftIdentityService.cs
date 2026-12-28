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
    /// Opens Identity's page in a small window, so that this page stays as it is. Returns the message to show when there is
    /// no new session. Call it directly in the user's click, or the browser blocks the window.
    /// </summary>
    /// <param name="ownSignInPage">Identity's own app: its sign-in page is on the same address and shares the session.</param>
    internal async Task<string?> LoginInWindowAsync(bool ownSignInPage)
    {
        object? page = ownSignInPage ? new { loginUrl = navManager.ToAbsoluteUri(Core.Constants.IdentityRoutePreifix + "/login") } : null;
        Redirect result;
        try { result = await session.ShiftAuthAsync<Redirect>("signInWithWindow", page); }
        catch (JSException) { return NotCompleted; }
        return result.Kind switch
        {
            "signedIn" or "cancelled" => null, // The user pressed the button again: the later window has the answer.
            "blocked" => "Your browser blocked the sign-in window. Allow pop-ups for this site, then try again.",
            "temporarilyUnavailable" => Unreachable,
            _ => NotCompleted
        };
    }

    /// <summary>Without a code there is no answer for a window to bring back, so such an app leaves the page to sign in.</summary>
    internal bool CanLoginInWindow(bool ownSignInPage) => ownSignInPage || !options.NoNeedAuthCode;

    private const string NotCompleted = "Sign-in could not be completed. Try again.";
    private const string Unreachable = "We couldn't reach the sign-in service. Try again.";

    /// <summary>
    /// Finishes the return from Identity's page. Returns the message to show when the code gave no session. The start
    /// page would only send the user to Identity's page again, and so round and round.
    /// </summary>
    internal async Task<string?> GetTokenAsync()
    {
        Redirect result;
        try { result = await session.SignInHereAsync<Redirect>("handleRedirect"); }
        catch (JSException) { return NotCompleted; } // Login JS did not load, or the browser refused to save the session.
        if (result.Kind == "signedIn")
        {
            navManager.NavigateTo(result.ReturnUrl ?? "/", true);
            return null;
        }
        // This page is in the small window, and closes by itself when the app that opened it has the answer.
        if (result.Kind == "window") return result.Received ? null : WindowNotNeeded;
        // No code was sent to Identity. The address was opened by hand or again, or another tab's sign-in ended this one.
        if (result.Reason is "noCode" or "noPendingSignIn")
        {
            navManager.NavigateTo("/");
            return null;
        }
        return result.Kind == "temporarilyUnavailable" ? Unreachable : NotCompleted;
    }

    internal const string WindowNotNeeded = "This sign-in window is no longer needed. You can close it.";

    private sealed record Redirect(string Kind, string? ReturnUrl, string? Reason, bool Received);
}
