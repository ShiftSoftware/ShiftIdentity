using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using PasswordLoginRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.PasswordLoginRequest;
using SignOutOtherDevicesRequest = ShiftSoftware.ShiftIdentity.Auth.Contracts.SignOutOtherDevicesRequest;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// The authority's routes that ShiftIdentity.Auth.AspNetCore has a ready-made endpoint for, mapped through that package
/// under the same names. They are the package's own endpoint classes, on the authority's <see cref="IdentityEndpointHost"/>
/// and flows.
/// </summary>
internal static class AuthoritySignInEndpoints
{
    private static readonly AuthEndpointSet Set = new AuthEndpointSet()
        .Add<SignInEndpoint<User, UserSession, PasswordLoginRequest>>(AuthEndpoints.SignIn, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Login)
        .Add<MfaSignInEndpoint<User, UserSession>>(AuthEndpoints.SignInMfa, AuthEndpointGroups.Account, "POST", IdentityV2Routes.LoginMfa)
        .Add<CancelOperationEndpoint<User, UserSession>>(AuthEndpoints.CancelOperation, AuthEndpointGroups.Account, "POST", IdentityV2Routes.OperationsCancel)
        .Add<ChangePasswordEndpoint<User, UserSession>>(AuthEndpoints.ChangePassword, AuthEndpointGroups.Password, "POST", IdentityV2Routes.PasswordChange)
        .Add<ChangePasswordProofEndpoint<User, UserSession>>(AuthEndpoints.ChangePasswordProof, AuthEndpointGroups.Password, "POST", IdentityV2Routes.PasswordChangePassword)
        .Add<ChangePasswordMfaEndpoint<User, UserSession>>(AuthEndpoints.ChangePasswordMfa, AuthEndpointGroups.Account, "POST", IdentityV2Routes.PasswordChangeMfa)
        .Add<ChangePasswordCompleteEndpoint<User, UserSession>>(AuthEndpoints.ChangePasswordComplete, AuthEndpointGroups.Account, "POST", IdentityV2Routes.PasswordChangeComplete)
        .Add<RefreshEndpoint<User, UserSession>>(AuthEndpoints.Refresh, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Refresh)
        .Add<SignOutEndpoint<User, UserSession>>(AuthEndpoints.SignOut, AuthEndpointGroups.Account, "POST", IdentityV2Routes.Logout)
        .Add<SessionsEndpoint<User, UserSession>>(AuthEndpoints.Sessions, AuthEndpointGroups.Sessions, "GET", IdentityV2Routes.Sessions)
        .Add<SignOutSessionEndpoint<User, UserSession>>(AuthEndpoints.SignOutSession, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOut)
        .Add<IdentitySignOutOthersEndpoint>(AuthEndpoints.SignOutOthers, AuthEndpointGroups.Sessions, "POST", IdentityV2Routes.SessionsSignOutOthers)
        .Add<MfaStatusEndpoint<User, UserSession>>(AuthEndpoints.MfaStatus, AuthEndpointGroups.Mfa, "GET", IdentityV2Routes.Mfa)
        .Add<MfaStartEndpoint<User, UserSession>>(AuthEndpoints.MfaStart, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaStart)
        .Add<MfaPasswordEndpoint<User, UserSession>>(AuthEndpoints.MfaPassword, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaPassword)
        .Add<MfaExistingEndpoint<User, UserSession>>(AuthEndpoints.MfaExisting, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaExisting)
        .Add<MfaConfirmEndpoint<User, UserSession>>(AuthEndpoints.MfaConfirm, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaConfirm)
        .Add<MfaTurnOffEndpoint<User, UserSession>>(AuthEndpoints.MfaTurnOff, AuthEndpointGroups.Mfa, "POST", IdentityV2Routes.MfaTurnOff)
        .Add<StartDeviceEndpoint<User, UserSession>>(AuthEndpoints.StartDevice, AuthEndpointGroups.Devices, "POST", IdentityV2Routes.DeviceAuthorize)
        .Add<PollDeviceEndpoint<User, UserSession>>(AuthEndpoints.PollDevice, AuthEndpointGroups.Devices, "POST", IdentityV2Routes.DeviceToken)
        .Add<DeviceEndpoint<User, UserSession>>(AuthEndpoints.Device, AuthEndpointGroups.Devices, "GET", IdentityV2Routes.Device)
        .Add<ApproveDeviceEndpoint<User, UserSession>>(AuthEndpoints.ApproveDevice, AuthEndpointGroups.Devices, "POST", IdentityV2Routes.DeviceApprove)
        .Add<DenyDeviceEndpoint<User, UserSession>>(AuthEndpoints.DenyDevice, AuthEndpointGroups.Devices, "POST", IdentityV2Routes.DeviceDeny)
        .Add<StartProviderSignInEndpoint<User, UserSession>>(AuthEndpoints.StartProviderSignIn, AuthEndpointGroups.Providers, "POST", IdentityV2Routes.ProvidersStart)
        .Add<ProviderCallbackEndpoint<User, UserSession>>(AuthEndpoints.ProviderCallback, AuthEndpointGroups.Providers, "GET", IdentityV2Routes.ProvidersCallback)
        .Add<CompleteProviderSignInEndpoint<User, UserSession>>(AuthEndpoints.CompleteProviderSignIn, AuthEndpointGroups.Providers, "POST", IdentityV2Routes.ProvidersComplete);

