using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftIdentity.Tests.Infrastructure;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The package's phone codes on SQL Server, in a database of their own: the lock that serialises a number's code, the
/// database row version, and checks and sends of one number running at the same time on separate connections.
/// </summary>
[Trait("Category", "Sql")]
public sealed class PhoneCodeSqlTests : IAsyncLifetime
{
    private const string Phone = "+9647501234567";

    private readonly string name = "ShiftIdentityAuthTests_" + Guid.NewGuid().ToString("N");
    private readonly QueueProvider provider = new();
    private readonly ControlledClock clock = new(DateTimeOffset.UtcNow);
    private string serverConnectionString = "";
    private string connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly PhoneCodeOptions Options = new()
    {
        Secret = Encoding.UTF8.GetBytes("a-test-secret-of-at-least-32-bytes!!"),
        MaxAttempts = 5,
        SendsPerPhone = 20,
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

    private CodeDb NewDb() => new(new DbContextOptionsBuilder<CodeDb>().UseSqlServer(connectionString).Options);

    private async Task<PhoneCodeSendResult> Send()
    {
        await using var db = NewDb();

        return await Codes(db).SendAsync(new("sign-in", Phone), Ct);
    }

    private async Task<PhoneCodeCheckResult> Check(string code)
    {
        await using var db = NewDb();

        return await Codes(db).CheckAsync("sign-in", Phone, code, Ct);
    }

    private PhoneCodes Codes(CodeDb db) => new(db, provider, Options)
    {
        Clock = clock,
    };

    [Fact]
    public async Task A_code_is_sent_checked_and_used_once_on_SQL_Server()
    {
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send()).Status);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(PhoneCodeSendStatus.ResendTooSoon, (await Send()).Status);

        var code = provider.Codes.Single();

        Assert.Equal(PhoneCodeCheckStatus.Wrong, (await Check(code == "000000" ? "111111" : "000000")).Status);
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(code)).Status);
        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(code)).Status);

        await using var db = NewDb();
        var row = await db.Set<AuthChallenge>().AsNoTracking().SingleAsync(Ct);

        Assert.Equal(2, row.Attempts);
        Assert.Equal(8, row.RowVersion.Length);
    }

    [Fact]
    public async Task Of_many_checks_of_the_right_code_at_once_one_is_accepted_and_the_attempt_limit_holds()
    {
        await Send();
        var code = provider.Codes.Single();

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Check(code))));

        Assert.Single(results, x => x.Status == PhoneCodeCheckStatus.Accepted);
        Assert.All(results, x => Assert.Contains(x.Status, new[] { PhoneCodeCheckStatus.Accepted, PhoneCodeCheckStatus.NoCode, PhoneCodeCheckStatus.TooManyAttempts }));

        await using var db = NewDb();
        Assert.True((await db.Set<AuthChallenge>().AsNoTracking().SingleAsync(Ct)).Attempts <= Options.MaxAttempts);
    }

    [Fact]
    public async Task Of_many_sends_to_one_number_at_once_one_is_sent()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(Send)));

        Assert.Single(results, x => x.Status == PhoneCodeSendStatus.Sent);
        Assert.All(results, x => Assert.Contains(x.Status, new[] { PhoneCodeSendStatus.Sent, PhoneCodeSendStatus.ResendTooSoon }));
        Assert.Single(provider.Codes);
    }

    private sealed class QueueProvider : IPhoneCodeProvider
    {
        public ConcurrentQueue<string> Codes { get; } = new();

        public bool ChecksCodes => false;

        public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken)
        {
            Codes.Enqueue(message.Code!);

            return Task.FromResult(true);
        }
    }

    private sealed class CodeDb(DbContextOptions<CodeDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthChallenges(new() { Schema = "Auth" });
            modelBuilder.ConfigureAuthThrottle(schema: "Auth");
        }
    }
}
