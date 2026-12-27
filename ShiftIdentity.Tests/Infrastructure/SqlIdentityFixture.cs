using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Data;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data.Seeding;
using Xunit;

namespace ShiftIdentity.Tests.Infrastructure;

public enum IdentityTestDatabase { SqlServer, SqliteInMemory, SqliteFile }

/// <summary>The fixture on a SQLite database in memory, for fast tests of a SQLite host.</summary>
public sealed class SqliteIdentityFixture : SqlIdentityFixture
{
    public SqliteIdentityFixture() => Database = IdentityTestDatabase.SqliteInMemory;
}

/// <summary>
/// One owned database per fixture. Never reads appsettings, user secrets or the configured test DB.
/// Teardown checks both the generated name and a private ownership marker.
/// </summary>
public class SqlIdentityFixture : IAsyncLifetime
{
    private readonly string name = "ShiftIdentityTests_" + Guid.NewGuid().ToString("N");
    private readonly Guid ownership = Guid.NewGuid();
    private string connectionString = "";
    private string serverConnectionString = "";
    public byte[] FactorSecret { get; } = RandomNumberGenerator.GetBytes(20);
    public string LegacyRefreshKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    public int LegacyRefreshLifetimeSeconds { get; set; } = 1800;
    public bool SeedLegacyFactorBeforeExpansion { get; init; }
    /// <summary>Maps the identity entities as temporal tables, the way the template's DbContext (UseTemporal) does.</summary>
    public bool Temporal { get; init; }
    /// <summary>The database this fixture owns: a disposable SQL Server database (the default), or SQLite in memory or in a file.</summary>
    public IdentityTestDatabase Database { get; init; } = IdentityTestDatabase.SqlServer;
    private string? sqliteFile;
    public ShiftSoftware.ShiftIdentity.Core.Models.FactorProtectionSettings FactorProtection { get; } = new()
    {
        ActiveKeyId = "fixture-key",
        Keys = new() { ["fixture-key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }
    };
    internal IdentityMaterialProtector Protection => new(FactorProtection);
    public TimeProvider Clock { get; set; } = TimeProvider.System;
    public ISecurityEmailSink? EmailSink { get; set; } = new LocalSecurityInbox();
    /// <summary>Microsoft sign-in for hosts built while it is set; <see cref="ResetAsync"/> clears it.</summary>
    internal MicrosoftSignIn? Microsoft { get; set; }
    /// <summary>Google sign-in for hosts built while it is set; <see cref="ResetAsync"/> clears it.</summary>
    internal GoogleSignIn? Google { get; set; }
    /// <summary>Device sign-in for request hosts built while it is set; <see cref="ResetAsync"/> clears it.</summary>
    internal DeviceGrantOptions? Device { get; set; }
    /// <summary>Trusted Microsoft tenants for hosts built while they are set; <see cref="ResetAsync"/> clears them.</summary>
    internal TrustedMicrosoftTenants TrustedTenants { get; set; } = TrustedMicrosoftTenants.None;
    /// <summary>
    /// The test budgets. Every ordinary public request sleeps until the sum of the three has elapsed (the response
    /// floor), so the sender wait stays short: the local inbox answers synchronously, and the padding is dropped.
    /// The result-persistence budget is the production default, because the audit or cancellation it bounds is written
    /// by a SQL transaction whose duration a loaded two-core agent decides, not the test; 100 ms was exceeded there.
    /// </summary>
    internal static SecurityDeliveryLimits TestDeliveryLimits => new(HandoffTimeoutMilliseconds: 100, ResultPersistenceTimeoutMilliseconds: 2000, PublicPaddingMilliseconds: 0);
    /// <summary>
    /// The shortest response floor, for a test that issues many public requests and reads only the inbox, the
    /// delivery counters or the response body. Such a test never observes the handoff result being persisted, so
    /// that budget may expire without changing what it asserts.
    /// </summary>
    internal static SecurityDeliveryLimits FastPublicResponses => new(HandoffTimeoutMilliseconds: 100, ResultPersistenceTimeoutMilliseconds: 100, PublicPaddingMilliseconds: 0);
    internal SecurityDeliveryLimits DeliveryLimits { get; set; } = TestDeliveryLimits;
    public void UseRuntimeDeliveryLimits() => DeliveryLimits = new();
    /// <summary>The passwords one address may try, for hosts built while it is set; zero is no limit. <see cref="ResetAsync"/> sets the default.</summary>
    internal int SignInsPerAddress { get; set; } = SignInLimit.DefaultPerAddress;
    /// <summary>
    /// How long the count in memory lasts, on the computer's own clock, for hosts built while it is set; <see cref="ResetAsync"/>
    /// sets the default. The window in the database is always the real one, on <see cref="Clock"/>.
    /// </summary>
    internal TimeSpan SignInMemoryWindow { get; set; } = SignInLimit.DefaultMemoryWindow;
    internal void UseFastPublicResponses() => DeliveryLimits = FastPublicResponses;
    public Func<DbContextOptions, ShiftIdentityDbContext>? ContextFactory { get; set; }
    internal IdentityAdmissionOptions Options { get; private set; } = null!;
    /// <summary>
    /// The password of every synthetic account. It is short on purpose, because people type it when they review by hand
    /// (the DevHost, the sample's identity development app). Signing in has no length rule; only a new password must
    /// pass the policy.
    /// </summary>
    public string Password { get; } = "1";
    /// <summary>
    /// A password that passes the new-password policy. A test that offers the current password as the new one, to see
    /// the "same as current" refusal, gives the account this password first with <see cref="SetPasswordAsync"/>: the
    /// policy would refuse <see cref="Password"/> as too short before comparing it with the current one.
    /// </summary>
    public const string PolicyValidPassword = "A current synthetic phrase 41!";
    public long UserID { get; private set; }
    public string Username { get; } = "synthetic-" + Guid.NewGuid().ToString("N");

    public async ValueTask InitializeAsync()
    {
        if (Database != IdentityTestDatabase.SqlServer) { await InitializeSqliteAsync(); return; }
        var configured = Environment.GetEnvironmentVariable("SHIFT_IDENTITY_TEST_SQL");
        var builder = new SqlConnectionStringBuilder(configured ??
            @"Server=.\SQLEXPRESS;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5");
        // A test override supplies local/container connection details, never a remote application DB.
        if (!Regex.IsMatch(builder.DataSource, @"^(?:\.\\SQLEXPRESS|localhost(?:,\d+)?|127\.0\.0\.1(?:,\d+)?)$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Identity SQL tests require a local disposable SQL Server.");
        if (!string.IsNullOrEmpty(builder.InitialCatalog) && builder.InitialCatalog != "master")
            throw new InvalidOperationException("Do not supply an existing database to identity SQL tests.");
        builder.InitialCatalog = "master";
        serverConnectionString = builder.ConnectionString;
        await using (var server = new SqlConnection(serverConnectionString))
        {
            await server.OpenAsync();
            await using var create = server.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{name}]";
            await create.ExecuteNonQueryAsync();
        }
        builder.InitialCatalog = name;
        connectionString = builder.ConnectionString;
        await using (var owned = new SqlConnection(connectionString))
        {
            await owned.OpenAsync();
            await using var mark = owned.CreateCommand();
            mark.CommandText = "CREATE TABLE [dbo].[IdentityTestOwnership] ([Marker] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO [dbo].[IdentityTestOwnership] VALUES (@marker)";
            mark.Parameters.AddWithValue("@marker", ownership);
            await mark.ExecuteNonQueryAsync();
        }
        CreateOptions();
        await using LegacyIdentityTestDbContext legacy = Temporal ? new TemporalLegacyIdentityTestDbContext(BuildOptions()) : new LegacyIdentityTestDbContext(BuildOptions());
        await legacy.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        var user = await SeedRowsAsync(legacy);
        // Exercise an actual relational migration from the existing identity model to the staged model.
        await using var current = CreateContext();
        var oldModel = legacy.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var newModel = current.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var operations = current.GetService<IMigrationsModelDiffer>().GetDifferences(oldModel, newModel);
        var commands = current.GetService<IMigrationsSqlGenerator>().Generate(operations, current.GetService<IDesignTimeModel>().Model);
        foreach (var command in commands)
            await current.Database.ExecuteSqlRawAsync(command.CommandText);
        await current.Database.ExecuteSqlRawAsync(
            "INSERT INTO [ShiftIdentity].[UserSecurityStates] ([UserID],[SecurityVersion],[FactorGeneration],[LocalMfaRecoveryRequired],[FailedProofs]) SELECT [ID],1,1,0,0 FROM [ShiftIdentity].[Users]");
        current.Set<AuthenticationPolicyState>().Add(new());
        RecoveryContact.InitializeLookup(user, await current.Set<UserSecurityState>().SingleAsync(x => x.UserID == UserID));
        await current.SaveChangesAsync();
    }

    /// <summary>
    /// A SQLite database, in memory or in a file, created from the current model the way a SQLite host creates it
    /// (<c>EnsureCreated</c>), and given the same rows as the SQL Server database through the SQLite seed, the way a
    /// SQLite host seeds it. The in-memory one is a named shared database, which ShiftEntity keeps alive for the
    /// process; the file is deleted when the fixture is disposed.
    /// </summary>
    private async Task InitializeSqliteAsync()
    {
        if (Temporal) throw new InvalidOperationException("SQLite has no temporal tables.");
        if (SeedLegacyFactorBeforeExpansion) throw new InvalidOperationException("A legacy factor is a SQL Server migration case; the SQLite seed does not write one.");
        if (Database == IdentityTestDatabase.SqliteFile)
        {
            sqliteFile = Path.Combine(Path.GetTempPath(), name + ".db");
            connectionString = new SqliteConnectionStringBuilder { DataSource = sqliteFile }.ConnectionString;
        }
        else
            connectionString = $"Data Source={name};Mode=Memory;Cache=Shared";
        CreateOptions();
        await using var db = CreateContext();
        await db.Database.EnsureCreatedAsync();
        await new IdentitySeeder(db, [typeof(ShiftIdentityActions)]).SeedAsync(new IdentitySeedData
        {
            Countries = [new() { Key = "country", Name = "Synthetic Country", CallingCode = "+1" }],
            Regions = [new() { Key = "region", Name = "Synthetic Region", Country = "country" }],
            Cities = [new() { Key = "city", Name = "Synthetic City", Region = "region" }],
            Companies = [new() { Key = "company", Name = "Synthetic Company" }],
            CompanyBranches = [new() { Key = "branch", Name = "Synthetic Branch", Company = "company", City = "city" }],
            Apps =
            [
                new() { AppId = "test-client", DisplayName = "Test", RedirectUri = "https://client.invalid/callback" },
                new() { AppId = "other-client", DisplayName = "Other", RedirectUri = "https://other.invalid/callback" },
            ],
            Users = [new() { Username = Username, Password = Password, FullName = "Synthetic User", CompanyBranch = "branch" }],
        });
        UserID = await db.Users.Where(x => x.Username == Username).Select(x => x.ID).SingleAsync();
        db.Set<AuthenticationPolicyState>().Add(new());
        await db.SaveChangesAsync();
    }

    private void CreateOptions()
    {
        using var rsa = RSA.Create(2048);
        Options = new("https://identity.invalid", "identity-refresh", rsa.ExportRSAPrivateKey(),
            RandomNumberGenerator.GetBytes(64), RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>The rows every fixture starts with: one branch and its geography, the synthetic user and two client apps.</summary>
    private async Task<User> SeedRowsAsync(ShiftIdentityDbContext db)
    {
        var hash = HashService.GenerateHash(Password);
        var country = new Country { Name = "Synthetic Country", CallingCode = "+1" };
        var region = new Region { Name = "Synthetic Region", Country = country };
        var city = new City { Name = "Synthetic City", Region = region };
        var company = new Company { Name = "Synthetic Company" };
        var branch = new CompanyBranch { Name = "Synthetic Branch", Company = company, Region = region, City = city };
        db.Add(branch);
        await db.SaveChangesAsync();
        var user = new User { Username = Username, FullName = "Synthetic User", IsActive = true,
            PasswordHash = hash.PasswordHash, Salt = hash.Salt, RegionID = region.ID, CountryID = country.ID,
            CompanyID = company.ID, CompanyBranchID = branch.ID,
            TotpSecret = SeedLegacyFactorBeforeExpansion ? FactorSecret : null };
        db.Users.Add(user);
        db.Apps.AddRange(new App { AppId = "test-client", DisplayName = "Test", RedirectUri = "https://client.invalid/callback" },
            new App { AppId = "other-client", DisplayName = "Other", RedirectUri = "https://other.invalid/callback" });
        await db.SaveChangesAsync();
        UserID = user.ID;
        return user;
    }

    public DbContextOptions BuildOptions(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        Database == IdentityTestDatabase.SqlServer
            ? new DbContextOptionsBuilder().UseSqlServer(connectionString).UseTemporal(Temporal).AddInterceptors(interceptors).Options
            : new DbContextOptionsBuilder().UseSqlite(connectionString).AddInterceptors(interceptors).Options;

    // Temporal fixtures use context types of their own: EF caches one model per context type.
    private ShiftIdentityDbContext DefaultContext(DbContextOptions options) =>
        Temporal ? new TemporalIdentityTestDbContext(options) : new IdentityTestDbContext(options);

    public ShiftIdentityDbContext CreateContext(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        ContextFactory?.Invoke(BuildOptions(interceptors)) ?? DefaultContext(BuildOptions(interceptors));

    public ShiftIdentityDbContext CreateContext(IServiceProvider services, params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder(BuildOptions(interceptors)).UseApplicationServiceProvider(services).Options;
        return ContextFactory?.Invoke(options) ?? DefaultContext(options);
    }

    /// <summary>Sets the fixture user's password and nothing else. <see cref="ResetAsync"/> restores <see cref="Password"/>.</summary>
    public async Task SetPasswordAsync(string password)
    {
        await using var db = CreateContext();
        var hash = HashService.GenerateHash(password);
        await db.Users.IgnoreQueryFilters().Where(x => x.ID == UserID)
            .ExecuteUpdateAsync(x => x.SetProperty(u => u.PasswordHash, hash.PasswordHash).SetProperty(u => u.Salt, hash.Salt));
    }

    /// <summary>Lets devices be signed in as the account (the fixture user by default). <see cref="ResetAsync"/> turns it off for the fixture user.</summary>
    public async Task AllowDeviceSignInAsync(bool allowed = true, long? userID = null)
    {
        await using var db = CreateContext();
        var id = userID ?? UserID;
        await db.Users.IgnoreQueryFilters().Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.AllowDeviceSignIn, allowed));
    }

    public async Task<long> CreateSyntheticUserAsync(string username, string? accessTree = null, bool mfa = false, string? email = null)
    {
        await using var db = CreateContext();
        var template = await db.Users.AsNoTracking().SingleAsync(x => x.ID == UserID);
        var hash = HashService.GenerateVersionedHash(Password);
        var user = new User
        {
            Username = username, Email = email, FullName = "Synthetic User", IsActive = true, PasswordHash = hash.PasswordHash, Salt = hash.Salt,
            CompanyID = template.CompanyID, CompanyBranchID = template.CompanyBranchID, CountryID = template.CountryID,
            RegionID = template.RegionID, AccessTree = accessTree
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var security = new UserSecurityState { UserID = user.ID };
        SetSyntheticFactor(security, mfa ? FactorSecret : null);
        RecoveryContact.InitializeLookup(user, security);
        db.Set<UserSecurityState>().Add(security);
        await db.SaveChangesAsync();
        return user.ID;
    }

    public async Task ResetAsync(bool mfa = false)
    {
        await using var db = CreateContext();
        EmailSink = new LocalSecurityInbox(Clock);
        DeliveryLimits = TestDeliveryLimits;
        SignInsPerAddress = SignInLimit.DefaultPerAddress; SignInMemoryWindow = SignInLimit.DefaultMemoryWindow;
        Microsoft = null; Google = null; Device = null; TrustedTenants = TrustedMicrosoftTenants.None;
        await db.Set<AuthProviderLink>().ExecuteDeleteAsync();
        await db.Set<AuthThrottleBucket>().ExecuteDeleteAsync();
        await db.Set<DeviceAuthorization>().ExecuteDeleteAsync();
        await db.Set<AuthenticationOperation>().ExecuteDeleteAsync();
        await db.Set<AuthenticationAuditEvent>().ExecuteDeleteAsync();
        await db.Set<UserSession>().ExecuteDeleteAsync();
        await db.Set<UsedRefreshToken>().ExecuteDeleteAsync();
        var user = await db.Users.SingleAsync(x => x.ID == UserID);
        var hash = HashService.GenerateHash(Password);
        user.PasswordHash = hash.PasswordHash; user.Salt = hash.Salt;
        user.IsActive = true; user.IsDeleted = false; user.RequireChangePassword = false; user.AllowDeviceSignIn = false;
        user.LockDownUntil = null; user.Email = null; user.EmailVerified = false;
        user.TotpSecret = null;
        var state = await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == UserID);
        state.SecurityVersion = 1; state.FactorGeneration = 1; state.LocalMfaRecoveryRequired = false;
        state.ContactRevision = 1; RecoveryContact.Invalidate(state);
        state.UsernameLookupKey = null; state.EmailLookupKey = null; RecoveryContact.InitializeLookup(user, state);
        state.LastDeliveryAt = null; state.DeliveryWindowStart = null; state.DeliveryCount = 0;
        state.TotpProtectionVersion = 0; state.MfaRecoveryOperationID = null;
        state.FailedProofs = 0; state.FailureWindowStart = null; state.LastAcceptedTotpStep = null;
        SetSyntheticFactor(state, mfa ? FactorSecret : null);
        var policy = await db.Set<AuthenticationPolicyState>().SingleAsync();
        policy.Revision = 1; policy.MfaEnabled = true; policy.MfaMandatory = false; policy.RequireVerifiedEmail = false;
        policy.TotpDigits = 6; policy.TotpPeriodSeconds = 30; policy.TotpWindowPast = 1; policy.TotpWindowFuture = 1;
        await db.SaveChangesAsync();
        Options = Options with { PolicyRevision = 1, RotateRefreshTokens = false };
    }

    /// <summary>The host's refresh token rotation, for hosts made after the call. ResetAsync turns it off again.</summary>
    public void RotateRefreshTokens(bool rotate) => Options = Options with { RotateRefreshTokens = rotate };

    // Controls for the isolated consumer preview. These never read application configuration.
    public async Task ChangeMfaPolicyAsync(bool mandatory)
    {
        await using var db = CreateContext();
        var policy = await db.Set<AuthenticationPolicyState>().SingleAsync();
        policy.MfaMandatory = mandatory;
        policy.Revision = checked(policy.Revision + 1);
        await db.SaveChangesAsync();
        Options = Options with { PolicyRevision = policy.Revision };
    }

    public async Task ChangeVerifiedEmailPolicyAsync(bool required)
    {
        await using var db = CreateContext();
        var policy = await db.Set<AuthenticationPolicyState>().SingleAsync();
        policy.RequireVerifiedEmail = required;
        policy.Revision = checked(policy.Revision + 1);
        await db.SaveChangesAsync();
        Options = Options with { PolicyRevision = policy.Revision };
    }

    public async Task<(long UserID, string? Code)> GetSyntheticFactorAsync(string username,
        DateTimeOffset? generatedAt = null, CancellationToken cancellationToken = default)
    {
        await using var db = CreateContext();
        var id = await db.Users.Where(x => x.Username == username).Select(x => x.ID).SingleAsync(cancellationToken);
        var state = await db.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == id, cancellationToken);
        if (state.ProtectedTotpSecret is null) return (id, null);
        var secret = ReadSyntheticFactor(state);
        try { return (id, new OtpNet.Totp(secret).ComputeTotp((generatedAt ?? Clock.GetUtcNow()).UtcDateTime)); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    public void SetSyntheticFactor(UserSecurityState state, byte[]? secret)
    {
        if (secret is null) { state.ProtectedTotpSecret = null; state.TotpProtectionVersion = 0; }
        else MfaMaterial.ProtectActive(Protection, state, secret);
    }

    public byte[] ReadSyntheticFactor(UserSecurityState state) => MfaMaterial.ReadActive(Protection, state);

    public async ValueTask DisposeAsync()
    {
        if (Database != IdentityTestDatabase.SqlServer)
        {
            if (sqliteFile is null) return;
            SqliteConnection.ClearPool(new SqliteConnection(connectionString));
            File.Delete(sqliteFile);
            return;
        }
        if (string.IsNullOrEmpty(connectionString)) return;
        if (!Regex.IsMatch(name, "^ShiftIdentityTests_[a-f0-9]{32}$")) throw new InvalidOperationException("Unsafe database name.");
        await using (var owned = new SqlConnection(connectionString))
        {
            await owned.OpenAsync();
            await using var check = owned.CreateCommand();
            check.CommandText = "SELECT [Marker] FROM [dbo].[IdentityTestOwnership]";
            if (await check.ExecuteScalarAsync() is not Guid marker || marker != ownership)
                throw new InvalidOperationException("Database ownership marker mismatch; refusing teardown.");
        }
        // Only this database's pooled connections must go before the drop; clearing every pool in the process would
        // cost the classes still running against their own databases a reconnect in the middle of a request.
        SqlConnection.ClearPool(new SqlConnection(connectionString));
        await using var server = new SqlConnection(serverConnectionString);
        await server.OpenAsync();
        await using var drop = server.CreateCommand();
        drop.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]";
        await drop.ExecuteNonQueryAsync();
    }
}
