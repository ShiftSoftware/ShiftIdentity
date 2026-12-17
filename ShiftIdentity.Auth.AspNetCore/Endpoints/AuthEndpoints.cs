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
}

/// <summary>The groups' names, for <see cref="ShiftAuthEndpointOptions.Groups"/>.</summary>
public static class AuthEndpointGroups
{
    /// <summary>Register, sign in, refresh, sign out and the signed-in account.</summary>
    public const string Account = "Account";
}
