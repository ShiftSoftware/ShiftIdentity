using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftBlazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Services;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// The code page for apps (<c>Identity/Auth/AuthCode</c>) over Identity's own session, with a scripted v2 app-code
/// address and a scripted v2 refresh address.
/// </summary>
internal sealed class AuthCodePageHost : IAsyncDisposable
{
    public static readonly Guid Code = Guid.Parse("7b0f4c38-7a64-4c52-9c43-2d7f1d6c0e11");

    public AuthCodePageHost(Func<int, HttpResponseMessage> answer, Func<Task<HttpResponseMessage>>? renew = null)
    {
        Codes = new AppCodeHttp(answer);
        Renewals = new RenewalHttp(renew ?? (() => throw new InvalidOperationException("Unexpected renewal")));
        Identity = new IdentitySessionTestHost(false, Renewals);

        Context = new BunitContext();
        Context.Services.AddShiftBlazor(options => options.ShiftConfiguration = config => config.BaseAddress = "https://identity.invalid");
        // Registered before the dashboard, whose own registrations then keep these.
        Context.Services.AddSingleton(Identity.Session);
        Context.Services.AddSingleton(new AuthenticationFlow(new HttpClient(Codes) { BaseAddress = new("https://identity.invalid/") }, Identity.Session));
        Context.Services.AddShiftIdentityDashboardBlazor(_ => { });
        Context.Services.AddTransient(sp => new ShiftIdentityLocalizer(sp, typeof(ShiftSoftwareLocalization.Identity.Resource)));
        Context.AddAuthorization();
        Context.JSInterop.Mode = JSRuntimeMode.Loose;

        // The page sends nothing through the dashboard's ordinary client any more.
        var unused = new HttpClient(new NoRequests()) { BaseAddress = new("https://identity.invalid/api/") };
        Context.Services.AddSingleton(sp => new AuthService(new HttpService(unused), Identity.Session, Identity.Auth,
            sp.GetRequiredService<NavigationManager>(), unused));
    }

    public BunitContext Context { get; }

    public IdentitySessionTestHost Identity { get; }

    public AppCodeHttp Codes { get; }

    public RenewalHttp Renewals { get; }

    public static HttpResponseMessage Issued(string redirectUri = "https://app.invalid", string? returnUrl = "/orders", DateTimeOffset? expiresAt = null) =>
        Answer(HttpStatusCode.OK, new AppCodeIssued(Code, expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(5), "consumer", "Consumer", redirectUri, returnUrl));

    // The status codes of the v2 addresses: 503 for Unavailable, 409 for StaleOperation, 400 for the other refusals.
    public static HttpResponseMessage Refused(AuthenticationFailure failure) => Answer(failure switch
    {
        AuthenticationFailure.Unavailable => HttpStatusCode.ServiceUnavailable,
        AuthenticationFailure.StaleOperation => HttpStatusCode.Conflict,
        _ => HttpStatusCode.BadRequest,
    }, new AuthenticationRefused(failure));

    // An account that owes a step: the code address cannot continue it, so the challenge has no handle.
    public static HttpResponseMessage Challenge() => Answer(HttpStatusCode.OK, new ChallengeRequired(
        new AuthenticationChallenge(AuthenticationStep.PasswordChange, null, DateTimeOffset.UtcNow.AddMinutes(5))));

    public static HttpResponseMessage Gateway() => new(HttpStatusCode.BadGateway)
    {
        Content = new StringContent("<html>gateway</html>", Encoding.UTF8, "text/html"),
    };

    public ValueTask DisposeAsync()
    {
        Identity.Dispose();
        return Context.DisposeAsync();
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, AuthOutcome outcome) => new(status)
    {
        Content = JsonContent.Create(outcome),
    };

    internal sealed class AppCodeHttp(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Address, string? Scheme, string? Credential, JsonElement Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));

            Requests.Add((
                request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter,
                body.RootElement.Clone()));

            return answer(Requests.Count);
        }
    }

    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
    }
}
