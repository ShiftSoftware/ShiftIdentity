using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using OtpNet;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Company;
using ShiftSoftware.ShiftIdentity.Core.DTOs.CompanyBranch;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Region;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Country;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Team;
using ShiftSoftware.ShiftIdentity.Core.DTOs.City;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.TypeAuth.Core;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

public partial class AuthService
{
    // Staged entry points share the existing coordinator. Only isolated fixtures map them in this slice.
    // Production registration remains unchanged until all issuers and security writers are adapted.
    internal static Task<AuthOutcome> BeginLoginAsync(
        IdentityAdmissionServices services,
        PasswordLoginRequest request,
        CancellationToken ct) =>
        AtBoundary(async () =>
        {
            var startedAt = services.Clock.GetUtcNow();

            if (request is null)
                return Refuse(AuthenticationFailure.InvalidRequest);

            request = request with { Username = request.Username?.Trim()! };

            if (!Valid(request) || !OperationCredential.IsChallenge(request.CodeChallenge))
                return Refuse(AuthenticationFailure.InvalidRequest);

            // ShiftIdentity sets no attempt limits on sign-in, so the start is found or not.
            var start = await services.PasswordSignIn.FindAsync(AuthIdentifierKind.Username, request.Username, null, ct);

            if (start.AccountID is not { } userID)
                return Refuse(AuthenticationFailure.InvalidProof);

            var snapshot = await services.Store.ReadProofAsync(userID, services.Client, ct);

            if (snapshot is null)
                return Refuse(AuthenticationFailure.InvalidProof);

            var check = services.PasswordSignIn.Check(snapshot.User, request.Password);

            var provenAt = services.Clock.GetUtcNow();

            services.Observe?.Invoke("PasswordProof");

            return await services.Store.AdmitAsync<AuthOutcome>(snapshot.User.ID, null, services.Client, async unit =>
            {
                var now = services.Clock.GetUtcNow();

                var refusal = CommonRefusal(services, unit, snapshot.Security.SecurityVersion, snapshot.Policy.Revision);

                if (refusal is not null)
                    return refusal;

                if (snapshot.Security.FactorGeneration != unit.Security.FactorGeneration)
                    return Refuse(AuthenticationFailure.StaleOperation);

                // The counter the direct issuer (an Azure Functions login) keeps is ShiftIdentity's own lock.
                var lockedDown = unit.User.LockDownUntil is { } lockedUntil && lockedUntil > now.UtcDateTime;

                var admission = services.PasswordSignIn.Admit(check, unit.User, unit.Security, lockedDown);

                switch (admission)
                {
                    case AuthPasswordAdmission.Stale:
                        return Refuse(AuthenticationFailure.StaleOperation);

                    case AuthPasswordAdmission.CannotSignIn:
                        return Refuse(AuthenticationFailure.AccountUnavailable);

                    case AuthPasswordAdmission.Exhausted:
                        return Refuse(AuthenticationFailure.AttemptsExhausted);

                    case AuthPasswordAdmission.WrongPassword:
                        unit.Audit("InvalidPassword", now);

                        return Refuse(AuthenticationFailure.InvalidProof);
                }

                if (now >= startedAt.AddMinutes(5))
                    return Refuse(AuthenticationFailure.Expired);

                // Only after a correct password, so the refusal never says which usernames are held to a tenant.
                if (SignInMethodRefusal(services, unit.User, null, null) is { } method)
                    return method;

                // A correct password clears the counter the direct issuer (an Azure Functions login) keeps on the same
                // account, and records the sign-in, also before a further step.
                unit.User.LoginAttempts = 0;
                unit.User.LockDownUntil = null;
                unit.User.UserLog ??= new Data.Entities.UserLog();
                unit.User.UserLog.LastSeen = now;

                services.PasswordSignIn.Upgrade(check, unit.User);

                return await ContinuePasswordLoginAsync(services, unit, request.CodeChallenge, startedAt, provenAt, ct);
            }, ct);
        });

