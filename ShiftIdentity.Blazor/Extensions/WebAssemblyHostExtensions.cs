using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using System.Net.Http.Headers;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class WebAssemblyHostExtensions
{
    /// <summary>
    /// Renews the stored session now, and then every <paramref name="everySeconds"/> seconds while this tab is visible,
    /// through the Identity host's v2 refresh address. Each renewal also records the user's last activity there.
    /// </summary>
    /// <exception cref="IdentityHostUpgradeRequiredException">
    /// The Identity host has no v2 refresh address: it runs an older release, or its authority is off. The app stops
    /// here, before it runs, with an error that says so.
    /// </exception>
    public static async Task<WebAssemblyHost> RefreshTokenAsync(this WebAssemblyHost host, int everySeconds)
    {
        if (host.Services.GetRequiredService<ShiftIdentityBlazorOptions>().UseLoginJs)
        {
            // Login JS renews before the token runs out and on this interval, while the tab is visible.
            var loginJs = host.Services.GetRequiredService<LoginJsSession>();
            loginJs.RenewEvery(Math.Max(10, everySeconds));
            await loginJs.StartAsync();
            await host.Services.GetRequiredService<IdentitySession>().RenewAsync();
            return host;
        }

        await RefreshAsync(host.Services, true);

        var timer = new System.Timers.Timer(TimeSpan.FromSeconds(everySeconds));

        timer.Elapsed += async (s, e) => await RefreshOnTimerAsync(host.Services, timer);
        timer.Enabled = true;

        return host;
    }

    internal static async Task RefreshOnTimerAsync(IServiceProvider services, System.Timers.Timer timer)
    {
        try
        {
            await RefreshAsync(services, false);
        }
        catch (IdentityHostUpgradeRequiredException error)
        {
            // The Identity host no longer has the v2 refresh address. Renewing again cannot help, so the timer stops.
            timer.Enabled = false;

            Logger(services)?.LogError(error, "{Message}", error.Message);
        }
        catch (Exception error)
        {
            // One failed renewal does not stop the timer. The next tick tries again.
            Logger(services)?.LogWarning(error, "The session renewal failed. The next tick tries again.");
        }
    }

    internal static async Task RefreshAsync(IServiceProvider services, bool firstRun)
    {
        var http = services.GetRequiredService<HttpClient>();
        var session = services.GetRequiredService<IdentitySession>();
        var messageService = services.GetRequiredService<MessageService>();

        // Skip the renewal while this tab is hidden.
        if (!firstRun && !await IsTabActive(services))
        {
            return;
        }

        var stored = await session.ReadCheckpointAsync();
        var headerToken = http.DefaultRequestHeaders.Authorization?.Parameter;

        // The default HTTP client's header holds the session this tab saw last. When another tab or window has
        // changed the stored session since then, this tab takes that session and does not renew it, so that the tabs
        // do not all renew at once.
        if (headerToken is not null && headerToken != stored.Access)
        {
            SetHeader(http, stored.Access);
            session.NotifyChangedElsewhere();

            return;
        }

        // Without a session, or with a restricted one (a password change or an MFA step), nothing is renewed. After a
        // definite refusal the session removes itself, and the app shows its sign-in page.
        if (!await session.RenewAsync())
        {
            return;
        }

        await messageService.RemoveWarningMessageAsync();

        var renewed = await session.ReadCheckpointAsync();

        SetHeader(http, renewed.Access);
    }

    private static void SetHeader(HttpClient http, string? access)
    {
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
    }

    private static ILogger? Logger(IServiceProvider services)
    {
        return services.GetService<ILoggerFactory>()?.CreateLogger(typeof(WebAssemblyHostExtensions).FullName!);
    }

    private static async Task<bool> IsTabActive(IServiceProvider services)
    {
        var js = services.GetRequiredService<IJSRuntime>();
        var visibility = await js.GetValueAsync<string>("document.visibilityState");
        return visibility == "visible";
    }
}
