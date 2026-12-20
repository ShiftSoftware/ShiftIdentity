using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// Login JS's auth pages answer at Identity's sign-in addresses. Reached inside the app, an address loads again, so a
/// host that maps the pages serves them; a host that serves the app there gets them mounted in the app's page.
/// </summary>
public sealed class AuthPagesTests
{
    private const string Module = "./_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth-pages.js";

    [Fact]
    public void An_address_reached_inside_the_app_loads_again_and_mounts_nothing()
    {
        using var context = Context(loadedAt: "http://localhost/UserList");

        context.Render<AuthPages>();

        context.JSInterop.VerifyNotInvoke("mount");
        Assert.Equal(2, Navigation(context).History.Count);
        var visit = Navigation(context).History.First();
        Assert.Equal("http://localhost/Identity/login?ReturnUrl=UserList", visit.Uri);
        Assert.True(visit.Options.ForceLoad);
    }

    [Fact]
    public void A_host_that_served_the_app_at_this_address_gets_the_pages_in_it()
    {
        using var context = Context(loadedAt: "http://localhost/identity/login/?ReturnUrl=UserList");

        context.Render<AuthPages>();

        context.JSInterop.VerifyInvoke("mount");
        Assert.Single(Navigation(context).History);
    }

    [Fact]
    public async Task Leaving_the_page_unmounts_them()
    {
        var context = Context(loadedAt: "http://localhost/Identity/login");
        context.Render<AuthPages>();

        await context.DisposeAsync();

        context.JSInterop.VerifyInvoke("unmount");
    }

    private static BunitContext Context(string loadedAt)
    {
        var context = new BunitContext();
        var module = context.JSInterop.SetupModule(Module);
        module.Setup<string>("loadedAt").SetResult(loadedAt);
        module.SetupVoid("mount").SetVoidResult();
        module.SetupVoid("unmount").SetVoidResult();
        Navigation(context).NavigateTo("http://localhost/Identity/login?ReturnUrl=UserList");
        return context;
    }

    private static BunitNavigationManager Navigation(BunitContext context) =>
        (BunitNavigationManager)context.Services.GetRequiredService<NavigationManager>();
}
