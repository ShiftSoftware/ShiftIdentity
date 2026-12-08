using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// The code page creates codes only from a current v2 session of Identity's own. A session saved in the older format
/// is renewed through the v2 refresh address first. That address does not exchange the older format, so the session
/// ends and the visitor signs in again, once.
/// </summary>
[Trait("Category", "Ui")]
public sealed class AuthCodeUpgradeTests
{
    private const string Address = "/Identity/Auth/AuthCode?AppId=old-consumer&CodeChallenge=challenge";

    [Fact]
    public async Task An_older_format_session_ends_at_its_renewal_and_creates_no_code()
    {
        await using var host = new AuthCodePageHost(
            _ => throw new InvalidOperationException("Unexpected app code request"),
            () => Task.FromResult(RenewalHttp.Refused(AuthenticationFailure.InvalidGrant)));
        await host.Identity.Storage.WriteAsync(IdentitySessionTests.Token("original", schema: "1"));
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForAssertion(() => Assert.True(navigation.History.First().Options.ForceLoad));
        Assert.Equal(1, host.Renewals.Calls);
        Assert.Empty(host.Codes.Requests);
        Assert.Null(host.Identity.Storage.Read());
    }

    [Fact]
    public async Task A_current_v2_session_creates_the_code_without_a_renewal()
    {
        await using var host = new AuthCodePageHost(_ => AuthCodePageHost.Issued());
        var original = IdentitySessionTests.Token("original");
        await host.Identity.Session.StoreTokenAsync(original);
        var navigation = host.Context.Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(Address);

        var cut = host.Context.Render<AuthCode>();

        cut.WaitForElement(".mud-card-actions button");
        Assert.Equal(0, host.Renewals.Calls);
        Assert.Equal(original.Token, Assert.Single(host.Codes.Requests).Credential);
    }
}
