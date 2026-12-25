using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared refresh with what is the authority's own: its tokens, the client each session was issued to, the user's
/// admission around the refresh with its checks, the tokens that name no session, and rotation off, when nothing is stored.
/// What the admission answers goes to the request's <see cref="IdentityEndpointHost"/>.
/// </summary>
internal sealed class IdentityRefreshFlow(IdentityAdmissionServices services, IdentityEndpointHost host)
    : AuthRefreshFlow<User, UserSession>(services.Sessions)
{
    /// <summary>The refresh as an outcome, for the deployed address, which has its own request and answer.</summary>
    internal static async Task<AuthOutcome> RunAsync(IdentityAdmissionServices services, string refreshToken, CancellationToken cancellationToken)
    {
        var host = new IdentityEndpointHost(services);

        try
        {
            await new IdentityRefreshFlow(services, host).RefreshAsync(refreshToken, new(), cancellationToken);
        }
        catch (AuthorityAnswerException e)
        {
            return e.Answer;
        }

        return host.Issued ?? (AuthOutcome)Refuse(AuthenticationFailure.InvalidGrant);
    }

    // With rotation off a token renews as it always did, with or without a session in it: no session is looked for.
    protected override AuthRefreshToken? Read(string refreshToken)
    {
        if (services.Tokens.ReadRefresh(refreshToken) is not { } credential)
            return null;

        return services.Options.RotateRefreshTokens
            ? new(credential.Proof.UserID, credential.SessionID, credential.TokenID, credential.ExpiresAt)
            : new(credential.Proof.UserID, null, null, credential.ExpiresAt);
    }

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

        var (answer, result) = await services.Store.AdmitAsync(
            session.AccountID,
            null,
            client,
            // The admission makes the hooks: they need the user as it locked it.
            unit => new AdmissionSessions(target, unit, services.Clock.GetUtcNow()).RefreshAsync(refresh),
            cancellationToken);

        host.Answered(answer);

        return result;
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

    /// <summary>
    /// With rotation on, a token issued without a session (before rotation was turned on, or while it was off) starts one,
    /// once. With rotation off the token itself is renewed.
    /// </summary>
    protected override async Task<AuthRefreshResult<UserSession>> RefreshWithoutSessionAsync(string refreshToken,
        AuthRefreshToken? token, AuthSessionHooks<UserSession, User> hooks, CancellationToken cancellationToken)
    {
        if (token is null || token.IsExpired(services.Clock.GetUtcNow()))
            return new(AuthRefreshStatus.UnknownToken);

        var credential = services.Tokens.ReadRefresh(refreshToken)!;

        host.Answered(services.Options.RotateRefreshTokens
            ? await AuthService.AdoptSignedSessionAsync(services, credential, refreshToken, cancellationToken)
            : await AuthService.RenewProvenSessionAsync(services, credential.Proof, new(refreshToken), cancellationToken));

        return new(AuthRefreshStatus.Refreshed);
    }

    private static AuthenticationClient ClientOf(UserSession session) => new(session.ClientID, session.Audience, session.External);
}
