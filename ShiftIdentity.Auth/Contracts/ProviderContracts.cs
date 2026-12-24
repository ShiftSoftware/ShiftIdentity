using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

/// <summary>Signs in with an ID token the app got from the provider (Google, Microsoft) itself.</summary>
public record ProviderSignInRequest : IShiftEntityValidatable
{
    /// <summary>The provider's ID token, issued to one of the host's clients.</summary>
    [Required]
    [MaxLength(16384)]
    public string IdToken { get; init; } = "";

    /// <summary>The nonce the app gave the provider for this sign-in, which the token must carry.</summary>
    [Required]
    [MaxLength(256)]
    public string Nonce { get; init; } = "";

    /// <summary>The challenge of the app's verifier, which a next step is proven with.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";

    /// <summary>The device's own ID, when the app has one, kept on the session.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}
