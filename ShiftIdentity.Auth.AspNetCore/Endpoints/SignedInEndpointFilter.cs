using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// Refuses a call to a signed-in endpoint whose access token is missing, wrong or expired: 400 with
/// <see cref="AuthResultCode.SessionUnknown"/>, before the request is checked and before any step of the endpoint.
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

        var body = new ShiftEntityResponse<object>
        {
            Message = refusal.Message,
            Additional = refusal.AdditionalData,
        };

        return Results.Json(body, statusCode: refusal.HttpStatusCode);
    }
}

/// <summary>On an endpoint that takes a signed-in caller.</summary>
internal sealed class SignedInEndpointMetadata;
