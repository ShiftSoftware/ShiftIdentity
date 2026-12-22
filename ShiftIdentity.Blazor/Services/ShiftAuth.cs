using System.Text.Json;
using Microsoft.JSInterop;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

// Login JS's global client, window.shiftAuth. It keeps the session where IIdentityTokenStorage reads it, renews it by
// itself, and its functions are called by name.
internal sealed class ShiftAuth(IJSRuntime js, ShiftIdentityBlazorOptions options)
{
    private Task? started;

    internal event Action? UserChanged;

    internal int? RefreshSeconds { get; set; }

    internal Task StartAsync() => started ??= LoadAsync();

    internal async Task<T> CallAsync<T>(string function, params object?[] args)
    {
        await StartAsync();
        return await js.InvokeAsync<T>("shiftAuth." + function, args);
    }

    internal async Task CallAsync(string function, params object?[] args)
    {
        await StartAsync();
        await js.InvokeVoidAsync("shiftAuth." + function, args);
    }

    private async Task LoadAsync()
    {
        await js.InvokeAsync<IJSObjectReference>("import", "./_content/ShiftSoftware.ShiftIdentity.Blazor/login-js/dist/global.js");
        var settings = new Dictionary<string, object>
        {
            ["identityUrl"] = ShiftIdentityHttpClient.ApiRootOf(options.BaseUrl).ToString().TrimEnd('/'),
            ["pageUrl"] = options.FrontEndBaseUrl.TrimEnd('/'),
            ["appId"] = options.AppId
        };
        if (options.RefreshTokenStorage == RefreshTokenStorage.Cookie && options.CookieDomain is not null) settings["cookieDomain"] = options.CookieDomain;
        if (RefreshSeconds is { } seconds) settings["refresh"] = new { everySeconds = seconds };
        await js.InvokeVoidAsync("shiftAuth.configure", settings);
        await js.InvokeVoidAsync("shiftAuth.onUserChange", DotNetObjectReference.Create(this), nameof(OnUserChanged));
    }

    [JSInvokable]
    public void OnUserChanged(JsonElement? user) => UserChanged?.Invoke();
}
