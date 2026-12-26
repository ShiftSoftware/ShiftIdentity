using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// What the registration sets up with nothing written by the host: the tables and the account's columns, in the one
/// context it was made for, on SQL Server and SQLite; and what stops the host at startup instead of at the first request.
/// </summary>
public sealed class HostSetupTests
{
    private static readonly Type[] Tables =
    [
        typeof(CustomerSession),
        typeof(AuthIdentifier),
        typeof(AuthSecurityState),
        typeof(AuthChallenge),
        typeof(AuthThrottleBucket),
    ];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_tables_and_the_account_columns_are_in_the_context_model(bool sqlServer)
    {
        using var provider = Services(sqlServer);
        using var scope = provider.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<TestDb>();
        var account = db.Model.FindEntityType(typeof(Customer))!;

        Assert.All(Tables, x => Assert.NotNull(db.Model.FindEntityType(x)));

        Assert.Equal(
            (32, 64, 128),
            (account.FindProperty("Phone")!.GetMaxLength(), account.FindProperty("PasswordHash")!.GetMaxLength(), account.FindProperty("Salt")!.GetMaxLength()));

        // The host set this one itself, after the base method.
        Assert.Equal(100, account.FindProperty("Email")!.GetMaxLength());
        Assert.Null(account.FindProperty("CanSignIn"));

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("AuthSecurityStates", script);
        Assert.Equal(sqlServer, script.Contains("rowversion"));
        Assert.Equal(sqlServer, script.Contains("CK_AuthSecurityStates_State"));
    }

    [Fact]
    public void Another_context_of_the_host_gets_none_of_it()
    {
        using var provider = Services(sqlServer: false);
        using var scope = provider.CreateScope();

        var other = scope.ServiceProvider.GetRequiredService<OtherDb>();

        Assert.All(Tables, x => Assert.Null(other.Model.FindEntityType(x)));
        Assert.Null(other.Model.FindEntityType(typeof(Customer))!.FindProperty("Phone")!.GetMaxLength());
    }

    [Fact]
    public void The_tables_take_the_host_names_and_schema()
    {
        using var provider = Services(sqlServer: true, o =>
        {
            o.Tables.Schema = "auth";
            o.Tables.Sessions = "Devices";
            o.Tables.SecurityStates = "States";
        });

        using var scope = provider.CreateScope();

        var model = scope.ServiceProvider.GetRequiredService<TestDb>().Model;

        Assert.Equal("auth.Devices", model.FindEntityType(typeof(CustomerSession))!.GetSchemaQualifiedTableName());
        Assert.Equal("auth.States", model.FindEntityType(typeof(AuthSecurityState))!.GetSchemaQualifiedTableName());
        Assert.Equal("auth.AuthIdentifiers", model.FindEntityType(typeof(AuthIdentifier))!.GetSchemaQualifiedTableName());
        Assert.Null(model.FindEntityType(typeof(Customer))!.GetSchema());
    }

