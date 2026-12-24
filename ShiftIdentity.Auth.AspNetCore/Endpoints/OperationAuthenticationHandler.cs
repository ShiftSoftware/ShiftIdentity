using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// Reads the handle of a next step from <c>Authorization: Operation {handle}</c>, before the request's body. A missing or
/// unknown one is refused with 401, and one of another purpose than the endpoint's with 403, in the endpoints' own answer.
/// </summary>
internal sealed class OperationAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AuthOperations operations,
    AuthAnswers answers) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string Prefix = "Operation ";
    private const string PurposeClaim = "auth_operation_purpose";

    /// <summary>The name of the scheme beside the one of the access tokens.</summary>
    public static string SchemeOf(string accessTokens) => accessTokens + "Operation";

    /// <summary>Lets a request through that has the handle of an operation of one of these purposes.</summary>
    public static AuthorizationPolicy PolicyFor(string scheme, IEnumerable<AuthOperationPurpose> purposes)
    {
        return new AuthorizationPolicyBuilder(scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(PurposeClaim, purposes.Select(x => x.ToString()))
            .Build();
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();

        if (!header.StartsWith(Prefix, StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.NoResult());

        if (operations.Read(header[Prefix.Length..]) is not { } operation)
            return Task.FromResult(AuthenticateResult.Fail("Unknown operation."));

        Context.Features.Set(operation);

        var identity = new ClaimsIdentity([new Claim(PurposeClaim, operation.Purpose.ToString())], Scheme.Name);

        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => RefuseAsync(StatusCodes.Status401Unauthorized);

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) => RefuseAsync(StatusCodes.Status403Forbidden);

    private Task RefuseAsync(int statusCode)
    {
        Response.Headers.CacheControl = "no-store";

        var result = AuthEndpointResult<object>.Refused(answers.Refuse(AuthResultCode.StepUnknown));

        result.StatusCode = statusCode;

        return result.ToHttp().ExecuteAsync(Context);
    }
}
