using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>The limit of passwords for one network address on SQL Server, whose lock on the count SQLite does not have.</summary>
[Trait("Category", "Sql"), Trait("Category", "Http")]
public sealed class SignInLimitSqlTests(SqlIdentityFixture fixture) : IClassFixture<SqlIdentityFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The first try of an address makes its count. The ones that come with it wait for the lock, and none may be refused for that.
    [Fact]
    public async Task As_many_tries_as_the_limit_at_the_same_moment_are_all_let_through()
    {
        await fixture.ResetAsync();

        using var first = new IdentityHttpHost(fixture);
        using var second = new IdentityHttpHost(fixture);

        var answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(i => TryAsync((i % 2 == 0 ? first : second).Client)));

        Assert.Equal(100, answers.Count(x => x == AuthenticationFailure.InvalidProof));
        Assert.Equal(AuthenticationFailure.AttemptsExhausted, await TryAsync(first.Client));
    }

    [Fact]
    public async Task Two_servers_share_one_count_when_the_tries_come_at_the_same_moment()
    {
        await fixture.ResetAsync();

        using var first = new IdentityHttpHost(fixture);
        using var second = new IdentityHttpHost(fixture);

        // Neither server alone sees more than the limit, so only the count they share can refuse.
        var answers = await Task.WhenAll(Enumerable.Range(0, 150).Select(i => TryAsync((i % 2 == 0 ? first : second).Client)));

        Assert.Equal(100, answers.Count(x => x == AuthenticationFailure.InvalidProof));
        Assert.Equal(50, answers.Count(x => x == AuthenticationFailure.AttemptsExhausted));

        await using var db = fixture.CreateContext();

        Assert.Equal(101, Assert.Single(await db.Set<AuthThrottleBucket>().ToListAsync(Ct)).Count);
        Assert.Single(await db.Set<AuthenticationAuditEvent>().Where(x => x.Outcome == "SignInLimited").ToListAsync(Ct));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public async Task The_hosts_setting_is_the_limit_and_zero_is_none(int perAddress)
    {
        await fixture.ResetAsync();

        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, c => c.Security.SignInsPerAddress = perAddress);

        Assert.Equal(AuthenticationFailure.InvalidProof, await TryAsync(host.Client));
        Assert.Equal(AuthenticationFailure.InvalidProof, await TryAsync(host.Client));

        Assert.Equal(
            perAddress == 0 ? AuthenticationFailure.InvalidProof : AuthenticationFailure.AttemptsExhausted,
            await TryAsync(host.Client));
    }

    private static async Task<AuthenticationFailure> TryAsync(HttpClient client) =>
        Assert.IsType<AuthenticationRefused>(await IdentityHttpHost.Read(await client.PostAsJsonAsync(
            "api/identity/v2/login",
            new PasswordLoginRequest("nobody", "not the password", IdentityHttpHost.Pkce().Challenge),
            Ct))).Code;
}
