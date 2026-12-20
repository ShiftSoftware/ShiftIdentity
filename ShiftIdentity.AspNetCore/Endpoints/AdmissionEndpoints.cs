using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// The authority's services and its api/identity/v2 routes. A host reaches them through AddShiftIdentityAuthority and
/// MapShiftIdentityAuthority (called by the dashboard registration when the authority is enabled); the fixtures call them directly.
/// </summary>
internal static class AdmissionEndpoints
{
    internal static void AddIdentityAdmissionAuthentication(this IServiceCollection services)
    {
        services.AddSingleton(sp => new IdentityMaterialProtector(
            sp.GetRequiredService<Core.ShiftIdentityConfiguration>().FactorProtection));
        services.AddHostedService<LegacyTotpMigration>();
        services.AddHostedService<AdmissionMaintenance>();
        // The legacy administrator writers find the staged authority through this registration; without it they
        // keep their direct writes. The operator is read from the current request.
        services.AddHttpContextAccessor();
        services.AddScoped<Data.Services.IUserAccountAuthority, AdmissionUserAccountAuthority>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, OperationAuthenticationHandler>(
            OperationAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorizationBuilder().AddPolicy("IdentityLoginContinuation", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim, AuthenticationOperationPurpose.Login.ToString()));
        services.AddAuthorizationBuilder().AddPolicy("IdentityPasswordChange", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim, AuthenticationOperationPurpose.PasswordChange.ToString()));
        services.AddAuthorizationBuilder().AddPolicy("IdentityOperation", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim,
                    AuthenticationOperationPurpose.Login.ToString(), AuthenticationOperationPurpose.PasswordChange.ToString(),
                    AuthenticationOperationPurpose.MfaEnrollment.ToString(), AuthenticationOperationPurpose.MfaReplacement.ToString(), AuthenticationOperationPurpose.MfaRecovery.ToString(),
                    AuthenticationOperationPurpose.AdministratorConfirmation.ToString()));
        services.AddAuthorizationBuilder().AddPolicy("IdentityMfaEnrollment", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim, AuthenticationOperationPurpose.MfaEnrollment.ToString()));
        services.AddAuthorizationBuilder().AddPolicy("IdentityMfaReplacement", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim, AuthenticationOperationPurpose.MfaReplacement.ToString()));
        services.AddAuthorizationBuilder().AddPolicy("IdentityNewFactor", policy =>
            policy.AddAuthenticationSchemes(OperationAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .RequireClaim(OperationAuthenticationHandler.PurposeClaim, AuthenticationOperationPurpose.MfaEnrollment.ToString(),
                    AuthenticationOperationPurpose.PasswordChange.ToString(), AuthenticationOperationPurpose.MfaReplacement.ToString(), AuthenticationOperationPurpose.MfaRecovery.ToString()));
    }

    /// <summary>
    /// Maps the authority's routes. <paramref name="sessionRoutes"/> maps the signed-in device routes too (the device
    /// list, its sign-outs and log out): a host maps them only while refresh tokens rotate, when devices are stored.
    /// </summary>
    internal static void MapIdentityAdmissionEndpoints(this IEndpointRouteBuilder endpoints, bool sessionRoutes)
    {
        var group = endpoints.MapGroup(IdentityV2Routes.Base).AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.HttpContext.Request.Path.Value is "/api/identity/v2/security-link/open" or "/api/identity/v2/password-reset/complete" or "/api/identity/v2/email-verification/complete"
                or "/api/identity/v2/providers/microsoft/callback" or "/api/identity/v2/providers/microsoft/complete"
                or "/api/identity/v2/providers/google/callback" or "/api/identity/v2/providers/google/complete")
            {
                var admission = context.HttpContext.RequestServices.GetRequiredService<IdentityAdmissionServices>();
                var ip = context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var key = AuthThrottleKeys.For(admission.Options.OperationKey, "link", ip);
                try
                {
                    if (!await admission.Store.ConsumeIngressAsync(key, admission.DeliveryLimits.LinkRequestsPerIpPer15Minutes,
                        TimeSpan.FromMinutes(15), context.HttpContext.RequestAborted))
                        return Result(new AuthenticationRefused(AuthenticationFailure.AttemptsExhausted));
                }
                catch (ShiftSoftware.ShiftIdentity.Data.Authentication.IdentitySecurityUnavailableException)
                { return Result(new AuthenticationRefused(AuthenticationFailure.Unavailable)); }
            }
            return await next(context);
        });
        group.MapPost(IdentityV2Routes.Login, async (PasswordLoginRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.BeginLoginAsync(services, request, ct)));
        group.MapPost(IdentityV2Routes.LoginMfa, async (CompleteMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.CompleteLoginMfaAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityLoginContinuation");
        group.MapPost(IdentityV2Routes.Refresh, async (RenewSessionRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.RenewSignedSessionAsync(services, request, ct)));
        // The redirect sign-in. Identity's page creates a one-time code for an app with Identity's own access token,
        // and the app exchanges the code for a session of its own. v2/refresh renews that session.
        group.MapPost(IdentityV2Routes.AppCode, async (
            CreateAppCodeRequest request,
            HttpContext context,
            IdentityAdmissionServices services,
            CancellationToken ct) =>
            Result(await AuthService.CreateAppCodeAsync(
                services,
                context.Request.Headers.Authorization.ToString(),
                request,
                ct)));
        group.MapPost(IdentityV2Routes.AppCodeToken, async (ExchangeAppCodeRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.ExchangeAppCodeAsync(services, request, ct)));
        group.MapPost(IdentityV2Routes.AdminConfirmation, async (StartPasswordChangeRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.BeginAdministratorConfirmationAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminConfirmationPassword, async (AdministratorPasswordProofRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ProveAdministratorPasswordAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminConfirmationMfa, async (AdministratorMfaProofRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ProveAdministratorMfaAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        // An account held to a trusted tenant confirms with a fresh Microsoft sign-in in a popup: start gives the popup's
        // address, Microsoft returns to the provider callback, and complete issues the confirmed session.
        group.MapPost(IdentityV2Routes.AdminConfirmationProviderStart, async (AdministratorProviderConfirmationRequest request, HttpContext context,
            IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.StartAdministratorProviderAsync(services, context.Request, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminConfirmationProviderComplete, async (AdministratorProviderConfirmationRequest request, HttpContext context,
            IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CompleteAdministratorProviderAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.PasswordChange, async (StartPasswordChangeRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.BeginPasswordChangeAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.PasswordChangePassword, async (PasswordChangeProofRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ProvePasswordAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityPasswordChange");
        group.MapPost(IdentityV2Routes.PasswordChangeComplete, async (CompletePasswordChangeRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CompletePasswordChangeAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityPasswordChange");
        group.MapPost(IdentityV2Routes.PasswordChangeMfa, async (CompleteMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CompleteMfaAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityPasswordChange");
        group.MapPost(IdentityV2Routes.OperationsCancel, async (CancelOperationRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CancelAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityOperation");
        group.MapGet(IdentityV2Routes.Mfa, async (HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ReadAuthenticatorAsync(services, context.Request.Headers.Authorization.ToString(), ct)));
        group.MapPost(IdentityV2Routes.MfaStart, async (StartMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.BeginMfaAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.MfaPassword, async (PasswordChangeProofRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ProveMfaPasswordAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityMfaEnrollment");
        group.MapPost(IdentityV2Routes.MfaExisting, async (CompleteMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ProveExistingFactorAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityMfaReplacement");
        group.MapPost(IdentityV2Routes.MfaConfirm, async (CompleteMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ConfirmNewFactorAsync(services, context.Request.Headers.Authorization.ToString()[10..], request, ct)))
            .RequireAuthorization("IdentityNewFactor");
        group.MapPost(IdentityV2Routes.MfaTurnOff, async (TurnOffMfaRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.TurnOffOwnMfaAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.MfaRecover, async (RecoverMfaRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.RecoverMfaAsync(services, request, ct)));
        group.MapPost(IdentityV2Routes.MfaRecoveryCode, async (IssueMfaRecoveryRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.IssueMfaRecoveryAsync(services, context.Request.Headers.Authorization.ToString(),
                request with { UserID = LinkTarget(services, request.UserID, request.UserKey), UserKey = null }, ct)));
        group.MapPost(IdentityV2Routes.PasswordResetRequest, async (RequestSecurityEmail request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.RequestSecurityEmailAsync(services, request, false, context.Connection.RemoteIpAddress?.ToString() ?? "unknown", ct)));
        group.MapPost(IdentityV2Routes.EmailVerificationRequest, async (RequestSecurityEmail request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.RequestSecurityEmailAsync(services, request, true, context.Connection.RemoteIpAddress?.ToString() ?? "unknown", ct)));
        group.MapPost(IdentityV2Routes.EmailVerificationRequestCurrent, async (RequestCurrentEmailVerification? request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.RequestCurrentEmailVerificationAsync(services, context.Request.Headers.Authorization.ToString(), ct, request?.Language)));
        group.MapPost(IdentityV2Routes.PasswordResetAdmin, async (AdminPasswordResetRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.AdminSecurityLinkAsync(services, context.Request.Headers.Authorization.ToString(), LinkTarget(services, request.UserID, request.UserKey),
                request.Manual ? AuthenticationOperationPurpose.PasswordResetManual : AuthenticationOperationPurpose.PasswordResetEmail, ct, request.Language)));
        group.MapPost(IdentityV2Routes.EmailVerificationAdmin, async (AdminEmailVerificationRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.AdminSecurityLinkAsync(services, context.Request.Headers.Authorization.ToString(), LinkTarget(services, request.UserID, request.UserKey), AuthenticationOperationPurpose.EmailVerify, ct, request.Language)));
        group.MapPost(IdentityV2Routes.AdminPassword, async (AdminSetPasswordRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.SetPasswordAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminUsername, async (AdminUsernameChangeRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ChangeUsernameAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminEmail, async (AdminEmailChangeRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ChangeEmailAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminStatus, async (AdminAccountStatusRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.SetActiveAsync(services, context.Request.Headers.Authorization.ToString(), request, ct)));
        group.MapPost(IdentityV2Routes.AdminMfaTurnOff, async (AdminMfaTurnOffRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.TurnOffAccountMfaAsync(services, context.Request.Headers.Authorization.ToString(),
                request with { UserID = LinkTarget(services, request.UserID, request.UserKey), UserKey = null }, ct)));
        group.MapPost(IdentityV2Routes.SecurityLinkOpen, async (OpenSecurityLinkRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.OpenSecurityLinkAsync(services, request, ct)));
        group.MapPost(IdentityV2Routes.PasswordResetComplete, async (CompletePasswordResetRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CompletePasswordResetAsync(services, request, ct)));
        group.MapPost(IdentityV2Routes.EmailVerificationComplete, async (CompleteEmailVerificationRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.CompleteEmailVerificationAsync(services, request, ct)));
        group.MapGet(IdentityV2Routes.Providers, (IdentityAdmissionServices services) =>
            Results.Ok(new SignInProviders(services.Microsoft is not null, services.Google is not null,
                services.TrustedTenants.Any ? services.TrustedTenants.Domains : null)));
        group.MapPost(IdentityV2Routes.ProvidersStart, (string provider, StartProviderSignInRequest request,
            HttpContext context, IdentityAdmissionServices services) =>
        {
            var signIn = ProviderSignIn.FromRouteName(provider)!.Value;
            return Result(AuthService.StartProviderSignIn(services, signIn, request, services.Provider(signIn)?.CallbackUri(context.Request) ?? ""));
        });
        // The provider returns the browser here. It always answers with a redirect to the login screen, carrying a
        // completion handle or the reason there is none in the fragment, which never reaches a server or a referrer.
        group.MapGet(IdentityV2Routes.ProvidersCallback, async (string provider, HttpContext context,
            IdentityAdmissionServices services, CancellationToken ct) =>
        {
            var signIn = ProviderSignIn.FromRouteName(provider)!.Value;
            if (services.Provider(signIn) is not { } enabled) return Results.NotFound();
            var query = context.Request.Query;
            var outcome = await AuthService.ProviderCallbackAsync(services, signIn, query["code"], query["state"],
                query["error"].Count > 0 ? (string?)query["error"] : null, enabled.CallbackUri(context.Request), ct);
            // A confirmation popup goes back to its own page, which reports to the dashboard that opened it and closes.
            if (outcome is ProviderConfirmationReturned confirmation) return Results.Redirect(enabled.ConfirmationReturnUrl(confirmation.Failure));
            return Results.Redirect(enabled.ReturnUrl((outcome as ProviderProven)?.Handle, (outcome as AuthenticationRefused)?.Code));
        });
        group.MapGet(IdentityV2Routes.ProvidersLinks, async (HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.ReadProviderLinksAsync(services, context.Request.Headers.Authorization, null, ct)));
        group.MapGet(IdentityV2Routes.ProvidersLinksByUserKey, async (string userKey, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.ReadProviderLinksAsync(services, context.Request.Headers.Authorization, userKey, ct)));
        // The handle's operation names its provider, so every provider completes the same way.
        group.MapPost(IdentityV2Routes.ProvidersComplete, async (CompleteProviderSignInRequest request,
            IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AuthService.CompleteProviderSignInAsync(services, request, ct)));
        // Device sign-in for screens: authorize, token, lookup, approve and deny.
        group.MapDeviceAuthorizationEndpoints();

        if (!sessionRoutes)
            return;

        // Signed-in devices: the account's own, an administrator's for a user, and logging out by refresh token.
        group.MapGet(IdentityV2Routes.Sessions, async (HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ReadDevicesAsync(services, context.Request.Headers.Authorization, null, ct)));
        group.MapGet(IdentityV2Routes.SessionsByUserKey, async (string userKey, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.ReadDevicesAsync(services, context.Request.Headers.Authorization, userKey, ct)));
        group.MapPost(IdentityV2Routes.SessionsSignOut, async (SignOutDeviceRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.SignOutDeviceAsync(services, context.Request.Headers.Authorization, request, ct)));
        group.MapPost(IdentityV2Routes.SessionsSignOutOthers, async (SignOutOtherDevicesRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.SignOutOtherDevicesAsync(services, context.Request.Headers.Authorization, request, ct)));
        group.MapPost(IdentityV2Routes.AdminSessionsSignOut, async (AdminSignOutDeviceRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.AdminSignOutDeviceAsync(services, context.Request.Headers.Authorization,
                request with { UserID = LinkTarget(services, request.UserID, request.UserKey), UserKey = null }, ct)));
        group.MapPost(IdentityV2Routes.AdminSessionsSignOutEverywhere, async (AdminSignOutEverywhereRequest request, HttpContext context, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.AdminSignOutEverywhereAsync(services, context.Request.Headers.Authorization,
                request with { UserID = LinkTarget(services, request.UserID, request.UserKey), UserKey = null }, ct)));
        group.MapPost(IdentityV2Routes.Logout, async (LogOutRequest request, IdentityAdmissionServices services, CancellationToken ct) =>
            Result(await AccountSecurityService.LogOutAsync(services, request, ct)));
    }

    private static long LinkTarget(IdentityAdmissionServices services, long id, string? key)
    {
        if (key is null) return id;
        if (id != 0 || key.Length is 0 or > 255) return 0;
        try { return services.HashIds.Decode<Core.DTOs.User.UserDTO>(key); }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException) { return 0; }
    }

    internal static IResult Result(AuthOutcome result) => Results.Json<AuthOutcome>(result, statusCode: result switch
    {
        AuthenticationRefused { Code: AuthenticationFailure.Unavailable } => 503,
        AuthenticationRefused { Code: AuthenticationFailure.StaleOperation } => 409,
        AuthenticationRefused { Code: AuthenticationFailure.ReauthenticationRequired } => 403,
        AuthenticationRefused => 400,
        SecurityDeliveryRequested => 202,
        _ => 200
    });
}
