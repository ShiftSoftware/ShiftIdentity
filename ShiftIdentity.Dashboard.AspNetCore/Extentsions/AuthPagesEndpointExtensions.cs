using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class AuthPagesEndpointExtensions
{
    /// <summary>The Login JS auth pages, as ShiftIdentity.Dashboard.Blazor ships them.</summary>
    public const string PageFile = "_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html";

    /// <summary>The addresses the auth pages answer, the same as the Blazor sign-in pages.</summary>
    public static readonly IReadOnlyList<string> Routes =
    [
        "Identity/login",
        "Identity/Auth/AuthCode",
        "Identity/device",
        "Identity/ResetPassword",
        "Identity/ResetPassword/{id}",
        "Identity/VerifyEmail",
        "Identity/SendResetPasswordLink",
        "Identity/SendEmailVerificationLink",
    ];

    /// <summary>
    /// Serves Login JS's auth pages at Identity's sign-in addresses, for a host that serves its Blazor client itself. Turn
    /// on <c>UseLoginJsAuthPages</c> in the client too, and call this before <c>MapFallbackToFile("index.html")</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapShiftIdentityAuthPages(this IEndpointRouteBuilder endpoints)
    {
        foreach (var route in Routes) endpoints.MapFallbackToFile(route, PageFile);
        return endpoints;
    }
}
