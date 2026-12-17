namespace ShiftIdentity.Auth.Sample.Web.Api;

// What the sample's API takes and answers, as this app reads it. An app in another language writes the same down from the
// OpenAPI document.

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

public record CustomerProfile(string ID, string? Phone, string? Email, string? City, string PreferredLanguage, DateTimeOffset MemberSince);

public enum SignInStep
{
    SignedIn = 1,

    /// <summary>A code of the customer's authenticator is needed.</summary>
    Mfa = 2,

    /// <summary>A new password is needed.</summary>
    ChangePassword = 3,
}

/// <summary>Where a sign-in stands: the tokens, or the value the next step sends back.</summary>
public record SignInProgress(SignInStep Step, SessionTokens? Session, string? Pending);

public record SessionTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset? RefreshTokenExpiresAt);

public record Device(string ID, bool Current, string? DeviceID, DateTimeOffset SignedInAt, DateTimeOffset LastSeenAt);

public record MfaStatus(bool Enabled);

/// <summary>An authenticator to add to an app. It works once a first code of it was sent back with the pending value.</summary>
public record MfaSetup(string Pending, string ManualKey, string Uri, string QrCodeSvg);

/// <summary>An answer with nothing in it but that it worked.</summary>
public record Nothing;
