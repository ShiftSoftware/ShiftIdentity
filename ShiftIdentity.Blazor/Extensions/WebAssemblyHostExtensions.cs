using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Blazor.Services;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class WebAssemblyHostExtensions
{
    /// <summary>
    /// Renews the stored session now, and then before it runs out and every <paramref name="everySeconds"/> seconds while
    /// this tab is visible, through Login JS. Each renewal also records the user's last activity on the Identity host.
    /// </summary>
    public static async Task<WebAssemblyHost> RefreshTokenAsync(this WebAssemblyHost host, int everySeconds)
    {
        var loginJs = host.Services.GetRequiredService<LoginJsSession>();
        loginJs.RenewEvery(Math.Max(10, everySeconds));
        await loginJs.StartAsync();
        await host.Services.GetRequiredService<IdentitySession>().RenewAsync();
        return host;
    }
}
