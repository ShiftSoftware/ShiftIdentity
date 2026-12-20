using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Shared;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// With the Login JS auth pages on, a sign-in page reached inside the app loads its address again, so the host serves
/// the static page. A host that served the app itself at that address shows the Blazor page.
/// </summary>
public sealed class AuthPagesGateTests
{
    private const string Module = "./_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth-pages-gate.js";

    [Fact]
    public void A_sign_in_page_reached_inside_the_app_loads_the_address_again()
    {
        using var context = Context(on: true, loadedAt: "http://localhost/UserList");

        var gate = context.Render<AuthPagesGate>(parameters => parameters.AddChildContent("<p id=\"blazor-page\"></p>"));

        Assert.Empty(gate.FindAll("#blazor-page"));
        Assert.Equal(2, Navigation(context).History.Count);
        var visit = Navigation(context).History.First();
        Assert.Equal("http://localhost/Identity/login?ReturnUrl=UserList", visit.Uri);
        Assert.True(visit.Options.ForceLoad);
    }

    [Fact]
    public void A_host_that_served_the_app_at_this_address_shows_the_Blazor_page()
    {
        using var context = Context(on: true, loadedAt: "http://localhost/identity/login/?ReturnUrl=UserList");

        var gate = context.Render<AuthPagesGate>(parameters => parameters.AddChildContent("<p id=\"blazor-page\"></p>"));

        gate.WaitForElement("#blazor-page");
        Assert.Single(Navigation(context).History);
    }

    [Fact]
    public void With_the_auth_pages_off_the_Blazor_page_shows()
    {
        using var context = Context(on: false, loadedAt: "http://localhost/UserList");

        var gate = context.Render<AuthPagesGate>(parameters => parameters.AddChildContent("<p id=\"blazor-page\"></p>"));

        gate.WaitForElement("#blazor-page");
        Assert.Single(Navigation(context).History);
        Assert.Empty(context.JSInterop.Invocations);
    }

    private static BunitContext Context(bool on, string loadedAt)
    {
        var context = new BunitContext();
        context.Services.AddSingleton(new ShiftIdentityDashboardBlazorOptions { UseLoginJsAuthPages = on });
        context.JSInterop.SetupModule(Module).Setup<string>("loadedAt").SetResult(loadedAt);
        Navigation(context).NavigateTo("http://localhost/Identity/login?ReturnUrl=UserList");
        return context;
    }

    private static BunitNavigationManager Navigation(BunitContext context) =>
        (BunitNavigationManager)context.Services.GetRequiredService<NavigationManager>();
}
