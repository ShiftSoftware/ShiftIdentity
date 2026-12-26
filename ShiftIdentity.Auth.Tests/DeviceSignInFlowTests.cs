using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The shared device sign-in on rows in memory: what the hosts' own tests, which run it on a database, do not reach.
/// </summary>
public class DeviceSignInFlowTests
{
    private const string Address = "192.0.2.1";

    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(x => (byte)x)];

    private readonly List<Row> rows = [];
    private readonly List<string> log = [];
    private readonly Dictionary<string, int> counts = [];

    private DateTimeOffset now = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private int collisions;
    private bool allowed = true;
    private Action? whileLocking;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("WDJB-MJHT", "WDJBMJHT")]
    [InlineData(" wdjb - mjht ", "WDJBMJHT")]
    [InlineData("WDJB-MJH", null)]
    [InlineData("WDJB-MJHTX", null)]
    [InlineData("WDJA-MJHT", null)]
    [InlineData("WDJB-MJH1", null)]
    [InlineData(null, null)]
    public void A_user_code_is_read_as_people_type_it(string? typed, string? expected)
    {
        Assert.Equal(expected, AuthDeviceUserCode.Normalize(typed));
        Assert.Null(AuthDeviceUserCode.Normalize(new string(' ', 57) + "WDJBMJHT"));
    }

    [Fact]
    public async Task Only_digests_are_kept_and_the_codes_are_gone_after_the_session()
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);
        var row = Assert.Single(rows);

        Assert.Equal((AuthDeviceSignInStatus.Done, 32, 32), (started.Status, row.DeviceCodeDigest!.Length, row.UserCodeDigest!.Length));
        Assert.Equal((now, now.AddMinutes(10), 5), (row.CreatedAt, row.ExpiresAt, row.Interval));

        var found = await flow.FindAsync(started.UserCode.ToLowerInvariant(), Address, Ct);

        Assert.Equal((started.UserCode, AuthDeviceSignInStatus.Done), (found.UserCode, found.Status));

        var approved = await flow.ApproveAsync(found, new(7, 3, 2, now), now, Ct);

        Assert.Equal((AuthDeviceSignInStatus.Done, "The screen"), (approved.Status, approved.ClientName));
        Assert.Equal((7L, 3L, 2L, now, now), (row.AccountID, row.SecurityVersion, row.FactorGeneration, row.AuthenticatedAt, row.ApprovedAt));

        Assert.Equal(AuthDeviceSignInStatus.Done, await flow.PollAsync(started.DeviceCode, Address, Ct));
        Assert.Equal(["account 7", "lock row", "may issue", "issue"], log[^4..]);
        Assert.Equal((AuthDeviceSignInState.Consumed, null, null), (row.State, row.DeviceCodeDigest, row.UserCodeDigest));
        Assert.Equal(AuthDeviceSignInStatus.UnknownCode, await flow.PollAsync(started.DeviceCode, Address, Ct));
    }

    [Fact]
    public async Task Another_code_is_drawn_when_one_is_taken_and_three_are_enough()
    {
        collisions = 2;

        Assert.Equal(AuthDeviceSignInStatus.Done, (await Flow().StartAsync("screen", Address, Ct)).Status);

        collisions = 3;

        Assert.Equal(AuthDeviceSignInStatus.Unavailable, (await Flow().StartAsync("screen", Address, Ct)).Status);
        Assert.Single(rows);
    }

    [Fact]
    public async Task An_early_poll_makes_the_interval_longer_up_to_a_minute()
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);

        Assert.Equal(AuthDeviceSignInStatus.Pending, await flow.PollAsync(started.DeviceCode, Address, Ct));

        for (var i = 0; i < 20; i++)
            Assert.Equal(AuthDeviceSignInStatus.SlowDown, await flow.PollAsync(started.DeviceCode, Address, Ct));

        Assert.Equal(60, rows[0].Interval);

        now = now.AddSeconds(60);

        Assert.Equal(AuthDeviceSignInStatus.Pending, await flow.PollAsync(started.DeviceCode, Address, Ct));
    }

    [Fact]
    public async Task An_account_the_host_refuses_keeps_the_code()
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);

        await flow.ApproveAsync(await flow.FindAsync(started.UserCode, Address, Ct), new(7, 3, 2, now), now, Ct);

        allowed = false;

        Assert.Equal(AuthDeviceSignInStatus.Refused, await flow.PollAsync(started.DeviceCode, Address, Ct));
        Assert.Equal(AuthDeviceSignInState.Approved, rows[0].State);

        allowed = true;

        Assert.Equal(AuthDeviceSignInStatus.Done, await flow.PollAsync(started.DeviceCode, Address, Ct));
    }

    [Theory]
    [InlineData(AuthDeviceSignInState.Denied)]
    [InlineData(AuthDeviceSignInState.Approved)]
    public async Task A_decision_made_meanwhile_stands(AuthDeviceSignInState state)
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);
        var found = await flow.FindAsync(started.UserCode, Address, Ct);

        (rows[0].State, rows[0].AccountID) = (state, 1);

        Assert.Equal(AuthDeviceSignInStatus.AlreadyDecided, (await flow.ApproveAsync(found, new(7, 3, 2, now), now, Ct)).Status);
        Assert.Equal((state, 1L), (rows[0].State, rows[0].AccountID));
    }

    [Fact]
    public async Task A_code_is_collected_only_for_the_account_that_was_locked_for_it()
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);

        await flow.ApproveAsync(await flow.FindAsync(started.UserCode, Address, Ct), new(7, 3, 2, now), now, Ct);

        whileLocking = () => rows[0].AccountID = 8;

        Assert.Equal(AuthDeviceSignInStatus.UnknownCode, await flow.PollAsync(started.DeviceCode, Address, Ct));
        Assert.DoesNotContain("issue", log);
    }

    [Fact]
    public async Task A_host_that_has_it_off_refuses_every_call()
    {
        var flow = new MemoryFlow(this, null);

        Assert.Equal(AuthDeviceSignInStatus.UnknownClient, (await flow.StartAsync("screen", Address, Ct)).Status);
        Assert.Equal(AuthDeviceSignInStatus.UnknownCode, await flow.PollAsync("code", Address, Ct));
        Assert.Equal(AuthDeviceSignInStatus.UnknownClient, (await flow.LookUpAsync("WDJB-MJHT", Address, Ct)).Status);
        Assert.Equal(AuthDeviceSignInStatus.UnknownClient, (await flow.DenyAsync("WDJB-MJHT", Address, Ct)).Status);
        Assert.Empty(counts);
    }

    [Fact]
    public async Task Each_kind_of_request_has_its_own_limit_for_an_address()
    {
        var flow = Flow();
        var started = await flow.StartAsync("screen", Address, Ct);

        await flow.LookUpAsync(started.UserCode, Address, Ct);
        await flow.LookUpAsync("BBBB-BBBB", Address, Ct);
        await flow.PollAsync("unknown", Address, Ct);
        await flow.PollAsync(started.DeviceCode, Address, Ct);
        await flow.LookUpAsync(started.UserCode, "192.0.2.2", Ct);

        // The start, the lookups, the one that matched nothing, the unknown poll, and another address.
        Assert.Equal([1, 1, 1, 1, 2], counts.Values.Order());
        Assert.All(counts.Keys, x => Assert.Equal(64, x.Length));
    }

    private MemoryFlow Flow() => new(this, new()
    {
        Clients = new Dictionary<string, string> { ["screen"] = "The screen" },
        VerificationUri = "https://example.invalid/device",
    });

    private sealed class MemoryFlow(DeviceSignInFlowTests test, AuthDeviceSignInOptions? options) : AuthDeviceSignInFlow<Row>(options, Key)
    {
        protected override DateTimeOffset Now => test.now;

        protected override Task<bool> AddAsync(Row row, CancellationToken cancellationToken)
        {
            if (test.collisions-- > 0)
                return Task.FromResult(false);

            test.rows.Add(row);

            return Task.FromResult(true);
        }

        protected override Task<Row?> ReadAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(test.rows.SingleOrDefault(x => x.ID == id));

        protected override Task<Row?> FindAsync(byte[] userCodeDigest, CancellationToken cancellationToken) =>
            Task.FromResult(test.rows.SingleOrDefault(x => x.UserCodeDigest is { } stored && stored.SequenceEqual(userCodeDigest)));

        protected override Task<Row?> LockAsync(Guid id, CancellationToken cancellationToken)
        {
            test.log.Add("lock row");

            return ReadAsync(id, cancellationToken);
        }

        protected override async Task<TResult> ChangeAsync<TResult>(Guid id, Func<Row?, TResult> change, CancellationToken cancellationToken) =>
            change(await ReadAsync(id, cancellationToken));

        protected override Task<bool> CountAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken)
        {
            test.counts[key] = test.counts.GetValueOrDefault(key) + 1;

            return Task.FromResult(test.counts[key] <= limit);
        }

        protected override Task<bool> IsUsedUpAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken) =>
            Task.FromResult(test.counts.GetValueOrDefault(key) >= limit);

        protected override Task<AuthDeviceSignInStatus> AdmitAsync(long accountID, Func<Task<AuthDeviceSignInStatus>> collect, CancellationToken cancellationToken)
        {
            test.log.Add("account " + accountID);
            test.whileLocking?.Invoke();

            return collect();
        }

        protected override Task<bool> CanIssueAsync(Row row, CancellationToken cancellationToken)
        {
            test.log.Add("may issue");

            return Task.FromResult(test.allowed);
        }

        protected override Task IssueAsync(Row row, CancellationToken cancellationToken)
        {
            test.log.Add("issue");

            return Task.CompletedTask;
        }
    }

    private sealed class Row : IAuthDeviceSignIn
    {
        public Guid ID { get; set; }

        public byte[]? DeviceCodeDigest { get; set; }

        public byte[]? UserCodeDigest { get; set; }

        public string ClientID { get; set; } = "";

        public AuthDeviceSignInState State { get; set; }

        public long? AccountID { get; set; }

        public long? SecurityVersion { get; set; }

        public long? FactorGeneration { get; set; }

        public DateTimeOffset? AuthenticatedAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset ExpiresAt { get; set; }

        public DateTimeOffset? ApprovedAt { get; set; }

        public DateTimeOffset? LastPolledAt { get; set; }

        public int Interval { get; set; }
    }
}
