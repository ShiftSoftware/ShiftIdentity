namespace Microsoft.Extensions.DependencyInjection;

/// <summary>How a host accepts ShiftIdentity's access tokens: see <c>AddShiftIdentity</c> on <see cref="IMvcBuilder"/>.</summary>
public sealed class ShiftIdentityBearerOptions
{
    /// <summary>
    /// The issuer's Base64 PKCS#1 public keys: the current key, and while keys rotate the next or the previous one.
    /// At least one.
    /// </summary>
    public IList<string> PublicKeysBase64 { get; } = new List<string>();

    /// <summary>
    /// Whether ShiftIdentity's "Bearer" scheme becomes the host's default for authenticating and challenging. True
    /// by default, as it always was, and the identity host itself must keep it: its endpoints rely on it. A host
    /// that accepts tokens of its own beside ShiftIdentity's sets it to false and names "Bearer" where staff
    /// tokens are accepted.
    /// </summary>
    public bool UseAsDefaultScheme { get; set; } = true;

    /// <summary>The localization resource for ShiftIdentity's texts; null uses ShiftIdentity's own.</summary>
    public Type? LocalizationResource { get; set; }

    /// <summary>The clock the token lifetime check reads: the system clock, unless a test host shares its authority's.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
}