    /// <summary>Adds what the ready-made endpoint classes run on, for the authority's users.</summary>
    internal static void AddAuthoritySignInEndpoints(this IServiceCollection services)
    {
        services.AddScoped<IdentityEndpointHost>();
        services.AddScoped<AuthEndpointHost<User, UserSession>>(x => x.GetRequiredService<IdentityEndpointHost>());

        services.AddScoped<AuthRefreshFlow<User, UserSession>, IdentityRefreshFlow>();
        services.AddScoped<AuthSignOutFlow<User, UserSession>, IdentitySignOutFlow>();
        services.AddScoped<AuthDevicesFlow<User, UserSession>, IdentityDevicesFlow>();
    }

    /// <summary>Maps them under the authority's own group, whose filter and address they share.</summary>
    internal static void MapAuthoritySignInEndpoints(this RouteGroupBuilder group, bool sessionRoutes)
    {
        // Around the package's own filter, so its refusal of a bad request is the authority's too.
        var signIn = group.MapGroup("");

        signIn.AddEndpointFilter(new AuthorityAnswerFilter());
        signIn.AddEndpointFilter(new ProviderOffFilter());

        signIn.MapAuthEndpointSet(Set, options =>
        {
            options.Prefix = "";

            // Devices are stored only while refresh tokens rotate.
            options.Groups[AuthEndpointGroups.Sessions] = sessionRoutes;
            options.Endpoints[AuthEndpoints.SignOut] = sessionRoutes;

            // A next step takes the handle of an operation, of the purposes its policy names.
            options.Configure(AuthEndpoints.SignInMfa, x => x.RequireAuthorization("IdentityLoginContinuation"));
            options.Configure(AuthEndpoints.CancelOperation, x => x.RequireAuthorization("IdentityOperation"));
            options.Configure(AuthEndpoints.ChangePasswordProof, x => x.RequireAuthorization("IdentityPasswordChange"));
            options.Configure(AuthEndpoints.ChangePasswordMfa, x => x.RequireAuthorization("IdentityPasswordChange"));
            options.Configure(AuthEndpoints.ChangePasswordComplete, x => x.RequireAuthorization("IdentityPasswordChange"));
            options.Configure(AuthEndpoints.MfaPassword, x => x.RequireAuthorization("IdentityMfaEnrollment"));
            options.Configure(AuthEndpoints.MfaExisting, x => x.RequireAuthorization("IdentityMfaReplacement"));
            options.Configure(AuthEndpoints.MfaConfirm, x => x.RequireAuthorization("IdentityNewFactor"));

            options.Configure(AuthEndpoints.ProviderCallback, x => x.WithMetadata(CountedLinkRequest.Mark));
            options.Configure(AuthEndpoints.CompleteProviderSignIn, x => x.WithMetadata(CountedLinkRequest.Mark));
        });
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
