using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

internal sealed class IdentitySessionTestHost : IDisposable
{
    private readonly ServiceProvider services;
    public IdentitySession Session => services.GetRequiredService<IdentitySession>();
    public IIdentityTokenStorage Storage => services.GetRequiredService<IIdentityTokenStorage>();
    public AuthenticationStateProvider Auth => services.GetRequiredService<AuthenticationStateProvider>();
    public BrowserStorageRuntime Browser { get; } = new();

    // The session this package renews, as AddIdentityAdmissionSession sets it up next to AddShiftIdentity. ownClient
    // false: through the ShiftIdentityHttpClient that AddShiftIdentity registers. ownClient true: an HTTP client of the
    // caller's own.
    public IdentitySessionTestHost(bool ownClient, HttpMessageHandler handler, IIdentityTokenStorage? storage = null,
        bool browser = false, bool cookie = false)
    {
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddSingleton<IJSRuntime>(Browser);
        if (!browser) registrations.AddSingleton<IIdentityTokenStorage>(storage ?? new InMemoryIdentityTokenStorage());
        registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/", configure: options =>
        {
            options.RefreshTokenStorage = cookie ? RefreshTokenStorage.Cookie : RefreshTokenStorage.LocalStorage;
            options.CookieDomain = ".example.invalid";
        });
        registrations.AddScoped(_ => new ShiftIdentityHttpClient(handler) { BaseAddress = new("https://identity.invalid/") });
        registrations.AddIdentityAdmissionSession(sp => ownClient
            ? new HttpClient(handler) { BaseAddress = new("https://identity.invalid/") }
            : sp.GetRequiredService<ShiftIdentityHttpClient>());
        services = registrations.BuildServiceProvider();
    }

    public T Get<T>() where T : notnull => services.GetRequiredService<T>();

    public void Dispose() => services.Dispose();
}

internal sealed class RenewalHttp(Func<Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private const string ReleaseCheckAddress = "https://identity.invalid/api/identity/v2/app-code/token";
    private int calls;
    private int releaseChecks;
    public int Calls => calls;

    // After a definite refusal the package asks whether the host runs this release: an empty code exchange. A host on
    // this release refuses it as an invalid request (400), the default here. An older host answers 404.
    public int ReleaseChecks => releaseChecks;
    public Func<HttpResponseMessage> ReleaseCheck { get; set; } = () => Refused(AuthenticationFailure.InvalidRequest);

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The refresh token of each renewal, in order.
    public List<string> RefreshTokens { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Null(request.Headers.Authorization);
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (request.RequestUri!.AbsoluteUri == ReleaseCheckAddress)
        {
            // Nothing in the empty exchange can match a code.
            Assert.Equal(Guid.Empty, body.RootElement.GetProperty("code").GetGuid());
            Assert.Equal("", body.RootElement.GetProperty("appId").GetString());
            Interlocked.Increment(ref releaseChecks);
            return ReleaseCheck();
        }
        Assert.Equal("https://identity.invalid/api/identity/v2/refresh", request.RequestUri!.AbsoluteUri);
        var refreshToken = body.RootElement.GetProperty("refreshToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(refreshToken));
        lock (RefreshTokens)
        {
            RefreshTokens.Add(refreshToken!);
        }
        Interlocked.Increment(ref calls);
        Started.TrySetResult();
        return await respond();
    }

    public static HttpResponseMessage Success(TokenDTO token) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create<AuthOutcome>(new SessionIssued(token))
    };

    // The status codes of the v2 addresses: 503 for Unavailable, 409 for StaleOperation, 400 for the other refusals.
    public static HttpResponseMessage Refused(AuthenticationFailure failure = AuthenticationFailure.InvalidGrant) => new(failure switch
    {
        AuthenticationFailure.Unavailable => HttpStatusCode.ServiceUnavailable,
        AuthenticationFailure.StaleOperation => HttpStatusCode.Conflict,
        _ => HttpStatusCode.BadRequest,
    })
    {
        Content = JsonContent.Create<AuthOutcome>(new AuthenticationRefused(failure))
    };

    // What an Identity host answers when it has no such address: an older release, or the authority is off.
    public static HttpResponseMessage Missing() => new(HttpStatusCode.NotFound);

    // The renewal's answer when the account now owes a step, for example an authenticator code: 200 with a challenge.
    public static HttpResponseMessage Challenge() => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create<AuthOutcome>(new ChallengeRequired(
            new AuthenticationChallenge(AuthenticationStep.ExistingMfa, null, DateTimeOffset.UtcNow.AddMinutes(5))))
    };
}

// Exercises the framework's real Blazored storage and cookie service without a browser or network.
internal sealed class BrowserStorageRuntime : IJSInProcessRuntime
{
    public Dictionary<string, string> Local { get; } = [];
    public string? RefreshCookie { get; set; }
    public List<string> CookieWrites { get; } = [];
    public TValue Invoke<TValue>(string identifier, params object?[]? args)
    {
        object? result = null;
        var key = args?.FirstOrDefault()?.ToString() ?? "";
        switch (identifier)
        {
            case "localStorage.getItem": result = Local.GetValueOrDefault(key); break;
            case "localStorage.setItem": Local[key] = args![1]!.ToString()!; break;
            case "localStorage.removeItem": Local.Remove(key); break;
            case "eval" when key == "decodeURIComponent(document.cookie)":
                result = RefreshCookie is null ? "" : "refresh-token=" + RefreshCookie; break;
            case "eval" when key.TrimStart().StartsWith("document.cookie"):
                CookieWrites.Add(key);
                var start = key.IndexOf("refresh-token=", StringComparison.Ordinal) + "refresh-token=".Length;
                RefreshCookie = key[start..key.IndexOf(';', start)];
                if (key.Contains("max-age=0;")) RefreshCookie = null;
                break;
            default: throw new InvalidOperationException("Unexpected browser call: " + identifier);
        }
        return result is null ? default! : (TValue)result;
    }
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => new(Invoke<TValue>(identifier, args));
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => new(Invoke<TValue>(identifier, args));
    public void Dispose() { }
}
