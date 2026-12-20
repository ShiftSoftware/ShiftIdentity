using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using Xunit;
using Keys = ShiftIdentity.Auth.Tests.TestKeys;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// A host shaped like a customer app, built only from the package: accounts that sign in with a phone code and may have
/// no email, its own table and column names, a session table that already navigates to its account and has its own
/// columns, rotation and every lifetime off, refresh tokens from before it used the package, and external logins from its
/// native apps linked without an email.
/// </summary>
public sealed class SecondHostTests : IAsyncLifetime
{
    private const string Phone = "+15550100";
    private const string SignInPurpose = "sign-in";
    private const string ServerClient = "server-client";
    private const string AndroidClient = "android-client";
    private const string Tenant = "8f0b6a1c-6f5c-4a43-9b3e-1f2a3b4c5d6e";
    private const string Person = "2c1d5b8e-3a4f-4b6c-8d9e-0a1b2c3d4e5f";

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly TestClock clock = new(Now);
    private readonly SigningKeyRing keys = new(new() { PrivateKeyBase64 = Keys.First.PrivateBase64 });
    private readonly CodeOutbox outbox = new();
    private readonly OldTokens oldTokens = new();
    private readonly RsaSecurityKey providerKey = new(RSA.Create(2048)) { KeyId = "provider-key" };

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Members.Add(new Member
        {
            ID = 7,
            PhoneNumber = Phone,
        });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private MemberDb NewDb() => new(new DbContextOptionsBuilder<MemberDb>().UseSqlite(connection).Options);

    // The host keeps its behaviour from before the package: no rotation, no lifetime but the access token's.
    private AuthSessionOptions<Member> Options() => new()
    {
        Issuer = "https://members.example.com",
        RotateRefreshTokens = false,
        RefreshTokenKey = Encoding.UTF8.GetBytes("a-test-secret-of-at-least-32-bytes!!"),
        RefreshTokenLifetime = null,
        IdleTimeout = null,
        AbsoluteLifetime = null,
        LegacyRefreshTokens = oldTokens,
    };

    private AuthSessions<MemberLogin, Member> Sessions(MemberDb db) => new(db, keys, Options())
    {
        Clock = clock,
    };

    private PhoneCodes Codes(MemberDb db) =>
        new(db, outbox, new PhoneCodeOptions { Secret = Encoding.UTF8.GetBytes("a-test-secret-of-at-least-32-bytes!!") })
        {
            Clock = clock,
        };

    private async Task<AuthSignInResult<MemberLogin>> SignInWithPhoneAsync(string device)
    {
        await using var db = NewDb();

        await Codes(db).SendAsync(new(SignInPurpose, Phone), Ct);

        var code = outbox.Codes[^1];

        Assert.True((await Codes(db).CheckAsync(SignInPurpose, Phone, code, Ct)).Accepted);

        var member = await db.Members.AsNoTracking().SingleAsync(x => x.PhoneNumber == Phone, Ct);

        return await Sessions(db).SignInAsync(member, device, Ct, login => login.Platform = "android");
    }

    private async Task<AuthRefreshResult<MemberLogin>> RefreshAsync(string token)
    {
        await using var db = NewDb();

        return await Sessions(db).RefreshAsync(token, Ct, login => login.AppVersion = "3.1");
    }

    [Fact]
    public async Task A_phone_account_signs_in_refreshes_signs_the_others_out_and_signs_out()
    {
        // A device signed in before the host used the package: its row has no hash, its token is of the old format.
        long oldDevice;

        await using (var db = NewDb())
        {
            var row = new MemberLogin
            {
                AccountID = 7,
                DeviceID = "device-old",
                Platform = "ios",
                SignedInAt = Now.AddYears(-1),
                LastSeenAt = Now.AddMonths(-2),
                RowVersion = [1],
            };

            db.Logins.Add(row);

            await db.SaveChangesAsync(Ct);

            oldDevice = row.ID;
            oldTokens.Sessions["old-format-token"] = row.ID;
        }

        var signedIn = await SignInWithPhoneAsync("device-new");

        Assert.Equal(AuthSignInStatus.SignedIn, signedIn.Status);

        // Months later, with every lifetime off, both devices still refresh, each keeping its token.
        clock.Advance(TimeSpan.FromDays(200));

        var refreshed = await RefreshAsync(signedIn.Tokens!.RefreshToken);
        var oldRefreshed = await RefreshAsync("old-format-token");

        Assert.Equal((AuthRefreshStatus.Refreshed, signedIn.Tokens.RefreshTokenID), (refreshed.Status, refreshed.Tokens!.RefreshTokenID));
        Assert.Equal((AuthRefreshStatus.Refreshed, "old-format-token"), (oldRefreshed.Status, oldRefreshed.Tokens!.RefreshToken));

        // The new device signs out every other one and gets new tokens.
        AuthSignOutOthersResult<MemberLogin> others;

        await using (var db = NewDb())
        {
            Assert.True(await Sessions(db).IsLiveAsync(7, signedIn.Session!.ID, Ct));

            others = await Sessions(db).SignOutOthersAsync(signedIn.Tokens!.RefreshToken, Ct);
        }

        Assert.Equal((AuthSignOutOthersStatus.SignedOutOthers, 1), (others.Status, others.SignedOut));

        var oldEnded = await RefreshAsync("old-format-token");

        Assert.Equal((AuthRefreshStatus.Ended, SessionRevokeReason.SignedOutOthers), (oldEnded.Status, oldEnded.Reason));
        Assert.Equal(AuthRefreshStatus.Refreshed, (await RefreshAsync(others.Tokens!.RefreshToken)).Status);

        // Signing out of this device needs only its refresh token, and ends it once.
        clock.Advance(TimeSpan.FromMinutes(1));

        await using (var db = NewDb())
        {
            var sessions = Sessions(db);

            Assert.True(await sessions.SignOutAsync(others.Tokens.RefreshToken, Ct));
            Assert.False(await sessions.SignOutAsync(others.Tokens.RefreshToken, Ct));

            var listed = await sessions.ListAsync(7, Ct, endedSince: Now);

            Assert.Equal(
                [
                    (signedIn.Session!.ID, SessionRevokeReason.SignedOut, "android", "3.1"),
                    (oldDevice, SessionRevokeReason.SignedOutOthers, "ios", "3.1"),
                ],
                listed.Select(x => (x.ID, x.RevokeReason!.Value, x.Platform, x.AppVersion)));
        }
    }

