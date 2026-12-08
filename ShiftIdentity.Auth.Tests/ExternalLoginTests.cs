using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class ExternalLoginTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync(Ct);
        db.AddRange(new Account { ID = 1 }, new Account { ID = 2 });
        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private LinkDb NewDb() => new(new DbContextOptionsBuilder<LinkDb>().UseSqlite(connection).Options);

    private static AuthProviderLink Link(long account, string tenant, string subject, DateTimeOffset createdAt, AuthProvider provider = AuthProvider.Microsoft) => new()
    {
        ID = Guid.NewGuid(),
        AccountID = account,
        Provider = provider,
        TenantID = tenant,
        ObjectID = subject,
        EmailLookupKey = "PERSON@EXAMPLE.COM",
        Email = "person@example.com",
        CreatedAt = createdAt,
        LastUsedAt = createdAt,
    };

    [Fact]
    public async Task A_link_is_read_for_change_by_all_three_of_its_identifiers_inside_a_transaction()
    {
        await using (var seed = NewDb())
        {
            seed.AddRange(
                Link(1, "tenant", "object", Now),
                Link(2, "tenant", "other-object", Now),
                Link(2, "other-tenant", "object", Now),
                Link(2, "tenant", "object", Now, AuthProvider.Google));

            await seed.SaveChangesAsync(Ct);
        }

        await using var db = NewDb();
        await Assert.ThrowsAsync<InvalidOperationException>(() => AuthProviderLinks.ReadForUpdateAsync(db, AuthProvider.Microsoft, "tenant", "object", Ct));

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, Ct);
        var link = await AuthProviderLinks.ReadForUpdateAsync(db, AuthProvider.Microsoft, "tenant", "object", Ct);
        Assert.Equal(1, link!.AccountID);
        Assert.Equal(EntityState.Unchanged, db.Entry(link).State);
        Assert.Null(await AuthProviderLinks.ReadForUpdateAsync(db, AuthProvider.Microsoft, "tenant", "nobody", Ct));
    }

    [Fact]
    public async Task One_provider_identity_reaches_one_account()
    {
        await using var db = NewDb();
        db.AddRange(Link(1, "tenant", "object", Now), Link(2, "tenant", "object", Now));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task An_accounts_links_are_listed_oldest_first_and_untracked()
    {
        await using (var seed = NewDb())
        {
            seed.AddRange(
                Link(1, "t", "newer", Now.AddHours(1)),
                Link(1, "t", "older", Now),
                Link(2, "t", "someone-else", Now.AddHours(-1)));

            await seed.SaveChangesAsync(Ct);
        }

        await using var db = NewDb();
        var links = await AuthProviderLinks.ListAsync(db, 1, Ct);
        Assert.Equal(["older", "newer"], links.Select(x => x.ObjectID));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public void A_link_holds_for_its_account_while_the_account_keeps_the_email_it_matched()
    {
        var link = Link(1, "t", "o", Now);
        Assert.True(link.HoldsFor(1, "PERSON@EXAMPLE.COM"));
        Assert.False(link.HoldsFor(2, "PERSON@EXAMPLE.COM"));
        Assert.False(link.HoldsFor(1, "OTHER@EXAMPLE.COM"));
        Assert.False(link.HoldsFor(1, null));
    }

    [Fact]
    public void On_SQL_Server_ShiftIdentitys_options_give_the_table_it_has_always_had()
    {
        using var db = new SqlServerLinkDb(new()
        {
            Name = "UserProviderLinks",
            Schema = "ShiftIdentity",
            AccountColumn = "UserID",
            CheckConstraint = "CK_UserProviderLink",
        });

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [ShiftIdentity].[UserProviderLinks]", script);
        Assert.Contains("[UserID] bigint NOT NULL", script);
        Assert.Contains("[Provider] int NOT NULL", script);
        Assert.Contains("[TenantID] nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL", script);
        Assert.Contains("[ObjectID] nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL", script);
        Assert.Contains("[EmailLookupKey] nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL", script);
        Assert.Contains("[Email] nvarchar(255) NOT NULL", script);
        Assert.Contains("[CreatedAt] datetimeoffset NOT NULL", script);
        Assert.Contains("CONSTRAINT [PK_UserProviderLinks] PRIMARY KEY ([ID])", script);
        Assert.Contains("CONSTRAINT [CK_UserProviderLink] CHECK ([Provider] IN (1, 2) AND DATALENGTH([TenantID]) > 0 AND DATALENGTH([ObjectID]) > 0 AND DATALENGTH([EmailLookupKey]) > 0)", script);
        Assert.Contains("CONSTRAINT [FK_UserProviderLinks_Users_UserID] FOREIGN KEY ([UserID]) REFERENCES [ShiftIdentity].[Users] ([ID])", script);
        Assert.Contains("CREATE UNIQUE INDEX [IX_UserProviderLinks_Provider_TenantID_ObjectID] ON [ShiftIdentity].[UserProviderLinks] ([Provider], [TenantID], [ObjectID])", script);
        Assert.Contains("CREATE INDEX [IX_UserProviderLinks_UserID] ON [ShiftIdentity].[UserProviderLinks] ([UserID])", script);
    }

    [Fact]
    public void A_link_not_tied_to_an_email_holds_for_its_account_alone()
    {
        var link = Link(1, GoogleLogin.Issuer, "subject", Now, AuthProvider.Google);

        link.EmailLookupKey = null;
        link.Email = null;

        Assert.True(link.HoldsFor(1));
        Assert.False(link.HoldsFor(2));
        Assert.False(link.HoldsFor(1, ""));
        Assert.False(link.HoldsFor(1, null));
    }

    [Fact]
    public void A_host_without_the_email_rule_gets_a_check_that_allows_links_without_an_email()
    {
        using var db = new SqlServerLinkDb(new()
        {
            Name = "CustomerProviderLinks",
            CheckConstraint = "CK_CustomerProviderLink",
            RequireEmail = false,
        });

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("[EmailLookupKey] nvarchar(255) COLLATE Latin1_General_100_BIN2 NULL", script);
        Assert.Contains("[Email] nvarchar(255) NULL", script);
        Assert.Contains("CONSTRAINT [CK_CustomerProviderLink] CHECK ([Provider] IN (1, 2) AND DATALENGTH([TenantID]) > 0 AND DATALENGTH([ObjectID]) > 0 AND ([EmailLookupKey] IS NULL OR DATALENGTH([EmailLookupKey]) > 0))", script);
    }

    [Fact]
    public void A_host_that_names_nothing_gets_the_packages_own_names()
    {
        using var db = new SqlServerLinkDb(null);
        var script = db.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE [AuthProviderLinks]", script);
        Assert.Contains("[AccountID] bigint NOT NULL", script);
        Assert.Contains("CONSTRAINT [CK_AuthProviderLink] CHECK", script);
    }

    [Fact]
    public void The_PKCE_challenge_is_the_SHA_256_of_the_verifier_and_every_sign_in_gets_new_secrets()
    {
        var first = ProviderAuthorization.Create();
        var second = ProviderAuthorization.Create();

        Assert.Equal(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(first.Verifier))), first.Challenge);
        Assert.Equal(43, first.Verifier.Length);
        Assert.Equal(43, first.Nonce.Length);
        Assert.NotEqual(first.Verifier, second.Verifier);
        Assert.NotEqual(first.Nonce, second.Nonce);
        Assert.NotEqual(first.Verifier, first.Nonce);
    }

    [Fact]
    public void The_client_ID_is_trimmed_and_the_secret_kept_as_given()
    {
        var client = new ProviderClient("  client-id ", " secret ");
        Assert.Equal(("client-id", " secret "), (client.ClientId, client.ClientSecret));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_client_ID_is_refused(string blank)
    {
        Assert.Throws<ArgumentException>(() => new ProviderClient(blank, "secret"));
        Assert.Throws<ArgumentNullException>(() => new ProviderClient(null!, "secret"));
    }

    [Fact]
    public void Trusted_tenants_are_validated_and_the_host_names_the_setting()
    {
        var tenant = Guid.NewGuid().ToString("D");
        Exception Invalid(string requirement) => new InvalidOperationException("Tenants " + requirement);

        Assert.Same(TrustedMicrosoftTenants.None, TrustedMicrosoftTenants.Create(null, Invalid));
        Assert.Same(TrustedMicrosoftTenants.None, TrustedMicrosoftTenants.Create([], Invalid));

        var trusted = new TrustedMicrosoftTenantOptions
        {
            TenantId = tenant.ToUpperInvariant(),
            Domains = ["@Contoso.Example"],
            SkipMfa = true,
        };

        var tenants = TrustedMicrosoftTenants.Create([trusted], Invalid);

        Assert.Equal(new TrustedMicrosoftTenant(tenant, tenants.Find(tenant)!.Domains, true), tenants.ForEmail("person@contoso.example"));
        Assert.Equal(["contoso.example"], tenants.Domains);
        Assert.Null(tenants.ForEmail("person@sub.contoso.example"));

        var consumer = new TrustedMicrosoftTenantOptions
        {
            TenantId = MicrosoftLogin.ConsumerTenant,
            Domains = ["contoso.example"],
        };

        var personal = Assert.Throws<InvalidOperationException>(() => TrustedMicrosoftTenants.Create([consumer], Invalid));
        Assert.StartsWith("Tenants cannot trust the personal Microsoft account tenant", personal.Message);

        var noDomain = Assert.Throws<InvalidOperationException>(() => TrustedMicrosoftTenants.Create(
            [new TrustedMicrosoftTenantOptions { TenantId = tenant }], Invalid));
        Assert.Contains("at least one", noDomain.Message);
    }

    public sealed class Account : IAuthAccount
    {
        public long ID { get; set; }
        public bool CanSignIn => true;
    }

    private sealed class LinkDb(DbContextOptions<LinkDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().Property(x => x.ID).ValueGeneratedNever();
            modelBuilder.ConfigureAuthProviderLinks<Account>(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthProviderLinks<Account>(new() { ForSqlServer = false }); // a second call changes nothing
        }
    }

    private sealed class SqlServerLinkDb(AuthProviderLinkTable? table) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused")
                // Two shapes of one context type in one test run: the model is cached per table name.
                .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, PerTableModelCacheKey>();

        internal string TableName => table?.Name ?? "default";

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>(e =>
            {
                e.ToTable("Users", table?.Schema);
                e.Ignore(x => x.CanSignIn);
            });


            modelBuilder.ConfigureAuthProviderLinks<Account>(table);
        }
    }

    private sealed class PerTableModelCacheKey : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((SqlServerLinkDb)context).TableName, designTime);
    }
}
