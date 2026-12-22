using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class AuthPagesEndpointExtensions
{
    public const string PageFile = "_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html";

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

    public static IEndpointRouteBuilder MapShiftIdentityAuthPages(this IEndpointRouteBuilder endpoints)
    {
        foreach (var route in Routes) endpoints.MapFallbackToFile(route, PageFile);
        return endpoints;
    }
}