    [Fact]
    public async Task A_copy_of_the_device_restored_from_a_backup_is_signed_out_by_signing_out_the_others()
    {
        var signedIn = await SignInWithPhoneAsync("device-new");

        await using (var db = NewDb())
            await Sessions(db).SignOutOthersAsync(signedIn.Tokens!.RefreshToken, Ct);

        clock.Advance(TimeSpan.FromMinutes(10));

        var copy = await RefreshAsync(signedIn.Tokens!.RefreshToken);

        Assert.Equal((AuthRefreshStatus.Ended, SessionRevokeReason.RefreshTokenReused), (copy.Status, copy.Reason));
    }

    [Fact]
    public async Task Sign_ins_from_the_hosts_apps_with_Google_and_Microsoft_are_linked_to_an_account_without_an_email()
    {
        var google = new GoogleTokenClient(new(ServerClient, "secret") { AppClientIds = [AndroidClient] }, new HttpClient(), Metadata());
        var microsoft = new MicrosoftTokenClient(new(ServerClient, "secret") { AppClientIds = [AndroidClient] }, new HttpClient(), Metadata());

        // The phone account links the identities while signed in; it has no email, and Microsoft gives none here.
        var googleIdentity = await google.ValidateAsync(GoogleToken(email: "person@example.com"), "nonce-1", Ct);
        var microsoftIdentity = await microsoft.ValidateAsync(MicrosoftToken(), "nonce-2", Ct);

        Assert.Null(microsoftIdentity!.Email);

        await LinkAsync(AuthProvider.Google, googleIdentity!);
        await LinkAsync(AuthProvider.Microsoft, microsoftIdentity);

        // Later sign-ins find the account by the link alone, whatever email the provider sends now.
        var laterGoogle = await google.ValidateAsync(GoogleToken(email: null), "nonce-1", Ct);

        foreach (var (provider, identity) in new[] { (AuthProvider.Google, laterGoogle!), (AuthProvider.Microsoft, microsoftIdentity) })
        {
            await using var db = NewDb();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            var link = await AuthProviderLinks.ReadForUpdateAsync(db, provider, identity.Directory, identity.Subject, Ct);

            Assert.True(link!.HoldsFor(7));

            await transaction.CommitAsync(Ct);

            db.ChangeTracker.Clear();

            var member = await db.Members.AsNoTracking().SingleAsync(x => x.ID == link.AccountID, Ct);

            Assert.Equal(AuthSignInStatus.SignedIn, (await Sessions(db).SignInAsync(member, "device-" + provider, Ct)).Status);
        }

        await using (var db = NewDb())
        {
            var links = await AuthProviderLinks.ListAsync(db, 7, Ct);

            Assert.Equal(
                [
                    (AuthProvider.Google, "person@example.com"),
                    (AuthProvider.Microsoft, (string?)null),
                ],
                links.Select(x => (x.Provider, x.Email)));

            Assert.All(links, x => Assert.Null(x.EmailLookupKey));
        }
    }

    [Fact]
    public void On_SQL_Server_the_hosts_tables_keep_its_names_and_the_session_has_one_foreign_key()
    {
        using var db = new SqlServerMemberDb();

        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [Members].[MemberLogins]", script);
        Assert.Contains("[MemberID] bigint NOT NULL", script);
        Assert.Contains("[LocalDeviceID] nvarchar(200) NULL", script);
        Assert.Contains("[PreviousRefreshTokenValidUntil] datetimeoffset NULL", script);
        Assert.Equal(1, Occurrences(script, "CONSTRAINT [FK_MemberLogins_Members_MemberID]"));
        Assert.Contains("CONSTRAINT [CK_MemberProviderLink] CHECK ([Provider] IN (1, 2) AND DATALENGTH([TenantID]) > 0 AND DATALENGTH([ObjectID]) > 0 AND ([EmailLookupKey] IS NULL OR DATALENGTH([EmailLookupKey]) > 0))", script);
    }

