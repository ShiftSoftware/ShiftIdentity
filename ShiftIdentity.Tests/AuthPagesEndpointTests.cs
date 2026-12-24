using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Extentsions;
using Xunit;

namespace ShiftIdentity.Tests;

public sealed class AuthPagesEndpointTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("auth-pages-").FullName;

    public AuthPagesEndpointTests()
    {
        foreach (var page in new[] { "Identity/login", "Identity/Auth/AuthCode" })
        {
            Directory.CreateDirectory(Path.Combine(root, "wwwroot", page));
            File.WriteAllText(Path.Combine(root, "wwwroot", page, "index.html"), "auth pages");
        }
        File.WriteAllText(Path.Combine(root, "wwwroot", "index.html"), "app");
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("/Identity/login", "auth pages")]
    [InlineData("/identity/login?ReturnUrl=%2F", "auth pages")]
    [InlineData("/Identity/Auth/AuthCode?AppId=x", "auth pages")]
    [InlineData("/Identity/Profile", "app")]
    [InlineData("/Identity/Auth", "app")]
    [InlineData("/products", "app")]
    public async Task An_address_with_a_shipped_page_gets_it_and_the_rest_get_the_app(string path, string expected)
    {
        using var server = new TestServer(new WebHostBuilder()
            .UseContentRoot(root)
            .UseWebRoot(Path.Combine(root, "wwwroot"))
            .ConfigureServices(services => services.AddRouting())
            .Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.MapFallbackToFile("index.html");
                    endpoints.MapShiftIdentityAuthPages();
                });
            }));

        Assert.Equal(expected, await server.CreateClient().GetStringAsync(path));
    }
}
