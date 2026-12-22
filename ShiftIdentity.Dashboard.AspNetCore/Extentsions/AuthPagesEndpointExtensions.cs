using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using ShiftSoftware.ShiftIdentity.Core;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class AuthPagesEndpointExtensions
{
    public const string PageFile = "_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html";

    public static IEndpointRouteBuilder MapShiftIdentityAuthPages(this IEndpointRouteBuilder endpoints)
    {
        foreach (var route in AuthPageRoutes.All) endpoints.MapFallbackToFile(route, PageFile);
        return endpoints;
    }
}
