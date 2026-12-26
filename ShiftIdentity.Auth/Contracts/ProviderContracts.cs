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

// Sign-in with a provider by redirect. The app asks for the provider's address and opens it in the browser. The provider sends the
// browser back to the host, which sends it on to the app's page with a handle in the fragment, and the app completes with the handle
// and its verifier.

/// <summary>Starts a sign-in with a provider by redirect.</summary>
public record StartProviderSignInRequest : IShiftEntityValidatable
{
    /// <summary>The challenge of the app's verifier. Only the verifier completes the sign-in, so the app keeps it until then.</summary>
    [Required]
    [RegularExpression(CodeChallengeFormat.Challenge)]
    public string CodeChallenge { get; init; } = "";

    /// <summary>
    /// The culture of the app. ShiftIdentity writes its notice of a newly linked provider account in it; a wrong one is ignored. The
    /// ready-made endpoints send no such notice.
    /// </summary>
    public string? Language { get; init; }
}

/// <summary>Completes a sign-in with a provider, with the handle the app's page was opened with.</summary>
public record CompleteProviderSignInRequest : IShiftEntityValidatable
{
    /// <summary>The handle in the fragment of the page's address.</summary>
    [Required]
    [MaxLength(2048)]
    public string Handle { get; init; } = "";

    /// <summary>The verifier whose challenge started the sign-in.</summary>
    [Required]
    [StringLength(CodeChallengeFormat.VerifierMaxLength, MinimumLength = CodeChallengeFormat.VerifierMinLength)]
    public string CodeVerifier { get; init; } = "";

    /// <summary>The device's own ID, when the app has one, kept on the session. Read by the package only.</summary>
    [MaxLength(128)]
    public string? DeviceID { get; init; }
}

/// <summary>Where the browser goes to sign in: <c>providerRedirect</c>. It carries nothing that signs anybody in.</summary>
public record ProviderRedirectAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "providerRedirect";

    /// <summary>The provider's address. The app opens it in the browser, in the place of its own page.</summary>
    public string Url { get; set; } = "";
}
