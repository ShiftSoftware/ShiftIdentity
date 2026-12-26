using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Security.Claims;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>The request an endpoint is handling.</summary>
public sealed class AuthEndpointContext
{
    /// <summary>The route value with the name of a provider.</summary>
    internal const string ProviderValue = "provider";

    internal AuthEndpointContext(HttpContext httpContext)
    {
        HttpContext = httpContext;
    }

    /// <summary>The request.</summary>
    public HttpContext HttpContext { get; }

    /// <summary>The signed-in caller; an anonymous principal on the sign-in endpoints.</summary>
    public ClaimsPrincipal User => HttpContext.User;

    /// <summary>What the request's handle continues; null on an endpoint that takes none.</summary>
    public AuthOperation? Operation => HttpContext.Features.Get<AuthOperation>();

    /// <summary>The request's services.</summary>
    public IServiceProvider Services => HttpContext.RequestServices;

    /// <summary>Cancelled when the client goes away.</summary>
    public CancellationToken CancellationToken => HttpContext.RequestAborted;

    /// <summary>The provider the request's address names, or a refusal.</summary>
    internal AuthProvider Provider => AuthProviderAddresses.Find(HttpContext.GetRouteValue(ProviderValue) as string)
        ?? throw Answers.Refuse(AuthResultCode.NotFound);

    /// <summary>The device that asks, once an endpoint has checked who is signed in.</summary>
    internal AuthSignedInDevice? SignedIn { get; set; }

    /// <summary>The package's refusals, said in the request's language.</summary>
    internal AuthAnswers Answers => Services.GetRequiredService<AuthAnswers>();
}
