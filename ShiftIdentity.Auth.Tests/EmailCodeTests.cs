using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// What email codes add to the rules <see cref="PhoneCodeTests"/> covers, which are the same code: the address, the lifetime,
/// and keeping apart from phone codes in the shared tables.
/// </summary>
public sealed class EmailCodeTests : IAsyncLifetime
{
    private const string SignIn = "sign-in";
    private const string Email = "person@example.com";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly FakeProvider provider = new();
    private readonly TestClock clock = new(new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));

    public async ValueTask InitializeAsync()
    {
        await connection.OpenAsync(Ct);

        await using var db = NewDb();

        await db.Database.EnsureCreatedAsync(Ct);
    }

    public async ValueTask DisposeAsync() => await connection.DisposeAsync();

    [Fact]
    public async Task A_code_is_emailed_and_accepted_once()
    {
        var sent = await SendAsync(Email);

        Assert.Equal((EmailCodeSendStatus.Sent, clock.Now.AddMinutes(1), clock.Now.AddMinutes(10)), (sent.Status, sent.ResendAfter, sent.ExpiresAt));

        var message = Assert.Single(provider.Sent);

        Assert.Equal((SignIn, Email, "en"), (message.Purpose, message.Email, message.Context));
        Assert.Matches("^[0-9]{6}$", message.Code);

        Assert.Equal(new(EmailCodeCheckStatus.Wrong, 4), await CheckAsync(Email, message.Code == "000000" ? "111111" : "000000"));
        Assert.True((await CheckAsync(Email, message.Code!)).Accepted);
        Assert.Equal(EmailCodeCheckStatus.NoCode, (await CheckAsync(Email, message.Code!)).Status);
    }

    [Fact]
    public async Task An_address_is_one_address_however_it_is_typed()
    {
        await SendAsync(" Person@Example.com ");

        // Delivered as typed, as a mailbox name may have letter case that matters to its server.
        Assert.Equal("Person@Example.com", Assert.Single(provider.Sent).Email);

        Assert.Equal(EmailCodeSendStatus.ResendTooSoon, (await SendAsync("PERSON@example.COM")).Status);
        Assert.True((await CheckAsync(Email, provider.Sent[0].Code!)).Accepted);
    }

    [Fact]
    public async Task An_address_that_only_upper_casing_makes_equal_gets_no_code_of_the_other()
    {
        // 'ſ' upper-cases to 'S', so this finds the account of person@example.com, and is another mailbox.
        await SendAsync("perſon@example.com");

        Assert.Equal(Email, Assert.Single(provider.Sent).Email);
    }

    [Fact]
    public async Task The_limits_are_its_own_and_not_those_of_phone_codes()
    {
        await using var db = NewDb();

        var phones = new PhoneCodes(db, new FakePhoneProvider(), new() { Secret = new byte[32], SendsPerAddress = 1 }) { Clock = clock };

        Assert.Equal(PhoneCodeSendStatus.Sent, (await phones.SendAsync(new(SignIn, "+9647501234567") { Address = "203.0.113.7" }, Ct)).Status);

        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(EmailCodeSendStatus.Sent, (await SendAsync(Email)).Status);

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(EmailCodeSendStatus.TooManySends, (await SendAsync(Email)).Status);
        Assert.Equal(EmailCodeSendStatus.Sent, (await SendAsync("other@example.com")).Status);
    }

    [Fact]
    public async Task A_send_that_delivers_nothing_is_answered_alike()
    {
        var silent = await SendAsync(Email, deliver: false);
        var real = await SendAsync("other@example.com");

        Assert.Equal(real, silent);
        Assert.Equal("other@example.com", Assert.Single(provider.Sent).Email);
    }

    [Fact]
    public async Task A_provider_that_checks_its_own_codes_is_asked()
    {
        provider.ChecksCodes = true;

        await SendAsync(Email);

        Assert.Null(Assert.Single(provider.Sent).Code);
        Assert.True((await CheckAsync(Email, FakeProvider.ProviderCode)).Accepted);

        // One that says it checks and does not fails loudly.
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            ((IEmailCodeProvider)new SendOnlyProvider()).CheckAsync(SignIn, Email, "123456", Ct));
    }

    [Fact]
    public void Its_statuses_are_those_of_phone_codes()
    {
        Assert.Equal(NamesAndNumbers<PhoneCodeSendStatus>(), NamesAndNumbers<EmailCodeSendStatus>());
        Assert.Equal(NamesAndNumbers<PhoneCodeCheckStatus>(), NamesAndNumbers<EmailCodeCheckStatus>());
    }

    private static IEnumerable<(string, int)> NamesAndNumbers<TEnum>()
        where TEnum : struct, Enum
    {
        return Enum.GetValues<TEnum>().Select(x => (x.ToString(), Convert.ToInt32(x)));
    }

    private CodeDb NewDb() => new(new DbContextOptionsBuilder<CodeDb>().UseSqlite(connection).Options);

    private EmailCodes NewCodes(CodeDb db) => new(db, provider, new() { Secret = new byte[32] }) { Clock = clock };

    private async Task<EmailCodeSendResult> SendAsync(string email, bool deliver = true)
    {
        await using var db = NewDb();

        return await NewCodes(db).SendAsync(new(SignIn, email) { Address = "203.0.113.7", Context = "en", Deliver = deliver }, Ct);
    }

    private async Task<EmailCodeCheckResult> CheckAsync(string email, string code)
    {
        await using var db = NewDb();

        return await NewCodes(db).CheckAsync(SignIn, email, code, Ct);
    }

    private sealed class FakeProvider : IEmailCodeProvider
    {
        public const string ProviderCode = "424242";

        public bool ChecksCodes { get; set; }

        public List<EmailCodeMessage> Sent { get; } = [];

        public Task<bool> SendAsync(EmailCodeMessage message, CancellationToken cancellationToken)
        {
            Sent.Add(message);

            return Task.FromResult(true);
        }

        public Task<bool> CheckAsync(string purpose, string email, string code, CancellationToken cancellationToken)
        {
            return Task.FromResult(email == Email && code == ProviderCode);
        }
    }

    private sealed class SendOnlyProvider : IEmailCodeProvider
    {
        public Task<bool> SendAsync(EmailCodeMessage message, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class FakePhoneProvider : IPhoneCodeProvider
    {
        public bool ChecksCodes => false;

        public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private sealed class CodeDb(DbContextOptions<CodeDb> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ConfigureAuthChallenges(new() { ForSqlServer = false });
            modelBuilder.ConfigureAuthThrottle(forSqlServer: false);
        }
    }
}
