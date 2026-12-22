using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

public sealed class AuthPagesTests
{
    private const string Module = "./_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth-pages.js";

    [Fact]
    public void The_page_answers_every_address_the_server_serves_it_at()
    {
        var routes = typeof(AuthPages).GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>().Select(route => route.Template);

        Assert.Equal(AuthPageRoutes.All.Order(), routes.Order());
    }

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
        Assert.Contains("rewrite rule", page.Markup);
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
