using ShiftSoftware.ShiftIdentity.Auth.Operations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>One ready-made endpoint: its name, its group, its method and default route, and the class that handles it.</summary>
internal sealed class AuthEndpointDescriptor
{
    public AuthEndpointDescriptor(string name, string group, string method, string route, Type endpointType)
    {
        Name = name;
        Group = group;
        Method = method;
        DefaultRoute = route;
        EndpointType = endpointType;
    }

    /// <summary>The name a host uses for the endpoint's route and configuration.</summary>
    public string Name { get; }

    /// <summary>The group a host turns on or off.</summary>
    public string Group { get; }

    /// <summary>The HTTP method.</summary>
    public string Method { get; }

    /// <summary>The route under the prefix, unless the host sets its own.</summary>
    public string DefaultRoute { get; }

    /// <summary>The class that handles it: the package's, or the host's replacement.</summary>
    public Type EndpointType { get; private set; }

    /// <summary>Whether the host named its own class for it.</summary>
    public bool Replaced { get; private set; }

    /// <summary>Whether it takes a signed-in caller.</summary>
    public bool SignedIn { get; init; }

    /// <summary>What the handle it takes may be for; empty on an endpoint that takes none.</summary>
    public IReadOnlyList<AuthOperationPurpose> Continues { get; init; } = [];

    /// <summary>The status code of its success, for the OpenAPI document.</summary>
    public int SuccessStatus { get; init; } = 200;

    /// <summary>Whether it is mapped only once the host replaced it: the package's class alone has nothing to do.</summary>
    public bool OnlyWhenReplaced { get; init; }

    public void ReplaceWith(Type replacement)
    {
        EndpointType = replacement;
        Replaced = true;
    }

    /// <summary>The request and response types, read from the class's <see cref="AuthEndpoint{TRequest, TResponse}"/> base.</summary>
    public (Type Request, Type Response) Shape => ShapeOf(EndpointType)
        ?? throw new InvalidOperationException($"{EndpointType.Name} does not derive from AuthEndpoint<TRequest, TResponse>.");

    public static (Type Request, Type Response)? ShapeOf(Type type)
    {
        for (var walk = type; walk is not null; walk = walk.BaseType)
        {
            if (walk.IsGenericType && walk.GetGenericTypeDefinition() == typeof(AuthEndpoint<,>))
            {
                var arguments = walk.GetGenericArguments();

                return (arguments[0], arguments[1]);
            }
        }

        return null;
    }
}

/// <summary>The endpoints a registration holds, in the order they are mapped.</summary>
internal sealed class AuthEndpointRegistry
{
    private readonly List<AuthEndpointDescriptor> endpoints = [];

    public IReadOnlyList<AuthEndpointDescriptor> Endpoints => endpoints;

    public void Add(AuthEndpointDescriptor endpoint)
    {
        if (endpoints.Any(x => string.Equals(x.Name, endpoint.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"An auth endpoint named '{endpoint.Name}' is already registered.");

        RequireEndpointClass(endpoint.EndpointType);

        endpoints.Add(endpoint);
    }

    public bool HasName(string name)
    {
        return endpoints.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasGroup(string group)
    {
        return endpoints.Any(x => string.Equals(x.Group, group, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Hands the endpoint that <paramref name="current"/> handles to <paramref name="replacement"/>. The replacement
    /// derives from it, or closes the same generic endpoint class with the host's own request and response types.
    /// </summary>
    public void Replace(Type current, Type replacement)
    {
        var endpoint = endpoints.SingleOrDefault(x => x.EndpointType == current)
            ?? throw new InvalidOperationException(
                $"{current.Name} is not one of the registered auth endpoints, or it was already replaced.");

        RequireEndpointClass(replacement);

        if (!Replaces(current, replacement))
            throw new InvalidOperationException(
                $"{replacement.Name} cannot replace {current.Name}: it must derive from {current.Name}, " +
                $"or from the same generic endpoint class with other type arguments.");

        endpoint.ReplaceWith(replacement);
    }

    /// <summary>Hands the one endpoint that <paramref name="replacement"/> can handle to it.</summary>
    public void Replace(Type replacement)
    {
        RequireEndpointClass(replacement);

        var endpoint = endpoints.SingleOrDefault(x => Replaces(x.EndpointType, replacement))
            ?? throw new InvalidOperationException($"{replacement.Name} does not derive from one of the registered auth endpoints.");

        if (endpoint.Replaced)
        {
            throw new InvalidOperationException(
                $"The endpoint '{endpoint.Name}' was already replaced with {endpoint.EndpointType.Name}.");
        }

        endpoint.ReplaceWith(replacement);
    }

    private static bool Replaces(Type current, Type replacement)
    {
        if (current.IsAssignableFrom(replacement))
            return true;

        return DefinitionsOf(current).Intersect(DefinitionsOf(replacement)).Any();
    }

    // The generic endpoint classes a type is or derives from, below the base of every endpoint.
    private static IEnumerable<Type> DefinitionsOf(Type type)
    {
        for (var walk = type; walk is not null; walk = walk.BaseType)
        {
            if (!walk.IsGenericType)
                continue;

            var definition = walk.GetGenericTypeDefinition();

            if (definition == typeof(AuthEndpoint<,>))
                yield break;

            // A base that several endpoints share says nothing about which of them a class is for.
            if (!definition.IsAbstract)
                yield return definition;
        }
    }

    private static void RequireEndpointClass(Type type)
    {
        if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
            throw new InvalidOperationException($"{type.Name} is not a class the endpoints can create.");

        if (AuthEndpointDescriptor.ShapeOf(type) is null)
            throw new InvalidOperationException($"{type.Name} does not derive from AuthEndpoint<TRequest, TResponse>.");
    }
}
