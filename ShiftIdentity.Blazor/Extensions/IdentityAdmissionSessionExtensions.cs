using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Providers;
using ShiftSoftware.ShiftIdentity.Blazor.Services;

namespace ShiftSoftware.ShiftIdentity.Blazor.Extensions;

public static class IdentityAdmissionSessionExtensions
{
    /// <summary>
    /// Sets up the v2 session with an HTTP client and storage that the caller chooses, renewed by this package rather
    /// than by Login JS. An app that calls <c>AddShiftIdentity</c> does not need this: Login JS renews its session. Two
    /// kinds of host use it: a host without <c>AddShiftIdentity</c>, such as a server-side circuit (it keeps the session
    /// in scoped memory), and a development client that gives the session its own HTTP client.
    /// Supply a dedicated HTTP client based at the identity API root, without a bearer handler.
    /// A storage key selects isolated browser persistence; otherwise register persistence before calling this,
    /// or use the default scoped in-memory storage for server circuits.
    /// </summary>
    public static IServiceCollection AddIdentityAdmissionSession(this IServiceCollection services,
        Func<IServiceProvider, HttpClient> http, string? storageKey = null)
    {
        if (storageKey is not null)
        {
            services.AddBlazoredLocalStorage();
            services.Replace(ServiceDescriptor.Scoped<IIdentityTokenStorage>(sp => new IdentityLocalStorageService(
                sp.GetRequiredService<ILocalStorageService>(), sp.GetRequiredService<ISyncLocalStorageService>(), storageKey)));
        }
        else services.TryAddScoped<IIdentityTokenStorage, InMemoryIdentityTokenStorage>();

        services.Replace(ServiceDescriptor.Scoped<IdentityRenewalTransport>(sp => new AdmissionIdentityRenewalTransport(http(sp))));
        services.Replace(ServiceDescriptor.Scoped(sp => new IdentitySession(sp.GetRequiredService<IIdentityTokenStorage>(),
            sp.GetRequiredService<IdentityRenewalTransport>())));
        services.Replace(ServiceDescriptor.Scoped<AuthenticationStateProvider, ShiftIdentityAuthStateProvider>());
        services.AddAuthorizationCore();
        return services;
    }

    /// <summary>Renews through the session's registered transport, sharing any renewal already in progress.</summary>
    public static Task<bool> RenewAsync(this IdentitySession session) => session.RenewAsync();
}
