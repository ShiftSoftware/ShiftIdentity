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
/// The shared device sign-outs with what is the authority's own: its tokens, and the user's admission around the sign-out, with
/// the checks of the signed-in session and the audit row in it. What the admission refuses is thrown as the authority's answer.
/// </summary>
internal sealed class IdentityDevicesFlow(IdentityAdmissionServices services, IdentityEndpointHost host)
    : AuthDevicesFlow<User, UserSession>(services.Sessions)
{
    protected override AuthRefreshToken? Read(string refreshToken) =>
        services.Tokens.ReadRefresh(refreshToken) is { } credential
            ? new(credential.Proof.UserID, credential.SessionID, credential.TokenID, credential.ExpiresAt)
            : null;

    protected override async Task<bool> EndAsync(AuthSignedInDevice asking, Func<Task<bool>> signOut, CancellationToken cancellationToken)
    {
        AuthenticationRefused? refusal = null;

        var ended = await services.Store.AdmitAsync(asking.AccountID, null, services.Client, async unit =>
        {
            refusal = SignedInRefusal(services, unit, host.SignedIn);

            // With rotation off no device is stored.
            if (refusal is not null || !services.Options.RotateRefreshTokens)
                return false;

            var ended = await signOut();

            if (ended)
                unit.Audit("DeviceSignedOut", services.Clock.GetUtcNow());

            host.Admitted(unit.User);

            return ended;
        }, cancellationToken);

        return refusal is null ? ended : throw new AuthorityAnswerException(refusal);
    }

    protected override async Task<AuthSignOutOthersResult<UserSession>> EndOthersAsync(AuthSignedInDevice asking,
        AuthSessionHooks<UserSession, User> hooks,
        Func<AuthSessionHooks<UserSession, User>, Task<AuthSignOutOthersResult<UserSession>>> signOut,
        CancellationToken cancellationToken)
    {
        AuthOutcome? answer = null;

        // The admission makes the hooks: they need the user as it locked it.
        var result = await services.Store.AdmitAsync(asking.AccountID, null, services.Client, async unit =>
        {
            answer = SignedInRefusal(services, unit, host.SignedIn);

            if (answer is not null)
                return new(AuthSignOutOthersStatus.Held);

            (answer, var result) = await new AdmissionSessions(services, unit, services.Clock.GetUtcNow()).SignOutOthersAsync(signOut);

            host.Admitted(unit.User);

            return result;
        }, cancellationToken);

        host.Issued = answer as SessionIssued ?? throw new AuthorityAnswerException(answer!);

        return result;
    }

    // A token without a session, from before rotation was turned on, names no device to keep.
    protected override Task<AuthSignOutOthersResult<UserSession>> SignOutOthersWithoutSessionAsync(AuthSignedInDevice asking,
        string refreshToken, AuthSessionHooks<UserSession, User> hooks, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthSignOutOthersResult<UserSession>(AuthSignOutOthersStatus.UnknownToken));
}
