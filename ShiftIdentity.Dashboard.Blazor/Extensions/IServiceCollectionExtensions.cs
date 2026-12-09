
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Services;

namespace ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Extensions;

public static class IServiceCollectionExtensions
{
    public static IServiceCollection AddShiftIdentityDashboardBlazor(this IServiceCollection services, Action<ShiftIdentityDashboardBlazorOptions> shiftIdentityDashboardBlazorOptionsBuilder)
    {
        var o = new ShiftIdentityDashboardBlazorOptions();

        shiftIdentityDashboardBlazorOptionsBuilder.Invoke(o);

        services.AddShiftIdentityDashboardBlazor(o);

        return services;
    }
    public static IServiceCollection AddShiftIdentityDashboardBlazor(this IServiceCollection services, ShiftIdentityDashboardBlazorOptions shiftIdentityDashboardBlazorOptions)
    {
        services.AddSingleton(shiftIdentityDashboardBlazorOptions);

        services.AddScoped<AuthService>();
        services.AddScoped<HttpService>();
        services.AddScoped<UserManagerService>();

        services.TryAddScoped<IAdministratorConfirmation, AdministratorConfirmation>();
        services.TryAddScoped(sp => new AdministratorActionContinuation(sp.GetRequiredService<IdentitySession>(),
            sp.GetRequiredService<IAdministratorConfirmation>(), StagedAuthorityHttpClient.ApiRootOf(sp.GetRequiredService<ShiftIdentityBlazorOptions>().BaseUrl)));
        // The v2 flows of sign-in, the code page for apps and the account screens. The flow addresses the v2 routes
        // from the identity API root and sets its own bearer and operation credentials, so it gets a raw client that
        // never passes through the ordinary bearer handler. A host that registered a flow of its own keeps it.
        services.TryAddScoped(sp => new StagedAuthorityHttpClient(new AdministratorActionHandler(sp.GetRequiredService<AdministratorActionContinuation>())
            { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = StagedAuthorityHttpClient.ApiRootOf(sp.GetRequiredService<ShiftIdentityBlazorOptions>().BaseUrl)
        });
        services.TryAddScoped(sp => new AuthenticationFlow(sp.GetRequiredService<StagedAuthorityHttpClient>(), sp.GetRequiredService<IdentitySession>()));

        return services;
    }
}
