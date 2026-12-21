using System.Globalization;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

[Trait("Category", "Ui")]
public sealed class SecurityLinkFlowTests
{
    [Theory]
    [InlineData("current")]
    [InlineData("admin-reset")]
    [InlineData("manual")]
    [InlineData("admin-verify")]
    public async Task No_security_link_action_accepts_a_session_response_or_changes_the_current_session(string action)
    {
        var store = new RecordingStore(); var previous = AuthenticationFlowTests.Session().Session;
        await store.Session.StoreTokenAsync(previous);
        var transport = new ScriptedHttp(_ => Task.FromResult<AuthOutcome>(AuthenticationFlowTests.Session()));
        var flow = new AuthenticationFlow(transport.Client(), store.Session);
        Assert.IsType<AuthenticationRefused>(await Invoke(flow, action));
        Assert.Same(previous, Assert.Single(store.Writes));
        Assert.Null(flow.Pending);
    }

    [Fact]
    public async Task Network_failure_refuses_without_removing_a_session()
    {
        var store = new RecordingStore(); await store.Session.StoreTokenAsync(AuthenticationFlowTests.Session().Session);
        var transport = new ScriptedHttp(_ => throw new HttpRequestException("Synthetic unavailable"));
        var flow = new AuthenticationFlow(transport.Client(), store.Session);
        Assert.Equal(AuthenticationFailure.Unavailable, Assert.IsType<AuthenticationRefused>(await flow.RequestCurrentEmailVerificationAsync("access")).Code);
        Assert.Single(store.Writes); Assert.False(flow.Busy);
    }

    [Fact]
    public async Task Every_email_request_names_the_language_the_app_is_showing()
    {
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("ru");
        try
        {
            var transport = new ScriptedHttp(_ => Task.FromResult<AuthOutcome>(new SecurityDeliveryRequested()));
            var flow = new AuthenticationFlow(transport.Client(), new RecordingStore().Session);
            await flow.RequestCurrentEmailVerificationAsync("access");
            await flow.RequestAdminPasswordResetAsync("access", 1);
            await flow.RequestAdminPasswordResetAsync("access", "key");
            await flow.RequestAdminEmailVerificationAsync("access", 1);
            await flow.RequestAdminEmailVerificationAsync("access", "key");
            Assert.Equal(5, transport.Requests.Count);
            Assert.All(transport.Requests, request => Assert.Contains("\"language\":\"ru\"", request.Body));
        }
        finally { CultureInfo.CurrentUICulture = culture; }
    }

    private static Task<AuthOutcome> Invoke(AuthenticationFlow flow, string action) => action switch
    {
        "current" => flow.RequestCurrentEmailVerificationAsync("access"),
        "admin-reset" => flow.RequestAdminPasswordResetAsync("access", 42),
        "manual" => flow.RequestAdminPasswordResetAsync("access", 42, true),
        _ => flow.RequestAdminEmailVerificationAsync("access", 42)
    };
}
