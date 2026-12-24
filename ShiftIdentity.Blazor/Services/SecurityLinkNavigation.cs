namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public static class SecurityLinkNavigation
{
    public static string ResetLink(string grant) => "Identity/ResetPassword#grant=" + Uri.EscapeDataString(grant) + "&purpose=PasswordResetManual";
    public const string LoginAfterCancel = "Identity/login?securityLink=cancelled";
}
