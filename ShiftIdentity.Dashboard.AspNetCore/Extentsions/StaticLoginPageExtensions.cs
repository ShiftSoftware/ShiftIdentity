using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.Core;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class StaticLoginPageExtensions
{
    /// <summary>
    /// For a host that serves the dashboard's Blazor client itself: answers the sign-in routes with the static sign-in
    /// page, so the browser loads no Blazor before the form. Call it before <c>UseStaticFiles</c>. A host on Azure
    /// Static Web Apps rewrites the same routes in <c>staticwebapp.config.json</c> instead.
    /// </summary>
    public static IApplicationBuilder UseShiftIdentityLoginPage(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (HttpMethods.IsGet(context.Request.Method) && StaticLoginPage.Serves(context.Request.Path.Value))
            context.Request.Path = StaticLoginPage.File;
        return next(context);
    });
}
