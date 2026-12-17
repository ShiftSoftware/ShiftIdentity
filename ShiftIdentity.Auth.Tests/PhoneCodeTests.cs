using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class PhoneCodeTests : IAsyncLifetime
{
    private const string Phone = "+9647501234567";
    private const string OtherPhone = "+9647507654321";
    private const string SignIn = "sign-in";
    private const string AddPhone = "add-phone";

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly FakeProvider provider = new();
    private readonly TestClock clock = new(Now);

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    private CodeDb NewDb() => new(new DbContextOptionsBuilder<CodeDb>().UseSqlite(connection).Options);

    private static PhoneCodeOptions Options(Action<PhoneCodeOptions>? change = null)
    {
        var options = new PhoneCodeOptions { Secret = Encoding.UTF8.GetBytes("a-test-secret-of-at-least-32-bytes!!") };
        change?.Invoke(options);

        return options;
    }

    // Send and Check set the clock to the time the test names, then call the package at that time.
    private async Task<PhoneCodeSendResult> Send(DateTimeOffset now, string purpose = SignIn, string phone = Phone,
        string? address = null, PhoneCodeOptions? options = null)
    {
        clock.Now = now;

        await using var db = NewDb();
        var codes = new PhoneCodes(db, provider, options ?? Options())
        {
            Clock = clock,
        };

        return await codes.SendAsync(new(purpose, phone) { Address = address, Context = "en" }, Ct);
    }

    private async Task<PhoneCodeCheckResult> Check(string code, DateTimeOffset now, string purpose = SignIn, string phone = Phone,
        PhoneCodeOptions? options = null)
    {
        clock.Now = now;

        await using var db = NewDb();
        var codes = new PhoneCodes(db, provider, options ?? Options())
        {
            Clock = clock,
        };

        return await codes.CheckAsync(purpose, phone, code, Ct);
    }

    private async Task<AuthChallenge[]> Challenges()
    {
        await using var db = NewDb();

        return await db.Set<AuthChallenge>().AsNoTracking().ToArrayAsync(Ct);
    }

    private async Task<int> Buckets()
    {
        await using var db = NewDb();

        return await db.Set<AuthThrottleBucket>().CountAsync(Ct);
    }

    private static string Wrong(string code) => code == "000000" ? "111111" : "000000";

    [Fact]
    public async Task A_code_is_made_sent_and_accepted_once()
    {
        var sent = await Send(Now);

        Assert.Equal(PhoneCodeSendStatus.Sent, sent.Status);
        Assert.Equal(Now.AddMinutes(1), sent.ResendAfter);
        Assert.Equal(Now.AddMinutes(5), sent.ExpiresAt);

        var message = Assert.Single(provider.Sent);
        Assert.Equal((SignIn, Phone, "en"), (message.Purpose, message.Phone, message.Context));
        Assert.Matches("^[0-9]{6}$", message.Code);

        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(" " + message.Code + " ", Now.AddMinutes(1))).Status);
        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(message.Code!, Now.AddMinutes(1))).Status);
    }

    [Fact]
    public async Task The_table_holds_neither_the_number_nor_the_code()
    {
        await Send(Now);
        var code = provider.Sent[0].Code!;

        var challenge = Assert.Single(await Challenges());
        Assert.Matches("^[0-9A-F]{64}$", challenge.Key);
        Assert.DoesNotContain("9647501234567", challenge.Key);
        Assert.Equal(32, challenge.CodeHash!.Length);
        Assert.DoesNotContain(code, Convert.ToHexString(challenge.CodeHash));
    }

    [Fact]
    public async Task A_code_is_accepted_only_for_its_number_and_purpose()
    {
        await Send(Now);
        var code = provider.Sent[0].Code!;

        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(code, Now, purpose: AddPhone)).Status);
        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(code, Now, phone: OtherPhone)).Status);
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(code, Now)).Status);
    }

    [Fact]
    public async Task Every_check_counts_and_the_limit_holds_even_for_the_right_code()
    {
        var options = Options(o => o.MaxAttempts = 3);
        await Send(Now, options: options);
        var code = provider.Sent[0].Code!;

        Assert.Equal(new PhoneCodeCheckResult(PhoneCodeCheckStatus.Wrong, 2), await Check(Wrong(code), Now, options: options));
        Assert.Equal(new PhoneCodeCheckResult(PhoneCodeCheckStatus.Wrong, 1), await Check(Wrong(code), Now, options: options));
        Assert.Equal(new PhoneCodeCheckResult(PhoneCodeCheckStatus.Wrong, 0), await Check(Wrong(code), Now, options: options));
        Assert.Equal(PhoneCodeCheckStatus.TooManyAttempts, (await Check(code, Now, options: options)).Status);

        // A new code starts again, and the old one is not accepted.
        await Send(Now.AddMinutes(1), options: options);
        var next = provider.Sent[1].Code!;

        if (next != code)
            Assert.Equal(PhoneCodeCheckStatus.Wrong, (await Check(code, Now.AddMinutes(1), options: options)).Status);

        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(next, Now.AddMinutes(1), options: options)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_send_that_delivers_nothing_is_counted_and_answered_alike_and_no_code_is_right(bool providerChecks)
    {
        provider.ChecksCodes = providerChecks;
        clock.Now = Now;

        await using var db = NewDb();
        var codes = new PhoneCodes(db, provider, Options()) { Clock = clock };

        var silent = await codes.SendAsync(new(SignIn, Phone) { Deliver = false }, Ct);
        var real = await codes.SendAsync(new(SignIn, OtherPhone), Ct);

        Assert.Equal(real, silent);
        Assert.Equal(OtherPhone, Assert.Single(provider.Sent).Phone);
        Assert.Equal(1, await BucketCount(Phone));
        Assert.Equal(PhoneCodeSendStatus.ResendTooSoon, (await codes.SendAsync(new(SignIn, Phone) { Deliver = false }, Ct)).Status);

        // The provider is not asked either: it never sent one.
        Assert.Equal(new(PhoneCodeCheckStatus.Wrong, 4), await Check(FakeProvider.ProviderCode, Now));
        Assert.Empty(provider.Checked);
    }

    [Fact]
    public async Task A_code_expires_at_the_end_of_its_lifetime()
    {
        await Send(Now);
        var code = provider.Sent[0].Code!;

        Assert.Equal(PhoneCodeCheckStatus.Expired, (await Check(code, Now.AddMinutes(5))).Status);
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(code, Now.AddMinutes(5).AddTicks(-1))).Status);
    }

    [Fact]
    public async Task A_resend_waits_and_costs_no_budget_while_it_waits()
    {
        await Send(Now);

        Assert.Equal(new PhoneCodeSendResult(PhoneCodeSendStatus.ResendTooSoon, Now.AddMinutes(1)), await Send(Now.AddSeconds(59)));
        Assert.Single(provider.Sent);
        Assert.Equal(1, (await BucketCount(Phone))!.Value);

        // The wait is per purpose, and a used code does not hold the next one back.
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddSeconds(59), purpose: AddPhone)).Status);
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(provider.Sent[0].Code!, Now.AddSeconds(30))).Status);
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddSeconds(40))).Status);
    }

    [Fact]
    public async Task A_clock_that_moved_back_waits_too()
    {
        await Send(Now, options: Options(o => o.ResendWait = TimeSpan.Zero));

        Assert.Equal(PhoneCodeSendStatus.ResendTooSoon, (await Send(Now.AddSeconds(-1), options: Options(o => o.ResendWait = TimeSpan.Zero))).Status);
    }

    [Fact]
    public async Task A_number_has_a_send_budget_across_purposes()
    {
        var options = Options(o => o.SendsPerPhone = 2);

        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, SignIn, options: options)).Status);
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, AddPhone, options: options)).Status);
        Assert.Equal(new PhoneCodeSendResult(PhoneCodeSendStatus.TooManySends), await Send(Now.AddMinutes(2), SignIn, options: options));
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddMinutes(2), SignIn, OtherPhone, options: options)).Status);
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddHours(1), SignIn, options: options)).Status);
        Assert.Equal(4, provider.Sent.Count);
    }

    [Fact]
    public async Task An_address_has_a_send_budget_across_numbers_and_spares_the_numbers_when_it_refuses()
    {
        var options = Options(o => o.SendsPerAddress = 1);

        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, phone: Phone, address: "203.0.113.7", options: options)).Status);
        Assert.Equal(PhoneCodeSendStatus.TooManySends, (await Send(Now, phone: OtherPhone, address: "203.0.113.7", options: options)).Status);
        Assert.Null(await BucketCount(OtherPhone));
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, phone: OtherPhone, address: "203.0.113.8", options: options)).Status);
        Assert.Equal(4, await Buckets());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_address_counts_no_address(string blank)
    {
        var options = Options(o => o.SendsPerAddress = 1);

        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, phone: Phone, address: blank, options: options)).Status);
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now, phone: OtherPhone, address: blank, options: options)).Status);
        Assert.Equal(2, await Buckets());
    }

    [Fact]
    public async Task A_failed_send_lifts_the_wait_and_keeps_the_code()
    {
        provider.Delivers = false;
        Assert.Equal(new PhoneCodeSendResult(PhoneCodeSendStatus.SendFailed, Now), await Send(Now));

        // The provider may have delivered it after all.
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(provider.Sent[0].Code!, Now)).Status);

        Assert.Equal(PhoneCodeSendStatus.SendFailed, (await Send(Now.AddSeconds(1))).Status);
        provider.Delivers = true;
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddSeconds(2))).Status);
    }

    [Fact]
    public async Task A_provider_that_throws_lifts_the_wait_and_the_error_reaches_the_caller()
    {
        provider.Throws = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => Send(Now));

        provider.Throws = false;
        Assert.Equal(PhoneCodeSendStatus.Sent, (await Send(Now.AddSeconds(1))).Status);
    }

    [Fact]
    public async Task A_provider_that_checks_its_own_codes_gets_no_code_and_the_package_keeps_the_limits()
    {
        provider.ChecksCodes = true;
        var options = Options(o => o.MaxAttempts = 2);

        await Send(Now, options: options);

        Assert.Null(provider.Sent[0].Code);
        Assert.Null(Assert.Single(await Challenges()).CodeHash);

        Assert.Equal(PhoneCodeCheckStatus.Wrong, (await Check("123456", Now, options: options)).Status);
        Assert.Equal(PhoneCodeCheckStatus.Accepted, (await Check(FakeProvider.ProviderCode, Now, options: options)).Status);
        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(FakeProvider.ProviderCode, Now, options: options)).Status);
        Assert.Equal([(SignIn, Phone, "123456"), (SignIn, Phone, FakeProvider.ProviderCode)], provider.Checked);
    }

    [Fact]
    public async Task Of_two_checks_of_the_right_code_at_the_same_time_one_is_accepted()
    {
        provider.ChecksCodes = true;
        await Send(Now);

        // The first check's provider call runs a second whole check before it answers.
        PhoneCodeCheckResult? second = null;
        provider.OnCheck = async () => second ??= await Check(FakeProvider.ProviderCode, Now);

        var first = await Check(FakeProvider.ProviderCode, Now);

        Assert.Equal(PhoneCodeCheckStatus.Accepted, second!.Status);
        Assert.Equal(PhoneCodeCheckStatus.NoCode, first.Status);
        Assert.Equal(2, Assert.Single(await Challenges()).Attempts);
    }

    [Fact]
    public async Task A_code_checked_while_a_new_one_is_sent_is_not_accepted()
    {
        provider.ChecksCodes = true;
        var options = Options(o => o.ResendWait = TimeSpan.Zero);
        await Send(Now, options: options);

        provider.OnCheck = async () => await Send(Now.AddSeconds(1), options: options);

        Assert.Equal(PhoneCodeCheckStatus.NoCode, (await Check(FakeProvider.ProviderCode, Now.AddSeconds(1), options: options)).Status);
    }

    [Fact]
    public async Task Cleanup_deletes_rows_past_both_their_expiry_and_their_wait()
    {
        await Send(Now);
        await Send(Now.AddHours(1), phone: OtherPhone);

        await using var db = NewDb();

        Assert.Equal(1, await PhoneCodes.DeleteExpiredAsync(db, Now.AddMinutes(30), Ct));
        Assert.Equal(0, await PhoneCodes.DeleteExpiredAsync(db, Now.AddMinutes(30), Ct));
        Assert.Single(await Challenges());
    }

    [Fact]
    public async Task Bad_options_a_missing_table_and_a_busy_context_are_refused()
    {
        await using var db = NewDb();

        Assert.Throws<InvalidOperationException>(() => new PhoneCodes(db, provider, new PhoneCodeOptions { Secret = new byte[16] }));
        Assert.Throws<InvalidOperationException>(() => new PhoneCodes(db, provider, Options(o => o.CodeLength = 3)));
        Assert.Throws<InvalidOperationException>(() => new PhoneCodes(db, provider, Options(o => o.MaxAttempts = 0)));

        await using (var other = new NoCodesDb(new DbContextOptionsBuilder<NoCodesDb>().UseSqlite(connection).Options))
            Assert.Throws<InvalidOperationException>(() => new PhoneCodes(other, provider, Options()));

        var codes = new PhoneCodes(db, provider, Options());
        db.Add(new AuthThrottleBucket { Key = "pending", WindowStart = Now, RowVersion = [1] });

        await Assert.ThrowsAsync<InvalidOperationException>(() => codes.SendAsync(new(SignIn, Phone), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => new PhoneCodes(NewDb(), provider, Options())
            .SendAsync(new(new string('p', 65), Phone), Ct));
    }

    [Fact]
    public void On_SQL_Server_the_table_has_its_row_version_check_and_index()
    {
        using var db = new SqlServerCodeDb();
        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE [Auth].[AuthChallenges]", script);
        Assert.Contains("[Key] nvarchar(64) NOT NULL", script);
        Assert.Contains("[CodeHash] varbinary(32) NULL", script);
        Assert.Contains("[SentAt] datetimeoffset NOT NULL", script);
        Assert.Contains("[RowVersion] rowversion NOT NULL", script);
        Assert.Contains("CONSTRAINT [CK_AuthChallenge] CHECK ([Attempts] >= 0 AND [ExpiresAt] > [SentAt] AND [ResendAfter] >= [SentAt] AND ([CodeHash] IS NULL OR DATALENGTH([CodeHash]) = 32))", script);
        Assert.Contains("CREATE INDEX [IX_AuthChallenges_ExpiresAt] ON [Auth].[AuthChallenges] ([ExpiresAt])", script);
    }

    private async Task<int?> BucketCount(string phone)
    {
        var key = AuthThrottleKeys.For(Options().Secret, "phone-code-send", phone);

        await using var db = NewDb();
        var bucket = await db.Set<AuthThrottleBucket>().AsNoTracking().SingleOrDefaultAsync(x => x.Key == key, Ct);

        return bucket?.Count;
    }

    private sealed class FakeProvider : IPhoneCodeProvider
    {
        public const string ProviderCode = "424242";

        public bool ChecksCodes { get; set; }

        public bool Delivers { get; set; } = true;

        public bool Throws { get; set; }

        public Func<Task>? OnCheck { get; set; }

        public List<(string Purpose, string Phone, string? Code, object? Context)> Sent { get; } = [];

        public List<(string Purpose, string Phone, string Code)> Checked { get; } = [];

        public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken)
        {
            if (Throws)
                throw new HttpRequestException("The sender is down.");

            Sent.Add((message.Purpose, message.Phone, message.Code, message.Context));

            return Task.FromResult(Delivers);
        }

        public async Task<bool> CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken)
        {
            Checked.Add((purpose, phone, code));

            if (OnCheck is { } onCheck)
            {
                OnCheck = null;
                await onCheck();
            }

            return code == ProviderCode;
        }
    }

    private sealed class CodeDb(DbContextOptions<CodeDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthChallenges(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthChallenges(new() { ForSqlServer = false }); // a second call changes nothing
            modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
        }
    }

    private sealed class NoCodesDb(DbContextOptions<NoCodesDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
    }

    private sealed class SqlServerCodeDb : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseSqlServer("Server=unused;Database=unused");

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ConfigureAuthChallenges(new() { Schema = "Auth" });
    }
}
