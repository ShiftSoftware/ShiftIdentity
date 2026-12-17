using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using System.ComponentModel.DataAnnotations;

namespace ShiftIdentity.Auth.Sample.Endpoints;

// The sample's own fields on the package's requests and answers. The fields go between these types and the customer by
// name, with no mapping code: naming the types in the endpoint classes below is all it takes.

/// <summary>Register, with the sample's own fields beside the package's phone, email and password.</summary>
public record CustomerRegisterRequest : RegisterRequest
{
    [MaxLength(100)]
    public string? City { get; init; }

    [MaxLength(10)]
    public string PreferredLanguage { get; init; } = "en";
}

/// <summary>What a customer may change on their own account: these fields and no others.</summary>
public record CustomerUpdateRequest : UpdateAccountRequest
{
    [MaxLength(100)]
    public string? City { get; init; }

    [Required, MaxLength(10)]
    public string? PreferredLanguage { get; init; }
}

/// <summary>The customer in every answer.</summary>
public record CustomerProfile : AccountResponse
{
    public string? City { get; set; }

    public string PreferredLanguage { get; set; } = "";
}

/// <summary><c>POST register</c> with the sample's fields.</summary>
public class CustomerRegister : RegisterEndpoint<Customer, CustomerSession, CustomerRegisterRequest, CustomerProfile>;

/// <summary><c>GET me</c> with the sample's fields.</summary>
public class CustomerMe : MeEndpoint<Customer, CustomerSession, CustomerProfile>;

/// <summary><c>PUT me</c>: it is there because the sample says here which fields a customer may change.</summary>
public class CustomerUpdateMe : UpdateMeEndpoint<Customer, CustomerSession, CustomerUpdateRequest, CustomerProfile>;
