namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// The endpoints' names, for <see cref="ShiftAuthEndpointOptions.Routes"/> and
/// <see cref="ShiftAuthEndpointOptions.Configure"/>.
/// </summary>
public static class AuthEndpoints
{
    /// <summary><c>POST register</c>: <see cref="Account.RegisterEndpoint{TAccount, TSession}"/>.</summary>
    public const string Register = "Register";

    /// <summary><c>POST login</c>: <see cref="Account.SignInEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignIn = "SignIn";

    /// <summary><c>POST refresh</c>: <see cref="Account.RefreshEndpoint{TAccount, TSession}"/>.</summary>
    public const string Refresh = "Refresh";

    /// <summary><c>POST logout</c>: <see cref="Account.SignOutEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignOut = "SignOut";

    /// <summary><c>GET me</c>: <see cref="Account.MeEndpoint{TAccount, TSession}"/>.</summary>
    public const string Me = "Me";

    /// <summary>
    /// <c>PUT me</c>: <see cref="Account.UpdateMeEndpoint{TAccount, TSession}"/>. Mapped once the host replaces it with the
    /// fields an account may change.
    /// </summary>
    public const string UpdateMe = "UpdateMe";

    /// <summary><c>POST login/mfa</c>: <see cref="Account.MfaSignInEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignInMfa = "SignInMfa";

    /// <summary><c>POST operations/cancel</c>: <see cref="Account.CancelOperationEndpoint{TAccount, TSession}"/>.</summary>
    public const string CancelOperation = "CancelOperation";

    /// <summary><c>POST codes/send</c>: <see cref="Codes.SendCodeEndpoint{TAccount, TSession}"/>.</summary>
    public const string SendCode = "SendCode";

    /// <summary><c>POST login/code</c>: <see cref="Account.CodeSignInEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignInCode = "SignInCode";

    /// <summary><c>POST password/forgot</c>: <see cref="Passwords.ForgotPasswordEndpoint{TAccount, TSession}"/>.</summary>
    public const string ForgotPassword = "ForgotPassword";

    /// <summary><c>POST password/reset</c>: <see cref="Passwords.ResetPasswordEndpoint{TAccount, TSession}"/>.</summary>
    public const string ResetPassword = "ResetPassword";

    /// <summary><c>POST password-change</c>: <see cref="Passwords.ChangePasswordEndpoint{TAccount, TSession}"/>.</summary>
    public const string ChangePassword = "ChangePassword";

    /// <summary><c>POST password-change/password</c>: <see cref="Passwords.ChangePasswordProofEndpoint{TAccount, TSession}"/>.</summary>
    public const string ChangePasswordProof = "ChangePasswordProof";

    /// <summary><c>POST password-change/mfa</c>: <see cref="Passwords.ChangePasswordMfaEndpoint{TAccount, TSession}"/>.</summary>
    public const string ChangePasswordMfa = "ChangePasswordMfa";

    /// <summary><c>POST password-change/complete</c>: <see cref="Passwords.ChangePasswordCompleteEndpoint{TAccount, TSession}"/>.</summary>
    public const string ChangePasswordComplete = "ChangePasswordComplete";

    /// <summary><c>GET sessions</c>: <see cref="Sessions.SessionsEndpoint{TAccount, TSession}"/>.</summary>
    public const string Sessions = "Sessions";

    /// <summary><c>POST sessions/sign-out</c>: <see cref="Sessions.SignOutSessionEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignOutSession = "SignOutSession";

    /// <summary><c>POST sessions/sign-out-others</c>: <see cref="Sessions.SignOutOthersEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignOutOthers = "SignOutOthers";

    /// <summary><c>POST providers/google</c>: <see cref="Providers.GoogleSignInEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignInGoogle = "SignInGoogle";

    /// <summary><c>POST providers/microsoft</c>: <see cref="Providers.MicrosoftSignInEndpoint{TAccount, TSession}"/>.</summary>
    public const string SignInMicrosoft = "SignInMicrosoft";

    /// <summary>
    /// <c>POST providers/{provider}/start</c>: <see cref="Providers.StartProviderSignInEndpoint{TAccount, TSession}"/>. A route of the
    /// host's own keeps <c>{provider}</c>, which is <c>google</c> or <c>microsoft</c>.
    /// </summary>
    public const string StartProviderSignIn = "StartProviderSignIn";

