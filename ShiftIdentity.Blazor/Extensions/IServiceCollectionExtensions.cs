using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net.Http;
using System.Net.Http.Headers;
using ShiftSoftware.ShiftIdentity.Blazor.Handlers;
using ShiftSoftware.ShiftIdentity.Blazor.Providers;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftwareLocalization.Identity;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class IServiceCollectionExtensions
{
    public static IServiceCollection AddShiftIdentity(this IServiceCollection services,
        string appId, string baseUrl, string frontEndBaseUrl, bool noNeedAuthCode = false, Type? localizationResource = null,
        Action<ShiftIdentityBlazorOptions>? configure = null)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        // Built up front rather than in a factory, because the token store registration below depends on it.
        var options = new ShiftIdentityBlazorOptions(appId, baseUrl, frontEndBaseUrl, noNeedAuthCode);
        configure?.Invoke(options);

        services.AddBlazoredLocalStorage();
        services.TryAddSingleton(options);
        services.TryAddScoped<CookieService>();
        services.TryAddScoped(sp => new ShiftIdentityService(sp.GetRequiredService<NavigationManager>(),
            sp.GetRequiredService<LoginJsSession>()));
        services.TryAddScoped<IShiftIdentityProvider, ShiftIdentityProvider>();

        // The client for the account screens' calls, at the identity API root. It has no bearer handler, so these calls
        // never run through TokenMessageHandlerWithAutoRefresh, which asks for one.
        services.AddScoped<ShiftIdentityHttpClient>(sp =>
        {
            var options = sp.GetRequiredService<ShiftIdentityBlazorOptions>();

            return new ShiftIdentityHttpClient
            {
                BaseAddress = ShiftIdentityHttpClient.ApiRootOf(options.BaseUrl),
            };
        });

        services.AddTransient<TokenMessageHandlerWithAutoRefresh>();

        if (options.RefreshTokenStorage == RefreshTokenStorage.Cookie)
            services.TryAddScoped<IIdentityTokenStorage, IdentityCookieStore>();
        else
            services.TryAddScoped<IIdentityTokenStorage, IdentityLocalStorageService>();

        // Login JS, which ships with this package, renews the session, signs in through Identity's page and signs out.
        services.TryAddScoped<IdentityRenewalTransport>(sp =>
            new AdmissionIdentityRenewalTransport(sp.GetRequiredService<ShiftIdentityHttpClient>()));
        services.TryAddScoped<LoginJsSession>();
        services.TryAddScoped(sp => new IdentitySession(sp.GetRequiredService<IIdentityTokenStorage>(),
            sp.GetRequiredService<IdentityRenewalTransport>(), sp.GetRequiredService<LoginJsSession>()));

        services.AddScoped<MessageService>();

        services.TryAddScoped<AuthenticationStateProvider, ShiftIdentityAuthStateProvider>();
        services.AddTransient<TokenMessageHandler>();
        services.AddAuthorizationCore();

        // Register localizer
        if (localizationResource is null)
            services.AddTransient(x => new ShiftIdentityLocalizer(x, typeof(Resource)));
        else
            services.AddTransient(x => new ShiftIdentityLocalizer(x, localizationResource));

        return services;
    }
}
