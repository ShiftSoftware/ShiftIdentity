using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests.Contract;

/// <summary>A server with the package's endpoints answers the shared sign-in contract as ShiftIdentity's own server does.</summary>
public sealed class SignInContractTests : SignInContract, IAsyncLifetime
{
    private readonly ContractClock clock = new();
    private readonly FakeProviders providers = new();

    private TestHost host = default!;

    protected override HttpClient Client => host.Client;

    protected override string Username => Flow.Email;

    // What a refusal says beside its code.
    protected override IReadOnlyCollection<string> OwnFields => ["Reason", "Message"];

    protected override DateTimeOffset Now => clock.GetUtcNow();

    public async ValueTask InitializeAsync()
    {
        host = await TestHost.StartAsync(
            map: o => o.Prefix = "api/identity/v2",
            options: o =>
            {
                // The contract signs in more often than a person does.
                o.Throttle.SignInsPerIdentifier = null;

                o.Mfa.Enabled = true;
                o.Mfa.AppName = "Example";
                o.Mfa.ActiveKeyId = "test";
                o.Mfa.Keys["test"] = Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(x => (byte)x)]);

                o.DeviceSignIn.Enabled = true;
                o.DeviceSignIn.Clients[DeviceClient] = "A screen";
                o.DeviceSignIn.VerificationUri = "https://example.com/device";

                o.Providers.Google.Enabled = true;
                o.Providers.Google.ClientId = FakeProviders.Server;
                o.Providers.Google.ClientSecret = FakeProviders.Secret;
                o.Providers.Google.Redirect = true;
                o.Providers.ReturnUri = ReturnPage;
            },
            services: x => x.AddHttpClient(ShiftAuthProviderOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => providers));

        host.App.Services.GetRequiredService<MfaServices>().Authenticator.Clock = clock;
        host.App.Services.GetRequiredService<AuthOperations>().Clock = clock;

        host.Client.BaseAddress = new(host.Client.BaseAddress!, "api/identity/v2/");

        var (status, _) = await host.Client.PostJsonAsync("register", new { Flow.Email, Password });

        Assert.Equal(200, status);

        // The device that registered is not one of the contract's.
        await host.WithAsync((TestDb db) => db.Set<CustomerSession>().ExecuteDeleteAsync(Ct));
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();

    [Fact]
    public Task The_package_answers_the_sign_in_contract() => CheckAsync();

    protected override void Advance(TimeSpan time) => clock.Now += time;

    protected override Task RequireNewPasswordAsync() => host.ChangeAccountAsync(x => x.RequireChangePassword = true);

    protected override Task SetActiveAsync(bool active) => host.ChangeAccountAsync(x => x.Blocked = !active);

    // Every account may, unless the host says otherwise.
    protected override Task AllowDeviceAsync() => Task.CompletedTask;

    protected override string SignInAtGoogle(string url) => providers.SignIn(url, nonce => providers.Google("person-1", Flow.Email, nonce: nonce));

    // The time of the steps and of the authenticator's codes, which the contract moves.
    private sealed class ContractClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