    // All local restrictions use the locked staged policy/factor state.
    private static async Task<AuthOutcome> ContinuePasswordLoginAsync(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        string challenge,
        DateTimeOffset started,
        DateTimeOffset provenAt,
        CancellationToken ct)
    {
        var next = LocalStep(unit, false);

        return next switch
        {
            AuthenticationStep.PasswordChange => AdmissionOperations.Create(
                services,
                unit,
                AuthenticationOperationPurpose.PasswordChange,
                AuthenticationOperationState.AwaitingNewPassword,
                challenge,
                started,
                started.AddMinutes(5),
                PasswordChangeOrigin.RequiredLogin,
                provenAt),
            AuthenticationStep.NewMfa => AdmissionOperations.Create(
                services,
                unit,
                AuthenticationOperationPurpose.MfaEnrollment,
                AuthenticationOperationState.AwaitingNewFactor,
                challenge,
                started,
                started.AddMinutes(10),
                passwordProvenAt: provenAt,
                prepareNewFactor: true),
            AuthenticationStep.ExistingMfa => AdmissionOperations.Create(
                services,
                unit,
                AuthenticationOperationPurpose.Login,
                AuthenticationOperationState.AwaitingMfa,
                challenge,
                started,
                started.AddMinutes(5),
                passwordProvenAt: provenAt),
            { } step => Restricted(step, services.Clock.GetUtcNow()),
            null => await IssueAsync(services, unit, Proof(unit, services, false, provenAt), services.Clock.GetUtcNow(), ct),
        };
    }

