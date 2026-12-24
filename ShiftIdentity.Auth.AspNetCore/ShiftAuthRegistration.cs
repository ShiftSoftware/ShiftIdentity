using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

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

        AddMapsOf(typeof(TReplacement));

        return this;
    }

    /// <summary>
    /// Handles the endpoint that <typeparamref name="TReplacement"/> derives from with it, as
    /// <see cref="Replace{TEndpoint, TReplacement}"/> does, without naming that endpoint.
    /// </summary>
    public ShiftAuthEndpointsBuilder Replace<TReplacement>()
        where TReplacement : class
    {
        Registration.Endpoints.Replace(typeof(TReplacement));

        AddMapsOf(typeof(TReplacement));

        return this;
    }

    /// <summary>
    /// Adds an endpoint of the host's own beside the ready-made ones: it answers and refuses as they do, and its route, its
    /// group and its configuration are set the same way.
    /// </summary>
    /// <typeparam name="TEndpoint">The class that handles it, on <see cref="AuthEndpoint{TRequest, TResponse}"/>.</typeparam>
    /// <param name="name">Its name, for the options.</param>
    /// <param name="group">Its group: one of <see cref="AuthEndpointGroups"/>, or a new one.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="route">Its default route under the prefix.</param>
    /// <param name="signedIn">Whether it takes a signed-in account: a call without one is refused before the endpoint runs.</param>
    public ShiftAuthEndpointsBuilder Add<TEndpoint>(string name, string group, string method, string route, bool signedIn = false)
        where TEndpoint : class
    {
        Registration.Endpoints.Add(new(name, group, method, route, typeof(TEndpoint)) { SignedIn = signedIn });

        AddMapsOf(typeof(TEndpoint));

        return this;
    }

    // The maps of an endpoint over the host's own types are generated into the project that declares the class. Registered
    // here, so a host writes no mapping line; a project without any has nothing to register, and a repeat changes nothing.
    private void AddMapsOf(Type endpoint)
    {
        Services.AddShiftMapper(endpoint.Assembly);
    }

    // For the tests.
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

    /// <summary>The authentication scheme of the access tokens.</summary>
    public required string Scheme { get; init; }

    /// <summary>Stops with a message when the host's account, model or settings cannot serve the endpoints.</summary>
    public required Action<IServiceProvider> RequireReady { get; init; }
}
