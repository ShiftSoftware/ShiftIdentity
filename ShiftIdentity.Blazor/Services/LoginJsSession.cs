using Microsoft.JSInterop;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

// Login JS keeps the session in the same places as the Blazor client (the "token" entry, and the shared cookie with a
// cookie domain), so a session saved before the switch carries on, and IIdentityTokenStorage still reads it.
internal sealed class LoginJsSession(IJSRuntime js, ShiftIdentityBlazorOptions options) : IAsyncDisposable, IDisposable
{
    private const string Module = "./_content/ShiftSoftware.ShiftIdentity.Blazor/login-js-blazor.js";

    private Task<IJSObjectReference>? module;
    private DotNetObjectReference<Listener>? listener;
    private int? everySeconds;

    internal event Action? Changed;

    internal void RenewEvery(int seconds) => everySeconds = seconds;

    internal Task StartAsync() => ModuleAsync();

    internal async Task<TokenRead> GetTokenAsync(bool renew = false)
    {
        var answer = await (await ModuleAsync()).InvokeAsync<TokenAnswer>("getToken", renew);
        return answer.Kind switch
        {
            "tokenAvailable" => TokenRead.Available,
            "temporarilyUnavailable" => TokenRead.Unavailable,
            _ => TokenRead.SignInRequired
        };
    }

    internal async Task SignInWithPageAsync(string returnUrl) =>
        await (await ModuleAsync()).InvokeVoidAsync("signInWithPage", "/" + returnUrl.TrimStart('/'));

    // The address to go to after a sign-in through the page, or null when the code could not be exchanged.
    internal async Task<string?> HandleRedirectAsync()
    {
        var answer = await (await ModuleAsync()).InvokeAsync<RedirectAnswer>("handleRedirect");
        return answer.Kind == "signedIn" ? answer.ReturnUrl ?? "/" : null;
    }

    internal async Task SignOutAsync() => await (await ModuleAsync()).InvokeVoidAsync("signOut");

    private Task<IJSObjectReference> ModuleAsync() => module ??= LoadAsync();

    private async Task<IJSObjectReference> LoadAsync()
    {
        var loaded = await js.InvokeAsync<IJSObjectReference>("import", Module);
        await loaded.InvokeVoidAsync("start", new
        {
            identityUrl = ShiftIdentityHttpClient.ApiRootOf(options.BaseUrl).ToString().TrimEnd('/'),
            pageUrl = options.FrontEndBaseUrl.TrimEnd('/'),
            appId = options.AppId,
            cookieDomain = options.RefreshTokenStorage == RefreshTokenStorage.Cookie ? options.CookieDomain : null,
            everySeconds,
            noNeedAuthCode = options.NoNeedAuthCode
        });
        listener = DotNetObjectReference.Create(new Listener(() => Changed?.Invoke()));
        await loaded.InvokeVoidAsync("subscribe", GetHashCode(), listener);
        return loaded;
    }

    // A container disposed synchronously cannot reach the browser: it only lets go of the listener.
    public void Dispose() => listener?.Dispose();

    public async ValueTask DisposeAsync()
    {
        if (module is null) return;
        try
        {
            var loaded = await module;
            await loaded.InvokeVoidAsync("unsubscribe", GetHashCode());
            await loaded.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        listener?.Dispose();
    }

    internal enum TokenRead { Available, SignInRequired, Unavailable }

    private sealed record TokenAnswer(string Kind, string? Reason);
    private sealed record RedirectAnswer(string Kind, string? ReturnUrl);

    internal sealed class Listener(Action changed)
    {
        [JSInvokable]
        public void UserChanged(System.Text.Json.JsonElement? user) => changed();
    }
}
