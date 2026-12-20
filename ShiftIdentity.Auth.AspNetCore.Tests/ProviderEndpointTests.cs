using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OtpNet;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Signing in with a token of Google or Microsoft: whose account it reaches, when it makes one, and what it does not prove.
/// The providers are a handler that serves their metadata and a key of the test.
/// </summary>
public sealed class ProviderEndpointTests
{
    private const string Phone = Flow.Phone;
    private const string Email = Flow.Email;
    private const string Password = Flow.Password;
    private const string Server = "server-client";
    private const string App = "ios-client";
    private const string Nonce = "a-nonce-of-the-app";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Outbox outbox = new();
    private readonly FakeProviders providers = new();

    [Fact]
    public async Task A_new_person_gets_an_account_and_comes_back_to_it()
    {
        await using var host = await StartAsync();

        var first = await GoogleAsync(host, "person-1", Email);

        Assert.Equal((200, 1), (first.Status, first.Step));
        Assert.Equal(Email, (await host.GetAsync("me", first.Session.AccessToken)).Entity.Get("Email").GetString());

        var customer = Assert.Single(await host.CustomersAsync());

        Assert.Equal((Email, (string?)null, 0), (customer.Email, customer.Phone, customer.PasswordHash.Length));
        Assert.Equal([(Email.ToUpperInvariant(), true)], await host.IdentifiersAsync());

        // By who the person is at Google, not by the email, which may change there.
        Assert.Equal(1, (await GoogleAsync(host, "person-1", "moved@example.com")).Step);
        Assert.Single(await host.CustomersAsync());
        Assert.Single(await LinksAsync(host));

        // The providers' keys are read once.
        Assert.Equal(2, providers.Requests.Count);
    }

    [Fact]
    public async Task Microsoft_signs_in_to_the_same_account_by_the_verified_email()
    {
        await using var host = await StartAsync();

        await GoogleAsync(host, "person-1", Email);

        var answer = await MicrosoftAsync(host, MicrosoftLogin.ConsumerTenant, Email);

        Assert.Equal((200, 1), (answer.Status, answer.Step));
        Assert.Single(await host.CustomersAsync());
        Assert.Equal([AuthProvider.Google, AuthProvider.Microsoft], (await LinksAsync(host)).Select(x => x.Provider));
    }

    [Fact]
    public async Task An_email_the_provider_does_not_vouch_for_reaches_nobody()
    {
        await using var host = await StartAsync();

        await GoogleAsync(host, "person-1", Email);

        // An administrator of any Microsoft directory can write any address on a user.
        var answer = await MicrosoftAsync(host, "8f0b6a1c-6f5c-4a43-9b3e-1f2a3b4c5d6e", Email);

        Assert.Equal((200, 1), (answer.Status, answer.Step));

        var customers = await host.CustomersAsync();

        Assert.Equal([Email, null], customers.Select(x => x.Email));
        Assert.Null((await LinksAsync(host))[1].Email);

        // Nor does an unverified one at Google.
        Assert.Equal(1, (await GoogleAsync(host, "person-2", Email, verified: false)).Step);
        Assert.Equal(3, (await host.CustomersAsync()).Count);
    }

    [Fact]
    public async Task A_token_for_another_app_with_another_nonce_or_of_another_signer_is_refused()
    {
        await using var host = await StartAsync();

        (int, string?) refused = (401, "ProviderTokenRefused");

        Assert.Equal(refused, (await GoogleAsync(host, "person-1", Email, audience: "another-app")).Refusal);
        Assert.Equal(refused, (await PostAsync(host, "google", providers.Google("person-1", Email), "another-nonce")).Refusal);
        Assert.Equal(refused, (await PostAsync(host, "google", new FakeProviders().Google("person-1", Email), Nonce)).Refusal);
        Assert.Equal(refused, (await PostAsync(host, "google", "not a token", Nonce)).Refusal);
        Assert.Equal(refused, (await PostAsync(host, "microsoft", providers.Google("person-1", Email), Nonce)).Refusal);
        Assert.Equal(400, (await host.PostAsync("providers/google", new { IdToken = "x" })).Status);
        Assert.Empty(await host.CustomersAsync());

        Assert.Equal(1, (await GoogleAsync(host, "person-1", Email, audience: App)).Step);
    }