    internal static Task<AuthOutcome> CompleteLoginMfaAsync(
        IdentityAdmissionServices services,
        string? handle,
        CompleteMfaRequest request,
        CancellationToken ct) =>
        AtBoundary(async () =>
        {
            if (!Valid(request))
                return Refuse(AuthenticationFailure.InvalidRequest);

            var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.Login, ct);

            if (reference is null)
                return Refuse(AuthenticationFailure.InvalidGrant);

            return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
            {
                var refusal = AdmissionOperations.Check(
                    services,
                    unit,
                    reference,
                    request.CodeVerifier,
                    AuthenticationOperationPurpose.Login,
                    AuthenticationOperationState.AwaitingMfa);

                if (refusal is not null)
                    return refusal;

                // A provider sign-in that asks for Shift MFA continues here too; its operation carries the provider.
                var pending = unit.Operation!;

                if (SignInMethodRefusal(services, unit.User, pending.SessionProvider, pending.SessionTenant) is { } method)
                    return method;

                if (SessionStep(services, unit, pending.SessionProvider, false, pending.SessionTenant) !=
                    AuthenticationStep.ExistingMfa)
                    return Refuse(AuthenticationFailure.StaleOperation);

                refusal = AdmissionOperations.VerifyMfa(services, unit, request.Code);

                if (refusal is not null)
                    return refusal;

                var op = unit.Operation!;
                var now = services.Clock.GetUtcNow();

                AdmissionOperations.Finish(op, now);

                var remaining = SessionStep(services, unit, op.SessionProvider, true, op.SessionTenant);

                return remaining is not null
                    ? Restricted(remaining.Value, now)
                    : await IssueAsync(
                        services,
                        unit,
                        Proof(unit, services, true, op.PasswordProvenAt ?? op.CreatedAt),
                        now,
                        ct);
            }, ct);
        });

    /// <summary>
    /// With rotation off: renews a signed refresh token's sign-in for services.Client, checked against the user as it is
    /// now, and answers with new signed tokens; nothing is stored. RenewProvenSessionAsync sets that client from the token.
    /// </summary>
    internal static Task<AuthOutcome> RenewSessionAsync(
        IdentityAdmissionServices services,
        RenewSessionRequest request,
        CancellationToken ct) =>
        AtBoundary(async () =>
        {
            if (!Valid(request))
                return Refuse(AuthenticationFailure.InvalidRequest);

            var proof = services.Tokens.ValidateRefresh(request.RefreshToken, services.Client);

            if (proof is null)
                return Refuse(AuthenticationFailure.InvalidGrant);

            services.Observe?.Invoke("RefreshProof");

            return await services.Store.AdmitAsync<AuthOutcome>(proof.UserID, null, services.Client, unit =>
            {
                var refusal = CommonRefusal(services, unit, proof.SecurityVersion, proof.PolicyRevision);

                if (refusal is not null)
                    return Task.FromResult<AuthOutcome>(refusal);

                // Time can pass while waiting for the admission lock. Revalidate the same credential.
                if (services.Tokens.ValidateRefresh(request.RefreshToken, services.Client) is null)
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.Expired));

                if (unit.Security.FactorGeneration != proof.FactorGeneration)
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));

                if (!AppSessionIsCurrent(unit, proof))
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.ClientDenied));

                if (ProviderRefusal(services, proof.Provider) is { } providerRefusal)
                    return Task.FromResult<AuthOutcome>(providerRefusal);

                // An account held to a trusted tenant renews only that tenant's Microsoft sessions: its password sessions
                // end when the rule starts to apply to it.
                if (SignInMethodRefusal(services, unit.User, proof.Provider, proof.Tenant) is { } methodRefusal)
                    return Task.FromResult<AuthOutcome>(methodRefusal);

                if (proof.Subject != services.HashIds.Encode<UserDTO>(unit.User.ID))
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.InvalidGrant));

                var now = services.Clock.GetUtcNow();
                var next = ExistingSessionStep(services, unit, proof, now);

                if (next is not null)
                    return Task.FromResult<AuthOutcome>(Restricted(next.Value, now));

                // Every renewal records LastSeen. The apps' renewal timer keeps it current through both refresh addresses.
                unit.User.UserLog ??= new Data.Entities.UserLog();
                unit.User.UserLog.LastSeen = now;

                return Task.FromResult<AuthOutcome>(Issue(services, unit, proof, now));
            }, ct);
        });

    /// <summary>
    /// With rotation on, refreshes the session a signed refresh token names (<c>sid</c>). The row names the client it was
    /// issued to, and the admission checks run on what the row recorded, under the user's lock. The token ID (<c>jti</c>) is
    /// checked there too: the current one refreshes, the one before it does until the new one is used (once, after the reuse
    /// window, and not on two refreshes in a row), and an older one ends the session.
    /// </summary>
    internal static async Task<AuthOutcome> RefreshSessionAsync(
        IdentityAdmissionServices services,
        SignedInContext credential,
        CancellationToken ct)
    {
        var session = await FindSessionAsync(services, credential, ct);

        if (session is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var client = new AuthenticationClient(session.ClientID, session.Audience, session.External);

        // Identity's own session stays bound to this authority. An app's session is checked against the app as it is now.
        if (session.AppBinding is null && client != services.Client)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var target = services with { Client = client };

        services.Observe?.Invoke("RefreshProof");

        return await services.Store.AdmitAsync<AuthOutcome>(
            session.AccountID,
            null,
            client,
            unit => new AdmissionSessions(target, unit, services.Clock.GetUtcNow()).RefreshAsync(session.ID, credential.TokenID!, ct),
            ct);
    }

    /// <summary>
    /// With rotation on, an expired refresh token of a session is refused, and the session is deleted when it has not been
    /// refreshed since: its refresh lifetime has passed. A session refreshed since with a newer token goes on.
    /// </summary>
    internal static async Task<AuthOutcome> EndExpiredSessionAsync(
        IdentityAdmissionServices services,
        SignedInContext credential,
        CancellationToken ct)
    {
        var session = await FindSessionAsync(services, credential, ct);

        if (session is null)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var client = new AuthenticationClient(session.ClientID, session.Audience, session.External);

        return await services.Store.AdmitAsync<AuthOutcome>(session.AccountID, null, client, async unit =>
        {
            if (await services.Sessions.FindAsync(unit.User.ID, session.ID, ct) is { } current &&
                !services.Sessions.IsLive(current))
            {
                await services.Sessions.RevokeAsync(
                    unit.User.ID,
                    current.ID,
                    ShiftSoftware.ShiftIdentity.Auth.Sessions.SessionRevokeReason.Expired,
                    ct);
            }

            return Refuse(AuthenticationFailure.InvalidGrant);
        }, ct);
    }

    // The session a signed refresh token names, of the user it names; null when there is none.
    private static async Task<UserSession?> FindSessionAsync(
        IdentityAdmissionServices services,
        SignedInContext credential,
        CancellationToken ct) =>
        credential is { SessionID: { } sessionID, TokenID: not null }
            ? await services.Sessions.FindAsync(credential.Proof.UserID, sessionID, ct)
            : null;

    /// <summary>
    /// With rotation on, a signed refresh token issued without a session (before rotation was turned on, or while it was
    /// off): checked as a refresh checks it with rotation off, recorded as used, and answered with a new session. Each
    /// such token starts one session, once.
    /// </summary>
    internal static async Task<AuthOutcome> AdoptSignedSessionAsync(
        IdentityAdmissionServices services,
        SignedInContext credential,
        string refreshToken,
        CancellationToken ct)
    {
        var proof = credential.Proof;
        var client = new AuthenticationClient(proof.ClientID, proof.Audience, proof.External);

        if (proof.AppBinding is null && client != services.Client)
            return Refuse(AuthenticationFailure.InvalidGrant);

        var target = services with { Client = client };

        services.Observe?.Invoke("RefreshProof");

        return await services.Store.AdmitAsync<AuthOutcome>(
            proof.UserID,
            null,
            client,
            unit => AdoptCheckedAsync(target, unit, credential, refreshToken, ct),
            ct);
    }

    private static async Task<AuthOutcome> AdoptCheckedAsync(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SignedInContext credential,
        string refreshToken,
        CancellationToken ct)
    {
        var proof = credential.Proof;

        // Time can pass while waiting for the admission lock. Revalidate the same credential.
        if (services.Tokens.ValidateRefresh(refreshToken, services.Client) is null)
            return Refuse(AuthenticationFailure.Expired);

        if (proof.Subject != services.HashIds.Encode<UserDTO>(unit.User.ID))
            return Refuse(AuthenticationFailure.InvalidGrant);

        var now = services.Clock.GetUtcNow();
        var digest = UsedTokenDigest(services, refreshToken);
        var used = await services.Store.FindUsedRefreshTokenAsync(digest, ct);

        // A token used before gets the same answer again while the session it started has not been used: inside the reuse
        // window (two tabs that held it), and once after it (the answer was lost). Otherwise it is refused, and the session
        // it started ends.
        var repeat = used is null
            ? (TokenRepeat?)null
            : await RepeatOfAsync(services, unit, used, now, ct);

        if (repeat == TokenRepeat.Refused)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (repeat == TokenRepeat.Reused)
        {
            await services.Sessions.RevokeAsync(
                unit.User.ID,
                used!.SessionID!.Value,
                ShiftSoftware.ShiftIdentity.Auth.Sessions.SessionRevokeReason.RefreshTokenReused,
                ct);

            return Refuse(AuthenticationFailure.InvalidGrant);
        }

        var sessions = new AdmissionSessions(services, unit, now);

        if (sessions.Checked(proof).Refusal is { } refusal)
            return refusal;

        if (used is null)
        {
            used = new UsedRefreshToken
            {
                UserID = unit.User.ID,
                TokenDigest = digest,
                UsedAt = now,
                ExpiresAt = credential.ExpiresAt,
            };

            services.Store.AddUsedRefreshToken(used);
        }
        else if (repeat == TokenRepeat.Retry)
        {
            // Later than the session's sign-in from now on: the retry is used up. A new window starts, for two tabs that
            // retry at once.
            used.UsedAt = now;
        }

        return await sessions.AdoptAsync(proof, System.Buffers.Text.Base64Url.EncodeToString(digest), used, ct);
    }

    private static async Task<TokenRepeat> RepeatOfAsync(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        UsedRefreshToken used,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (used.UserID != unit.User.ID || used.SessionID is not { } sessionID)
            return TokenRepeat.Refused;

        if (await services.Sessions.FindAsync(unit.User.ID, sessionID, ct) is not { } session || !services.Sessions.IsLive(session))
            return TokenRepeat.Refused;

        // The token the session started with has been used, or replaced: this one's answer arrived.
        if (session.RotatedAt is not null)
            return TokenRepeat.Reused;

        if (now <= used.UsedAt.AddSeconds(services.Options.RefreshReuseGraceSeconds))
            return TokenRepeat.InWindow;

        // The first use is recorded just before the session signs in, a retry after it.
        return used.UsedAt > session.SignedInAt
            ? TokenRepeat.Reused
            : TokenRepeat.Retry;
    }

    // What a refresh token without a session is when it comes again.
    private enum TokenRepeat
    {
        Refused,
        InWindow,
        Retry,
        Reused,
    }

    /// <summary>The digest a used refresh token without a session is recorded by: HMAC-SHA256 with the operation key.</summary>
    internal static byte[] UsedTokenDigest(IdentityAdmissionServices services, string refreshToken) =>
        HMACSHA256.HashData(services.Options.OperationKey, Encoding.UTF8.GetBytes(refreshToken));

    internal static Task<AuthOutcome> ExchangeLegacyRefreshAsync(
        IdentityAdmissionServices services,
        RenewSessionRequest request,
        CancellationToken ct) =>
        AtBoundary(async () =>
        {
            if (!Valid(request) || services.Client.External || services.LegacyRefreshTokens is not { } legacyTokens)
                return Refuse(AuthenticationFailure.InvalidGrant);

            var legacy = legacyTokens.Validate(request.RefreshToken);

            if (legacy is null)
                return Refuse(AuthenticationFailure.InvalidGrant);

            if (LegacySubject(services, legacy.Subject) is not { } userID)
                return Refuse(AuthenticationFailure.InvalidGrant);

            var digest = HMACSHA256.HashData(services.Options.OperationKey, Encoding.UTF8.GetBytes(request.RefreshToken));

            services.Observe?.Invoke("LegacyRefreshProof");

            return await services.Store.AdmitLegacyRefreshAsync<AuthOutcome>(userID, digest, services.Client, async unit =>
            {
                if (unit.Operation is not null)
                    return Refuse(AuthenticationFailure.InvalidGrant);

                var current = legacyTokens.Validate(request.RefreshToken);
                var now = services.Clock.GetUtcNow();

                if (current is null ||
                    current.Subject != legacy.Subject ||
                    current.ExpiresAt != legacy.ExpiresAt ||
                    now >= legacy.ExpiresAt)
                    return Refuse(AuthenticationFailure.Expired);

                var refusal = LegacyCredentialRefusal(services, unit) ?? SignInMethodRefusal(services, unit.User, null, null);

                if (refusal is not null)
                    return refusal;

                var proof = new SessionProof(
                    unit.User.ID,
                    unit.Security.SecurityVersion,
                    unit.Policy.Revision,
                    unit.Security.FactorGeneration,
                    false,
                    DateTimeOffset.UnixEpoch,
                    services.Client.ID,
                    services.Client.Audience,
                    false,
                    services.HashIds.Encode<UserDTO>(unit.User.ID),
                    LegacyCompatibilityExpiresAt: legacy.ExpiresAt);

                var exchange = new AuthenticationOperation
                {
                    ID = Guid.NewGuid(),
                    UserID = unit.User.ID,
                    Purpose = AuthenticationOperationPurpose.LegacyRefreshExchange,
                    State = AuthenticationOperationState.Completed,
                    SecurityVersion = unit.Security.SecurityVersion,
                    PolicyRevision = unit.Policy.Revision,
                    FactorGeneration = unit.Security.FactorGeneration,
                    ClientID = services.Client.ID,
                    Audience = services.Client.Audience,
                    External = false,
                    HandleDigest = digest,
                    CreatedAt = now,
                    ExpiresAt = legacy.ExpiresAt,
                    CompletedAt = now,
                };

                unit.AddOperation(exchange);
                unit.User.UserLog ??= new Data.Entities.UserLog();
                unit.User.UserLog.LastSeen = now;
                unit.Audit("LegacyRefreshExchanged", now, exchange.ID);

                return await IssueAsync(services, unit, proof, now, ct, freshAuthentication: false);
            }, ct);
        });

    /// <summary>Both the hash-encoded subject of current credentials and the numeric subject of older ones.</summary>
    internal static long? LegacySubject(IdentityAdmissionServices services, string subject)
    {
        try
        {
            var userID = services.HashIds.Decode<UserDTO>(subject);

            if (userID <= 0 && !long.TryParse(subject, NumberStyles.None, CultureInfo.InvariantCulture, out userID))
                return null;

            return userID > 0 ? userID : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
