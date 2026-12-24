using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShiftSoftware.ShiftEntity.Model.Validation;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

// Endpoints shaped like the package's: a class per endpoint over its own request and response, registered through the
// same internal call the package's groups use, so the mapping, the answers and the replacement are tested before the
// first real endpoint lands.

public record EchoRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(20)]
    public string Text { get; init; } = "";
}

public sealed record LongerEchoRequest : EchoRequest
{
    public string Suffix { get; init; } = "";
}

public record EchoResponse
{
    public string Text { get; set; } = "";
}

public class EchoEndpoint<TRequest> : AuthEndpoint<TRequest, EchoResponse>
    where TRequest : EchoRequest
{
    public override Task<AuthEndpointResult<EchoResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        return Task.FromResult(AuthEndpointResult<EchoResponse>.Ok(new() { Text = request.Text }));
    }
}

/// <summary>A host's override: calls the base, then changes the answer.</summary>
public sealed class LoudEcho : EchoEndpoint<EchoRequest>
{
    public override async Task<AuthEndpointResult<EchoResponse>> HandleAsync(EchoRequest request, AuthEndpointContext context)
    {
        var result = await base.HandleAsync(request, context);

        result.Body.Entity!.Text = result.Body.Entity.Text.ToUpperInvariant();

        return result;
    }
}

/// <summary>A host's endpoint over its own request type: the same generic endpoint, closed with a derived request.</summary>
public sealed class LongerEcho : EchoEndpoint<LongerEchoRequest>
{
    public override async Task<AuthEndpointResult<EchoResponse>> HandleAsync(LongerEchoRequest request, AuthEndpointContext context)
    {
        var result = await base.HandleAsync(request, context);

        result.Body.Entity!.Text += request.Suffix;

        return result;
    }
}

public sealed class UnrelatedEndpoint : AuthEndpoint<AuthNoRequest, string>
{
    public override Task<AuthEndpointResult<string>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        return Task.FromResult(AuthEndpointResult<string>.Ok("unrelated"));
    }
}

/// <summary>Refuses by throwing, as an override does.</summary>
public sealed class RefusingEndpoint : AuthEndpoint<AuthNoRequest, string>
{
    public override Task<AuthEndpointResult<string>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        throw AuthFailure.Exception(403, AuthResultCode.SignInNotAllowed, "This account cannot sign in.");
    }
}

/// <summary>Refuses by answering.</summary>
public sealed class SlowDownEndpoint : AuthEndpoint<AuthNoRequest, string>
{
    public override Task<AuthEndpointResult<string>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        return Task.FromResult(AuthEndpointResult<string>.Failed(429, AuthResultCode.TooManyAttempts, "Too many attempts."));
    }
}

/// <summary>Takes the account store from its constructor, as the account endpoints will.</summary>
public sealed class StoreEndpoint(ShiftSoftware.ShiftIdentity.Auth.Accounts.IAuthAccountStore<Customer> store) : AuthEndpoint<AuthNoRequest, string>
{
    public override Task<AuthEndpointResult<string>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        return Task.FromResult(AuthEndpointResult<string>.Ok(store.GetType().Name));
    }
}

/// <summary>Needs a map from the host's mapper, as an endpoint with extended types does.</summary>
public sealed class MappingEndpoint : EchoEndpoint<EchoRequest>
{
    internal override IEnumerable<(Type Source, Type Destination)> RequiredMaps => [(typeof(EchoRequest), typeof(Customer))];
}

/// <summary>A host's own signed-in endpoint.</summary>
public sealed class WhoEndpoint : AuthEndpoint<AuthNoRequest, long>
{
    public override Task<AuthEndpointResult<long>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        return Task.FromResult(AuthEndpointResult<long>.Ok(context.User.AccountID() ?? 0));
    }
}

/// <summary>A host's own body: the entity under <c>ok</c>, or the refusal's text under <c>no</c>.</summary>
public sealed class PlainFormat : IAuthAnswerFormat
{
    public IResult Write<T>(AuthEndpointResult<T> result)
    {
        return result.Body.Message is { } message
            ? Results.Json(new Dictionary<string, object?> { ["no"] = message.Title }, statusCode: result.StatusCode)
            : Results.Json(new Dictionary<string, object?> { ["ok"] = result.Body.Entity }, statusCode: result.StatusCode);
    }

    public Type? BodyOf(Type response) => null;
}

/// <summary>The scheme of a host's staff: the bearer token "staff".</summary>
public sealed class StaffHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.Authorization != "Bearer staff")
            return Task.FromResult(AuthenticateResult.NoResult());

        var principal = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Name, "staff")], Scheme.Name));

        return Task.FromResult(AuthenticateResult.Success(new(principal, Scheme.Name)));
    }
}
