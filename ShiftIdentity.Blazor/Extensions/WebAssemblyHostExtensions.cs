using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Blazor.Services;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class WebAssemblyHostExtensions
{
    /// <summary>
    /// Optional: the session already renews by itself every 50 seconds. This changes the interval to
    /// <paramref name="everySeconds"/>, and renews once before the app starts.
    /// </summary>
    public static async Task<WebAssemblyHost> RefreshTokenAsync(this WebAssemblyHost host, int everySeconds)
    {
        host.Services.GetRequiredService<ShiftAuth>().RefreshSeconds = Math.Max(10, everySeconds);
        await host.Services.GetRequiredService<IdentitySession>().RenewAsync();
        return host;
    }
}
