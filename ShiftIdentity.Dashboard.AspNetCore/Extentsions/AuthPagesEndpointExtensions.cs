using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;

public static class AuthPagesEndpointExtensions
{
    public static IEndpointRouteBuilder MapShiftIdentityAuthPages(this IEndpointRouteBuilder endpoints)
    {
        var files = endpoints.ServiceProvider.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;
        Map(endpoints, files, Core.Constants.IdentityRoutePreifix);
        return endpoints;
    }

    private static void Map(IEndpointRouteBuilder endpoints, IFileProvider files, string folder)
    {
        foreach (var entry in files.GetDirectoryContents(folder))
        {
            if (entry.IsDirectory) Map(endpoints, files, folder + "/" + entry.Name);
            else if (entry.Name == "index.html") endpoints.MapFallbackToFile(folder, folder + "/index.html").AllowAnonymous();
        }
    }
}
