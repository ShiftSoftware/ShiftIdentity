using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftIdentity.Auth.Sample.Endpoints;

/// <summary>The answer of a sign-in, with a field of the sample's own. A client that does not know it passes over it.</summary>
public record CustomerSignInAnswer : SignInAnswer
{
    public CustomerSignInAnswer(SignInAnswer answer)
        : base(answer)
    {
    }

    /// <summary>A welcome in the customer's language.</summary>
    public string Greeting { get; init; } = "";
}

/// <summary>
/// <c>POST login</c> with the whole endpoint overridden: the sample's work goes around the package's, which runs in the call
/// of the base. It is for what no step covers: here a refusal, and a field more in the answer, said in the customer's
/// language through the sample's texts and the package's.
/// </summary>
public class CustomerSignIn(ILogger<CustomerSignIn> logger, ShiftAuthLocalizer localizer) : SignInEndpoint<Customer, CustomerSession>
{
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(SignInRequest request, AuthEndpointContext context)
    {
        AuthEndpointResult<SignInAnswer> result;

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

        // Not while a step is still needed.
        if (result.Answer is { Session: not null } signedIn)
        {
            result.Answer = new CustomerSignInAnswer(signedIn)
            {
                Greeting = localizer["Welcome back."],
            };
        }

        return result;
    }
}
