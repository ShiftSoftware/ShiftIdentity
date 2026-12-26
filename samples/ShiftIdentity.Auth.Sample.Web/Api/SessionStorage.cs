using Blazored.LocalStorage;
using Microsoft.JSInterop;
using System.Text.Json;

namespace ShiftIdentity.Auth.Sample.Web.Api;

/// <summary>Where this device keeps its session.</summary>
public interface ISessionStorage
{
    ValueTask<StoredTokens?> ReadAsync();

    /// <summary>Keeps the tokens, or forgets them when given none.</summary>
    ValueTask WriteAsync(StoredTokens? tokens);

    /// <summary>This device's own ID, made once: the device list shows it, and a new sign-in here replaces the old one.</summary>
    ValueTask<string> DeviceIDAsync();

    /// <summary>Keeps a sign-in for this tab alone while its browser is at the provider.</summary>
    ValueTask KeepStartedAsync(StartedSignIn started);

    /// <summary>The sign-in this tab kept, which is then forgotten; null when it kept none.</summary>
    ValueTask<StartedSignIn?> TakeStartedAsync();

    /// <summary>
    /// Does the work while nothing else that shares the storage does any. A refresh token works once, so two tabs must not
    /// send the same one.
    /// </summary>
    Task<T> LockedAsync<T>(Func<Task<T>> work);
}

/// <summary>
/// The browser's local storage, which all tabs share. Any script on the page can read it, so a site that keeps tokens there
/// must not run scripts it does not trust.
/// </summary>
public sealed class BrowserSessionStorage(ILocalStorageService storage, IJSRuntime js) : ISessionStorage
{
    private const string SessionKey = "session";
    private const string DeviceKey = "device";
    private const string StartedKey = "started-sign-in";

    private Task<IJSObjectReference>? script;

    public ValueTask<StoredTokens?> ReadAsync() => storage.GetItemAsync<StoredTokens>(SessionKey);

    public ValueTask WriteAsync(StoredTokens? tokens)
    {
        return tokens is null
            ? storage.RemoveItemAsync(SessionKey)
            : storage.SetItemAsync(SessionKey, tokens);
    }

    public async ValueTask<string> DeviceIDAsync()
    {
        if (await storage.GetItemAsync<string>(DeviceKey) is { } known)
            return known;

        var made = $"browser-{Guid.NewGuid().ToString("N")[..8]}";

        await storage.SetItemAsync(DeviceKey, made);

        return made;
    }

    // The tab's own storage, which another tab does not see and which ends with the tab.
    public ValueTask KeepStartedAsync(StartedSignIn started)
    {
        return js.InvokeVoidAsync("sessionStorage.setItem", StartedKey, JsonSerializer.Serialize(started));
    }

    public async ValueTask<StartedSignIn?> TakeStartedAsync()
    {
        if (await js.InvokeAsync<string?>("sessionStorage.getItem", StartedKey) is not { } kept)
            return null;

        await js.InvokeVoidAsync("sessionStorage.removeItem", StartedKey);

        return JsonSerializer.Deserialize<StartedSignIn>(kept);
    }

    public async Task<T> LockedAsync<T>(Func<Task<T>> work)
    {
        T result = default!;

        script ??= js.InvokeAsync<IJSObjectReference>("import", "./session.js").AsTask();

        using var callback = DotNetObjectReference.Create(new LockedWork(async () => result = await work()));

        await (await script).InvokeVoidAsync("locked", callback);

        return result;
    }

    /// <summary>What the script calls once it has the lock.</summary>
    public sealed class LockedWork(Func<Task> work)
    {
        [JSInvokable]
        public Task RunAsync() => work();
    }
}
