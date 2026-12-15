using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the ready-made auth endpoints.</summary>
public static class ShiftAuthServiceCollectionExtensions
{
    /// <summary>
    /// Registers the ready-made auth endpoints for <typeparamref name="TAccount"/> and its sessions; map them with
    /// <c>app.MapShiftAuthEndpoints&lt;TAccount, TSession&gt;()</c>.
    /// </summary>
    /// <remarks>
    /// The context is named once, here: every service the endpoints use gets the request's one instance of it, so a
    /// request is one unit of work. It is needed even when the host has one context, because <c>AddDbContext&lt;T&gt;()</c>
    /// registers <typeparamref name="TDbContext"/>, not <see cref="DbContext"/>. The account store is chosen when first
    /// needed: the class named with <see cref="ShiftAuthOptions{TAccount}.UseAccountStore{TStore}"/>; else the host's own
    /// ShiftRepository for the account; else, for a ShiftEntity account, a plain ShiftRepository; else the EF store.
    /// </remarks>
    /// <typeparam name="TDbContext">The host's context, whose model has the account and the package's tables.</typeparam>
    /// <typeparam name="TAccount">The host's account entity.</typeparam>
    /// <typeparam name="TSession">The host's session entity.</typeparam>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">Changes what the endpoints use.</param>
    public static ShiftAuthEndpointsBuilder AddShiftAuthEndpoints<TDbContext, TAccount, TSession>(
        this IServiceCollection services,
        Action<ShiftAuthOptions<TAccount>>? configure = null)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(x => x.ServiceType == typeof(ShiftAuthRegistration)))
            throw new InvalidOperationException("AddShiftAuthEndpoints is called once per host.");

        var options = new ShiftAuthOptions<TAccount>();

        configure?.Invoke(options);

        var accountStore = new AccountStoreSelection(services, typeof(TDbContext), typeof(TAccount), options.AccountStoreType);
        var registration = new ShiftAuthRegistration(typeof(TDbContext), typeof(TAccount), typeof(TSession), accountStore);

        services.AddSingleton(registration);
        services.AddScoped(provider => (IAuthAccountStore<TAccount>)registration.AccountStore.Create(provider));

        return new ShiftAuthEndpointsBuilder(services, registration);
    }
}
