using System.Text.Json;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;

namespace ShiftIdentity.Blazor.Tests;

internal static class TestSessions
{
    // A session whose Login JS keeps the saved session as it is.
    public static IdentitySession Create(IIdentityTokenStorage storage) =>
        new(storage, new ShiftAuth(new SavedSessionLoginJs(), new ShiftIdentityBlazorOptions("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/", false)));

    // An unsigned access token in the shape the Identity host issues, which runs out after the given seconds.
    public static TokenDTO Token(string id, int seconds = 600, string schema = "2", string purpose = "access")
    {
        string Encode(object value) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new()
        {
            Token = Encode(new { alg = "none" }) + "." + Encode(new { shift_schema = schema, shift_purpose = purpose,
                exp = DateTimeOffset.UtcNow.AddSeconds(seconds).ToUnixTimeSeconds(), jti = id }) + ".",
            RefreshToken = id, TokenLifeTimeInSeconds = 600, RefreshTokenLifeTimeInSeconds = 3600
        };
    }

    private sealed class SavedSessionLoginJs : IJSRuntime, IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => identifier switch
        {
            "import" => ValueTask.FromResult((TValue)(object)this),
            "shiftAuth.getToken" => ValueTask.FromResult(JsonSerializer.Deserialize<TValue>("""{"kind":"tokenAvailable"}""", JsonSerializerOptions.Web)!),
            _ => ValueTask.FromResult(default(TValue)!),
        };

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class MemoryTokenStorage(TokenDTO? token = null) : IIdentityTokenStorage
{
    private TokenDTO? token = token;
    public TokenDTO? Read() => token;
    public Task<TokenDTO?> ReadAsync() => Task.FromResult(token);
    public Task WriteAsync(TokenDTO value) { token = value; return Task.CompletedTask; }
    public Task RemoveAsync() { token = null; return Task.CompletedTask; }
}
