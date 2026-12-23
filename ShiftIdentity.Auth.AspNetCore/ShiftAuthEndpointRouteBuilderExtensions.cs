using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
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
    /// code with its message and additional data, and a request that fails its DataAnnotations answers 400 in the shape of
    /// ShiftEntity's validation filter. The package's texts are in the request's language (see
    /// <see cref="ShiftAuthLocalizer"/>). Mapping stops with an error when a name in the options is not an endpoint or a
    /// group, when the account store cannot be chosen, when the account lacks what a sign-in method needs, when the
    /// context's model lacks a table, when a key or the issuer is missing, or when the host's mapper lacks a map.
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

        using (var scope = app.ServiceProvider.CreateScope())
            registration.RequireReady(scope.ServiceProvider);

        var endpoints = registration.Endpoints.Endpoints
            .Where(x => options.Groups[x.Group])
            .Where(x => x.Replaced || !x.OnlyWhenReplaced)
            .ToList();

        RequireMaps(app.ServiceProvider, registration, endpoints);

        // Reads the caller from the package's scheme and refuses nobody: the filter below does, in the endpoints' own answer.
        // A policy the host adds to an endpoint is checked with the same caller.
        var readCaller = new AuthorizationPolicyBuilder(registration.Scheme)
            .RequireAssertion(_ => true)
            .Build();

        var group = app.MapGroup(options.Prefix);

        group.AddEndpointFilter<RouteGroupBuilder, SignedInEndpointFilter>();
        group.AddEndpointFilter<RouteGroupBuilder, AuthValidationEndpointFilter>();

        foreach (var endpoint in endpoints)
        {
            var route = options.Routes[endpoint.Name] ?? endpoint.DefaultRoute;
            var (request, response) = endpoint.Shape;

            var builder = (RouteHandlerBuilder)MapOneMethod
                .MakeGenericMethod(request, response)
                .Invoke(null, [group, endpoint, route])!;

            if (endpoint.SignedIn)
                builder.RequireAuthorization(readCaller).WithMetadata(new SignedInEndpointMetadata());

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

        builder.Produces<ShiftEntityResponse<TResponse>>(endpoint.SuccessStatus);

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
            return Refused<TResponse>(exception);
        }
        catch (Exception exception) when (exception
            is AuthThrottleUnavailableException
            or AuthSessionUnavailableException
            or PhoneCodeUnavailableException
            or EmailCodeUnavailableException)
        {
            return Refused<TResponse>(http.RequestServices.GetRequiredService<AuthAnswers>().Refuse(AuthResultCode.Unavailable));
        }
    }

    private static IResult Refused<TResponse>(ShiftEntityException exception)
    {
        var body = new ShiftEntityResponse<TResponse>
        {
            Message = exception.Message,
            Additional = exception.AdditionalData,
        };

        return Results.Json(body, statusCode: exception.HttpStatusCode);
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

    // A host with a repository for the account expects its own code there to run, so writing past it is refused.
    private static void RequireTheRepositoryView(ShiftAuthRegistration registration, IUpdatesAccount endpoint)
    {
        var view = registration.AccountStore.ViewType;

        if (endpoint.ViewType == view)
            return;

        var name = endpoint.GetType().Name;

        throw new InvalidOperationException(view is null
            ? $"{name} writes the account through {endpoint.ViewType!.Name}, but the host has no repository for " +
              $"{registration.AccountType.Name}. Derive it from UpdateMeEndpoint<TAccount, TSession, TRequest, TResponse>."
            : $"{name} must write the account through the view DTO of the host's repository. Derive it from " +
              $"UpdateMeEndpoint<TAccount, TSession, TRequest, {view.Name}, TResponse>.");
    }

    private static void RequireMaps(
        IServiceProvider services,
        ShiftAuthRegistration registration,
        IReadOnlyList<AuthEndpointDescriptor> endpoints)
    {
        using var scope = services.CreateScope();

        var instances = endpoints
            .Select(x => (IAuthEndpoint)ActivatorUtilities.GetServiceOrCreateInstance(scope.ServiceProvider, x.EndpointType))
            .ToList();

        foreach (var endpoint in instances.OfType<IUpdatesAccount>())
            RequireTheRepositoryView(registration, endpoint);

        var required = instances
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