    [Fact]
    public async Task Keys_out_of_reach_are_not_the_persons_fault()
    {
        await using var host = await StartAsync();

        providers.Down = true;

        Assert.Equal((503, "Unavailable"), (await GoogleAsync(host, "person-1", Email)).Refusal);

        providers.Down = false;

        Assert.Equal(1, (await GoogleAsync(host, "person-1", Email)).Step);
    }

    [Fact]
    public async Task An_email_somebody_typed_and_never_proved_is_the_provider_persons()
    {
        await using var host = await StartAsync(o => o.Password.VerifiedOnly = false);

        var stranger = (await host.PostAsync("register", new { Email, Password })).Session;

        Assert.Equal(1, (await GoogleAsync(host, "person-1", Email)).Step);
        Assert.Single(await host.CustomersAsync());
        Assert.Equal(401, (await host.GetAsync("me", stranger.AccessToken)).Status);
        Assert.Equal((401, "InvalidCredentials"), (await host.SignInAsync(identifier: Email)).Refusal);
    }

    [Fact]
    public async Task An_email_typed_into_an_account_that_proved_its_phone_does_not_open_it()
    {
        await using var host = await StartAsync();

        await host.RegisterAsync(outbox, email: Email);

        Assert.Equal((409, "IdentifierInUse"), (await GoogleAsync(host, "person-1", Email)).Refusal);
        Assert.Single(await host.CustomersAsync());
        Assert.Empty(await LinksAsync(host));
    }

    [Fact]
    public async Task A_phone_typed_into_an_account_of_a_provider_does_not_open_it()
    {
        await using var host = await StartAsync();

        // The account's only proof is the person at Google: it has no verified phone or email of its own.
        await GoogleAsync(host, "person-1", Email, verified: false);

        await host.WithAsync(async (TestDb db) =>
        {
            db.Add(new Identifiers.AuthIdentifier { AccountID = 1, Kind = Identifiers.AuthIdentifierKind.Phone, Key = Phone });

            return await db.SaveChangesAsync(Ct);
        });

        await host.PostAsync("codes/send", new { Purpose = 1, Phone });

        Assert.Empty(outbox.Sent);
    }

