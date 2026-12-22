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
        var page = Path.Combine(root, "wwwroot", AuthPagesEndpointExtensions.PageFile);
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        File.WriteAllText(page, "auth pages");
        File.WriteAllText(Path.Combine(root, "wwwroot", "index.html"), "app");
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("/Identity/login", "auth pages")]
    [InlineData("/identity/login?ReturnUrl=%2F", "auth pages")]
    [InlineData("/Identity/Auth/AuthCode?AppId=x", "auth pages")]
    [InlineData("/Identity/device", "auth pages")]
    [InlineData("/Identity/ResetPassword", "auth pages")]
    [InlineData("/Identity/ResetPassword/abc", "auth pages")]
    [InlineData("/Identity/VerifyEmail", "auth pages")]
    [InlineData("/Identity/SendResetPasswordLink", "auth pages")]
    [InlineData("/Identity/SendEmailVerificationLink", "auth pages")]
    [InlineData("/Identity/Profile", "app")]
    [InlineData("/products", "app")]
    public async Task Sign_in_addresses_get_the_auth_pages_and_the_rest_get_the_app(string path, string expected)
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
