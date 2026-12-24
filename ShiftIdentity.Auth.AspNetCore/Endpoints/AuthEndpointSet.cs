namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// Endpoints that a host handles entirely with its own classes, mapped with <c>app.MapAuthEndpointSet(set)</c>: the names,
/// the routes, the switches and the configuration of the ready-made endpoints, without their accounts and services.
/// ShiftIdentity's own sign-in is one.
/// </summary>
/// <remarks>
/// An endpoint named as a ready-made one (<see cref="AuthEndpoints"/>) does what that one does, for the host's own accounts.
/// An exception goes to the host, as from any minimal API endpoint.
/// </remarks>
public sealed class AuthEndpointSet
{
    internal AuthEndpointRegistry Registry { get; } = new();

    /// <summary>Adds the endpoint that <typeparamref name="TEndpoint"/> handles.</summary>
    /// <typeparam name="TEndpoint">The class that handles it, on <see cref="AuthEndpoint{TRequest, TResponse}"/>.</typeparam>
    /// <param name="name">Its name, for the options.</param>
    /// <param name="group">Its group, for the options.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="route">Its default route under the prefix.</param>
    public AuthEndpointSet Add<TEndpoint>(string name, string group, string method, string route)
        where TEndpoint : class
    {
        Registry.Add(new(name, group, method, route, typeof(TEndpoint)));

        return this;
    }
}
