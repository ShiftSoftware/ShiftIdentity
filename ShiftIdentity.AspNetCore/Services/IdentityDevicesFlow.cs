using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared device sign-outs with what is the authority's own: its tokens, the user's admission around the sign-out, with
/// the checks of the signed-in session and the audit row in it, and its answers. One is made for each request.
/// </summary>
internal sealed class IdentityDevicesFlow(IdentityAdmissionServices services, SignedInContext signedIn)
    : AuthDevicesFlow<User, UserSession>(services.Sessions)
{
    private readonly AuthSignedInDevice asking = new(signedIn.Proof.UserID, signedIn.SessionID);

    // What the admission answered itself: a refusal, or this device's new tokens.
    private AuthOutcome? answer;

    internal async Task<AuthOutcome> SignOutDeviceAsync(long sessionID, CancellationToken cancellationToken)
    {
        var ended = await SignOutAsync(asking, sessionID, cancellationToken);

        return answer ?? new DevicesSignedOut(ended ? 1 : 0);
    }

    internal async Task<AuthOutcome> SignOutOtherDevicesAsync(string refreshToken, CancellationToken cancellationToken)
    {
        // The admission makes the hooks: they need the user as it locked them.
        await SignOutOthersAsync(asking, refreshToken, new(), cancellationToken);

        return answer ?? Refuse(AuthenticationFailure.InvalidGrant);
    }

    protected override AuthRefreshToken? Read(string refreshToken) =>
        services.Tokens.ReadRefresh(refreshToken) is { } credential
            ? new(credential.Proof.UserID, credential.SessionID, credential.TokenID, credential.ExpiresAt)
            : null;

    protected override Task<bool> EndAsync(AuthSignedInDevice asking, Func<Task<bool>> signOut, CancellationToken cancellationToken) =>
        services.Store.AdmitAsync(asking.AccountID, null, services.Client, async unit =>
        {
            answer = SignedInRefusal(services, unit, signedIn);

            // With rotation off no device is stored.
            if (answer is not null || !services.Options.RotateRefreshTokens)
                return false;

            var ended = await signOut();

            if (ended)
                unit.Audit("DeviceSignedOut", services.Clock.GetUtcNow());

            return ended;
        }, cancellationToken);

    protected override Task<AuthSignOutOthersResult<UserSession>> EndOthersAsync(AuthSignedInDevice asking,
        AuthSessionHooks<UserSession, User> hooks,
        Func<AuthSessionHooks<UserSession, User>, Task<AuthSignOutOthersResult<UserSession>>> signOut,
        CancellationToken cancellationToken) =>
        services.Store.AdmitAsync(asking.AccountID, null, services.Client, async unit =>
        {
            answer = SignedInRefusal(services, unit, signedIn);

            if (answer is not null)
                return new(AuthSignOutOthersStatus.Held);

            (answer, var result) = await new AdmissionSessions(services, unit, services.Clock.GetUtcNow()).SignOutOthersAsync(signOut);

            return result;
        }, cancellationToken);

    // A token without a session, from before rotation was turned on, names no device to keep.
    protected override Task<AuthSignOutOthersResult<UserSession>> SignOutOthersWithoutSessionAsync(AuthSignedInDevice asking,
        string refreshToken, AuthSessionHooks<UserSession, User> hooks, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthSignOutOthersResult<UserSession>(AuthSignOutOthersStatus.UnknownToken));
}