    /// <summary>
    /// <c>GET providers/{provider}/callback</c>: <see cref="Providers.ProviderCallbackEndpoint{TAccount, TSession}"/>. Its address is
    /// the one registered at the provider. A route of the host's own keeps <c>{provider}</c>.
    /// </summary>
    public const string ProviderCallback = "ProviderCallback";

    /// <summary>
    /// <c>POST providers/{provider}/complete</c>: <see cref="Providers.CompleteProviderSignInEndpoint{TAccount, TSession}"/>.
    /// </summary>
    public const string CompleteProviderSignIn = "CompleteProviderSignIn";

    /// <summary><c>GET mfa</c>: <see cref="Mfa.MfaStatusEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaStatus = "MfaStatus";

    /// <summary><c>POST mfa/start</c>: <see cref="Mfa.MfaStartEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaStart = "MfaStart";

    /// <summary><c>POST mfa/password</c>: <see cref="Mfa.MfaPasswordEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaPassword = "MfaPassword";

    /// <summary><c>POST mfa/existing</c>: <see cref="Mfa.MfaExistingEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaExisting = "MfaExisting";

    /// <summary><c>POST mfa/confirm</c>: <see cref="Mfa.MfaConfirmEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaConfirm = "MfaConfirm";

    /// <summary><c>POST mfa/turn-off</c>: <see cref="Mfa.MfaTurnOffEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaTurnOff = "MfaTurnOff";

    /// <summary><c>POST device/authorize</c>: <see cref="Devices.StartDeviceEndpoint{TAccount, TSession}"/>.</summary>
    public const string StartDevice = "StartDevice";

    /// <summary><c>POST device/token</c>: <see cref="Devices.PollDeviceEndpoint{TAccount, TSession}"/>.</summary>
    public const string PollDevice = "PollDevice";

    /// <summary>
    /// <c>GET device/{userCode}</c>: <see cref="Devices.DeviceEndpoint{TAccount, TSession}"/>. A route of the host's own without
    /// <c>{userCode}</c> takes the code from the query, <c>?userCode=</c>.
    /// </summary>
    public const string Device = "Device";

    /// <summary><c>POST device/approve</c>: <see cref="Devices.ApproveDeviceEndpoint{TAccount, TSession}"/>.</summary>
    public const string ApproveDevice = "ApproveDevice";

    /// <summary><c>POST device/approve-signed-in</c>: <see cref="Devices.ApproveDeviceSignedInEndpoint{TAccount, TSession}"/>.</summary>
    public const string ApproveDeviceSignedIn = "ApproveDeviceSignedIn";

    /// <summary><c>POST device/deny</c>: <see cref="Devices.DenyDeviceEndpoint{TAccount, TSession}"/>.</summary>
    public const string DenyDevice = "DenyDevice";
}

/// <summary>The groups' names, for <see cref="ShiftAuthEndpointOptions.Groups"/>.</summary>
public static class AuthEndpointGroups
{
    /// <summary>
    /// Register, sign in with every step a sign-in can ask for, refresh, sign out and the signed-in account.
    /// </summary>
    public const string Account = "Account";

    /// <summary>Sending a code, and signing in with one. Mapped while the host sends codes.</summary>
    public const string Codes = "Codes";

    /// <summary>
    /// Forgot, reset and change the password. Mapped while passwords are on; forgot and reset need the host to send codes. The
    /// steps that a sign-in can ask for, a new password among them, are in <see cref="Account"/>, so turning this group off
    /// locks out nobody who owes one.
    /// </summary>
    public const string Password = "Password";

    /// <summary>The signed-in account's devices. Mapped while refresh tokens rotate.</summary>
    public const string Sessions = "Sessions";

    /// <summary>Sign-in with Google and Microsoft. Mapped for each one the host turns on.</summary>
    public const string Providers = "Providers";

    /// <summary>
    /// The signed-in account's authenticator: status, add, replace, turn off. The sign-in step that takes a code is in
    /// <see cref="Account"/>, so turning this group off locks out nobody who has an authenticator.
    /// </summary>
    public const string Mfa = "Mfa";

    /// <summary>
    /// Signing in a device without a keyboard, with a code a phone approves. Mapped while the host has it on. The devices an
    /// account is signed in on are in <see cref="Sessions"/>.
    /// </summary>
    public const string Devices = "Devices";
}
