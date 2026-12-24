using Xunit;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using ShiftSoftware.ShiftIdentity.Blazor.Components;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// ShiftBlazor's DefaultApp asks for sign-in on every page that is not marked [AllowAnonymous]. The pages that sign the
/// user in must be marked, or nobody can sign in. No other page of these packages may be open.
/// </summary>
public class PublicPageTests
{
    [Fact]
    public void Only_the_sign_in_pages_are_open_without_sign_in()
    {
        var open = new[] { typeof(Token).Assembly, typeof(AuthPages).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.GetCustomAttributes<RouteAttribute>().Any() && type.GetCustomAttribute<AllowAnonymousAttribute>() is not null);

        Assert.Equal([typeof(AuthPages), typeof(Token)], open.OrderBy(type => type.Name));
    }
}
