using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftIdentity.Auth.Sample.Endpoints;

/// <summary>
/// <c>POST login</c> with the whole endpoint overridden: the sample's work goes around the package's, which runs in the call
/// of the base. It is for what no step covers: here a refusal, and the answer's message, said in the customer's language
/// through the sample's texts and the package's.
/// </summary>
public class CustomerSignIn(ILogger<CustomerSignIn> logger, ShiftAuthLocalizer localizer) : SignInEndpoint<Customer, CustomerSession>
{
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(SignInRequest request, AuthEndpointContext context)
    {
        AuthEndpointResult<SignInResponse> result;

        try
        {
            result = await base.HandleAsync(request, context);
        }
        catch (ShiftEntityException refusal)
        {
            // Who tried is left out: a log is read by more people than the accounts are.
            logger.LogWarning("A sign-in was refused: {Code}.", refusal.AdditionalData?.GetValueOrDefault(AuthFailure.CodeKey));

            throw;
        }

        if (result.Body.Entity?.Step == SignInStep.SignedIn)
            result.Body.Message = new Message(localizer["Welcome back."]);

        return result;
    }
}
