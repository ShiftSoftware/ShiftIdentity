using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using System.Text.Json.Serialization;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The answers of the endpoints, one body for all of them: kind says which answer it is, and the rest is its content. They
// are the answers of ShiftIdentity's own sign-in, so one client reads both. The records are open: a host adds its own
// fields in a derived record, and a client that does not know a field passes over it.

/// <summary>An answer. <see cref="Kind"/> tells a program which one it is.</summary>
public abstract record AuthAnswer
{
    /// <summary>Which answer it is, under the fixed name <c>kind</c>.</summary>
    [JsonPropertyName("kind")]
    [JsonPropertyOrder(-1)]
    public string Kind => GetKind();

    /// <summary>
    /// What <see cref="Kind"/> says. A method, as the serializer would write a property again, under its own name, for each
    /// type that overrides it.
    /// </summary>
    protected abstract string GetKind();
}

/// <summary>
/// The answer of a sign-in: <c>session</c> with the tokens, or <c>challenge</c> with the step that is still needed.
/// </summary>
public record SignInAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => Session is null ? "challenge" : "session";

    /// <summary>The tokens, when the sign-in is complete.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionTokens? Session { get; set; }

    /// <summary>The next step, when it is not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuthChallengeStep? Challenge { get; set; }
}

/// <summary>
/// The answer of a step of a password change: <c>challenge</c> with the next step, or <c>passwordChanged</c> once the new
/// password is saved, with the session that goes on.
/// </summary>
public record PasswordChangeAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => Continuation is null ? "challenge" : "passwordChanged";

    /// <summary>The next step.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuthChallengeStep? Challenge { get; set; }

    /// <summary>What comes after the change: this device's new session.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SignInAnswer? Continuation { get; set; }
}

/// <summary>
/// The answer of a step that changes the authenticator: <c>challenge</c> with the next step, or <c>mfaChanged</c> once it is
/// on, replaced or off, with the session that goes on.
/// </summary>
public record MfaChangeAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => Continuation is null ? "challenge" : "mfaChanged";

    /// <summary>The next step.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuthChallengeStep? Challenge { get; set; }

    /// <summary>What comes after the change: this device's new session.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SignInAnswer? Continuation { get; set; }

    /// <summary>Whether a new password was saved with it: false here, and null in a challenge.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PasswordAlsoChanged => Continuation is null ? null : false;
}

/// <summary>A step that is still needed. It is not an error, and it carries no tokens.</summary>
public record AuthChallengeStep
{
    /// <summary>What the step asks for.</summary>
    public AuthOperationStep Step { get; set; }

    /// <summary>
    /// What the next request sends in its header, <c>Authorization: Operation {handle}</c>, with the verifier of the code
    /// challenge in its body. Null when the step starts with a new sign-in.
    /// </summary>
    public string? Handle { get; set; }

    /// <summary>When it stops working.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>What the steps are for.</summary>
    public AuthOperationPurpose Purpose { get; set; } = AuthOperationPurpose.Login;

    /// <summary>The authenticator to add to an app, with <see cref="AuthOperationStep.NewMfa"/>.</summary>
    public NewAuthenticator? NewAuthenticator { get; set; }

    /// <summary>The sign-in provider that can prove the step; null here, where no step is proven by one.</summary>
    public int? Provider { get; set; }
}

/// <summary>A new authenticator to add to an app. The account has it once a first code of it was right.</summary>
/// <param name="Secret">The secret, to type into an app that cannot scan.</param>
/// <param name="Uri">The <c>otpauth://</c> URI, to open the app on the same device.</param>
/// <param name="Svg">The URI as a QR code, in SVG.</param>
public sealed record NewAuthenticator(string Secret, string Uri, string Svg);

/// <summary>A session's tokens.</summary>
public record SessionTokens
{
    /// <summary>The access token, sent as <c>Authorization: Bearer</c>.</summary>
    public string Token { get; set; } = "";

    /// <summary>How long it lasts from this answer.</summary>
    public long? TokenLifeTimeInSeconds { get; set; }

    /// <summary>What the session gets its next tokens with.</summary>
    public string RefreshToken { get; set; } = "";

    /// <summary>How long it lasts from this answer; null when the host sets no limit.</summary>
    public long? RefreshTokenLifeTimeInSeconds { get; set; }

    /// <summary>Always none: the tokens are a session's.</summary>
    public SessionFlow Flow { get; set; }

    /// <summary>The account, for a screen to show.</summary>
    public SessionUser UserData { get; set; } = new();
}

/// <summary>What tokens are for.</summary>
public enum SessionFlow
{
    /// <summary>A session.</summary>
    None = 0,
}

/// <summary>The signed-in account, as its tokens bring it.</summary>
public record SessionUser
{
    /// <summary>The account's ID, encoded as the host encodes keys.</summary>
    public string ID { get; set; } = "";

    /// <summary>The username the host gave the account; else its email, else its phone.</summary>
    public string Username { get; set; } = "";

    /// <summary>The person's name, when the host sets it.</summary>
    public string FullName { get; set; } = "";

    /// <summary>The account's email; null when it has none.</summary>
    public List<SessionEmail>? Emails { get; set; }

    /// <summary>The account's phone; null when it has none.</summary>
    public List<SessionPhone>? Phones { get; set; }

    /// <summary>The host's own fields, written beside the others.</summary>
    [JsonExtensionData]
    public Dictionary<string, object?> Additional { get; set; } = [];
}

/// <summary>An email of the account, and whether the account proved it.</summary>
public sealed record SessionEmail(string Email, bool IsVerified);

/// <summary>A phone of the account, and whether the account proved it.</summary>
public sealed record SessionPhone(string Phone, bool IsVerified);

/// <summary>A refusal: <c>refused</c>.</summary>
public record RefusedAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "refused";

    /// <summary>What kind of refusal it is, for a program.</summary>
    public AuthFailureCode Code { get; set; }

    /// <summary>The rule a new password breaks, with <see cref="AuthFailureCode.InvalidNewPassword"/>.</summary>
    public AuthPasswordFailure? PasswordFailure { get; set; }

    /// <summary>
    /// The error code of OAuth, only in the refusal of a device's poll (<see cref="DeviceTokenErrors"/>): what the device does
    /// next.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }

    /// <summary>Exactly which refusal it is: a name of <see cref="AuthResultCode"/>, or the host's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    /// <summary>
    /// The refusal in words, in the request's language. One about a field has a message under it whose <c>For</c> is the
    /// field's name.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Message? Message { get; set; }

    /// <summary>What else the refusal says, written beside the others: when a new code can be asked for, the host's own.</summary>
    [JsonExtensionData]
    public Dictionary<string, object?> Additional { get; set; } = [];
}

/// <summary>What was asked for is done, and the person signs in: <c>returnToLogin</c>.</summary>
public record ReturnToLoginAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "returnToLogin";
}

/// <summary>A step that was waiting was given up: <c>cancelled</c>.</summary>
public record CancelledAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "cancelled";
}
