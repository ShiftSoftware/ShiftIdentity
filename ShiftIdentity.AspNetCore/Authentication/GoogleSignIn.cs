using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// Sign in with Google for one host: its OAuth client and where the browser goes (<see cref="GoogleLogin"/>). Any
/// Google account may sign in; which Shift account it reaches is decided by admission.
/// </summary>
internal sealed class GoogleSignIn(GoogleSignInSettings settings, string? frontEndUrl, IProviderTokenClient tokens)
    : ProviderSignIn(SignInProvider.Google, settings.ClientId!, settings.RedirectUri, settings.RequireShiftMfa, frontEndUrl, tokens)
{
    public override string AuthorizeUrl(string state, string nonce, string codeChallenge, string redirectUri) =>
        GoogleLogin.AuthorizeUrl(ClientId, state, nonce, codeChallenge, redirectUri);

    /// <summary>Google takes no domain hint: <paramref name="domainHint"/> is ignored.</summary>
    public override string ConfirmationUrl(string state, string nonce, string codeChallenge, string redirectUri, string? loginHint, string? domainHint) =>
        GoogleLogin.ReauthenticationUrl(ClientId, state, nonce, codeChallenge, redirectUri, loginHint);
}