    private async Task LinkAsync(AuthProvider provider, ProviderIdentity identity)
    {
        await using var db = NewDb();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        Assert.Null(await AuthProviderLinks.ReadForUpdateAsync(db, provider, identity.Directory, identity.Subject, Ct));

        db.Set<AuthProviderLink>().Add(new AuthProviderLink
        {
            ID = Guid.NewGuid(),
            AccountID = 7,
            Provider = provider,
            TenantID = identity.Directory,
            ObjectID = identity.Subject,
            Email = identity.Email,
            PersonalAccount = identity.PersonalAccount,
            CreatedAt = clock.Now,
            LastUsedAt = clock.Now,
        });

        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        clock.Advance(TimeSpan.FromMinutes(1));
    }

    private StaticConfigurationManager<OpenIdConnectConfiguration> Metadata()
    {
        var configuration = new OpenIdConnectConfiguration();

        configuration.SigningKeys.Add(providerKey);

        return new(configuration);
    }

    // An Android app's token for the server: the server is the audience, the app the authorized party.
    private string GoogleToken(string? email)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "google-subject",
            ["azp"] = AndroidClient,
            ["nonce"] = "nonce-1",
        };

        if (email is not null)
        {
            claims["email"] = email;
            claims["email_verified"] = true;
        }

        return ProviderToken(GoogleLogin.Issuer, ServerClient, claims);
    }

    // A native app's own token: the app is the audience.
    private string MicrosoftToken() =>
        ProviderToken($"https://login.microsoftonline.com/{Tenant}/v2.0", AndroidClient, new()
        {
            ["tid"] = Tenant,
            ["oid"] = Person,
            ["nonce"] = "nonce-2",
        });

    private string ProviderToken(string issuer, string audience, Dictionary<string, object> claims) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(providerKey, SecurityAlgorithms.RsaSha256),
        });

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;

    public sealed class Member : IPhoneAuthAccount
    {
        public long ID { get; set; }

        public string PhoneNumber { get; set; } = "";

        public bool Blocked { get; set; }

        public List<MemberLogin> Logins { get; set; } = [];

        // The host's column has another name: an explicit implementation matches it, with no migration.
        string? IPhoneAuthAccount.Phone
        {
            get => PhoneNumber;
            set => PhoneNumber = value ?? "";
        }

        public bool CanSignIn => !Blocked;
    }

    public sealed class MemberLogin : AuthSession<MemberLogin>
    {
        public Member? Member { get; set; }

        public string? Platform { get; set; }

        public string? AppVersion { get; set; }

        public string? PushToken { get; set; }
    }

    private sealed class CodeOutbox : IPhoneCodeProvider
    {
        public List<string> Codes { get; } = [];

        public bool ChecksCodes => false;

        public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken)
        {
            Codes.Add(message.Code!);

            return Task.FromResult(true);
        }
    }

    private sealed class OldTokens : ILegacyRefreshTokens
    {
        public Dictionary<string, long> Sessions { get; } = [];

        public ValueTask<long?> FindSessionAsync(string refreshToken, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Sessions.TryGetValue(refreshToken, out var id) ? id : (long?)null);
    }

    private static void Configure(ModelBuilder modelBuilder, bool forSqlServer)
    {
        modelBuilder.Entity<Member>(e =>
        {
            e.ToTable("Members", "Members");
            e.Property(x => x.ID).ValueGeneratedNever();
            e.Ignore(x => x.CanSignIn);
        });

        modelBuilder.ConfigureAuthSessions<MemberLogin, Member>(new()
        {
            Name = "MemberLogins",
            Schema = "Members",
            AccountColumn = "MemberID",
            DeviceColumn = "LocalDeviceID",
            ForSqlServer = forSqlServer,
        });

        modelBuilder.ConfigureAuthProviderLinks<Member>(new()
        {
            Name = "MemberProviderLinks",
            Schema = "Members",
            AccountColumn = "MemberID",
            CheckConstraint = "CK_MemberProviderLink",
            RequireEmail = false,
            ForSqlServer = forSqlServer,
        });

        modelBuilder.ConfigureAuthChallenges(new() { ForSqlServer = forSqlServer });
        modelBuilder.ConfigureAuthThrottle(forSqlServer: forSqlServer);
    }

    private sealed class MemberDb(DbContextOptions<MemberDb> options) : DbContext(options)
    {
        public DbSet<Member> Members => Set<Member>();

        public DbSet<MemberLogin> Logins => Set<MemberLogin>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => Configure(modelBuilder, forSqlServer: false);
    }

    private sealed class SqlServerMemberDb : DbContext
    {
        public DbSet<Member> Members => Set<Member>();

        public DbSet<MemberLogin> Logins => Set<MemberLogin>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder) => Configure(modelBuilder, forSqlServer: true);
    }
}
