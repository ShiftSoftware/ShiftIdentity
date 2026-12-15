using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>What <c>AddShiftAuthEndpoints</c> is told: set in its callback.</summary>
public sealed class ShiftAuthOptions<TAccount>
    where TAccount : class, IAuthAccount
{
    internal Type? AccountStoreType { get; private set; }

    /// <summary>
    /// The account store the endpoints use, in place of the one chosen for the account: the host's repository for it,
    /// a plain ShiftRepository, or the EF store. Derive from <see cref="ShiftRepositoryAccountStore{TAccount, TListDTO, TViewDTO}"/>
    /// to keep the repository and change one step. The class is created for each request from the request's services.
    /// </summary>
    public ShiftAuthOptions<TAccount> UseAccountStore<TStore>()
        where TStore : class, IAuthAccountStore<TAccount>
    {
        AccountStoreType = typeof(TStore);

        return this;
    }
}

/// <summary>What <c>AddShiftAuthEndpoints</c> returns, to change the endpoints it registered.</summary>
public sealed class ShiftAuthEndpointsBuilder
{
    internal ShiftAuthEndpointsBuilder(IServiceCollection services, ShiftAuthRegistration registration)
    {
        Services = services;
        Registration = registration;
    }

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    internal ShiftAuthRegistration Registration { get; }

    /// <summary>
    /// Handles the endpoint that <typeparamref name="TEndpoint"/> handles with <typeparamref name="TReplacement"/>: a class
    /// that derives from it, or that closes the same generic endpoint class with the host's own request and response
    /// types. Its route, group and configuration stay the endpoint's.
    /// </summary>
    public ShiftAuthEndpointsBuilder Replace<TEndpoint, TReplacement>()
        where TEndpoint : class
        where TReplacement : class
    {
        Registration.Endpoints.Replace(typeof(TEndpoint), typeof(TReplacement));

        return this;
    }

    // For the package's own groups as each stage adds them, and for the tests.
    internal ShiftAuthEndpointsBuilder Add(string name, string group, string method, string route, Type endpointType)
    {
        Registration.Endpoints.Add(new(name, group, method, route, endpointType));

        return this;
    }
}

/// <summary>One <c>AddShiftAuthEndpoints</c> call: the types it was made for, its endpoints and its account store.</summary>
internal sealed class ShiftAuthRegistration
{
    public ShiftAuthRegistration(Type dbContextType, Type accountType, Type sessionType, AccountStoreSelection accountStore)
    {
        DbContextType = dbContextType;
        AccountType = accountType;
        SessionType = sessionType;
        AccountStore = accountStore;
    }

    public Type DbContextType { get; }

    public Type AccountType { get; }

    public Type SessionType { get; }

    public AuthEndpointRegistry Endpoints { get; } = new();

    public AccountStoreSelection AccountStore { get; }
}
