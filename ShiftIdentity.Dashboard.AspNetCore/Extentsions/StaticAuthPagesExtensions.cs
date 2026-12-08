using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.Core;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class StaticAuthPagesExtensions
{
    /// <summary>
    /// For a host that serves the dashboard's Blazor client itself: answers the auth routes with the static auth
    /// page, so the browser loads no Blazor before the form. Call it before <c>UseStaticFiles</c>. A host on Azure
    /// Static Web Apps rewrites the same routes in <c>staticwebapp.config.json</c> instead.
    /// </summary>
    public static IApplicationBuilder UseShiftIdentityAuthPages(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (HttpMethods.IsGet(context.Request.Method) && StaticAuthPages.Serves(context.Request.Path.Value))
            context.Request.Path = StaticAuthPages.File;
        return next(context);
    });
}
