using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// The app's callback (<c>Auth/Token</c>) exchanges the code from the Identity host's code page for a session of the
/// app, at the v2 exchange address. Any answer other than a session sends the user to the start page. An Identity
/// host without the address stops the app with an error that names the address.
/// </summary>
public sealed class AppCodeExchangeTests
{
    private static readonly Guid Code = Guid.Parse("4f9c2b1e-0d7a-4c55-8f3e-6a1b2c3d4e5f");

    [Fact]
    public async Task The_callback_exchanges_the_code_at_the_v2_address_and_stores_the_session()
    {
        using var host = new ExchangeHost(() => Answer(HttpStatusCode.OK, new SessionIssued(IdentitySessionTests.Token("issued"))));
        await host.Get<CodeVerifierStorageService>().StoreCodeVerifierAsync("verifier-123");

        await host.Get<ShiftIdentityService>().GetTokenAsync(Code, "orders");

        var request = Assert.Single(host.Exchange.Requests);
        Assert.Equal("https://identity.invalid/api/identity/v2/app-code/token", request.Address);
        Assert.Null(request.Authorization);
        Assert.Equal("synthetic-app", request.Body.GetProperty("appId").GetString());
        Assert.Equal(Code, request.Body.GetProperty("code").GetGuid());
        Assert.Equal("verifier-123", request.Body.GetProperty("codeVerifier").GetString());
        Assert.Equal("issued", host.Storage.Read()?.RefreshToken);
        Assert.Null(await host.Get<CodeVerifierStorageService>().LoadCodeVerifierAsync());
        Assert.Equal(("/orders", true), Assert.Single(host.Navigation.Visits));
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("unavailable")]
    [InlineData("gateway")]
    public async Task Any_other_answer_sends_the_user_to_the_start_page_and_stores_nothing(string answer)
    {
        using var host = new ExchangeHost(() => answer switch
        {
            "refused" => Answer(HttpStatusCode.BadRequest, new AuthenticationRefused(AuthenticationFailure.InvalidGrant)),
            "unavailable" => Answer(HttpStatusCode.ServiceUnavailable, new AuthenticationRefused(AuthenticationFailure.Unavailable)),
            _ => new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("<html>gateway</html>", Encoding.UTF8, "text/html"),
            },
        });

        await host.Get<ShiftIdentityService>().GetTokenAsync(Code, "orders");

        Assert.Single(host.Exchange.Requests);
        Assert.Null(host.Storage.Read());
        Assert.Equal(("/", false), Assert.Single(host.Navigation.Visits));
    }

    [Fact]
    public async Task An_identity_host_without_the_v2_exchange_stops_with_the_upgrade_error()
    {
        using var host = new ExchangeHost(() => new HttpResponseMessage(HttpStatusCode.NotFound));

        var error = await Assert.ThrowsAsync<IdentityHostUpgradeRequiredException>(
            () => host.Get<ShiftIdentityService>().GetTokenAsync(Code, "orders"));

        Assert.Equal(new Uri("https://identity.invalid/api/identity/v2/app-code/token"), error.Address);
        Assert.Contains(error.Address.AbsoluteUri, error.Message);
        Assert.Null(host.Storage.Read());
        Assert.Empty(host.Navigation.Visits);
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, AuthOutcome outcome)
    {
        return new HttpResponseMessage(status)
        {
            Content = JsonContent.Create(outcome),
        };
    }

    /// <summary>The services of an app that calls AddShiftIdentity, with a scripted exchange address.</summary>
    private sealed class ExchangeHost : IDisposable
    {
        private readonly ServiceProvider services;

        public ExchangeHost(Func<HttpResponseMessage> answer)
        {
            Exchange = new ExchangeHttp(answer);

            var registrations = new ServiceCollection();

            registrations.AddLogging();
            registrations.AddSingleton<IJSRuntime>(new BrowserStorageRuntime());
            registrations.AddSingleton<IIdentityTokenStorage>(new InMemoryIdentityTokenStorage());
            registrations.AddSingleton<NavigationManager>(Navigation);
            registrations.AddShiftIdentity("synthetic-app", "https://identity.invalid/api/", "https://client.invalid/");
            registrations.AddScoped(_ => new ShiftIdentityHttpClient(Exchange) { BaseAddress = new("https://identity.invalid/") });

            services = registrations.BuildServiceProvider();
        }

        public ExchangeHttp Exchange { get; }

        public RecordingNavigation Navigation { get; } = new();

        public IIdentityTokenStorage Storage => services.GetRequiredService<IIdentityTokenStorage>();

        public T Get<T>() where T : notnull
        {
            return services.GetRequiredService<T>();
        }

        public void Dispose()
        {
            services.Dispose();
        }
    }

    private sealed class ExchangeHttp(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Address, string? Authorization, JsonElement Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));

            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body.RootElement.Clone()));

            return answer();
        }
    }

    private sealed class RecordingNavigation : NavigationManager
    {
        public RecordingNavigation()
        {
            Initialize("https://client.invalid/", "https://client.invalid/Auth/Token");
        }

        public List<(string Uri, bool ForceLoad)> Visits { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Visits.Add((uri, options.ForceLoad));
        }
    }
}
