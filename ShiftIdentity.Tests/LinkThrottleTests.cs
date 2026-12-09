using System.Net.Http.Json;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>The routes an emailed link or a provider's return opens count against one limit per address.</summary>
[Trait("Category", "Http")]
public sealed class LinkThrottleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_link_routes_share_one_limit_however_the_path_is_written()
    {
        await using var fixture = new SqliteIdentityFixture
        {
            DeliveryLimits = SqlIdentityFixture.TestDeliveryLimits with { LinkRequestsPerIpPer15Minutes = 2 }
        };
        await fixture.InitializeAsync();
        using var host = new IdentityHttpHost(fixture);
        var link = new OpenSecurityLinkRequest("not-a-grant", AuthenticationOperationPurpose.PasswordResetEmail);

        Assert.NotEqual(AuthenticationFailure.AttemptsExhausted,
            await RefusalAsync(host.Client.PostAsJsonAsync("api/identity/v2/security-link/open", link, Ct)));
        Assert.NotEqual(AuthenticationFailure.AttemptsExhausted,
            await RefusalAsync(host.Client.PostAsJsonAsync("api/identity/v2/email-verification/complete", new CompleteEmailVerificationRequest("not-a-handle"), Ct)));
        Assert.Equal(AuthenticationFailure.AttemptsExhausted,
            await RefusalAsync(host.Client.PostAsJsonAsync("API/Identity/V2/Security-Link/Open", link, Ct)));
    }

    [Fact]
    public async Task Other_routes_do_not_count_against_the_link_limit()
    {
        await using var fixture = new SqliteIdentityFixture
        {
            DeliveryLimits = SqlIdentityFixture.TestDeliveryLimits with { LinkRequestsPerIpPer15Minutes = 1 }
        };
        await fixture.InitializeAsync();
        using var host = new IdentityHttpHost(fixture);

        await IdentityHttpHost.SignInAsync(host.Client, fixture.Username, fixture.Password);
        await IdentityHttpHost.SignInAsync(host.Client, fixture.Username, fixture.Password);
        Assert.NotEqual(AuthenticationFailure.AttemptsExhausted, await RefusalAsync(host.Client.PostAsJsonAsync("api/identity/v2/security-link/open",
            new OpenSecurityLinkRequest("not-a-grant", AuthenticationOperationPurpose.PasswordResetEmail), Ct)));
    }

    private static async Task<AuthenticationFailure?> RefusalAsync(Task<HttpResponseMessage> request) =>
        (await IdentityHttpHost.Read(await request) as AuthenticationRefused)?.Code;
}
