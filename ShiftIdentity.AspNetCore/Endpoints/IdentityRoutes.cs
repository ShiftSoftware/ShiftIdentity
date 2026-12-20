using ShiftSoftware.ShiftIdentity.Core;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

[TypeScriptModel]
internal static class IdentityV2Routes
{
    public const string Base = "api/identity/v2";

    public const string Login = "login";
    public const string LoginMfa = "login/mfa";
    public const string Refresh = "refresh";
    public const string AppCode = "app-code";
    public const string AppCodeToken = "app-code/token";

    public const string AdminConfirmation = "admin-confirmation";
    public const string AdminConfirmationPassword = "admin-confirmation/password";
    public const string AdminConfirmationMfa = "admin-confirmation/mfa";
    public const string AdminConfirmationProviderStart = "admin-confirmation/provider/start";
    public const string AdminConfirmationProviderComplete = "admin-confirmation/provider/complete";

    public const string PasswordChange = "password-change";
    public const string PasswordChangePassword = "password-change/password";
    public const string PasswordChangeComplete = "password-change/complete";
    public const string PasswordChangeMfa = "password-change/mfa";
    public const string OperationsCancel = "operations/cancel";

    public const string Mfa = "mfa";
    public const string MfaStart = "mfa/start";
    public const string MfaPassword = "mfa/password";
    public const string MfaExisting = "mfa/existing";
    public const string MfaConfirm = "mfa/confirm";
    public const string MfaTurnOff = "mfa/turn-off";
    public const string MfaRecover = "mfa/recover";
    public const string MfaRecoveryCode = "mfa/recovery-code";

    public const string PasswordResetRequest = "password-reset/request";
    public const string EmailVerificationRequest = "email-verification/request";
    public const string EmailVerificationRequestCurrent = "email-verification/request-current";
    public const string PasswordResetAdmin = "password-reset/admin";
    public const string EmailVerificationAdmin = "email-verification/admin";

    public const string AdminPassword = "admin/password";
    public const string AdminUsername = "admin/username";
    public const string AdminEmail = "admin/email";
    public const string AdminStatus = "admin/status";
    public const string AdminMfaTurnOff = "admin/mfa/turn-off";

    public const string SecurityLinkOpen = "security-link/open";
    public const string PasswordResetComplete = "password-reset/complete";
    public const string EmailVerificationComplete = "email-verification/complete";

    public const string Providers = "providers";
    public const string ProvidersStart = "providers/{provider:regex(^microsoft$|^google$)}/start";
    public const string ProvidersCallback = "providers/{provider:regex(^microsoft$|^google$)}/callback";
    public const string ProvidersLinks = "providers/links";
    public const string ProvidersLinksByUserKey = "providers/links/{userKey}";
    public const string ProvidersComplete = "providers/{provider:regex(^microsoft$|^google$)}/complete";

    public const string DeviceAuthorize = "device/authorize";
    public const string DeviceToken = "device/token";
    public const string Device = "device/{userCode}";
    public const string DeviceApprove = "device/approve";
    public const string DeviceDeny = "device/deny";

    public const string Sessions = "sessions";
    public const string SessionsByUserKey = "sessions/{userKey}";
    public const string SessionsSignOut = "sessions/sign-out";
    public const string SessionsSignOutOthers = "sessions/sign-out-others";
    public const string AdminSessionsSignOut = "admin/sessions/sign-out";
    public const string AdminSessionsSignOutEverywhere = "admin/sessions/sign-out-everywhere";
    public const string Logout = "logout";
}

[TypeScriptModel]
internal static class IdentityAuthRoutes
{
    public const string Refresh = "api/Auth/Refresh";
    public const string AuthCode = "api/Auth/AuthCode";
    public const string TokenWithAppIdOnly = "api/Auth/TokenWithAppIdOnly";
}
