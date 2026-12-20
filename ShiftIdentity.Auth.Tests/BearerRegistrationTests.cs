using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using Xunit;

namespace ShiftIdentity.Auth.Tests;

public sealed class BearerRegistrationTests
{
    private const string Issuer = "https://identity.invalid";

    [Fact]
    public async Task The_scheme_is_registered_under_its_name_and_the_host_default_stays()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication(o =>
            {
                o.DefaultScheme = "HostDefault";
                o.DefaultChallengeScheme = "HostChallenge";
            })
            .AddJwtBearer("HostDefault")
            .AddShiftAuthBearer("Accounts", o =>
            {
                o.Issuer = Issuer;
                o.PublicKeysBase64.Add(TestKeys.First.PublicBase64);
                o.PublicKeysBase64.Add(TestKeys.Second.PublicBase64);
            });
        using var provider = services.BuildServiceProvider();

        var authentication = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Equal("HostDefault", authentication.DefaultScheme);
        Assert.Equal("HostChallenge", authentication.DefaultChallengeScheme);
        Assert.Null(authentication.DefaultAuthenticateScheme);
        Assert.NotNull(await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync("Accounts"));

        var bearer = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Accounts");
        Assert.Equal(Issuer, bearer.TokenValidationParameters.ValidIssuer);
        Assert.Equal(
            [AuthSigningKeys.FromPublicKey(TestKeys.First.PublicBase64).KeyId, AuthSigningKeys.FromPublicKey(TestKeys.Second.PublicBase64).KeyId],
            bearer.TokenValidationParameters.IssuerSigningKeys.Select(k => k.KeyId));
        Assert.Equal([SecurityAlgorithms.RsaSha256], bearer.TokenValidationParameters.ValidAlgorithms);
    }

    [Fact]
    public async Task Without_a_name_the_scheme_is_Bearer_and_a_second_issuer_needs_its_own_name()
    {
        var services = new ServiceCollection().AddLogging();
        var authentication = services.AddAuthentication()
            .AddShiftAuthBearer(o => { o.Issuer = Issuer; o.PublicKeysBase64.Add(TestKeys.First.PublicBase64); });
        authentication.AddShiftAuthBearer("Accounts", o => { o.Issuer = "https://accounts.invalid"; o.PublicKeysBase64.Add(TestKeys.Second.PublicBase64); });
        using var provider = services.BuildServiceProvider();

        var schemes = provider.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.NotNull(await schemes.GetSchemeAsync(JwtBearerDefaults.AuthenticationScheme));
        Assert.NotNull(await schemes.GetSchemeAsync("Accounts"));
        Assert.Equal(Issuer, provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters.ValidIssuer);
        // Neither registration chose a default; with two schemes there is none until the host names one.
        Assert.Null(provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme);
    }

    [Fact]
    public void The_host_configures_the_rest_of_the_bearer_handler()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication().AddShiftAuthBearer("Accounts",
            o => { o.Issuer = Issuer; o.PublicKeysBase64.Add(TestKeys.First.PublicBase64); },
            bearer => bearer.SaveToken = true);
        using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get("Accounts").SaveToken);
    }

    [Fact]
    public void One_scheme_without_an_issuer_fails_the_start_check_and_the_other_keeps_its_own()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication()
            .AddShiftAuthBearer("Accounts", o => o.PublicKeysBase64.Add(TestKeys.Second.PublicBase64))
            .AddShiftAuthBearer(o => { o.Issuer = Issuer; o.PublicKeysBase64.Add(TestKeys.First.PublicBase64); });
        using var provider = services.BuildServiceProvider();

        // What the host runs when it starts.
        var refused = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Equal("Accounts", refused.OptionsName);

        var schemes = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();
        Assert.NotNull(schemes.Get("Accounts").TokenValidationParameters.IssuerValidator);

        var withIssuer = schemes.Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        Assert.Equal(Issuer, withIssuer.ValidIssuer);
        Assert.Null(withIssuer.IssuerValidator);
    }

    [Fact]
    public void A_malformed_key_stops_the_registration()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddAuthentication()
            .AddShiftAuthBearer("Accounts", o => { o.Issuer = Issuer; o.PublicKeysBase64.Add("bm90IGEga2V5"); }));
    }
}
