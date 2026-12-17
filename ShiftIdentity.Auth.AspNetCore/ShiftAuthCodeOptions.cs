using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>
/// One-time codes by phone or email: to sign in, to register and to set a forgotten password. Off until the host names the
/// service that sends them.
/// </summary>
/// <remarks>
/// A code to sign in or to reset a password is sent only when there is an account for it, and the answer is the same either
/// way. A provider that waits for a slow service still makes the answer take longer when a message went out, and one that
/// reports a failure shows that there was something to send: one that puts the message in a queue does neither.
/// </remarks>
public sealed class ShiftAuthCodeOptions
{
    internal Type? PhoneProvider { get; private set; }

    internal Type? EmailProvider { get; private set; }

    internal bool Enabled => PhoneProvider is not null || EmailProvider is not null;

    /// <summary>The limits of phone codes. The secret is made from the refresh token key when none is set.</summary>
    public PhoneCodeOptions Phone { get; } = new();

    /// <summary>The limits of email codes. The secret is made from the refresh token key when none is set.</summary>
    public EmailCodeOptions Email { get; } = new();

    /// <summary>
    /// Turns phone codes on, sent by <typeparamref name="TProvider"/>, which is created for each request from the request's
    /// services. It needs an account that implements <see cref="IPhoneAuthAccount"/>. The purposes it is told are in
    /// <see cref="AuthCodePurposes"/>, and the number is written as the host stores numbers, spaces included.
    /// </summary>
    public ShiftAuthCodeOptions UsePhone<TProvider>()
        where TProvider : class, IPhoneCodeProvider
    {
        PhoneProvider = typeof(TProvider);

        return this;
    }

    /// <summary>
    /// Turns email codes on, sent by <typeparamref name="TProvider"/>, which is created for each request from the request's
    /// services. It needs an account that implements <see cref="IEmailAuthAccount"/>. The purposes it is told are in
    /// <see cref="AuthCodePurposes"/>.
    /// </summary>
    public ShiftAuthCodeOptions UseEmail<TProvider>()
        where TProvider : class, IEmailCodeProvider
    {
        EmailProvider = typeof(TProvider);

        return this;
    }
}

/// <summary>What the endpoints' codes are for, as the code provider is told, to choose the message's text.</summary>
public static class AuthCodePurposes
{
    /// <summary>To sign in.</summary>
    public const string SignIn = "sign-in";

    /// <summary>To register an account.</summary>
    public const string Register = "register";

    /// <summary>To set a new password without the old one.</summary>
    public const string ResetPassword = "reset-password";
}
