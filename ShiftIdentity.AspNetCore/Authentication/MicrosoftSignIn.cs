using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// Sign in with Microsoft for one host: its app registration and where the browser goes (<see cref="MicrosoftLogin"/>).
/// Any work, school or personal Microsoft account may sign in; which Shift account it reaches is decided by admission.
/// </summary>
internal sealed class MicrosoftSignIn(MicrosoftSignInSettings settings, string? frontEndUrl, IProviderTokenClient tokens)
    : ProviderSignIn(SignInProvider.Microsoft, settings.ClientId!, settings.RedirectUri, settings.RequireShiftMfa, frontEndUrl, tokens)
{
    public override string AuthorizeUrl(string state, string nonce, string codeChallenge, string redirectUri) =>
        MicrosoftLogin.AuthorizeUrl(ClientId, state, nonce, codeChallenge, redirectUri);

    public override string ConfirmationUrl(string state, string nonce, string codeChallenge, string redirectUri, string? loginHint, string? domainHint) =>
        MicrosoftLogin.ReauthenticationUrl(ClientId, state, nonce, codeChallenge, redirectUri, loginHint, domainHint);
}
