using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>
/// Says every refusal of a device's poll as RFC 8628 does: with an error code of OAuth, and with 400, or 503 when the same poll
/// may work later. Around the others, so a request without a code is said so too.
/// </summary>
internal sealed class DeviceTokenErrorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);

        if (!IsPoll(context.HttpContext) || result is not IValueHttpResult { Value: RefusedAnswer refused })
            return result;

        refused.Error = DeviceTokenErrors.Of(refused.Code);

        return Results.Json(refused, statusCode: refused.Code == AuthFailureCode.Unavailable ? 503 : 400);
    }

    /// <summary>Whether the request is a device's poll.</summary>
    public static bool IsPoll(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ShiftAuthEndpointMetadata>()?.Name == AuthEndpoints.PollDevice;
}