    [Fact]
    public async Task A_context_without_the_tables_stops_the_mapping_and_names_the_calls()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<PlainDb, Customer, CustomerSession>());

        Assert.Contains("ConfigureAuthSessions", error.Message);
        Assert.Contains("ConfigureAuthSecurityStates", error.Message);
    }

    [Fact]
    public async Task A_plain_context_that_makes_the_calls_itself_works()
    {
        await using var host = await TestHost.StartAsync<ConfiguredPlainDb, Customer, CustomerSession>();

        var (status, _) = await host.Client.PostJsonAsync(
            "api/auth/register",
            new { Phone = "+964 750 123 4567", Password = "a long walk by the river" });

        Assert.Equal(200, status);
    }

    [Fact]
    public async Task An_account_without_the_password_interface_stops_the_mapping_unless_the_password_is_off()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<VisitorDb, Visitor, VisitorSession>());

        Assert.Contains("Sign-in with a password is on, but Visitor does not implement IPasswordAuthAccount", error.Message);

        await using var host = await TestHost.StartAsync<VisitorDb, Visitor, VisitorSession>(options: o => o.Password.Enabled = false);

        Assert.Equal(400, (await host.Client.GetJsonAsync("api/auth/me")).Status);
    }

    [Theory]
    [InlineData("issuer", "issuer")]
    [InlineData("refresh", "refresh token key")]
    [InlineData("signing", "signing key")]
    [InlineData("throttle", "throttle secret")]
    [InlineData("transactions", "HostTransactions")]
    public async Task A_missing_or_wrong_setting_stops_the_mapping_not_the_registration(string missing, string message)
    {
        // The registration itself runs: design-time tools run it with settings files that leave the keys out.
        new ServiceCollection().AddShiftAuthEndpoints<TestDb, Customer, CustomerSession>();

        var error = await Assert.ThrowsAnyAsync<Exception>(() => TestHost.StartAsync(options: o =>
        {
            switch (missing)
            {
                case "issuer":
                    o.Sessions.Issuer = "";
                    break;

                case "refresh":
                    o.Sessions.RefreshTokenKey = null;
                    break;

                case "signing":
                    o.SigningKeys.PrivateKeyBase64 = "";
                    break;

                case "transactions":
                    o.Sessions.HostTransactions = true;
                    break;

                default:
                    o.Throttle.Secret = [1, 2, 3];
                    break;
            }
        }));

        Assert.Contains(message, error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_table_of_linked_accounts_is_there_while_a_provider_is_on(bool on)
    {
        // Without a ClientId: a design-time tool has none, and makes the same model.
        using var provider = Services(sqlServer: true, o =>
        {
            o.Providers.Microsoft.Enabled = on;
            o.Tables.Schema = "auth";
            o.Tables.ProviderLinks = "Links";
        });

        using var scope = provider.CreateScope();

        var links = scope.ServiceProvider.GetRequiredService<TestDb>().Model.FindEntityType(typeof(AuthProviderLink));

        Assert.Equal(on ? "auth.Links" : null, links?.GetSchemaQualifiedTableName());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_table_of_the_device_sign_ins_is_there_only_while_they_are_on(bool on)
    {
        using var services = Services(sqlServer: true, o =>
        {
            o.DeviceSignIn.Enabled = on;
            o.Tables.Schema = "auth";
            o.Tables.DeviceSignIns = "Screens";
        });

        using var scope = services.CreateScope();

        var table = scope.ServiceProvider.GetRequiredService<TestDb>().Model.FindEntityType(typeof(AuthDeviceSignIn));

        Assert.Equal(on ? "auth.Screens" : null, table?.GetSchemaQualifiedTableName());
    }

    [Fact]
    public async Task Codes_providers_and_device_sign_ins_need_their_tables()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<ConfiguredPlainDb, Customer, CustomerSession>(options: o =>
            {
                Flow.WithCodes(o);

                o.Providers.Google.Enabled = true;
                o.DeviceSignIn.Enabled = true;
            }));

        Assert.Contains("ConfigureAuthChallenges", error.Message);
        Assert.Contains("ConfigureAuthProviderLinks", error.Message);
        Assert.Contains("ConfigureAuthDeviceSignIns", error.Message);
    }

    [Fact]
    public async Task Codes_need_an_account_with_the_column()
    {
        var email = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<VisitorDb, Visitor, VisitorSession>(options: o =>
            {
                o.Password.Enabled = false;
                o.Codes.UseEmail<TestSender>();
            }));

        var phone = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestHost.StartAsync<VisitorDb, Subscriber, SubscriberSession>(options: o =>
            {
                o.Password.Enabled = false;
                o.Codes.UsePhone<TestSender>();
            }));

        Assert.Contains("Codes by email are on, but Visitor does not implement IEmailAuthAccount", email.Message);
        Assert.Contains("Codes by phone are on, but Subscriber does not implement IPhoneAuthAccount", phone.Message);
    }

    [Theory]
    [InlineData("google", "Sign-in with Google is on but has no ClientId")]
    [InlineData("microsoft", "Sign-in with Microsoft is on but has no ClientId")]
    [InlineData("step", "StepLifetime")]
    public async Task A_wrong_setting_of_a_provider_or_a_step_stops_the_mapping(string wrong, string message)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => TestHost.StartAsync(options: o =>
        {
            switch (wrong)
            {
                case "google":
                    o.Providers.Google.Enabled = true;
                    break;

                case "microsoft":
                    o.Providers.Microsoft.Enabled = true;
                    break;

                default:
                    o.Password.StepLifetime = TimeSpan.Zero;
                    break;
            }
        }));

        Assert.Contains(message, error.Message);
    }

    private static ServiceProvider Services(bool sqlServer, Action<ShiftAuthOptions<Customer>>? options = null)
    {
        var services = new ServiceCollection();

        void Use(DbContextOptionsBuilder x)
        {
            // Never opened: only the model is read.
            if (sqlServer)
                x.UseSqlServer("Server=none;Database=none");
            else
                x.UseSqlite("Data Source=:memory:");

            x.EnableServiceProviderCaching(false);
        }

        services.AddDbContext<TestDb>(Use);
        services.AddDbContext<OtherDb>(Use);
        services.AddShiftAuthEndpoints<TestDb, Customer, CustomerSession>(options);

        return services.BuildServiceProvider();
    }

    /// <summary>An account with an email and no phone.</summary>
    public sealed class Subscriber : ShiftEntity<Subscriber>, IEmailAuthAccount
    {
        public string? Email { get; set; }

        public bool CanSignIn => !IsDeleted;
    }

    public sealed class SubscriberSession : AuthSession<SubscriberSession>;

    /// <summary>Not a ShiftDbContext, so nothing configures the package's part.</summary>
    public sealed class PlainDb(DbContextOptions<PlainDb> options) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();
    }

    /// <summary>The same, making the calls itself.</summary>
    public sealed class ConfiguredPlainDb(DbContextOptions<ConfiguredPlainDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthAccount<Customer>();
            modelBuilder.ConfigureAuthSessions<CustomerSession, Customer>(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthIdentifiers<Customer>(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthSecurityStates<Customer>(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
        }
    }
}
