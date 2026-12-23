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
    internal event Action? Changed;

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
        await js.InvokeVoidAsync("shiftAuth.onUserChange", DotNetObjectReference.Create(this), nameof(UserChanged));
    }

    [JSInvokable]
    public void UserChanged(object? user) => Changed?.Invoke();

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

    public string? GetToken() => storage.Read() is { Flow: AuthPurpose.None, Token.Length: > 0 } token ? token.Token : null;

    public async Task<TokenDTO?> GetTokenAsync() => (await ReadAsync()).Token;

    public async Task<bool> RenewAsync() => (await ReadAsync(renew: true)).Token is not null;

    internal async Task<SessionRead> ReadAsync(bool renew = false)
    {
        var saved = await storage.ReadAsync();
        if (saved is null) return new(null);
        if (saved.Flow != AuthPurpose.None) return new(saved);

        var read = await ShiftAuthAsync<TokenRead>("getToken", new { renew });
        if (read.Kind == "temporarilyUnavailable")
        {
            _ = TellWhenRenewedAsync(saved.Token);
            return new(null, Unavailable: true);
        }

        var token = await storage.ReadAsync();
        if (read.Kind != "tokenAvailable")
        {
            if (token is not null && string.IsNullOrWhiteSpace(token.RefreshToken)) await RemoveTokenAsync();
            return new(null);
        }
        return string.IsNullOrWhiteSpace(token?.Token) ? new(null) : new(token);
    }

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
        Notify();
    }

    private void Notify() => Changed?.Invoke();

    internal sealed record SessionRead(TokenDTO? Token, bool Unavailable = false);

    private sealed record TokenRead(string Kind);
}
