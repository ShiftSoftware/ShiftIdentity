using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// Says that a provider is off before anything of the request is checked: the start refuses, and the address of the return is not
/// there. A completion does not need it, as its handle names the provider.
/// </summary>
internal sealed class ProviderOffFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var endpoint = http.GetEndpoint()?.Metadata.GetMetadata<ShiftAuthEndpointMetadata>()?.Name;

        // Without a body there is no request, and the framework answers that itself.
        if (endpoint is not (AuthEndpoints.StartProviderSignIn or AuthEndpoints.ProviderCallback) || context.Arguments[0] is null)
            return next(context);

        // The route also takes the name in capitals, and no provider has that name.
        if (ProviderSignIn.FromRouteName(http.GetRouteValue("provider") as string) is { } provider &&
            http.RequestServices.GetRequiredService<IdentityAdmissionServices>().Provider(provider) is not null)
            return next(context);

        return ValueTask.FromResult<object?>(endpoint == AuthEndpoints.ProviderCallback
            ? Results.NotFound()
            : AdmissionEndpoints.Result(AdmissionRules.Refuse(AuthenticationFailure.ClientDenied)));
    }
}
