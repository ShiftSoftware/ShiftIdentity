using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared sign-out with what is the authority's own: its tokens, the user's admission around the sign-out with the audit
/// row in it, and the tokens that name no session (issued before rotation was turned on, or while it was off).
/// </summary>
internal sealed class IdentitySignOutFlow(IdentityAdmissionServices services) : AuthSignOutFlow<User, UserSession>(services.Sessions)
{
    // With rotation off nothing is stored, and there is nothing to end.
    protected override AuthRefreshToken? Read(string refreshToken)
    {
        if (!services.Options.RotateRefreshTokens || services.Tokens.ReadRefresh(refreshToken) is not { } credential)
            return null;

        return new(credential.Proof.UserID, credential.SessionID, credential.TokenID, credential.ExpiresAt);
    }

    protected override Task<bool> EndAsync(long accountID, Func<Task<bool>> signOut, CancellationToken cancellationToken) =>
        services.Store.AdmitAsync(accountID, null, services.Client, async unit =>
        {
            var ended = await signOut();

            if (ended)
                unit.Audit("SignedOut", services.Clock.GetUtcNow());

            return ended;
        }, cancellationToken);

    /// <summary>
    /// Records the token as used, so it can no longer start a session. When it started one already, that session ends.
    /// </summary>
    protected override async Task<bool> SignOutWithoutSessionAsync(string refreshToken, AuthRefreshToken? token,
        CancellationToken cancellationToken)
    {
        if (token is null)
            return false;

        return await services.Store.AdmitAsync(token.AccountID, null, services.Client, async unit =>
        {
            var now = services.Clock.GetUtcNow();
            var digest = AuthService.UsedTokenDigest(services, refreshToken);
            var used = await services.Store.FindUsedRefreshTokenAsync(digest, cancellationToken);

            if (used is null)
            {
                // An expired token can no longer start a session: nothing to record.
                if (token.ExpiresAt is { } expiresAt && expiresAt > now)
                {
                    services.Store.AddUsedRefreshToken(new UsedRefreshToken
                    {
                        UserID = unit.User.ID,
                        TokenDigest = digest,
                        UsedAt = now,
                        ExpiresAt = expiresAt,
                    });
                }

                return false;
            }

            if (used.UserID != unit.User.ID || used.SessionID is not { } sessionID)
                return false;

            var ended = await services.Sessions.RevokeAsync(unit.User.ID, sessionID, SessionRevokeReason.SignedOut, cancellationToken);

            if (ended)
                unit.Audit("SignedOut", now);

            return ended;
        }, cancellationToken);
    }
}
