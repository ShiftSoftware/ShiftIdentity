using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using SignOutOtherDevicesRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.SignOutOtherDevicesRequest;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// The authority's routes that ShiftIdentity.Auth.AspNetCore has a ready-made endpoint for, mapped through that package
/// under the same names. Signing out and the devices are the package's own endpoint classes, on the authority's
/// <see cref="IdentityEndpointHost"/> and flows. The others are still classes of the authority, whose body is an
/// <see cref="AuthOutcome"/>.
/// </summary>
internal static class AuthoritySignInEndpoints
{
    private static readonly AuthEndpointSet Set = new AuthEndpointSet()
        .Add<LoginEndpoint>(AuthEndpoints.SignIn, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Login)
        .Add<LoginMfaEndpoint>(AuthEndpoints.SignInMfa, AuthEndpointGroups.Account, "POST", IdentityV2Routes.LoginMfa)
        .Add<RefreshEndpoint>(AuthEndpoints.Refresh, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Refresh)
        .Add<SignOutEndpoint<User, UserSession>>(AuthEndpoints.SignOut, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Logout)
        .Add<SessionsEndpoint<User, UserSession>>(AuthEndpoints.Sessions, AuthEndpointGroups.Sessions, "GET", IdentityV2Routes.Sessions)
        .Add<SignOutSessionEndpoint<User, UserSession>>(AuthEndpoints.SignOutSession, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOut)
        .Add<IdentitySignOutOthersEndpoint>(AuthEndpoints.SignOutOthers, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOutOthers)
        .Add<MfaStatusEndpoint>(AuthEndpoints.MfaStatus, AuthEndpointGroups.Mfa, "GET", IdentityV2Routes.Mfa)
        .Add<TurnOffMfaEndpoint>(AuthEndpoints.MfaTurnOff, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaTurnOff);

    /// <summary>Adds what the ready-made endpoint classes run on, for the authority's users.</summary>
    internal static void AddAuthoritySignInEndpoints(this IServiceCollection services)
    {
        services.AddScoped<IdentityEndpointHost>();
        services.AddScoped<AuthEndpointHost<User, UserSession>>(x => x.GetRequiredService<IdentityEndpointHost>());

        services.AddScoped<AuthSignOutFlow<User, UserSession>, IdentitySignOutFlow>();
        services.AddScoped<AuthDevicesFlow<User, UserSession>, IdentityDevicesFlow>();
    }

    /// <summary>Maps them under the authority's own group, whose filter and address they share.</summary>
    internal static void MapAuthoritySignInEndpoints(this RouteGroupBuilder group, bool sessionRoutes)
    {
        // Around the package's own filter, so its refusal of a bad request is the authority's too.
        var signIn = group.MapGroup("");

        signIn.AddEndpointFilter(new AuthorityAnswerFilter());

        signIn.MapAuthEndpointSet(Set, options =>
        {
            options.Prefix = "";

            // Devices are stored only while refresh tokens rotate.
            options.Groups[AuthEndpointGroups.Sessions] = sessionRoutes;
            options.Endpoints[AuthEndpoints.SignOut] = sessionRoutes;

            options.Configure(AuthEndpoints.SignInMfa, x => x.RequireAuthorization("IdentityLoginContinuation"));
        });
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

/// <summary>
/// The ready-made endpoint, and its answer while refresh tokens do not rotate. A host maps no device route then; the tests do.
/// </summary>
internal sealed class IdentitySignOutOthersEndpoint(IdentityAdmissionServices services, IdentityEndpointHost host)
    : SignOutOthersEndpoint<User, UserSession>
{
    protected override async Task CheckAsync(SignOutOtherDevicesRequest request, AuthEndpointContext context)
    {
        if (services.Options.RotateRefreshTokens)
            return;

        var caller = await host.SignedInAsync(context);

        var refusal = await services.Store.AdmitAsync(
            caller.Device.AccountID,
            null,
            services.Client,
            unit => Task.FromResult(AdmissionRules.SignedInRefusal(services, unit, host.SignedIn)),
            context.CancellationToken);

        // No device is stored, so none is signed out.
        throw new AuthorityAnswerException(refusal ?? (AuthOutcome)new DevicesSignedOut(0));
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
