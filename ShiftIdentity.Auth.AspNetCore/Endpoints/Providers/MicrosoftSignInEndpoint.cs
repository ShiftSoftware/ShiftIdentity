using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary><see cref="MicrosoftSignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class MicrosoftSignInEndpoint<TAccount, TSession> : MicrosoftSignInEndpoint<TAccount, TSession, ProviderSignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Signs in with a Microsoft ID token. The steps are in <see cref="ProviderSignInEndpoint{TAccount, TSession, TRequest}"/>.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class MicrosoftSignInEndpoint<TAccount, TSession, TRequest> : ProviderSignInEndpoint<TAccount, TSession, TRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : ProviderSignInRequest
{
    private protected override AuthProvider Provider => AuthProvider.Microsoft;
}
