using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class WebAssemblyHostExtensions
{
    [Obsolete("The session renews by itself. Remove this call.")]
    public static Task<WebAssemblyHost> RefreshTokenAsync(this WebAssemblyHost host, int everySeconds) => Task.FromResult(host);
}
