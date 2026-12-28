using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Services;
using ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// How a host turns the authority on: ShiftIdentityConfiguration.Authority through the ordinary dashboard registration.
/// Off, nothing is registered or mapped; on, the configuration is validated at registration and the services and
/// routes exist. No database is involved here.
/// </summary>
[Trait("Category", "Policy")]
public sealed class AuthorityRegistrationTests
{
    private static readonly string PrivateKey;
    private static readonly string PublicKey;
    private static readonly string RefreshKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    private static readonly string OperationKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    static AuthorityRegistrationTests()
    {
        using var rsa = RSA.Create(2048);
        PrivateKey = Convert.ToBase64String(rsa.ExportRSAPrivateKey());
        PublicKey = Convert.ToBase64String(rsa.ExportRSAPublicKey());
    }

    private static ShiftIdentityConfiguration Valid(bool enabled = true) => new()
    {
        Token = new() { Issuer = "https://identity.invalid", Audience = "configured-api", ExpireSeconds = 600, RSAPrivateKeyBase64 = PrivateKey },
        RefreshToken = new() { Issuer = "https://identity.invalid", Audience = "configured-refresh", ExpireSeconds = 3600, Key = "legacy-refresh-key-" + new string('x', 60) },
        TemporaryTokenSettings = new() { Issuer = "https://identity.invalid", Audience = "temporary", ExpireSeconds = 300, Key = "legacy-temporary-key-" + new string('y', 60) },
        Security = new(), SASToken = new() { Key = "sas", ExpiresInSeconds = 3600 },
        HashIdSettings = new() { AcceptUnencodedIds = true, UserIdsSalt = "synthetic", UserIdsMinHashLength = 5 },
        MfaSettings = new() { Enabled = true, Mandatory = false }, ActionTrees = [],
        FactorProtection = new() { ActiveKeyId = "k1", Keys = new() { ["k1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } },
        Authority = new() { Enabled = enabled, ClientId = "identity-host", RefreshKey = RefreshKey, OperationKey = OperationKey, RequireVerifiedEmail = true }
    };

    [Fact]
    public void Options_come_from_the_configured_token_settings_and_the_authority_keys()
    {
        var registration = IdentityAuthorityRegistration.Create(Valid());
        var options = registration.Options;
        Assert.Equal("https://identity.invalid", options.Issuer);
        Assert.Equal("configured-refresh", options.RefreshAudience);
        Assert.Equal(Convert.FromBase64String(PrivateKey), options.AccessPrivateKey);
        Assert.Equal(Convert.FromBase64String(RefreshKey), options.RefreshKey);
        Assert.Equal(Convert.FromBase64String(OperationKey), options.OperationKey);
        Assert.Equal(600, options.AccessLifetimeSeconds);
        Assert.Equal(3600, options.RefreshLifetimeSeconds);
        Assert.Equal(72000, options.AdministratorAuthenticationGraceSeconds);
        Assert.Equal(1, options.PolicyRevision);
        Assert.False(options.RotateRefreshTokens);
        Assert.Equal(10, options.RefreshReuseGraceSeconds);
        Assert.Equal(new AuthenticationClient("identity-host", "configured-api"), registration.Client);
        Assert.True(registration.MfaEnabled); Assert.False(registration.MfaMandatory); Assert.True(registration.RequireVerifiedEmail);
        Assert.Equal("identity-host", registration.ClientDisplayName);
        Assert.Equal("/", registration.RedirectUri);
    }

    [Fact]
    public void Explicit_lifetimes_audiences_and_names_override_the_derived_ones()
    {
        var configuration = Valid();
        configuration.FrontEndUrl = "https://identity.invalid/app/";
        configuration.Authority.AccessLifetimeSeconds = 300; configuration.Authority.RefreshLifetimeSeconds = 60;
        configuration.Authority.AdministratorAuthenticationGraceSeconds = 120;
        configuration.Authority.Audience = "explicit-api"; configuration.Authority.RefreshAudience = "explicit-refresh";
        configuration.Authority.ClientDisplayName = "  Identity  "; configuration.Authority.ClientId = " identity-host ";
        var registration = IdentityAuthorityRegistration.Create(configuration);
        Assert.Equal(300, registration.Options.AccessLifetimeSeconds); Assert.Equal(60, registration.Options.RefreshLifetimeSeconds);
        Assert.Equal(120, registration.Options.AdministratorAuthenticationGraceSeconds);
        Assert.Equal("explicit-refresh", registration.Options.RefreshAudience);
        Assert.Equal(new AuthenticationClient("identity-host", "explicit-api"), registration.Client);
        Assert.Equal("Identity", registration.ClientDisplayName);
        Assert.Equal("https://identity.invalid/app/", registration.RedirectUri);
    }

    [Fact]
    public void The_session_settings_come_from_the_authority_settings()
    {
        var configuration = Valid();
        configuration.Authority.RotateRefreshTokens = true;
        configuration.Authority.RefreshReuseGraceSeconds = 30;

        var options = IdentityAuthorityRegistration.Create(configuration).Options;
        var sessions = IdentityAdmissionServices.SessionOptions(options);

        Assert.Equal(options.Issuer, sessions.Issuer);
        Assert.Equal(TimeSpan.FromSeconds(options.AccessLifetimeSeconds), sessions.AccessTokenLifetime);
        Assert.True(sessions.RotateRefreshTokens);
        Assert.True(sessions.HostTransactions);
        Assert.True(sessions.DeleteEndedSessions);
        Assert.Equal(TimeSpan.FromSeconds(30), sessions.ReuseGraceWindow);
        // The refresh lifetime slides with every refresh, as the signed refresh token's did; no other limit.
        Assert.Equal(TimeSpan.FromSeconds(options.RefreshLifetimeSeconds), sessions.IdleTimeout);
        Assert.Null(sessions.RefreshTokenLifetime);
        Assert.Null(sessions.AbsoluteLifetime);
        // Derived from the refresh key, never the refresh key itself, which still signs the older refresh tokens.
        Assert.Equal(32, sessions.RefreshTokenKey!.Length);
        Assert.NotEqual(options.RefreshKey.Take(32), sessions.RefreshTokenKey);
        Assert.Equal(sessions.RefreshTokenKey, IdentityAdmissionServices.SessionOptions(options).RefreshTokenKey);
    }

    // The expected limits are written by hand: attempts and minutes.
    [Theory]
    [InlineData(8, 2, 8, 2)]
    [InlineData(5, 30, 5, 30)]
    [InlineData(10, 15, 10, 15)]
    [InlineData(1_000_000, 0, 1_000_000, 15)]
    [InlineData(0, 30, 10, 30)]
    [InlineData(0, 0, 10, 15)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue)]
    public void The_lockout_settings_apply_as_written_and_zero_takes_the_default(
        int attempts, int minutes, int expectedAttempts, int expectedMinutes)
    {
        var configuration = Valid();
        configuration.Security.LoginAttemptsForLockDown = attempts;
        configuration.Security.LockDownInMinutes = minutes;

        var registration = IdentityAuthorityRegistration.Create(configuration);

        Assert.Equal(expectedAttempts, registration.ProofLimit.MaximumFailures);
        Assert.Equal(expectedMinutes, registration.ProofLimit.Window.TotalMinutes);
    }

    [Fact]
    public void A_host_without_security_settings_gets_the_default_lockout()
    {
        var configuration = Valid();
        configuration.Security = null!;

        var registration = IdentityAuthorityRegistration.Create(configuration);

        Assert.Equal(10, registration.ProofLimit.MaximumFailures);
        Assert.Equal(TimeSpan.FromMinutes(15), registration.ProofLimit.Window);
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public async Task The_sign_in_limit_applies_as_written_and_zero_turns_it_off(int? perAddress, int expected)
    {
        var configuration = Valid();
        configuration.Security.SignInsPerAddress = perAddress;

        Assert.Equal(expected, IdentityAuthorityRegistration.Create(configuration).SignInsPerAddress);

        await using var provider = new ServiceCollection().AddShiftIdentityAuthority(configuration).BuildServiceProvider();

        Assert.Equal(expected > 0, provider.GetService<SignInLimit>() is not null);
    }

    [Fact]
    public void A_host_without_security_settings_gets_the_default_sign_in_limit()
    {
        var configuration = Valid();
        configuration.Security = null!;

        Assert.Equal(100, IdentityAuthorityRegistration.Create(configuration).SignInsPerAddress);
    }

    [Fact]
    public void Text_keys_are_accepted_when_long_enough_and_read_as_utf8()
    {
        // A key is Base64 when it parses as Base64; these do not, so they are the UTF-8 bytes of the text.
        var configuration = Valid();
        configuration.Authority.RefreshKey = "Please-Change-This-Authority-RefreshKey:" + new string('r', 40);
        configuration.Authority.OperationKey = "Please-Change-This-Authority-OperationKey:" + new string('o', 8);
        var options = IdentityAuthorityRegistration.Create(configuration).Options;
        Assert.Equal(Encoding.UTF8.GetBytes(configuration.Authority.RefreshKey), options.RefreshKey);
        Assert.Equal(Encoding.UTF8.GetBytes(configuration.Authority.OperationKey), options.OperationKey);
    }

    public static TheoryData<string, Action<ShiftIdentityConfiguration>> Invalid => new()
    {
        { "Authority.ClientId", c => c.Authority.ClientId = " " },
        { "Token.AcceptedRSAPublicKeysBase64", c => c.Token.AcceptedRSAPublicKeysBase64 = ["bm90IGEga2V5"] },
        { "Authority.RefreshKey", c => c.Authority.RefreshKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(63)) },
        { "RefreshToken.Key", c => { c.Authority.RefreshKey = null; c.RefreshToken.Key = "short"; } },
        { "RefreshToken.Key", c => { c.Authority.RefreshKey = null; c.RefreshToken.Key = " "; } },
        { "Authority.OperationKey", c => c.Authority.OperationKey = "short" },
        { "Authority.AccessLifetimeSeconds", c => c.Token.ExpireSeconds = 3600 },
        { "Authority.AccessLifetimeSeconds", c => c.Authority.AccessLifetimeSeconds = 901 },
        { "Authority.RefreshLifetimeSeconds", c => { c.RefreshToken.ExpireSeconds = 0; c.Authority.RefreshLifetimeSeconds = null; } },
        { "Authority.AdministratorAuthenticationGraceSeconds", c => c.Authority.AdministratorAuthenticationGraceSeconds = 0 },
        { "Authority.AdministratorAuthenticationGraceSeconds", c => c.Authority.AdministratorAuthenticationGraceSeconds = -1 },
        { "Authority.RefreshReuseGraceSeconds", c => c.Authority.RefreshReuseGraceSeconds = -1 },
        { "Authority.RefreshReuseGraceSeconds", c => c.Authority.RefreshReuseGraceSeconds = 301 },
        { "Security.LoginAttemptsForLockDown", c => c.Security.LoginAttemptsForLockDown = -1 },
        { "Security.LockDownInMinutes", c => c.Security.LockDownInMinutes = -1 },
        { "Security.SignInsPerAddress", c => c.Security.SignInsPerAddress = -1 },
        { "Token.RSAPrivateKeyBase64", c => c.Token.RSAPrivateKeyBase64 = PublicKey },
        { "Token.Issuer", c => c.Token.Issuer = "" },
        { "FactorProtection", c => c.FactorProtection = new() },
        { "Authority.Enabled", c => c.Authority.Enabled = false },
        { "EmailVerificationRedirectUrl", c => c.EmailVerificationRedirectUrl = "/caller/path" },
        { "EmailVerificationRedirectUrl", c => c.EmailVerificationRedirectUrl = "javascript:alert(1)" },
        { "EmailVerificationRedirectUrl", c => c.EmailVerificationRedirectUrl = "https://user:pass@example.invalid/" },
        { "EmailLogoUrl", c => c.EmailLogoUrl = "/img/logo.png" },
        { "EmailLogoUrl", c => c.EmailLogoUrl = "javascript:alert(1)" },
        { "Authority.DeviceClients", c => c.Authority.DeviceClients = new() { ["service screen"] = "Service Screen" } },
        { "Authority.DeviceClients", c => c.Authority.DeviceClients = new() { ["-screen"] = "Service Screen" } },
        { "Authority.DeviceClients", c => c.Authority.DeviceClients = new() { ["screen"] = " " } },
        { "Authority.DeviceVerificationUri", c => c.Authority.DeviceClients = new() { ["screen"] = "Screen" } },
        { "Authority.DeviceVerificationUri", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.FrontEndUrl = "/front"; } },
        { "Authority.DeviceVerificationUri", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.Authority.DeviceVerificationUri = "/Identity/device"; } },
        { "Authority.DeviceVerificationUri", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.Authority.DeviceVerificationUri = "https://identity.invalid/Identity/device?code=1"; } },
        { "Authority.DeviceCodeLifetimeSeconds", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.FrontEndUrl = "https://identity.invalid"; c.Authority.DeviceCodeLifetimeSeconds = 59; } },
        { "Authority.DevicePollingIntervalSeconds", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.FrontEndUrl = "https://identity.invalid"; c.Authority.DevicePollingIntervalSeconds = 0; } },
        { "Authority.DevicePollingIntervalSeconds", c => { c.Authority.DeviceClients = new() { ["screen"] = "Screen" }; c.FrontEndUrl = "https://identity.invalid"; c.Authority.DeviceCodeLifetimeSeconds = 60; c.Authority.DevicePollingIntervalSeconds = 60; } }
    };

    [Fact]
    public void Device_sign_in_is_off_until_device_clients_are_configured()
    {
        Assert.Null(IdentityAuthorityRegistration.Create(Valid()).Device);
    }

    [Fact]
    public void Device_clients_take_the_configured_phone_page_or_the_front_end_default()
    {
        var configuration = Valid();
        configuration.Authority.DeviceClients = new() { ["service-screen"] = " Service Screen ", ["lobby.tv_2"] = "Lobby" };
        configuration.FrontEndUrl = "https://identity.invalid/";
        var device = IdentityAuthorityRegistration.Create(configuration).Device!;
        Assert.Equal("https://identity.invalid/Identity/device", device.VerificationUri);
        Assert.Equal("Service Screen", device.Clients["service-screen"]);
        Assert.Equal((600, 5), (device.LifetimeSeconds, device.IntervalSeconds));
        // Client IDs are exact: another casing is another client.
        Assert.False(device.Clients.ContainsKey("Service-Screen"));
        configuration.Authority.DeviceVerificationUri = " https://phone.invalid/device ";
        configuration.Authority.DeviceCodeLifetimeSeconds = 900;
        configuration.Authority.DevicePollingIntervalSeconds = 10;
        device = IdentityAuthorityRegistration.Create(configuration).Device!;
        Assert.Equal(("https://phone.invalid/device", 900, 10), (device.VerificationUri, device.LifetimeSeconds, device.IntervalSeconds));
    }

    [Theory, MemberData(nameof(Invalid))]
    public void A_misconfigured_authority_is_refused_at_registration_naming_the_setting(string setting, Action<ShiftIdentityConfiguration> corrupt)
    {
        var configuration = Valid();
        corrupt(configuration);
        var error = Assert.Throws<InvalidOperationException>(() => IdentityAuthorityRegistration.Create(configuration));
        Assert.Contains("ShiftIdentityConfiguration." + setting, error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Omitted_authority_refresh_key_reuses_the_exact_existing_utf8_bytes(bool base64Text)
    {
        var configuration = Valid();
        configuration.Authority.RefreshKey = null;
        configuration.RefreshToken.Key = base64Text
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            : "  existing-refresh-secret:" + new string('x', 64) + "  ";
        var options = IdentityAuthorityRegistration.Create(configuration).Options;
        Assert.Equal(Encoding.UTF8.GetBytes(configuration.RefreshToken.Key), options.RefreshKey);
        Assert.Equal(Convert.FromBase64String(OperationKey), options.OperationKey);
    }

    [Fact]
    public void An_explicit_refresh_key_may_match_the_existing_issuer()
    {
        var configuration = Valid();
        var shared = new RefreshTokenSettingsModel
        {
            Issuer = configuration.RefreshToken.Issuer, Audience = "shared-key-refresh",
            Key = "shared-refresh-secret:" + new string('s', 64), ExpireSeconds = 3600
        };
        configuration.RefreshToken = shared;
        configuration.Authority.RefreshKey = Convert.ToBase64String(Encoding.UTF8.GetBytes(shared.Key));
        Assert.Equal(Encoding.UTF8.GetBytes(shared.Key), IdentityAuthorityRegistration.Create(configuration).Options.RefreshKey);
    }

    [Fact]
    public void The_dashboard_registration_registers_nothing_of_the_authority_while_it_is_off()
    {
        var services = Dashboard(Valid(enabled: false));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IdentityAuthorityRegistration));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IdentityAdmissionServices));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IIdentitySecurityStore));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IUserAccountAuthority));
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(IHostedService) &&
            x.ImplementationType is var job && (job == typeof(IdentityAuthorityStartup) || job == typeof(LegacyTotpMigration) || job == typeof(AdmissionMaintenance)));
    }

    [Fact]
    public void The_dashboard_registration_registers_the_authority_and_its_startup_order_when_it_is_on()
    {
        var services = Dashboard(Valid());
        Assert.Single(services, x => x.ServiceType == typeof(IdentityAuthorityRegistration));
        Assert.Single(services, x => x.ServiceType == typeof(IdentityAdmissionServices) && x.Lifetime == ServiceLifetime.Scoped);
        Assert.Single(services, x => x.ServiceType == typeof(IIdentitySecurityStore));
        Assert.Single(services, x => x.ServiceType == typeof(IngressMemory) && x.Lifetime == ServiceLifetime.Singleton);
        Assert.Single(services, x => x.ServiceType == typeof(IUserAccountAuthority));
        Type[] authorityJobs = [typeof(IdentityAuthorityStartup), typeof(LegacyTotpMigration), typeof(AdmissionMaintenance)];
        var hosted = services.Where(x => x.ServiceType == typeof(IHostedService) && authorityJobs.Contains(x.ImplementationType))
            .Select(x => x.ImplementationType).ToArray();
        // Hosted services start in registration order: the policy and client rows are readied before the visitor admits the first user.
        Assert.Equal(authorityJobs, hosted);
        // Registering twice (a host that also calls AddShiftIdentityAuthority itself) adds nothing.
        services.AddShiftIdentityAuthority(Valid());
        Assert.Single(services, x => x.ServiceType == typeof(IdentityAuthorityRegistration));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_v2_routes_are_mapped_only_while_the_authority_is_on(bool enabled)
    {
        var configuration = Valid(enabled);
        using var server = new TestServer(new WebHostBuilder().UseEnvironment("Testing").ConfigureServices(services =>
        {
            services.AddRouting();
            services.AddSingleton<IHashIdService>(new HashIdService(Options.Create(new ShiftEntityOptions())));
            services.AddDbContext<IdentityTestDbContext>(o => o.UseSqlServer("Server=(none);Connect Timeout=1"));
            services.AddScoped<ShiftSoftware.ShiftIdentity.Data.ShiftIdentityDbContext>(sp => sp.GetRequiredService<IdentityTestDbContext>());
            if (enabled) services.AddShiftIdentityAuthority(configuration);
            // Startup readiness needs a database; this checks the mapping alone.
            services.RemoveAll<IHostedService>();
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapShiftIdentityAuthority());
        }));
        using var response = await server.CreateClient().GetAsync("/api/identity/v2/mfa");
        // Without a bearer the route answers with a refusal, not with 404; and it does that before touching the store.
        Assert.Equal(enabled ? HttpStatusCode.BadRequest : HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_host_sink_overrides_the_adapter_before_or_after_authority_registration(bool before)
    {
        var services = new ServiceCollection();
        var inbox = new LocalSecurityInbox();
        if (before) services.AddSingleton<ISecurityEmailSink>(inbox);
        services.AddShiftIdentityAuthority(Valid());
        if (!before) services.AddSingleton<ISecurityEmailSink>(inbox);
        using var provider = services.BuildServiceProvider();
        Assert.Same(inbox, provider.GetRequiredService<ISecurityEmailSink>());
        // A custom sink does not need any legacy provider or a front-end URL.
        IdentityAuthorityStartup.CheckAdapters(provider);
        Assert.Null(IdentityAuthorityStartup.CheckEmail(provider));
    }

    [Fact]
    public async Task A_sender_that_cannot_be_built_fails_its_send_and_nothing_else()
    {
        // Sign-in, refresh and every other flow resolve the admission services; they must not build the host's
        // senders, so a missing email connection or setting stays the failure of the send that needs it.
        var configuration = Valid();
        configuration.FrontEndUrl = "https://identity.invalid/app/";
        var services = new ServiceCollection();
        services.AddSingleton<IHashIdService>(new HashIdService(Options.Create(new ShiftEntityOptions())));
        services.AddDbContext<IdentityTestDbContext>(o => o.UseSqlServer("Server=(none);Connect Timeout=1"));
        services.AddScoped<ShiftSoftware.ShiftIdentity.Data.ShiftIdentityDbContext>(sp => sp.GetRequiredService<IdentityTestDbContext>());
        services.AddShiftIdentityAuthority(configuration);
        services.AddScoped<ISecurityEmailSender>(_ => throw new InvalidOperationException("Synthetic: the queue connection is not configured."));
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var admission = scope.ServiceProvider.GetRequiredService<IdentityAdmissionServices>();
        Assert.NotNull(admission.EmailSink);
        IdentityAuthorityStartup.CheckAdapters(scope.ServiceProvider);
        Assert.Contains("Synthetic: the queue connection is not configured.", IdentityAuthorityStartup.CheckEmail(scope.ServiceProvider));
        var message = new SecurityEmail(Guid.NewGuid(), "saved@example.invalid", "Security message", "grant",
            ShiftSoftware.ShiftIdentity.Core.Authentication.AuthenticationOperationPurpose.PasswordResetEmail, DateTimeOffset.UtcNow.AddMinutes(30));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            admission.EmailSink!.DeliverAsync(message, TestContext.Current.CancellationToken));
        Assert.Equal("Synthetic: the queue connection is not configured.", error.Message);
    }

    private static ServiceCollection Dashboard(ShiftIdentityConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHashIdService>(new HashIdService(Options.Create(new ShiftEntityOptions())));
        services.AddControllers().AddShiftIdentity(configuration.Token.Issuer, PublicKey).AddShiftIdentityDashboard<IdentityTestDbContext>(configuration);
        return services;
    }
}
