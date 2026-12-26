using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>
/// The shared sign-in by redirect, on a host that adds nothing to it: the state the browser carries, and what the provider's
/// return says.
/// </summary>
public sealed class ProviderRedirectFlowTests : IProviderTokenClient
{
    private const string Address = "https://shop.example/return";

    private static readonly string Challenge = ProviderAuthorization.Create().Challenge;
    private static readonly ProviderIdentity Person = new(GoogleLogin.Issuer, "a-person", null, false, true);
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    private readonly List<(string Code, string Verifier, string RedirectUri, string Nonce)> calls = [];

    private Func<ProviderIdentity?> answer = () => Person;

    [Fact]
    public void A_state_comes_back_as_it_went_and_says_nothing_on_the_way()
    {
        var flow = new Host();
        var state = StateOf();
        var written = flow.WriteState(state);

        Assert.Equal(state, flow.Read(AuthProvider.Google, written));
        Assert.Matches("^[A-Za-z0-9_-]+$", written);
        Assert.NotEqual(written, flow.WriteState(state));
        Assert.DoesNotContain(state.Nonce, System.Text.Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(written)));

        // One whose time passed is read. Redeeming it says so.
        Assert.NotNull(new Host(Start.AddDays(1)).Read(AuthProvider.Google, written));
    }

    [Fact]
    public void A_state_is_good_only_where_it_was_made_and_for_what()
    {
        var written = new Host().WriteState(StateOf());

        Assert.Null(new Host().Read(AuthProvider.Microsoft, written));
        Assert.Null(new Host(client: "another").Read(AuthProvider.Google, written));
        Assert.Null(new Host(key: 2).Read(AuthProvider.Google, written));
        Assert.Null(new Host().Read(AuthProvider.Google, new Host(purpose: "AnotherThing").WriteState(StateOf())));
        Assert.Null(new Host().Read(AuthProvider.Google, new Host().WriteState(StateOf() with { Challenge = "short" })));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("~~~")]
    [InlineData("AAAA")]
    public void What_is_no_state_is_none(string? state) => Assert.Null(new Host().Read(AuthProvider.Google, state));

    [Fact]
    public void A_state_longer_than_any_of_ours_is_not_read()
    {
        var flow = new Host();
        var written = Enumerable.Range(1000, 1000)
            .Select(x => flow.WriteState(StateOf() with { Nonce = new string('n', x) }))
            .ToList();

        // 2,048 characters are the most.
        Assert.All(written.Where(x => x.Length <= 2048).TakeLast(1), x => Assert.InRange(x.Length, 2046, 2048));
        Assert.All(written, x => Assert.Equal(x.Length <= 2048, flow.Read(AuthProvider.Google, x) is not null));
    }

    [Fact]
    public async Task The_code_is_redeemed_with_what_the_sign_in_started_with()
    {
        var result = await RedeemAsync(Start);

        // Whether an email is needed is the host's: this person has none.
        Assert.Equal(new AuthProviderReturn(AuthProviderReturnStatus.Proven, Person), result);
        Assert.Equal(("a-code", "a-verifier", Address, "a-nonce"), Assert.Single(calls));

        answer = () => null;

        Assert.Equal(new AuthProviderReturn(AuthProviderReturnStatus.Refused), await RedeemAsync(Start));
    }

    [Theory]
    [InlineData("a-code", "access_denied")]
    [InlineData("a-code", "")]
    [InlineData(null, null)]
    [InlineData("", null)]
    public async Task A_return_without_a_code_asks_the_provider_nothing(string? code, string? error)
    {
        Assert.Equal(new AuthProviderReturn(AuthProviderReturnStatus.Refused), await RedeemAsync(Start, code, error));
        Assert.Equal(new AuthProviderReturn(AuthProviderReturnStatus.Refused), await RedeemAsync(Start, new string('c', 4097)));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task The_time_is_over_at_its_end_whatever_else_the_return_says()
    {
        Assert.Equal(AuthProviderReturnStatus.Proven, (await RedeemAsync(Start.AddMinutes(10).AddSeconds(-1))).Status);

        calls.Clear();

        Assert.Equal(AuthProviderReturnStatus.Expired, (await RedeemAsync(Start.AddMinutes(10))).Status);
        Assert.Equal(AuthProviderReturnStatus.Expired, (await RedeemAsync(Start.AddMinutes(10), null, "access_denied")).Status);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task A_provider_out_of_reach_is_no_refusal_and_a_mistake_of_the_host_is_not_hidden()
    {
        Exception[] faults = [new HttpRequestException(), new JsonException(), new TaskCanceledException(), new InvalidOperationException()];

        foreach (var fault in faults)
        {
            answer = () => throw fault;

            Assert.Equal(new AuthProviderReturn(AuthProviderReturnStatus.Unavailable, Fault: fault), await RedeemAsync(Start));
        }

        answer = () => throw new NotSupportedException();

        await Assert.ThrowsAsync<NotSupportedException>(() => RedeemAsync(Start));
    }

    Task<ProviderIdentity?> IProviderTokenClient.RedeemAsync(string code, string codeVerifier, string redirectUri, string nonce, CancellationToken cancellationToken)
    {
        calls.Add((code, codeVerifier, redirectUri, nonce));

        return Task.FromResult(answer());
    }

    private Task<AuthProviderReturn> RedeemAsync(DateTimeOffset now, string? code = "a-code", string? error = null) =>
        new Host(now).RedeemAsync(this, StateOf(), code, error, Address, TestContext.Current.CancellationToken);

    private static AuthProviderState StateOf() =>
        new(Challenge, "a-nonce", "a-verifier", Start.AddMinutes(10).ToUnixTimeSeconds(), "shop", AuthProvider.Google);

    private sealed class Host(DateTimeOffset? now = null, string client = "shop", byte key = 1, string? purpose = null)
        : AuthProviderRedirectFlow<AuthProviderState>(ProtectorOf(key, purpose))
    {
        protected override DateTimeOffset Now => now ?? Start;

        protected override string Client => client;

        public string WriteState(AuthProviderState state) => Write(state);

        private static AuthMaterialProtector ProtectorOf(byte key, string? purpose)
        {
            var protector = new AuthMaterialProtector("test", new Dictionary<string, string> { ["test"] = Convert.ToBase64String([.. Enumerable.Repeat(key, 32)]) });

            return purpose is null ? protector : protector.CreateProtector(purpose);
        }
    }
}
