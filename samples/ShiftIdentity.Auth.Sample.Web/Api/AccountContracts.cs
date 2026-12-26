using System.Text.Json.Serialization;

namespace ShiftIdentity.Auth.Sample.Web.Api;

// What the sample's API takes and answers, as this app reads it. An app in another language writes the same down from the
// OpenAPI document. Every answer also has a kind, which names it: this app knows it from what it asked for.

/// <summary>A phone number or an email address, whichever the customer typed.</summary>
public record PhoneOrEmail(string? Phone, string? Email)
{
    /// <summary>The fields an answer can be about.</summary>
    public static readonly string[] Fields = [nameof(Phone), nameof(Email)];

    public static PhoneOrEmail Of(string typed)
    {
        typed = typed.Trim();

        return typed.Contains('@') ? new(null, typed) : new(typed, null);
    }
}

public enum CodePurpose
{
    SignIn = 1,
    Register = 2,
}

/// <summary>A code was sent, if an account has the phone or the email: the answer is the same when none does.</summary>
public record CodeSent(DateTimeOffset ResendAfter, DateTimeOffset ExpiresAt);

public record Registration(string? Phone, string? Email, string Password, string Code, string? City, string? PreferredLanguage);

public record Registered(CustomerProfile Account, SessionTokens? Session);

/// <summary>The signed-in customer.</summary>
public record Me(CustomerProfile Account);

public record CustomerProfile(string ID, string? Phone, string? Email, string? City, string PreferredLanguage, DateTimeOffset MemberSince);

/// <summary>
/// Where a sign-in, a new password or a change of the authenticator stands: done, with the session that goes on, or the step
/// that is still needed.
/// </summary>
public record Progress(SessionTokens? Session, NextStep? Challenge, Progress? Continuation)
{
    /// <summary>The tokens of a sign-in, or of what goes on after a change.</summary>
    [JsonIgnore]
    public SessionTokens? Tokens => Session ?? Continuation?.Session;
}

public enum StepKind
{
    /// <summary>A code of the customer's authenticator.</summary>
    Authenticator = 0,

    /// <summary>A new password.</summary>
    NewPassword = 1,

    /// <summary>The first code of a new authenticator.</summary>
    NewAuthenticator = 3,

    /// <summary>The customer's current password.</summary>
    Password = 5,
}

/// <summary>A step that is still needed, and the handle that the next request sends back.</summary>
public record NextStep(StepKind Step, string? Handle, NewAuthenticator? NewAuthenticator)
{
    /// <summary>
    /// What this app started with, and the API only knows the hash of. The next request has it, so a handle that somebody
    /// else saw is of no use to them.
    /// </summary>
    [JsonIgnore]
    public string Verifier { get; set; } = "";
}

/// <summary>An authenticator to add to an app: a key to type, a link to open the app with, and both as a QR code.</summary>
public record NewAuthenticator(string Secret, string Uri, string Svg);

/// <summary>The tokens as the API answers them, with how long they last from now.</summary>
public record SessionTokens(
    string Token,
    long? TokenLifeTimeInSeconds,
    string RefreshToken,
    long? RefreshTokenLifeTimeInSeconds);

/// <summary>The tokens as this device keeps them, with when they end.</summary>
public record StoredTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset? RefreshTokenExpiresAt)
{
    public static StoredTokens Of(SessionTokens tokens)
    {
        var now = DateTimeOffset.UtcNow;

        return new(
            tokens.Token,
            now.AddSeconds(tokens.TokenLifeTimeInSeconds ?? 0),
            tokens.RefreshToken,
            tokens.RefreshTokenLifeTimeInSeconds is { } seconds ? now.AddSeconds(seconds) : null);
    }
}

public record DeviceList(List<Device> Devices);

public record Device(long ID, bool Current, string? DeviceID, DateTimeOffset SignedInAt, DateTimeOffset LastSeenAt);

/// <summary>
/// The codes of a screen that asks to be signed in. It keeps the first to itself and asks with it every few seconds, and shows
/// the second for somebody to approve on a phone.
/// </summary>
public record ScreenCodes(string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int ExpiresIn, int Interval);

/// <summary>
/// A screen as the phone sees it, or the step the customer owes before they can approve one: they take it by signing in.
/// </summary>
public record Screen(string UserCode, string ClientDisplayName, string? AccountName, ScreenState State, NextStep? Challenge);

public enum ScreenState
{
    Waiting = 1,
    Approved = 2,
    Denied = 3,
    SignedIn = 4,
    Expired = 5,
}

/// <summary>How many devices were signed out.</summary>
public record SignedOut(int Count);

public record MfaStatus(bool Enrolled);

/// <summary>An answer with nothing in it but that it worked.</summary>
public record Nothing;