    [Fact]
    public async Task A_host_that_makes_no_accounts_this_way_says_so_and_still_links()
    {
        await using var host = await StartAsync(o => o.Providers.CreateAccounts = false);

        Assert.Equal((404, "NotFound"), (await GoogleAsync(host, "person-1", Email)).Refusal);
        Assert.Empty(await host.CustomersAsync());

        await host.PostAsync("codes/send", new { Purpose = 2, Email });
        await host.PostAsync("register", new { Email, Password, Code = outbox.LastCode });

        Assert.Equal(1, (await GoogleAsync(host, "person-1", Email)).Step);

        // The email was proven, so the password is the person's own and stays.
        Assert.Equal(1, (await host.SignInAsync(identifier: Email)).Step);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_authenticator_is_asked_for_unless_the_host_trusts_the_provider(bool requireMfa)
    {
        await using var host = await StartAsync(o =>
        {
            o.Providers.RequireMfa = requireMfa;
            o.Mfa.Enabled = true;
            o.Mfa.AppName = "Example";
            o.Mfa.ActiveKeyId = "test";
            o.Mfa.Keys["test"] = Convert.ToBase64String(new byte[32]);
        });

        await host.PostAsync("codes/send", new { Purpose = 2, Email });

        var device = (await host.PostAsync("register", new { Email, Password, Code = outbox.LastCode })).Session;
        var setup = await host.PostAsync("mfa/setup", new { Password }, device.AccessToken);
        var code = new Totp(Base32Encoding.ToBytes(setup.Entity.Get("ManualKey").GetString())).ComputeTotp(DateTime.UtcNow);

        await host.PostAsync("mfa/activate", new { setup.Pending, Code = code }, device.AccessToken);

        var answer = await GoogleAsync(host, "person-1", Email);

        Assert.Equal((200, requireMfa ? 2 : 1, !requireMfa), (answer.Status, answer.Step, answer.HasSession));
    }

    [Fact]
    public async Task A_blocked_account_is_not_signed_in_and_gets_no_second_one()
    {
        await using var host = await StartAsync();

        await GoogleAsync(host, "person-1", Email);
        await host.ChangeAccountAsync(x => x.Blocked = true);

        Assert.Equal((403, "SignInNotAllowed"), (await GoogleAsync(host, "person-1", Email)).Refusal);

        // Deleted rows are hidden from the host's repository, and the person is still known.
        await host.ChangeAccountAsync(x => (x.Blocked, x.IsDeleted) = (false, true));

        Assert.Equal((403, "SignInNotAllowed"), (await GoogleAsync(host, "person-1", Email)).Refusal);
        Assert.Equal(1, await host.WithAsync((TestDb db) => db.Customers.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task New_accounts_count_as_registrations()
    {
        await using var host = await StartAsync(o => o.Throttle.RegistrationsPerAddress = 1);

        Assert.Equal(200, (await GoogleAsync(host, "person-1", Email)).Status);
        Assert.Equal((429, "TooManyAttempts"), (await GoogleAsync(host, "person-2", "second@example.com")).Refusal);
        Assert.Equal(200, (await GoogleAsync(host, "person-1", Email)).Status);
    }

    [Fact]
    public async Task The_steps_run_in_order_for_the_provider_that_was_replaced()
    {
        var log = new List<string>();

        await using var host = await StartAsync(
            endpoints: x => x.Replace<LoggedGoogle>(),
            services: x => x.AddSingleton(log));

        await GoogleAsync(host, "person-1", Email);

        Assert.Equal(["check", "fill person-1", "registered 1", "may sign in", "signed in"], log);
        Assert.Equal("Erbil", (await host.CustomersAsync())[0].City);

        log.Clear();

        await GoogleAsync(host, "person-1", Email);

        Assert.Equal(["check", "may sign in", "signed in"], log);

        log.Clear();

        Assert.Equal(200, (await MicrosoftAsync(host, MicrosoftLogin.ConsumerTenant, Email)).Status);
        Assert.Empty(log);
    }

    [Fact]
    public async Task Only_the_providers_that_are_on_are_there()
    {
        await using var host = await TestHost.StartAsync(options: o =>
        {
            o.Providers.Google.Enabled = true;
            o.Providers.Google.ClientId = Server;
        });

        Assert.Equal(400, (await host.PostAsync("providers/google", new { })).Status);
        Assert.Equal(404, (await host.PostAsync("providers/microsoft", new { })).Status);
    }

    private Task<TestHost> StartAsync(
        Action<ShiftAuthOptions<Customer>>? options = null,
        Action<ShiftAuthEndpointsBuilder>? endpoints = null,
        Action<IServiceCollection>? services = null)
    {
        return Flow.StartAsync(
            outbox,
            o =>
            {
                o.Providers.Google.Enabled = true;
                o.Providers.Google.ClientId = Server;
                o.Providers.Google.AppClientIds.Add(App);
                o.Providers.Microsoft.Enabled = true;
                o.Providers.Microsoft.ClientId = Server;

                options?.Invoke(o);
            },
            endpoints,
            x =>
            {
                x.AddHttpClient(ShiftAuthProviderOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => providers);

                services?.Invoke(x);
            });
    }

    private Task<Answer> GoogleAsync(TestHost host, string person, string email, bool verified = true, string audience = Server)
    {
        return PostAsync(host, "google", providers.Google(person, email, verified, audience), Nonce);
    }

    private Task<Answer> MicrosoftAsync(TestHost host, string tenant, string email)
    {
        return PostAsync(host, "microsoft", providers.Microsoft(tenant, email), Nonce);
    }

    private static Task<Answer> PostAsync(TestHost host, string provider, string token, string nonce)
    {
        return host.PostAsync("providers/" + provider, new { IdToken = token, Nonce = nonce });
    }

    private static Task<List<AuthProviderLink>> LinksAsync(TestHost host)
    {
        return host.WithAsync((TestDb db) => db.Set<AuthProviderLink>().AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync(Ct));
    }

    /// <summary>Google and Microsoft: their metadata and keys over HTTP, and their tokens.</summary>
    private sealed class FakeProviders : HttpMessageHandler
    {
        private readonly RsaSecurityKey key = new(RSA.Create(2048)) { KeyId = "provider-key" };

        public List<string> Requests { get; } = [];

        public bool Down { get; set; }

        public string Google(string person, string email, bool verified = true, string audience = Server)
        {
            return Token("https://accounts.google.com", audience, new()
            {
                ["sub"] = person,
                ["email"] = email,
                ["email_verified"] = verified,
                ["nonce"] = Nonce,
            });
        }

        public string Microsoft(string tenant, string email)
        {
            return Token($"https://login.microsoftonline.com/{tenant}/v2.0", Server, new()
            {
                ["tid"] = tenant,
                ["oid"] = "2c1d5b8e-3a4f-4b6c-8d9e-0a1b2c3d4e5f",
                ["email"] = email,
                ["nonce"] = Nonce,
            });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down)
                throw new HttpRequestException("No route to the provider.");

            Requests.Add(request.RequestUri!.ToString());

            var parameters = key.Rsa.ExportParameters(includePrivateParameters: false);

            object body = request.RequestUri.AbsolutePath == "/keys"
                ? new
                {
                    keys = new[]
                    {
                        new
                        {
                            kty = "RSA",
                            use = "sig",
                            kid = key.KeyId,
                            n = Base64UrlEncoder.Encode(parameters.Modulus),
                            e = Base64UrlEncoder.Encode(parameters.Exponent),
                        },
                    },
                }
                : new { issuer = "https://provider.test", jwks_uri = "https://provider.test/keys" };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
        }

        // The factory owns the handlers it makes, and this one is the test's.
        protected override void Dispose(bool disposing)
        {
        }

        private string Token(string issuer, string audience, Dictionary<string, object> claims)
        {
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer,
                Audience = audience,
                Claims = claims,
                IssuedAt = DateTime.UtcNow.AddMinutes(-1),
                NotBefore = DateTime.UtcNow.AddMinutes(-1),
                Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
            });
        }
    }

    public sealed class LoggedGoogle(List<string> log) : GoogleSignInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(ProviderSignInRequest request, AuthEndpointContext context) => Log("check");

        protected override Task FillAccountAsync(
            ProviderSignInRequest request,
            ProviderIdentity identity,
            Customer account,
            AuthEndpointContext context)
        {
            account.City = "Erbil";

            return Log("fill " + identity.Subject);
        }

        protected override Task OnRegisteredAsync(ProviderSignInRequest request, Customer account, AuthEndpointContext context)
        {
            return Log("registered " + account.ID);
        }

        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await Log("may sign in");

            return true;
        }

        protected override Task OnSignedInAsync(
            ProviderSignInRequest request,
            Customer account,
            CustomerSession session,
            AuthEndpointContext context) => Log("signed in");

        private Task Log(string step)
        {
            log.Add(step);

            return Task.CompletedTask;
        }
    }
}
