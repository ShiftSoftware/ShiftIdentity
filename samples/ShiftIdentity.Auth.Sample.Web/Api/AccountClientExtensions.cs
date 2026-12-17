using Microsoft.AspNetCore.Components.Authorization;

namespace ShiftIdentity.Auth.Sample.Web.Api;

public static class AccountClientExtensions
{
    /// <summary>
    /// The account client, and the signed-in customer for the router and the pages. The app also registers an
    /// <see cref="HttpClient"/> with the API's address, and an <see cref="ISessionStorage"/>.
    /// </summary>
    public static IServiceCollection AddAccountClient(this IServiceCollection services)
    {
        services.AddAuthorizationCore();
        services.AddCascadingAuthenticationState();

        services.AddScoped<SessionState>();
        services.AddScoped<AuthenticationStateProvider>(x => x.GetRequiredService<SessionState>());
        services.AddScoped<AccountClient>();

        return services;
    }
}
