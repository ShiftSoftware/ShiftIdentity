using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and responses of the account endpoints: register, sign in, refresh, log out and the signed-in account.
// They are open records: a host adds its own fields in a derived record, and the endpoints bind and answer with it.
// The package reads and writes only the members declared here. Every request is IShiftEntityValidatable, so ShiftEntity's
// minimal API validation checks its DataAnnotations and answers a failure the way it answers a DTO's.

/// <summary>Creates an account. A host derives from it to add its own fields.</summary>
public record RegisterRequest : IShiftEntityValidatable
{
    /// <summary>The account's phone number; the host's rules say whether it is required.</summary>
    [MaxLength(32)]
    public string? Phone { get; init; }

    /// <summary>The account's email address; the host's rules say whether it is required.</summary>
    [MaxLength(256)]
    [EmailAddress]
    public string? Email { get; init; }

    /// <summary>
    /// The new account's password: required when the host signs in with passwords, and refused when it does not. Read by the
    /// package only: it is never mapped onto the account.
    /// </summary>
    [MaxLength(1024)]
    public string? Password { get; init; }

    /// <summary>
    /// The code sent to the phone or the email to prove it (<see cref="CodePurpose.Register"/>): required when the host takes
    /// no passwords, and otherwise the account's to give. With both a phone and an email, it is the code sent to the phone, or
    /// the one sent to the email when none was sent to the phone. Read by the package only.
    /// </summary>
    [MaxLength(16)]
    public string? Code { get; init; }

    /// <summary>The device's own ID, when the app has one, kept on the session. Read by the package only.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}

/// <summary>Signs in with an identifier (a username, an email or a phone, as the host accepts) and a password.</summary>
public record SignInRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(256)]
    public string Identifier { get; init; } = "";

    [Required]
    [MaxLength(1024)]
    public string Password { get; init; } = "";

    /// <summary>The device's own ID, when the app has one, kept on the session.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}

/// <summary>Gets new tokens for a session.</summary>
public record RefreshRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(4096)]
    public string RefreshToken { get; init; } = "";
}

/// <summary>Ends the session this refresh token belongs to.</summary>
public record LogOutRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(4096)]
    public string RefreshToken { get; init; } = "";
}

/// <summary>
/// Changes the signed-in account. It has no member of its own: a host derives from it and adds the fields a person may
/// change on their own account, and only those are ever written. The phone, the email and the password have endpoints of
/// their own.
/// </summary>
public record UpdateAccountRequest : IShiftEntityValidatable;

/// <summary>An account, as the endpoints answer it. A host derives from it to add its own fields.</summary>
public record AccountResponse
{
    /// <summary>The account's ID, encoded as the host encodes keys.</summary>
    public string ID { get; set; } = "";

    public string? Phone { get; set; }

    public string? Email { get; set; }
}

/// <summary>The answer of a registration: the new account, and its first session when it may sign in already.</summary>
/// <typeparam name="TAccount">The answer for the account.</typeparam>
public record RegisterResponse<TAccount>
    where TAccount : AccountResponse
{
    public TAccount Account { get; set; } = default!;

    /// <summary>
    /// The tokens; null when the account cannot sign in yet, for example until it has proven its phone or email.
    /// </summary>
    public SessionResponse? Session { get; set; }
}

/// <summary>A session's tokens.</summary>
public record SessionResponse
{
    public string AccessToken { get; set; } = "";

    public DateTimeOffset AccessTokenExpiresAt { get; set; }

    public string RefreshToken { get; set; } = "";

    /// <summary>When the refresh token stops working at the latest; null when the host sets no limit.</summary>
    public DateTimeOffset? RefreshTokenExpiresAt { get; set; }

    /// <summary>The tokens a sign-in, a refresh or signing out the other devices issued.</summary>
    public static SessionResponse From(AuthTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        return new()
        {
            AccessToken = tokens.AccessToken,
            AccessTokenExpiresAt = tokens.AccessTokenExpiresAt,
            RefreshToken = tokens.RefreshToken,
            RefreshTokenExpiresAt = tokens.RefreshTokenExpiresAt,
        };
    }
}

/// <summary>Where a sign-in stands.</summary>
public enum SignInStep
{
    /// <summary>Signed in: the answer has the session's tokens.</summary>
    SignedIn = 1,

    /// <summary>The account also needs a code of its authenticator: send it with the pending value.</summary>
    Mfa = 2,

    /// <summary>The account must set a new password before it signs in: send one with the pending value.</summary>
    ChangePassword = 3,
}

/// <summary>
/// The answer of a sign-in. A step that is not finished is not an error: it carries no tokens, and a value that the next
/// call sends to go on.
/// </summary>
public record SignInResponse
{
    public SignInStep Step { get; set; }

    /// <summary>The tokens, when <see cref="Step"/> is <see cref="SignInStep.SignedIn"/>.</summary>
    public SessionResponse? Session { get; set; }

    /// <summary>What the next step sends back, when the sign-in is not finished.</summary>
    public string? Pending { get; set; }
}
