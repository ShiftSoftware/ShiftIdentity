using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// The authority's routes that ShiftIdentity.Auth.AspNetCore has a ready-made endpoint for, mapped through that package
/// under the same names. Each class calls the authority's own services, and the body is an <see cref="AuthOutcome"/>.
/// </summary>
internal static class AuthoritySignInEndpoints
{
    private static readonly AuthEndpointSet Set = new AuthEndpointSet()
        .Add<LoginEndpoint>(AuthEndpoints.SignIn, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Login)
        .Add<LoginMfaEndpoint>(AuthEndpoints.SignInMfa, AuthEndpointGroups.Account, "POST", IdentityV2Routes.LoginMfa)
        .Add<RefreshEndpoint>(AuthEndpoints.Refresh, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Refresh)
        .Add<LogOutEndpoint>(AuthEndpoints.SignOut, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Logout)
        .Add<DevicesEndpoint>(AuthEndpoints.Sessions, AuthEndpointGroups.Sessions, "GET", IdentityV2Routes.Sessions)
        .Add<SignOutDeviceEndpoint>(AuthEndpoints.SignOutSession, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOut)
        .Add<SignOutOtherDevicesEndpoint>(AuthEndpoints.SignOutOthers, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOutOthers)
        .Add<MfaStatusEndpoint>(AuthEndpoints.MfaStatus, AuthEndpointGroups.Mfa, "GET", IdentityV2Routes.Mfa)
        .Add<TurnOffMfaEndpoint>(AuthEndpoints.MfaTurnOff, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaTurnOff);

    /// <summary>Maps them under the authority's own group, whose filter and address they share.</summary>
    internal static void MapAuthoritySignInEndpoints(this RouteGroupBuilder group, bool sessionRoutes)
    {
        group.MapAuthEndpointSet(Set, options =>
        {
            options.Prefix = "";
            options.AnswerFormat = new AuthOutcomeFormat();

            // Devices are stored only while refresh tokens rotate.
            options.Groups[AuthEndpointGroups.Sessions] = sessionRoutes;
            options.Endpoints[AuthEndpoints.SignOut] = sessionRoutes;

            options.Configure(AuthEndpoints.SignInMfa, x => x.RequireAuthorization("IdentityLoginContinuation"));
        });
    }

    /// <summary>The outcome itself as the body, its <c>kind</c> saying which one it is.</summary>
    private sealed class AuthOutcomeFormat : IAuthAnswerFormat
    {
        public IResult Write<T>(AuthEndpointResult<T> result) => Results.Json<T>(result.Body.Entity!, statusCode: result.StatusCode);

        public Type? BodyOf(Type response) => null;
    }
}

/// <summary>An endpoint whose answer is an outcome of the authority, with the status code the authority gives it.</summary>
internal abstract class AuthorityEndpoint<TRequest> : AuthEndpoint<TRequest, AuthOutcome>
    where TRequest : class
{
    public sealed override async Task<AuthEndpointResult<AuthOutcome>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var outcome = await RunAsync(request, context.HttpContext.Request, context.CancellationToken);

        return AuthEndpointResult<AuthOutcome>.Ok(outcome, AdmissionEndpoints.StatusOf(outcome));
    }

    protected abstract Task<AuthOutcome> RunAsync(TRequest request, HttpRequest http, CancellationToken ct);
}

internal sealed class LoginEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<PasswordLoginRequest>
{
    protected override Task<AuthOutcome> RunAsync(PasswordLoginRequest request, HttpRequest http, CancellationToken ct)
    {
        return AuthService.BeginLoginAsync(services, request, ct);
    }
}

internal sealed class LoginMfaEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<CompleteMfaRequest>
{
    protected override Task<AuthOutcome> RunAsync(CompleteMfaRequest request, HttpRequest http, CancellationToken ct)
    {
        // The policy let the request through, so the header is "Operation " and the handle.
        var handle = http.Headers.Authorization.ToString()[10..];

        return AuthService.CompleteLoginMfaAsync(services, handle, request, ct);
    }
}

internal sealed class RefreshEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<RenewSessionRequest>
{
    protected override Task<AuthOutcome> RunAsync(RenewSessionRequest request, HttpRequest http, CancellationToken ct)
    {
        return AuthService.RenewSignedSessionAsync(services, request, ct);
    }
}

/// <summary>Logs out by the refresh token, so it works after the access token expired.</summary>
internal sealed class LogOutEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<LogOutRequest>
{
    protected override Task<AuthOutcome> RunAsync(LogOutRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.LogOutAsync(services, request, ct);
    }
}

internal sealed class DevicesEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<AuthNoRequest>
{
    protected override Task<AuthOutcome> RunAsync(AuthNoRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.ReadDevicesAsync(services, http.Headers.Authorization, null, ct);
    }
}

internal sealed class SignOutDeviceEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<SignOutDeviceRequest>
{
    protected override Task<AuthOutcome> RunAsync(SignOutDeviceRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.SignOutDeviceAsync(services, http.Headers.Authorization, request, ct);
    }
}

internal sealed class SignOutOtherDevicesEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<SignOutOtherDevicesRequest>
{
    protected override Task<AuthOutcome> RunAsync(SignOutOtherDevicesRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.SignOutOtherDevicesAsync(services, http.Headers.Authorization, request, ct);
    }
}

internal sealed class MfaStatusEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<AuthNoRequest>
{
    protected override Task<AuthOutcome> RunAsync(AuthNoRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.ReadAuthenticatorAsync(services, http.Headers.Authorization.ToString(), ct);
    }
}

internal sealed class TurnOffMfaEndpoint(IdentityAdmissionServices services) : AuthorityEndpoint<TurnOffMfaRequest>
{
    protected override Task<AuthOutcome> RunAsync(TurnOffMfaRequest request, HttpRequest http, CancellationToken ct)
    {
        return AccountSecurityService.TurnOffOwnMfaAsync(services, http.Headers.Authorization.ToString(), request, ct);
    }
}
