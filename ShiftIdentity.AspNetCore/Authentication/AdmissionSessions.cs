using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// Staff sessions inside one admission, with rotation on. A sign-in makes the device's row, with what it proved; a refresh
/// finds the row by the session its signed refresh token names and runs the admission checks on what the row recorded,
/// as they run on a signed refresh token without a session. A session that ends is deleted. Everything runs in the
/// admission's transaction, after its locks, and the answers keep their shape.
/// </summary>
internal sealed class AdmissionSessions(IdentityAdmissionServices services, IdentitySecurityTransaction unit, DateTimeOffset now)
{
    // The refusal the admission checks gave a refresh, when they gave one: the answer, whether the session ended or holds.
    private AuthOutcome? refused;

    // What the access token was built from, to build the answer from.
    private IssuanceDecision? decision;

    /// <summary>
    /// Starts a session for a proof the admission accepted. <paramref name="replaces"/> is the session of the device asking
    /// (its access token's <c>sid</c>), which ends: the device now holds the new one.
    /// </summary>
    internal async Task<AuthOutcome> SignInAsync(SessionProof proof, long? replaces, CancellationToken ct)
    {
        if (replaces is { } previous)
            await services.Sessions.RevokeAsync(unit.User.ID, previous, SessionRevokeReason.SignedInAgain, ct);

        var result = await services.Sessions.SignInAsync(unit.User, null, Hooks(proof), ct);

        return result.Status == AuthSignInStatus.SignedIn
            ? Issued(result.Tokens!)
            : Refuse(AuthenticationFailure.AccountUnavailable);
    }

    /// <summary>
    /// Refreshes the session a signed refresh token names (<c>sid</c>), when its token ID (<c>jti</c>) still refreshes and the
    /// admission checks hold. An older token ID of the session ends it. <paramref name="refresh"/> does it with the hooks it
    /// gets.
    /// </summary>
    internal async Task<(AuthOutcome Answer, AuthRefreshResult<UserSession> Result)> RefreshAsync(
        Func<AuthSessionHooks<UserSession, User>, Task<AuthRefreshResult<UserSession>>> refresh)
    {
        var result = await refresh(Hooks(null));

        return (Answer(result), result);
    }

    /// <summary>
    /// Starts the session of a signed refresh token issued without one, the caller having checked it and recorded it as
    /// used. The key is the token's digest: the same token again (two tabs, or the one retry of a lost answer) lands on the
    /// same session and gets the same token ID back.
    /// </summary>
    internal async Task<AuthOutcome> AdoptAsync(SessionProof proof, string key, UsedRefreshToken used, CancellationToken ct)
    {
        var result = await services.Sessions.AdoptAsync(unit.User, key, Hooks(proof), ct);

        if (result.Status == AuthRefreshStatus.Refreshed)
            used.SessionID = result.Session!.ID;

        return Answer(result);
    }

    /// <summary>
    /// Signs out every other device of the user and refreshes this device's session, with the same checks as a refresh.
    /// <paramref name="signOut"/> does it with the hooks it gets. The access token and the refresh token have been checked,
    /// and name the same session.
    /// </summary>
    internal async Task<(AuthOutcome Answer, AuthSignOutOthersResult<UserSession> Result)> SignOutOthersAsync(
        Func<AuthSessionHooks<UserSession, User>, Task<AuthSignOutOthersResult<UserSession>>> signOut)
    {
        var result = await signOut(Hooks(null));

        return (Answer(result), result);
    }

    private AuthOutcome Answer(AuthSignOutOthersResult<UserSession> result)
    {
        switch (result.Status)
        {
            case AuthSignOutOthersStatus.SignedOutOthers:
                if (result.SignedOut > 0)
                    unit.Audit("OtherDevicesSignedOut", now);

                SeenNow();

                return Issued(result.Tokens!);

            // A step the session still owes is taken at a sign-in or at the next refresh, not on the device list.
            case AuthSignOutOthersStatus.Held:
                return refused as AuthenticationRefused ?? Refuse(AuthenticationFailure.ReauthenticationRequired);

            case AuthSignOutOthersStatus.Ended:
                return refused ?? Ended(result.Reason);

            default:
                return Refuse(AuthenticationFailure.InvalidGrant);
        }
    }

    /// <summary>
    /// The admission checks a refresh runs on a session's proof, and what they mean for the session: a refusal that will
    /// not pass ends it, one that may (an owed step, a setting of the host) holds it.
    /// </summary>
    internal (AuthOutcome? Refusal, AuthRefreshCheck Check) Checked(SessionProof proof)
    {
        if (CommonRefusal(services, unit, proof.SecurityVersion, proof.PolicyRevision) is { } common)
            return (common, CommonEnd(common, proof));

        if (unit.Security.FactorGeneration != proof.FactorGeneration)
            return (Refuse(AuthenticationFailure.StaleOperation), AuthRefreshCheck.End(UserSessionEnds.FactorChanged));

        if (!Services.AuthService.AppSessionIsCurrent(unit, proof))
            return (Refuse(AuthenticationFailure.ClientDenied), AuthRefreshCheck.End(UserSessionEnds.AppChanged));

        // The host turned the provider off; turned on again, the session goes on.
        if (ProviderRefusal(services, proof.Provider) is { } provider)
            return (provider, AuthRefreshCheck.Hold);

        // An account held to a trusted tenant renews only that tenant's Microsoft sessions: its password sessions end
        // when the rule starts to apply to it.
        if (SignInMethodRefusal(services, unit.User, proof.Provider, proof.Tenant) is { } method)
            return (method, AuthRefreshCheck.End(UserSessionEnds.SignInMethodRefused));

        if (ExistingSessionStep(services, unit, proof, now) is { } step)
            return (Restricted(step, now), AuthRefreshCheck.Hold);

        return (null, AuthRefreshCheck.Continue);
    }

