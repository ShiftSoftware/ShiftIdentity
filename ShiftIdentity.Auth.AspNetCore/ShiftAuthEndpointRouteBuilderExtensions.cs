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
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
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
    /// Every endpoint answers an <see cref="AuthAnswer"/>, whose <c>kind</c> says which one it is: the answers of
    /// ShiftIdentity's own sign-in, so one client works with both. A <see cref="ShiftEntityException"/> becomes a
    /// <see cref="RefusedAnswer"/> with its status code, its message and its additional data, and so does a request that fails
    /// its DataAnnotations. The package's texts are in the request's language (see <see cref="ShiftAuthLocalizer"/>). Mapping stops with an error when a name in the options is not an endpoint or a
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

        RequireKnownNames(registration.Endpoints, options);

        // Chosen now, so an ambiguous or wrong registration stops the host at startup, not at the first sign-in.
        _ = registration.AccountStore.Kind;

        using (var scope = app.ServiceProvider.CreateScope())
            registration.RequireReady(scope.ServiceProvider);

        var endpoints = MappedOf(registration.Endpoints, options);

        RequireMaps(app.ServiceProvider, registration, endpoints);

        // Reads the caller from the package's scheme and refuses nobody: the filter does, in the endpoints' own answer. A
        // policy the host adds to an endpoint is checked with the same caller.
        var readCaller = new AuthorizationPolicyBuilder(registration.Scheme)
            .RequireAssertion(_ => true)
            .Build();

        return MapAll(app, endpoints, options, new(readCaller, OperationAuthenticationHandler.SchemeOf(registration.Scheme)));
    }

    /// <summary>
    /// Maps the endpoints of a host's own <see cref="AuthEndpointSet"/> and returns their group. The options are those of
    /// <see cref="MapShiftAuthEndpoints"/>; who may call each endpoint is the host's to say, with
    /// <see cref="ShiftAuthEndpointOptions.Configure"/>.
    /// </summary>
    public static RouteGroupBuilder MapAuthEndpointSet(
        this IEndpointRouteBuilder app,
        AuthEndpointSet set,
        Action<ShiftAuthEndpointOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(set);

        var options = new ShiftAuthEndpointOptions();

        configure?.Invoke(options);

        RequireKnownNames(set.Registry, options);

        return MapAll(app, MappedOf(set.Registry, options), options, callers: null);
    }

    private static List<AuthEndpointDescriptor> MappedOf(AuthEndpointRegistry registry, ShiftAuthEndpointOptions options)
    {
        return registry.Endpoints
            .Where(x => options.Groups[x.Group] && options.Endpoints[x.Name])
            .Where(x => x.Replaced || !x.OnlyWhenReplaced)
            .ToList();
    }

    // Without callers the endpoints are a host's own set, whose callers, headers and exceptions are the host's.
    private static RouteGroupBuilder MapAll(
        IEndpointRouteBuilder app,
        IReadOnlyList<AuthEndpointDescriptor> endpoints,
        ShiftAuthEndpointOptions options,
        CallerPolicies? callers)
    {
        var group = app.MapGroup(options.Prefix);

        if (callers is not null)
        {
            group.AddEndpointFilter(new PrivateAnswerFilter());
            group.AddEndpointFilter(new DeviceTokenErrorFilter());
        }

        group.AddEndpointFilter(new AuthValidationEndpointFilter());

        if (callers is not null)
            group.AddEndpointFilter(new SignedInEndpointFilter());

        foreach (var endpoint in endpoints)
        {
            var route = options.Routes[endpoint.Name] ?? endpoint.DefaultRoute;
            var (request, response) = endpoint.Shape;

            var builder = (RouteHandlerBuilder)MapOneMethod
                .MakeGenericMethod(request, response)
                .Invoke(null, [group, endpoint, route, callers is not null])!;

            if (endpoint.SignedIn && callers is not null)
                builder.RequireAuthorization(callers.AccessToken).WithMetadata(new SignedInEndpointMetadata());

            if (endpoint.Continues.Count > 0 && callers is not null)
                builder.RequireAuthorization(OperationAuthenticationHandler.PolicyFor(callers.OperationScheme, endpoint.Continues));

            if (options.Conventions.TryGetValue(endpoint.Name, out var conventions))
            {
                foreach (var convention in conventions)
                    convention(builder);
            }
        }

        return group;
    }

    private static RouteHandlerBuilder MapOne<TRequest, TResponse>(
        RouteGroupBuilder group,
        AuthEndpointDescriptor endpoint,
        string route,
        bool readyMade)
        where TRequest : class
    {
        var endpointType = endpoint.EndpointType;

        Task<IResult> Run(TRequest request, HttpContext http)
        {
            return readyMade
                ? RunAnsweringExceptionsAsync<TRequest, TResponse>(endpointType, request, http)
                : RunAsync<TRequest, TResponse>(endpointType, request, http);
        }

        RouteHandlerBuilder builder;

        if (typeof(TRequest) == typeof(AuthNoRequest))
        {
            // Cast to Delegate: a lambda over HttpContext alone would otherwise bind as a RequestDelegate and drop the result.
            builder = group.MapMethods(route, [endpoint.Method],
                (Delegate)((HttpContext http) => Run((TRequest)(object)AuthNoRequest.Instance, http)));
        }
        else
        {
            builder = group.MapMethods(route, [endpoint.Method],
                ([FromBody] TRequest request, HttpContext http) => Run(request, http));
        }

        builder.WithMetadata(new ShiftAuthEndpointMetadata(endpoint.Name, endpoint.Group));

        if (readyMade && typeof(TResponse) == typeof(AuthNoAnswer))
        {
            builder.Produces(StatusCodes.Status302Found);
        }
        else if (readyMade)
        {
            builder
                .Produces(endpoint.SuccessStatus, typeof(TResponse))
                .Produces(StatusCodes.Status400BadRequest, typeof(RefusedAnswer));
        }

        return builder;
    }

    private static async Task<IResult> RunAsync<TRequest, TResponse>(
        Type endpointType,
        TRequest request,
        HttpContext http)
        where TRequest : class
    {
        var endpoint = (AuthEndpoint<TRequest, TResponse>)ActivatorUtilities.GetServiceOrCreateInstance(http.RequestServices, endpointType);

        var result = await endpoint.HandleAsync(request, new AuthEndpointContext(http));

        return result.ToHttp();
    }

    private static async Task<IResult> RunAnsweringExceptionsAsync<TRequest, TResponse>(
        Type endpointType,
        TRequest request,
        HttpContext http)
        where TRequest : class
    {
        try
        {
            return await RunAsync<TRequest, TResponse>(endpointType, request, http);
        }
        catch (ShiftEntityException exception)
        {
            return AuthEndpointResult<TResponse>.Refused(exception).ToHttp();
        }
        catch (Exception exception) when (exception
            is AuthThrottleUnavailableException
            or AuthSessionUnavailableException
            or PhoneCodeUnavailableException
            or EmailCodeUnavailableException)
        {
            var refusal = http.RequestServices.GetRequiredService<AuthAnswers>().Refuse(AuthResultCode.Unavailable);

            return AuthEndpointResult<TResponse>.Refused(refusal).ToHttp();
        }
    }

    private static void RequireKnownNames(AuthEndpointRegistry registry, ShiftAuthEndpointOptions options)
    {
        var unknown = options.Routes.Values.Keys
            .Concat(options.Conventions.Keys)
            .Concat(options.Endpoints.Values.Keys)
            .Where(x => !registry.HasName(x))
            .Select(x => $"endpoint '{x}'")
            .Concat(options.Groups.Values.Keys
                .Where(x => !registry.HasGroup(x))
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

    // How a ready-made endpoint reads its caller: the policy of the access tokens, and the scheme of the handles.
    private sealed record CallerPolicies(AuthorizationPolicy AccessToken, string OperationScheme);
}

/// <summary>On every ready-made auth endpoint: its name and group, for a host's filter or OpenAPI transformer to read.</summary>
public sealed record ShiftAuthEndpointMetadata(string Name, string Group);
