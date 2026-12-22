using System.Collections.Generic;

namespace ShiftSoftware.ShiftIdentity.Core;

public static class AuthPageRoutes
{
    public const string Login = Constants.IdentityRoutePreifix + "/login";
    public const string AuthCode = Constants.IdentityRoutePreifix + "/Auth/AuthCode";
    public const string Device = Constants.IdentityRoutePreifix + "/device";
    public const string ResetPassword = Constants.IdentityRoutePreifix + "/ResetPassword";
    public const string ResetPasswordWithId = Constants.IdentityRoutePreifix + "/ResetPassword/{Id}";
    public const string VerifyEmail = Constants.IdentityRoutePreifix + "/VerifyEmail";
    public const string SendResetPasswordLink = Constants.IdentityRoutePreifix + "/SendResetPasswordLink";
    public const string SendEmailVerificationLink = Constants.IdentityRoutePreifix + "/SendEmailVerificationLink";

    public static readonly IReadOnlyList<string> All =
    [
        Login,
        AuthCode,
        Device,
        ResetPassword,
        ResetPasswordWithId,
        VerifyEmail,
        SendResetPasswordLink,
        SendEmailVerificationLink,
    ];
}
