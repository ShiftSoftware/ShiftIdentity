using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;

namespace ShiftSoftware.ShiftIdentity.Blazor;

public sealed class IdentitySession
{
    private readonly IIdentityTokenStorage storage;
    private readonly IJSRuntime js;
    private readonly ShiftIdentityBlazorOptions options;
    private readonly SemaphoreSlim state = new(1, 1);
    private Task? loginJs;
    private long generation;
    private bool waitingForRenewal;
    private string? pageToken;
    private string? pageUser;
    private bool otherUser;
    private bool signedOut;
    private bool signsInHere;
    internal event Action? Changed;

    /// <summary>
    /// Runs when <see cref="Ended"/> changes. Subscribe only where the user is then asked to sign in: with nobody here, an
    /// ended session is a sign-out, so that the app's own page guard sends the user to sign in.
    /// </summary>
    internal event Action? EndedChanged;

    /// <summary>
    /// Identity no longer accepts the session that this page was using, and the user has not signed out. The page keeps its
    /// user, so what is open stays, but nothing is sent until the user signs in again.
    /// </summary>
    internal bool Ended { get; private set; }

    internal IdentitySession(IIdentityTokenStorage storage, IJSRuntime js, ShiftIdentityBlazorOptions options)
    {
        this.storage = storage;
        this.js = js;
        this.options = options;
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            await LoginJsAsync();
            await ReadAsync();
        }
        catch (Exception) { }
    }

    private async Task LoadLoginJsAsync()
    {
        await js.InvokeAsync<IJSObjectReference>("import", "./_content/ShiftSoftware.ShiftIdentity.Blazor/login-js/dist/global.js");
        var settings = new Dictionary<string, object>
        {
            ["identityUrl"] = ShiftIdentityHttpClient.ApiRootOf(options.BaseUrl).ToString().TrimEnd('/'),
            ["pageUrl"] = options.FrontEndBaseUrl.TrimEnd('/'),
            ["appId"] = options.AppId
        };
        if (options.RefreshTokenStorage == RefreshTokenStorage.Cookie && options.CookieDomain is not null) settings["cookieDomain"] = options.CookieDomain;
        await js.InvokeVoidAsync("shiftAuth.configure", settings);
        var page = DotNetObjectReference.Create(this);
        try { await js.InvokeVoidAsync("shiftAuth.onSessionChange", page, nameof(SessionChanged)); }
        catch (JSException) { } // An older Login JS from the browser's cache. An ended session is then a sign-out.
        await js.InvokeVoidAsync("shiftAuth.onUserChange", page, nameof(UserChanged));
    }

    [JSInvokable]
    public void UserChanged(object? user) => Notify();

    /// <summary>Login JS calls this before <see cref="UserChanged"/>.</summary>
    [JSInvokable]
    public void SessionChanged(SessionChange change)
    {
        var wasEnded = Ended;
        var wasSignedOut = signedOut;
        signedOut = false;
        if (change.State == "signedIn")
        {
            if (IsForThisPage(change.UserId)) SetEnded(false);
        }
        else if (change.State == "ended" && EndedChanged is not null && pageToken is not null) SetEnded(true);
        else
        {
            signedOut = true;
            StopKeepingUser();
        }
        // Login JS reports a change of the user only once, and that can have been before the page stopped keeping its user.
        if (signedOut || wasSignedOut || (wasEnded && !Ended)) Notify();
    }

    public sealed record SessionChange(string State, string? UserId = null, string? Reason = null);

    private void SetEnded(bool ended)
    {
        if (Ended == ended) return;
        Ended = ended;
        EndedChanged?.Invoke();
    }

    // A page belongs to the first user that it asks a token for. What is open on it is that user's work, so it is never sent
    // for another one, not even after a sign-out in between: the page loads again for the new user.
    private bool IsForThisPage(string? user)
    {
        if (signsInHere) pageUser = user;
        if (otherUser) return false;
        if (string.IsNullOrEmpty(user) || pageUser is null || user == pageUser) return true;
        otherUser = true;
        _ = ReloadAsync();
        return false;
    }

    private async Task ReloadAsync()
    {
        try { await js.InvokeVoidAsync("location.reload"); }
        catch (Exception) { } // The page is gone.
    }

    private static string? UserOf(TokenDTO? token) => token?.UserData?.ID is { Length: > 0 } user ? user : null;

    private void StopKeepingUser()
    {
        otherUser = false;
        SetEnded(false);
    }

    private Task LoginJsAsync()
    {
        if (loginJs is null || loginJs.IsFaulted || loginJs.IsCanceled) loginJs = LoadLoginJsAsync();
        return loginJs;
    }

    internal async Task<T> ShiftAuthAsync<T>(string function, params object?[] args)
    {
        await LoginJsAsync();
        return await js.InvokeAsync<T>("shiftAuth." + function, args);
    }

    /// <summary>Calls a function that signs a user in on this page itself, so the page then belongs to that user.</summary>
    internal async Task<T> SignInHereAsync<T>(string function)
    {
        signsInHere = true;
        try { return await ShiftAuthAsync<T>(function); }
        finally { signsInHere = false; }
    }

    /// <summary>
    /// The token that says who the page's user is. It can be one that Identity no longer accepts, so use
    /// <see cref="GetTokenAsync"/> for a request.
    /// </summary>
    public string? GetToken()
    {
        // After a sign-out in another app that shares the cookie, this app's own access token is still saved.
        if (!KeepsUser) pageToken = !signedOut && storage.Read() is { Flow: AuthPurpose.None, Token.Length: > 0 } token ? token.Token : null;
        return pageToken;
    }

    private bool KeepsUser => Ended || otherUser;

    public async Task<TokenDTO?> GetTokenAsync() => (await ReadAsync()).Token;

    public async Task<bool> RenewAsync() => (await ReadAsync(renew: true)).Token is not null;

    /// <summary>The token for a request, or nothing for a page without a session.</summary>
    /// <exception cref="HttpRequestException">
    /// The request must not be sent. The session has ended or is another user's, or it could not be renewed now. This is what
    /// a network failure gives, so the page keeps what the user has typed.
    /// </exception>
    internal async Task<string> BearerAsync()
    {
        var read = await ReadAsync();
        if (read.NotSent is null)
        {
            RequestsAllowed++;
            return read.Token?.Token ?? "";
        }
        throw Ended ? new SessionEndedException(read.NotSent) : new HttpRequestException(read.NotSent);
    }

    /// <summary>How many requests could go out. It tells whether a piece of work had already sent something when it failed.</summary>
    internal int RequestsAllowed { get; private set; }

    internal async Task<SessionRead> ReadAsync(bool renew = false)
    {
        var saved = await storage.ReadAsync();
        // While the page still shows a user, ask Login JS where the session went. It says so before it answers.
        if (saved is null && pageToken is null) return NoToken();
        if (saved is not null && saved.Flow != AuthPurpose.None) return new(saved);

        TokenRead read;
        try { read = await ShiftAuthAsync<TokenRead>("getToken", new { renew }); }
        catch (JSException)
        {
            pageUser ??= UserOf(saved);
            throw;
        }
        if (read.Kind == "temporarilyUnavailable")
        {
            pageUser ??= UserOf(saved);
            _ = TellWhenRenewedAsync(saved?.Token);
            return new(null, "The session could not be renewed now. The session is kept. Try again.");
        }

        var token = await storage.ReadAsync();
        if (read.Kind != "tokenAvailable")
        {
            // While a token that nobody accepts stays saved, the app takes the user as signed in and never asks them to
            // sign in. Not a token that another tab has saved in the meantime.
            if (!Ended && token is not null && (token.Token == saved?.Token || string.IsNullOrWhiteSpace(token.RefreshToken))) await RemoveTokenAsync();
            return NoToken();
        }
        if (string.IsNullOrWhiteSpace(token?.Token)) return NoToken();

        if (!IsForThisPage(UserOf(token))) return NoToken();
        pageUser ??= UserOf(token);
        return new(token);
    }

    private SessionRead NoToken() => new(null,
        Ended ? "The session has ended. Sign in, then try again." :
        otherUser ? "Another user has signed in. Load the page again." : null);

    // Login JS renews the session by itself when Identity is back, and reports only a change of the user, not a renewal
    // for the same one. This looks at the saved session until then, and sends no request.
    private async Task TellWhenRenewedAsync(string? expired)
    {
        if (waitingForRenewal) return;
        waitingForRenewal = true;
        try
        {
            TokenDTO? current;
            do
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                current = await storage.ReadAsync();
            }
            while (current is not null && current.Token == expired);
            if (current is not null) Notify();
        }
        catch (Exception) { } // The page is gone.
        finally { waitingForRenewal = false; }
    }

    public async Task StoreTokenAsync(TokenDTO token)
    {
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.WriteAsync(token);
        }
        finally { state.Release(); }
        // The app itself signs this user in, on this page.
        pageUser = UserOf(token);
        signedOut = false;
        StopKeepingUser();
        Notify();
    }

    internal sealed record Checkpoint(long Generation, string? Access, string? Refresh);

    internal async Task<Checkpoint> ReadCheckpointAsync()
    {
        await state.WaitAsync();
        try
        {
            var token = await storage.ReadAsync();
            return new(generation, token?.Token, token?.RefreshToken);
        }
        finally { state.Release(); }
    }

    internal async Task<bool> MatchesAsync(Checkpoint expected) => expected == await ReadCheckpointAsync();

    internal async Task<bool> TryStoreTokenAsync(Checkpoint expected, TokenDTO replacement)
    {
        await state.WaitAsync();
        try
        {
            var current = await storage.ReadAsync();
            if (expected.Generation != generation || expected.Access != current?.Token || expected.Refresh != current?.RefreshToken) return false;
            generation++;
            await storage.WriteAsync(replacement);
        }
        finally { state.Release(); }
        Notify();
        return true;
    }

    public async Task LogOutAsync()
    {
        await state.WaitAsync();
        try { generation++; }
        finally { state.Release(); }
        try { await ShiftAuthAsync<object?>("signOut"); }
        catch (JSException) { await storage.RemoveAsync(); }
        StopKeepingUser();
        Notify();
    }

    public async Task RemoveTokenAsync()
    {
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.RemoveAsync();
        }
        finally { state.Release(); }
        StopKeepingUser();
        Notify();
    }

    private void Notify()
    {
        if (!KeepsUser) Changed?.Invoke();
    }

    /// <summary><paramref name="NotSent"/> says why a request must not be sent, not even without a token.</summary>
    internal sealed record SessionRead(TokenDTO? Token, string? NotSent = null);

    private sealed record TokenRead(string Kind);
}

/// <summary>
/// A request was not sent, because the session has ended. The user is asked to sign in, over the page, so a component that
/// catches this needs no error of its own.
/// </summary>
internal sealed class SessionEndedException(string message) : HttpRequestException(message);