    /// <summary>The proof a session recorded at its sign-in, as the signed refresh token carried it.</summary>
    internal static SessionProof ProofOf(IdentityAdmissionServices services, UserSession session) => new(
        session.AccountID,
        session.SecurityVersion ?? 0,
        session.PolicyRevision,
        session.FactorGeneration,
        session.MfaSatisfied,
        session.AuthenticatedAt,
        session.ClientID,
        session.Audience,
        session.External,
        services.HashIds.Encode<UserDTO>(session.AccountID),
        session.AppBinding,
        session.LegacyCompatibilityExpiresAt,
        session.Provider,
        session.Tenant,
        session.ProviderConfirmed);

    private AuthSessionHooks<UserSession, User> Hooks(SessionProof? proof) => new()
    {
        Describe = proof is null ? null : session => Describe(session, proof),
        Check = Check,
        AccessToken = AccessToken,
        RefreshTokenClaims = (session, _) => AdmissionTokenCodec.RefreshClaims(ProofOf(services, session)),
    };

    private void Describe(UserSession session, SessionProof proof)
    {
        session.ClientID = proof.ClientID;
        session.Audience = proof.Audience;
        session.External = proof.External;
        session.AppBinding = proof.AppBinding;
        session.Provider = proof.Provider;
        session.Tenant = proof.Tenant;
        session.ProviderConfirmed = proof.ProviderConfirmed;
        session.MfaSatisfied = proof.MfaSatisfied;
        session.FactorGeneration = proof.FactorGeneration;
        session.PolicyRevision = proof.PolicyRevision;
        session.AuthenticatedAt = proof.AuthenticatedAt;
        session.LegacyCompatibilityExpiresAt = proof.LegacyCompatibilityExpiresAt;
        session.UserAgent = services.UserAgent;

        // A session converted from a token of the old format ends at that token's deadline, as it did.
        session.ExpiresAt = proof.LegacyCompatibilityExpiresAt;
    }

    private ValueTask<AuthRefreshCheck> Check(UserSession session, User account)
    {
        var (refusal, check) = Checked(ProofOf(services, session));

        refused = refusal;

        return ValueTask.FromResult(check);
    }

    private AuthAccessToken AccessToken(UserSession session, User account)
    {
        decision = Decision(services, unit, ProofOf(services, session), now);

        return services.Tokens.AccessToken(decision);
    }

    // A stale version or policy ends the session; a host whose policy revision is not the database's holds it.
    private AuthRefreshCheck CommonEnd(AuthenticationRefused refusal, SessionProof proof) => refusal.Code switch
    {
        AuthenticationFailure.AccountUnavailable => AuthRefreshCheck.End(SessionRevokeReason.AccountUnavailable),
        AuthenticationFailure.StaleOperation when unit.Security.SecurityVersion != proof.SecurityVersion =>
            AuthRefreshCheck.End(SessionRevokeReason.SecurityVersionChanged),
        AuthenticationFailure.StaleOperation => AuthRefreshCheck.End(UserSessionEnds.PolicyChanged),
        _ => AuthRefreshCheck.Hold,
    };

    private AuthOutcome Answer(AuthRefreshResult<UserSession> result)
    {
        switch (result.Status)
        {
            case AuthRefreshStatus.Refreshed:
                SeenNow();

                return Issued(result.Tokens!);

            case AuthRefreshStatus.Held:
                return refused ?? Refuse(AuthenticationFailure.Unavailable);

            case AuthRefreshStatus.Ended:
                return refused ?? Ended(result.Reason);

            default:
                return Refuse(AuthenticationFailure.InvalidGrant);
        }
    }

    // A session that has ended answers as its signed refresh token answered once it could no longer renew. One ended
    // while the account was unavailable answers stale once the account is back: it does not come back with it.
    private AuthenticationRefused Ended(SessionRevokeReason? reason) => reason switch
    {
        SessionRevokeReason.AccountUnavailable when ((IAuthAccount)unit.User).CanSignIn => Refuse(AuthenticationFailure.StaleOperation),
        SessionRevokeReason.AccountUnavailable => Refuse(AuthenticationFailure.AccountUnavailable),
        SessionRevokeReason.SecurityVersionChanged or UserSessionEnds.PolicyChanged or UserSessionEnds.FactorChanged =>
            Refuse(AuthenticationFailure.StaleOperation),
        UserSessionEnds.AppChanged => Refuse(AuthenticationFailure.ClientDenied),
        _ => Refuse(AuthenticationFailure.InvalidGrant),
    };

    private SessionIssued Issued(AuthTokens tokens) => new(services.Tokens.Answer(decision!, tokens));

    // Every renewal records LastSeen. The apps' renewal timer keeps it current through both refresh addresses.
    private void SeenNow()
    {
        unit.User.UserLog ??= new UserLog();
        unit.User.UserLog.LastSeen = now;
    }
}
