using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared refresh, with rotation on, and what is the authority's own: the client each session was issued to, the user's
/// admission around the refresh with its checks, the tokens that name no session, and its answers. One is made for each
/// request, for a refresh token the authority has read.
/// </summary>
internal sealed class IdentityRefreshFlow(IdentityAdmissionServices services, SignedInContext credential)
    : AuthRefreshFlow<User, UserSession>(services.Sessions)
{
    // What the authority answered itself: a refusal, a step, or the new tokens.
    private AuthOutcome? answer;

    internal async Task<AuthOutcome> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        // The admission makes the hooks: they need the user as it locked them.
        await RefreshAsync(refreshToken, new(), cancellationToken);

        return answer ?? Refuse(AuthenticationFailure.InvalidGrant);
    }

    protected override AuthRefreshToken? Read(string refreshToken) =>
        new(credential.Proof.UserID, credential.SessionID, credential.TokenID, credential.ExpiresAt);

    /// <summary>
    /// The row names the client the session was issued to, and the admission checks run on what the row recorded, under the
    /// user's lock.
    /// </summary>
    protected override async Task<AuthRefreshResult<UserSession>> RenewAsync(UserSession session,
        AuthSessionHooks<UserSession, User> hooks,
        Func<AuthSessionHooks<UserSession, User>, Task<AuthRefreshResult<UserSession>>> refresh,
        CancellationToken cancellationToken)
    {
        var client = ClientOf(session);

        // Identity's own session stays bound to this authority. An app's session is checked against the app as it is now.
        if (session.AppBinding is null && client != services.Client)
            return new(AuthRefreshStatus.UnknownToken);

        var target = services with { Client = client };

        services.Observe?.Invoke("RefreshProof");

        return await services.Store.AdmitAsync(session.AccountID, null, client, async unit =>
        {
            (answer, var result) = await new AdmissionSessions(target, unit, services.Clock.GetUtcNow()).RefreshAsync(refresh);

            return result;
        }, cancellationToken);
    }

    /// <summary>
    /// An expired token is refused, and the session is deleted when it has not been refreshed since: its refresh lifetime has
    /// passed. A session refreshed since with a newer token goes on.
    /// </summary>
    protected override Task<AuthRefreshResult<UserSession>> RefreshExpiredAsync(UserSession session, string refreshToken,
        AuthSessionHooks<UserSession, User> hooks, CancellationToken cancellationToken) =>
        services.Store.AdmitAsync(session.AccountID, null, ClientOf(session), async unit =>
        {
            if (await services.Sessions.FindAsync(unit.User.ID, session.ID, cancellationToken) is { } current &&
                !services.Sessions.IsLive(current))
            {
                await services.Sessions.RevokeAsync(unit.User.ID, current.ID, SessionRevokeReason.Expired, cancellationToken);
            }

            return new AuthRefreshResult<UserSession>(AuthRefreshStatus.UnknownToken);
        }, cancellationToken);

    /// <summary>A token issued before rotation was turned on, or while it was off, starts one session, once.</summary>
    protected override async Task<AuthRefreshResult<UserSession>> RefreshWithoutSessionAsync(string refreshToken,
        AuthRefreshToken? token, AuthSessionHooks<UserSession, User> hooks, CancellationToken cancellationToken)
    {
        if (credential.ExpiresAt > services.Clock.GetUtcNow())
            answer = await AuthService.AdoptSignedSessionAsync(services, credential, refreshToken, cancellationToken);

        return new(AuthRefreshStatus.UnknownToken);
    }

    private static AuthenticationClient ClientOf(UserSession session) => new(session.ClientID, session.Audience, session.External);
}
