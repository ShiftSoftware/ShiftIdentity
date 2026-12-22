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
    private bool known;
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
            await (loginJs ??= LoadLoginJsAsync());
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
    }

    internal async Task<T> ShiftAuthAsync<T>(string function, params object?[] args)
    {
        await (loginJs ??= LoadLoginJsAsync());
        return await js.InvokeAsync<T>("shiftAuth." + function, args);
    }

    public string? GetToken() => storage.Read()?.Token;

    public async Task<TokenDTO?> GetTokenAsync() => (await ReadAsync()).Token;

    public async Task<bool> RenewAsync() => (await ReadAsync(renew: true)).Token is not null;

    internal async Task<SessionRead> ReadAsync(bool renew = false)
    {
        var read = await ReadThroughLoginJsAsync(renew);
        if (read.Token is not null) known = true;
        else if (known && !read.Unavailable)
        {
            known = false;
            Notify();
        }
        return read;
    }

    private async Task<SessionRead> ReadThroughLoginJsAsync(bool renew)
    {
        var saved = await storage.ReadAsync();
        if (saved is null) return new(null);
        if (saved.Flow != AuthPurpose.None) return new(saved);

        var read = await ShiftAuthAsync<TokenRead>("getToken", new { renew });
        if (read.Kind == "temporarilyUnavailable") return new(null, Unavailable: true);
        if (read.Kind != "tokenAvailable") return new(null);

        var token = await storage.ReadAsync();
        return string.IsNullOrWhiteSpace(token?.Token) ? new(null) : new(token);
    }

    public async Task StoreTokenAsync(TokenDTO token)
    {
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.WriteAsync(token);
            known = true;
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
            known = true;
        }
        finally { state.Release(); }
        Notify();
        return true;
    }

    public async Task LogOutAsync()
    {
        await state.WaitAsync();
        try { generation++; known = false; }
        finally { state.Release(); }
        await ShiftAuthAsync<object?>("signOut");
        Notify();
    }

    public async Task RemoveTokenAsync()
    {
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.RemoveAsync();
            known = false;
        }
        finally { state.Release(); }
        Notify();
    }

    private void Notify() => Changed?.Invoke();

    internal sealed record SessionRead(TokenDTO? Token, bool Unavailable = false);

    private sealed record TokenRead(string Kind);
}
