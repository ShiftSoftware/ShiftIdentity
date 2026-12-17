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

    /// <summary><c>GET mfa</c>: <see cref="Mfa.MfaStatusEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaStatus = "MfaStatus";

    /// <summary><c>POST mfa/setup</c>: <see cref="Mfa.MfaSetupEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaSetup = "MfaSetup";

    /// <summary><c>POST mfa/activate</c>: <see cref="Mfa.MfaActivateEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaActivate = "MfaActivate";

    /// <summary><c>POST mfa/turn-off</c>: <see cref="Mfa.MfaTurnOffEndpoint{TAccount, TSession}"/>.</summary>
    public const string MfaTurnOff = "MfaTurnOff";
}

/// <summary>The groups' names, for <see cref="ShiftAuthEndpointOptions.Groups"/>.</summary>
public static class AuthEndpointGroups
{
    /// <summary>Register, sign in, refresh, sign out and the signed-in account.</summary>
    public const string Account = "Account";

    /// <summary>
    /// The signed-in account's authenticator: status, set up, activate, turn off. The sign-in step that takes a code is in
    /// <see cref="Account"/>, so turning this group off locks out nobody who has an authenticator.
    /// </summary>
    public const string Mfa = "Mfa";
}
