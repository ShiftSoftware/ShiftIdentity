using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftEntity.Web.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Reflection;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps the ready-made auth endpoints.</summary>
public static class ShiftAuthEndpointRouteBuilderExtensions
{
    private static readonly MethodInfo MapOneMethod = typeof(ShiftAuthEndpointRouteBuilderExtensions)
        .GetMethod(nameof(MapOne), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Maps the endpoints that <c>AddShiftAuthEndpoints</c> registered, under <c>api/auth</c> unless the options say
    /// otherwise, and returns their group: anything minimal API allows on a group (tags, policies, filters, the host's
    /// own endpoints beside them) goes on it.
    /// </summary>
    /// <remarks>
    /// Every endpoint answers <see cref="ShiftEntityResponse{T}"/>: a <see cref="ShiftEntityException"/> becomes its status
    /// code with its message and additional data, and a request that fails its DataAnnotations answers 400 through
    /// ShiftEntity's validation filter. Mapping stops with an error when a name in the options is not an endpoint or a
    /// group, when the account store cannot be chosen, or when the host's mapper lacks a map an endpoint needs.
    /// </remarks>
    public static RouteGroupBuilder MapShiftAuthEndpoints<TAccount, TSession>(
        this IEndpointRouteBuilder app,
        Action<ShiftAuthEndpointOptions>? configure = null)
        where TAccount : class, IAuthAccount
        where TSession : AuthSession<TSession>
    {
        ArgumentNullException.ThrowIfNull(app);

        var registration = app.ServiceProvider.GetService<ShiftAuthRegistration>()
            ?? throw new InvalidOperationException(
                "Register the auth endpoints with services.AddShiftAuthEndpoints<TDbContext, TAccount, TSession>() before mapping them.");

        if (registration.AccountType != typeof(TAccount) || registration.SessionType != typeof(TSession))
        {
            throw new InvalidOperationException(
                $"The auth endpoints were registered for {registration.AccountType.Name} and {registration.SessionType.Name}, " +
                $"not {typeof(TAccount).Name} and {typeof(TSession).Name}.");
        }

        var options = new ShiftAuthEndpointOptions();

        configure?.Invoke(options);

        RequireKnownNames(registration, options);

        // Chosen now, so an ambiguous or wrong registration stops the host at startup, not at the first sign-in.
        _ = registration.AccountStore.Kind;

        var endpoints = registration.Endpoints.Endpoints
            .Where(x => options.Groups[x.Group])
            .ToList();

        RequireMaps(app.ServiceProvider, endpoints);

        var group = app.MapGroup(options.Prefix);

        group.AddEndpointFilter<RouteGroupBuilder, ShiftEntityValidationEndpointFilter>();

        foreach (var endpoint in endpoints)
        {
            var route = options.Routes[endpoint.Name] ?? endpoint.DefaultRoute;
            var (request, response) = endpoint.Shape;

            var builder = (RouteHandlerBuilder)MapOneMethod
                .MakeGenericMethod(request, response)
                .Invoke(null, [group, endpoint, route])!;

            if (options.Conventions.TryGetValue(endpoint.Name, out var conventions))
            {
                foreach (var convention in conventions)
                    convention(builder);
            }
        }

        return group;
    }

    private static RouteHandlerBuilder MapOne<TRequest, TResponse>(RouteGroupBuilder group, AuthEndpointDescriptor endpoint, string route)
        where TRequest : class
    {
        var endpointType = endpoint.EndpointType;

        RouteHandlerBuilder builder;

        if (typeof(TRequest) == typeof(AuthNoRequest))
        {
            // Cast to Delegate: a lambda over HttpContext alone would otherwise bind as a RequestDelegate and drop the result.
            builder = group.MapMethods(route, [endpoint.Method],
                (Delegate)((HttpContext http) => RunAsync<TRequest, TResponse>(endpointType, (TRequest)(object)AuthNoRequest.Instance, http)));
        }
        else
        {
            builder = group.MapMethods(route, [endpoint.Method],
                ([FromBody] TRequest request, HttpContext http) => RunAsync<TRequest, TResponse>(endpointType, request, http));
        }

        builder.WithMetadata(new ShiftAuthEndpointMetadata(endpoint.Name, endpoint.Group));

        builder.Produces<ShiftEntityResponse<TResponse>>(StatusCodes.Status200OK);

        return builder;
    }

    private static async Task<IResult> RunAsync<TRequest, TResponse>(Type endpointType, TRequest request, HttpContext http)
        where TRequest : class
    {
        var endpoint = (AuthEndpoint<TRequest, TResponse>)ActivatorUtilities.GetServiceOrCreateInstance(http.RequestServices, endpointType);

        try
        {
            var result = await endpoint.HandleAsync(request, new AuthEndpointContext(http));

            return Results.Json(result.Body, statusCode: result.StatusCode);
        }
        catch (ShiftEntityException exception)
        {
            var body = new ShiftEntityResponse<TResponse>
            {
                Message = exception.Message,
                Additional = exception.AdditionalData,
            };

            return Results.Json(body, statusCode: exception.HttpStatusCode);
        }
    }

    private static void RequireKnownNames(ShiftAuthRegistration registration, ShiftAuthEndpointOptions options)
    {
        var unknown = options.Routes.Values.Keys
            .Concat(options.Conventions.Keys)
            .Where(x => !registration.Endpoints.HasName(x))
            .Select(x => $"endpoint '{x}'")
            .Concat(options.Groups.Values.Keys
                .Where(x => !registration.Endpoints.HasGroup(x))
                .Select(x => $"group '{x}'"))
            .Distinct()
            .ToList();

        if (unknown.Count > 0)
            throw new InvalidOperationException($"The auth endpoint options name no such {string.Join(", ", unknown)}.");
    }

    private static void RequireMaps(IServiceProvider services, IReadOnlyList<AuthEndpointDescriptor> endpoints)
    {
        using var scope = services.CreateScope();

        var required = endpoints
            .Select(x => (IAuthEndpoint)ActivatorUtilities.GetServiceOrCreateInstance(scope.ServiceProvider, x.EndpointType))
            .SelectMany(x => x.RequiredMaps)
            .Distinct()
            .ToList();

        if (required.Count == 0)
            return;

        var mapper = scope.ServiceProvider.GetService<IMapper>();

        var missing = required
            .Where(x => mapper is null || !mapper.CanMap(x.Source, x.Destination))
            .Select(x => $"{x.Source.Name} → {x.Destination.Name}")
            .ToList();

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The auth endpoints need these maps in the host's ShiftMapper mapper: {string.Join(", ", missing)}. " +
                $"Register the host's mapper with services.AddShiftMapper(), from the project that closes the endpoint classes.");
        }
    }
}

/// <summary>On every ready-made auth endpoint: its name and group, for a host's filter or OpenAPI transformer to read.</summary>
public sealed record ShiftAuthEndpointMetadata(string Name, string Group);
