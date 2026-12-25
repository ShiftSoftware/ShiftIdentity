using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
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
/// and with a database that fails answered as everywhere in the authority.
/// </summary>
internal sealed class AuthorityAnswerFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            var result = await next(context);

            return result is IValueHttpResult { Value: RefusedAnswer refused }
                ? AdmissionEndpoints.Result(new AuthenticationRefused(
                    (AuthenticationFailure)refused.Code,
                    (PasswordPolicyFailure?)refused.PasswordFailure))
                : result;
        }
        catch (AuthorityAnswerException e)
        {
            return AdmissionEndpoints.Result(e.Answer);
        }
        catch (Exception e) when (AdmissionRules.RefusalOf(e) is not null)
        {
            return AdmissionEndpoints.Result(AdmissionRules.RefusalOf(e)!);
        }
    }
}
