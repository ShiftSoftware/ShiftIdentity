using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The package's sessions on SQL Server, in a database of their own: the lock on the account and the database row
/// version, with refreshes, sign-outs and sign-ins of one account running at the same time on separate connections.
/// </summary>
[Trait("Category", "Sql")]
public sealed class SessionSqlTests : IAsyncLifetime
{
    private const string Device = "device-1";

    private readonly string name = "ShiftIdentityAuthTests_" + Guid.NewGuid().ToString("N");
    private readonly ControlledClock clock = new(DateTimeOffset.UtcNow);
    private readonly SigningKeyRing keys = NewKeys();
    private string serverConnectionString = "";
    private string connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AuthSessionOptions<Account> Options = new()
    {
        Issuer = "https://identity.example.com",
        RefreshTokenKey = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray(),
    };

    public async ValueTask InitializeAsync()
    {
        // The same rule as the identity's SQL fixture: a local disposable server only, never an existing database.
        var configured = Environment.GetEnvironmentVariable("SHIFT_IDENTITY_TEST_SQL");
        var builder = new SqlConnectionStringBuilder(configured ??
            @"Server=.\SQLEXPRESS;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5");

        if (!Regex.IsMatch(builder.DataSource, @"^(?:\.\\SQLEXPRESS|localhost(?:,\d+)?|127\.0\.0\.1(?:,\d+)?)$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("Identity SQL tests require a local disposable SQL Server.");

        builder.InitialCatalog = "master";
        serverConnectionString = builder.ConnectionString;

        builder.InitialCatalog = name;
        connectionString = builder.ConnectionString;

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);

        db.Set<Account>().Add(new Account { ID = 1 });

        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();

        await using var server = new SqlConnection(serverConnectionString);
        await server.OpenAsync();

        await using var drop = server.CreateCommand();
        drop.CommandText = $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END";
        await drop.ExecuteNonQueryAsync();
    }

    private SessionDb NewDb() => new(new DbContextOptionsBuilder<SessionDb>().UseSqlServer(connectionString).Options);

    private AuthSessions<DeviceSession, Account> Sessions(SessionDb db) => new(db, keys, Options)
    {
        Clock = clock,
    };

    private async Task<AuthSignInResult<DeviceSession>> SignIn()
    {
        await using var db = NewDb();

        var account = await db.Set<Account>().AsNoTracking().SingleAsync(Ct);

        return await Sessions(db).SignInAsync(account, Device, Ct);
    }

    private async Task<AuthRefreshResult<DeviceSession>> Refresh(string token)
    {
        await using var db = NewDb();

        return await Sessions(db).RefreshAsync(token, Ct);
    }

    private async Task<int> SignOutEverywhere()
    {
        await using var db = NewDb();

        return await Sessions(db).RevokeAllAsync(1, SessionRevokeReason.SignedOutEverywhere, Ct);
    }

    private async Task<DeviceSession[]> Rows()
    {
        await using var db = NewDb();

        return await db.Set<DeviceSession>().AsNoTracking().ToArrayAsync(Ct);
    }

    [Fact]
    public async Task A_session_signs_in_refreshes_and_signs_out_on_SQL_Server()
    {
        var signedIn = await SignIn();
        var refreshed = await Refresh(signedIn.Tokens!.RefreshToken);

        Assert.Equal(AuthRefreshStatus.Refreshed, refreshed.Status);

        await using (var db = NewDb())
            Assert.True(await Sessions(db).SignOutAsync(refreshed.Tokens!.RefreshToken, Ct));

        var row = Assert.Single(await Rows());

        Assert.Equal(SessionRevokeReason.SignedOut, row.RevokeReason);
        Assert.Equal(8, row.RowVersion.Length);
    }

    [Fact]
    public async Task Two_refreshes_of_one_token_at_once_get_the_same_new_token_and_nothing_ends()
    {
        for (var round = 0; round < 5; round++)
        {
            var token = (await SignIn()).Tokens!.RefreshToken;

            var results = await Task.WhenAll(Task.Run(() => Refresh(token)), Task.Run(() => Refresh(token)));

            Assert.All(results, x => Assert.Equal(AuthRefreshStatus.Refreshed, x.Status));
            Assert.Equal(results[0].Tokens!.RefreshTokenID, results[1].Tokens!.RefreshTokenID);
            Assert.Equal(AuthRefreshStatus.Refreshed, (await Refresh(results[1].Tokens!.RefreshToken)).Status);
        }

        // Each round signed the device in again, which ended the round before it; the last session is live.
        Assert.Single(await Rows(), x => x.RevokedAt is null);
    }

    [Fact]
    public async Task Two_retries_of_a_lost_answer_at_once_get_the_same_token_and_a_later_one_ends_the_session()
    {
        for (var round = 0; round < 5; round++)
        {
            var token = (await SignIn()).Tokens!.RefreshToken;
            var lost = await Refresh(token);

            clock.Advance(TimeSpan.FromHours(1));

            var results = await Task.WhenAll(Task.Run(() => Refresh(token)), Task.Run(() => Refresh(token)));

            Assert.All(results, x => Assert.Equal(lost.Tokens!.RefreshTokenID, x.Tokens?.RefreshTokenID));

            clock.Advance(TimeSpan.FromSeconds(11));

            Assert.Equal(SessionRevokeReason.RefreshTokenReused, (await Refresh(token)).Reason);
        }
    }

    [Fact]
    public async Task A_refresh_racing_a_sign_out_everywhere_never_leaves_the_session_live()
    {
        for (var round = 0; round < 5; round++)
        {
            var token = (await SignIn()).Tokens!.RefreshToken;

            var refresh = Task.Run(() => Refresh(token));
            var signOut = Task.Run(SignOutEverywhere);

            await Task.WhenAll(refresh, signOut);

            Assert.Equal(1, signOut.Result);
            Assert.Contains(refresh.Result.Status, new[] { AuthRefreshStatus.Refreshed, AuthRefreshStatus.Ended });

            // Whichever came first, the token the device holds now refreshes no more.
            var after = await Refresh(refresh.Result.Tokens?.RefreshToken ?? token);

            Assert.Equal(AuthRefreshStatus.Ended, after.Status);
            Assert.Equal(SessionRevokeReason.SignedOutEverywhere, after.Reason);
        }

        Assert.All(await Rows(), x => Assert.NotNull(x.RevokedAt));
    }

    [Fact]
    public async Task Signing_out_the_others_racing_a_refresh_with_the_same_token_gives_both_the_same_new_token()
    {
        for (var round = 0; round < 5; round++)
        {
            var signedIn = await SignIn();
            var token = signedIn.Tokens!.RefreshToken;

            var refresh = Task.Run(() => Refresh(token));
            var signOut = Task.Run(() => SignOutOthers(token));

            await Task.WhenAll(refresh, signOut);

            Assert.Equal(AuthRefreshStatus.Refreshed, refresh.Result.Status);
            Assert.Equal(AuthSignOutOthersStatus.SignedOutOthers, signOut.Result.Status);

            // Whichever came first, the other one got the token it had made.
            Assert.Equal(refresh.Result.Tokens!.RefreshTokenID, signOut.Result.Tokens!.RefreshTokenID);

            var row = (await Rows()).Single(x => x.ID == signedIn.Session!.ID);

            Assert.Null(row.RevokedAt);
        }
    }

    private async Task<AuthSignOutOthersResult<DeviceSession>> SignOutOthers(string refreshToken)
    {
        await using var db = NewDb();

        return await Sessions(db).SignOutOthersAsync(refreshToken, Ct);
    }

    [Fact]
    public async Task Of_many_sign_ins_of_one_device_at_once_one_session_stays_live()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(SignIn)));

        Assert.All(results, x => Assert.Equal(AuthSignInStatus.SignedIn, x.Status));

        var rows = await Rows();

        Assert.Equal(8, rows.Length);
        Assert.Single(rows, x => x.RevokedAt is null);
        Assert.Equal(7, rows.Count(x => x.RevokeReason == SessionRevokeReason.SignedInAgain));
    }

    private static SigningKeyRing NewKeys()
    {
        using var rsa = RSA.Create(2048);

        return new(new SigningKeyRingOptions
        {
            PrivateKeyBase64 = Convert.ToBase64String(rsa.ExportRSAPrivateKey()),
        });
    }

    public sealed class Account : IAuthAccount
    {
        public long ID { get; set; }

        public bool CanSignIn => true;
    }

    public sealed class DeviceSession : AuthSession<DeviceSession>
    {
    }

    private sealed class SessionDb(DbContextOptions<SessionDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Account>().ToTable("Accounts", "Auth").Property(x => x.ID).ValueGeneratedNever();
            modelBuilder.ConfigureAuthSessions<DeviceSession, Account>(new() { Schema = "Auth" });
        }
    }
}
