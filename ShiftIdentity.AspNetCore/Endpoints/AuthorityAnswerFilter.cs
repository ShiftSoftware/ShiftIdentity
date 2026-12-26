using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>An answer of the authority that ends a ready-made endpoint early, most often a refusal.</summary>
internal sealed class AuthorityAnswerException(AuthOutcome answer) : Exception
{
    public AuthOutcome Answer { get; } = answer;
}

/// <summary>
/// Makes what a ready-made endpoint refuses the authority's own refusal: without the texts and the reason the package adds,
/// and with a database that fails answered as everywhere in the authority. A device's poll says it with an error code of OAuth.
/// </summary>
internal sealed class AuthorityAnswerFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            var result = await next(context);

            return result is IValueHttpResult { Value: RefusedAnswer refused }
                ? ResultOf(context, new AuthenticationRefused(
                    (AuthenticationFailure)refused.Code,
                    (PasswordPolicyFailure?)refused.PasswordFailure))
                : result;
        }
        catch (AuthorityAnswerException e)
        {
            return ResultOf(context, e.Answer);
        }
        catch (Exception e) when (AdmissionRules.RefusalOf(e) is not null)
        {
            return ResultOf(context, AdmissionRules.RefusalOf(e)!);
        }
    }

    private static IResult ResultOf(EndpointFilterInvocationContext context, AuthOutcome answer)
    {
        if (answer is not AuthenticationRefused refused || !DeviceTokenErrorFilter.IsPoll(context.HttpContext))
            return AdmissionEndpoints.Result(answer);

        // As RFC 8628 answers a poll: every refusal is a 400 with its error code, except a temporary failure, which is a 503.
        return Results.Json<AuthOutcome>(
            AuthService.DeviceRefusal(refused.Code),
            statusCode: refused.Code == AuthenticationFailure.Unavailable ? 503 : 400);
    }
}
