using Microsoft.AspNetCore.Http.Headers;
using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;

namespace ShiftIdentity.Auth.Sample.Endpoints;

/// <summary>
/// <c>POST register</c> with the sample's fields, and two of its steps changed. A step is the place for a small change: the
/// rest of the endpoint, every check included, stays the package's.
/// </summary>
/// <remarks>The class is created for each request, so it takes any service the sample registered.</remarks>
public class CustomerRegister(IConfiguration settings, ShiftAuthLocalizer localizer)
    : RegisterEndpoint<Customer, CustomerSession, CustomerRegisterRequest, CustomerProfile>
{
    private static readonly string[] Languages = ["en", "ku", "ar"];

    /// <summary>Runs first. A refusal here leaves no account, and the code the customer was sent still works later.</summary>
    protected override Task CheckAsync(CustomerRegisterRequest request, AuthEndpointContext context)
    {
        if (!settings.GetValue("Sample:RegistrationOpen", true))
        {
            // Any status, message and code of the host's own, the message in the customer's language. The code is the
            // answer's Reason.
            throw new ShiftEntityException(
                new Message(localizer["New accounts are closed for now."]),
                StatusCodes.Status403Forbidden,
                new() { ["Code"] = "RegistrationClosed" });
        }

        return Task.CompletedTask;
    }

    /// <summary>Runs after the request's fields went onto the customer, and before the customer is saved.</summary>
    protected override Task FillAccountAsync(CustomerRegisterRequest request, Customer account, AuthEndpointContext context)
    {
        if (string.IsNullOrWhiteSpace(request.PreferredLanguage))
            account.PreferredLanguage = LanguageOf(context.HttpContext.Request.GetTypedHeaders());

        return Task.CompletedTask;
    }

    // The first language the customer's device asks for that the sample has.
    private static string LanguageOf(RequestHeaders headers)
    {
        var asked = headers.AcceptLanguage
            .OrderByDescending(x => x.Quality ?? 1)
            .Select(x => x.Value.ToString().Split('-')[0].ToLowerInvariant());

        return asked.FirstOrDefault(Languages.Contains) ?? Languages[0];
    }
}
