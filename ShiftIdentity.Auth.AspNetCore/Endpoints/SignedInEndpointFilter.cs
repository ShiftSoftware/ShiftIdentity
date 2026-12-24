using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// Refuses a call to a signed-in endpoint whose access token is missing, wrong or expired: 400 with
/// <see cref="AuthResultCode.SessionUnknown"/>, before any step of the endpoint.
/// </summary>
internal sealed class SignedInEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        var signedIn = http.GetEndpoint()?.Metadata.GetMetadata<SignedInEndpointMetadata>() is not null;

        if (!signedIn || http.User.Identity?.IsAuthenticated == true)
            return await next(context);

        var refusal = http.RequestServices.GetRequiredService<AuthAnswers>().Refuse(AuthResultCode.SessionUnknown);

        return AuthEndpointResult<object>.Refused(refusal).ToHttp();
    }
}

/// <summary>On an endpoint that takes a signed-in caller.</summary>
internal sealed class SignedInEndpointMetadata;

/// <summary>Keeps every answer out of caches, and the address of the page out of the requests it leads to.</summary>
internal sealed class PrivateAnswerFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var headers = context.HttpContext.Response.Headers;

        headers.CacheControl = "no-store";
        headers["Referrer-Policy"] = "no-referrer";

        return next(context);
    }
}
