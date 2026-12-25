using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and responses of the account endpoints: register, sign in, refresh, log out and the signed-in account.
// They are open records: a host adds its own fields in a derived record, and the endpoints bind and answer with it.
// The package reads and writes only the members declared here. Every request is IShiftEntityValidatable:
// the endpoints check its DataAnnotations and answer a failure per field.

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

/// <summary>Signs in with a username, an email or a phone, and a password.</summary>
public record PasswordLoginRequest : IShiftEntityValidatable
{
    /// <summary>The account's username, email or phone. The spaces around it do not count.</summary>
    [Required]
    [MaxLength(255)]
    public string Username
    {
        get;
        init => field = value?.Trim() ?? "";
    } = "";

    [Required]
    [MaxLength(1024)]
    public string Password { get; init; } = "";

    /// <summary>The challenge of the app's verifier, which a next step is proven with.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";
}

/// <summary><see cref="PasswordLoginRequest"/> to a host that keeps the devices' own IDs. A host derives from it to add its own fields.</summary>
public record SignInRequest : PasswordLoginRequest
{
    /// <summary>The device's own ID, when the app has one, kept on the session.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}

/// <summary>Gets new tokens for a session.</summary>
public record RenewSessionRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(16384)]
    public string RefreshToken { get; init; } = "";
}

/// <summary>Ends the session this refresh token belongs to.</summary>
public record LogOutRequest : IShiftEntityValidatable
{
    [Required]
    [MaxLength(16384)]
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

/// <summary>The signed-in account: <c>account</c>.</summary>
/// <typeparam name="TAccount">The answer for the account.</typeparam>
public record AccountAnswer<TAccount> : AuthAnswer
    where TAccount : AccountResponse
{
    /// <inheritdoc/>
    protected override string GetKind() => "account";

    public TAccount Account { get; set; } = default!;
}

/// <summary>A new account, and its first session when it may sign in already: <c>registered</c>.</summary>
/// <typeparam name="TAccount">The answer for the account.</typeparam>
public record RegisteredAnswer<TAccount> : AuthAnswer
    where TAccount : AccountResponse
{
    /// <inheritdoc/>
    protected override string GetKind() => "registered";

    public TAccount Account { get; set; } = default!;

    /// <summary>
    /// The tokens; null when the account cannot sign in yet, for example until it has proven its phone or email.
    /// </summary>
    public SessionTokens? Session { get; set; }
}
