using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// The host serves Login JS's auth page at Identity's sign-in addresses. Reached inside the app, an address loads again.
/// </summary>
public sealed class AuthPagesTests
{
    private const string Module = "./_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth-pages.js";

    [Fact]
    public void An_address_reached_inside_the_app_loads_again()
    {
        using var context = Context(loadedAt: "http://localhost/UserList");

        context.Render<AuthPages>();

        Assert.Equal(2, Navigation(context).History.Count);
        var visit = Navigation(context).History.First();
        Assert.Equal("http://localhost/Identity/login?ReturnUrl=UserList", visit.Uri);
        Assert.True(visit.Options.ForceLoad);
    }

    [Fact]
    public void A_host_that_served_the_app_at_this_address_is_told_to_serve_the_page_instead_of_loading_again()
    {
        using var context = Context(loadedAt: "http://localhost/identity/login/?ReturnUrl=UserList");

        var page = context.Render<AuthPages>();

        Assert.Single(Navigation(context).History);
        Assert.Contains("MapShiftIdentityAuthPages", page.Markup);
    }

    private static BunitContext Context(string loadedAt)
    {
        var context = new BunitContext();
        context.JSInterop.SetupModule(Module).Setup<string>("loadedAt").SetResult(loadedAt);
        Navigation(context).NavigateTo("http://localhost/Identity/login?ReturnUrl=UserList");
        return context;
    }

    private static BunitNavigationManager Navigation(BunitContext context) =>
        (BunitNavigationManager)context.Services.GetRequiredService<NavigationManager>();
}
