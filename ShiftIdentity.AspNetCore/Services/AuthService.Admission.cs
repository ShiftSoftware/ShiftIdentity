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
    internal static Task<AuthOutcome> BeginLoginAsync(IdentityAdmissionServices services, PasswordLoginRequest request, CancellationToken ct) =>
        AtBoundary(async () =>
        {
            var startedAt = services.Clock.GetUtcNow();
            if (request is null) return Refuse(AuthenticationFailure.InvalidRequest);
            request = request with { Username = request.Username?.Trim()! };
            if (!Valid(request) || !OperationCredential.IsChallenge(request.CodeChallenge))
                return Refuse(AuthenticationFailure.InvalidRequest);
            var snapshot = await services.Store.ReadProofAsync(request.Username, services.Client, ct);
            if (snapshot is null) return Refuse(AuthenticationFailure.InvalidProof);
            var validPassword = HashService.VerifyVersionedPassword(request.Password, snapshot.User.Salt, snapshot.User.PasswordHash);
            var provenAt = services.Clock.GetUtcNow();
            var upgrade = validPassword && VersionedPasswordHash.NeedsUpgrade(snapshot.User.PasswordHash)
                ? HashService.GenerateVersionedHash(request.Password) : null;
            services.Observe?.Invoke("PasswordProof");
            return await services.Store.AdmitAsync<AuthOutcome>(snapshot.User.ID, null, services.Client, unit =>
            {
                var now = services.Clock.GetUtcNow();
                var refusal = CommonRefusal(services, unit, snapshot.Security.SecurityVersion, snapshot.Policy.Revision);
                if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
                if (!CryptographicOperations.FixedTimeEquals(snapshot.User.PasswordHash, unit.User.PasswordHash) ||
                    !CryptographicOperations.FixedTimeEquals(snapshot.User.Salt, unit.User.Salt) ||
                    snapshot.Security.FactorGeneration != unit.Security.FactorGeneration)
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));
                if (BudgetExhausted(unit.Security, now))
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.AttemptsExhausted));
                if (unit.User.LockDownUntil is { } lockedUntil && lockedUntil > now.UtcDateTime)
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.AttemptsExhausted));
                if (!validPassword)
                {
                    FailedProof(unit.Security, now);
                    unit.Audit("InvalidPassword", now);
                    return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.InvalidProof));
                }
                if (now >= startedAt.AddMinutes(5)) return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.Expired));
                // Only after a correct password, so the refusal never says which usernames are held to a tenant.
                if (SignInMethodRefusal(services, unit.User, null, null) is { } method) return Task.FromResult<AuthOutcome>(method);
                // A correct password clears the counter the direct issuer (an Azure Functions login) keeps on the same
                // account, and records the sign-in, also before a further step.
                unit.User.LoginAttempts = 0;
                unit.User.LockDownUntil = null;
                unit.User.UserLog ??= new Data.Entities.UserLog();
                unit.User.UserLog.LastSeen = now;
                if (upgrade is not null)
                {
                    unit.User.PasswordHash = upgrade.PasswordHash;
                    unit.User.Salt = upgrade.Salt;
                }
                return Task.FromResult(ContinuePasswordLogin(services, unit, request.CodeChallenge, startedAt, provenAt));
            }, ct);
        });

    // All local restrictions use the locked staged policy/factor state.
    private static AuthOutcome ContinuePasswordLogin(IdentityAdmissionServices services, IdentitySecurityTransaction unit,
        string challenge, DateTimeOffset started, DateTimeOffset provenAt)
    {
        var next = LocalStep(unit, false);
        return next switch
        {
            AuthenticationStep.PasswordChange => AdmissionOperations.Create(services, unit,
                AuthenticationOperationPurpose.PasswordChange, AuthenticationOperationState.AwaitingNewPassword,
                challenge, started, started.AddMinutes(5), PasswordChangeOrigin.RequiredLogin, provenAt),
            AuthenticationStep.NewMfa => AdmissionOperations.Create(services, unit,
                AuthenticationOperationPurpose.MfaEnrollment, AuthenticationOperationState.AwaitingNewFactor,
                challenge, started, started.AddMinutes(10), passwordProvenAt: provenAt, prepareNewFactor: true),
            AuthenticationStep.ExistingMfa => AdmissionOperations.Create(services, unit,
                AuthenticationOperationPurpose.Login, AuthenticationOperationState.AwaitingMfa,
                challenge, started, started.AddMinutes(5), passwordProvenAt: provenAt),
            { } step => Restricted(step, services.Clock.GetUtcNow()),
            null => Issue(services, unit, Proof(unit, services, false, provenAt), services.Clock.GetUtcNow())
        };
    }

    internal static Task<AuthOutcome> CompleteLoginMfaAsync(IdentityAdmissionServices services, string? handle,
        CompleteMfaRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request)) return Refuse(AuthenticationFailure.InvalidRequest);
        var reference = await AdmissionOperations.ReadAsync(services, handle, AuthenticationOperationPurpose.Login, ct);
        if (reference is null) return Refuse(AuthenticationFailure.InvalidGrant);
        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, unit =>
        {
            var refusal = AdmissionOperations.Check(services, unit, reference, request.CodeVerifier,
                AuthenticationOperationPurpose.Login, AuthenticationOperationState.AwaitingMfa);
            if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
            // A provider sign-in that asks for Shift MFA continues here too; its operation carries the provider.
            var pending = unit.Operation!;
            if (SignInMethodRefusal(services, unit.User, pending.SessionProvider, pending.SessionTenant) is { } method)
                return Task.FromResult<AuthOutcome>(method);
            if (SessionStep(services, unit, pending.SessionProvider, false, pending.SessionTenant) != AuthenticationStep.ExistingMfa)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.StaleOperation));
            refusal = AdmissionOperations.VerifyMfa(services, unit, request.Code);
            if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
            var op = unit.Operation!;
            var now = services.Clock.GetUtcNow();
            AdmissionOperations.Finish(op, now);
            var remaining = SessionStep(services, unit, op.SessionProvider, true, op.SessionTenant);
            return Task.FromResult<AuthOutcome>(remaining is not null ? Restricted(remaining.Value, now)
                : Issue(services, unit, Proof(unit, services, true, op.PasswordProvenAt ?? op.CreatedAt), now));
        }, ct);
    });
    // Renews a session of services.Client. RenewProvenSessionAsync sets that client from the signed token.
    internal static Task<AuthOutcome> RenewSessionAsync(IdentityAdmissionServices services, RenewSessionRequest request,
        CancellationToken ct) =>
        AtBoundary(async () =>
        {
            if (!Valid(request)) return Refuse(AuthenticationFailure.InvalidRequest);
            var proof = services.Tokens.ValidateRefresh(request.RefreshToken, services.Client);
            if (proof is null) return Refuse(AuthenticationFailure.InvalidGrant);
            services.Observe?.Invoke("RefreshProof");
            return await services.Store.AdmitAsync<AuthOutcome>(proof.UserID, null, services.Client, unit =>
            {
                var refusal = CommonRefusal(services, unit, proof.SecurityVersion, proof.PolicyRevision);
                if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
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
                if (next is not null) return Task.FromResult<AuthOutcome>(Restricted(next.Value, now));
                // Every renewal records LastSeen. The apps' renewal timer keeps it current through both refresh addresses.
                unit.User.UserLog ??= new Data.Entities.UserLog();
                unit.User.UserLog.LastSeen = now;

                return Task.FromResult(Issue(services, unit, proof, now, false));
            }, ct);
        });

    internal static Task<AuthOutcome> ExchangeLegacyRefreshAsync(IdentityAdmissionServices services,
        RenewSessionRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request) || services.Client.External || services.LegacyRefreshTokens is not { } legacyTokens)
            return Refuse(AuthenticationFailure.InvalidGrant);
        var legacy = legacyTokens.Validate(request.RefreshToken);
        if (legacy is null) return Refuse(AuthenticationFailure.InvalidGrant);
        if (LegacySubject(services, legacy.Subject) is not { } userID) return Refuse(AuthenticationFailure.InvalidGrant);
        var digest = HMACSHA256.HashData(services.Options.OperationKey, Encoding.UTF8.GetBytes(request.RefreshToken));
        services.Observe?.Invoke("LegacyRefreshProof");
        return await services.Store.AdmitLegacyRefreshAsync<AuthOutcome>(userID, digest, services.Client, unit =>
        {
            if (unit.Operation is not null) return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.InvalidGrant));
            var current = legacyTokens.Validate(request.RefreshToken);
            var now = services.Clock.GetUtcNow();
            if (current is null || current.Subject != legacy.Subject || current.ExpiresAt != legacy.ExpiresAt || now >= legacy.ExpiresAt)
                return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.Expired));
            var refusal = LegacyCredentialRefusal(services, unit) ?? SignInMethodRefusal(services, unit.User, null, null);
            if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
            var proof = new SessionProof(unit.User.ID, unit.Security.SecurityVersion, unit.Policy.Revision,
                unit.Security.FactorGeneration, false, DateTimeOffset.UnixEpoch, services.Client.ID,
                services.Client.Audience, false, services.HashIds.Encode<UserDTO>(unit.User.ID),
                LegacyCompatibilityExpiresAt: legacy.ExpiresAt);
            var exchange = new AuthenticationOperation
            {
                ID = Guid.NewGuid(), UserID = unit.User.ID,
                Purpose = AuthenticationOperationPurpose.LegacyRefreshExchange,
                State = AuthenticationOperationState.Completed,
                SecurityVersion = unit.Security.SecurityVersion, PolicyRevision = unit.Policy.Revision,
                FactorGeneration = unit.Security.FactorGeneration, ClientID = services.Client.ID,
                Audience = services.Client.Audience, External = false, HandleDigest = digest,
                CreatedAt = now, ExpiresAt = legacy.ExpiresAt, CompletedAt = now
            };
            unit.AddOperation(exchange);
            unit.User.UserLog ??= new Data.Entities.UserLog();
            unit.User.UserLog.LastSeen = now;
            unit.Audit("LegacyRefreshExchanged", now, exchange.ID);
            return Task.FromResult(Issue(services, unit, proof, now, freshAuthentication: false));
        }, ct);
    });

    /// <summary>Both the hash-encoded subject of current credentials and the numeric subject of older ones.</summary>
    internal static long? LegacySubject(IdentityAdmissionServices services, string subject)
    {
        try
        {
            var userID = services.HashIds.Decode<UserDTO>(subject);
            if (userID <= 0 && !long.TryParse(subject, NumberStyles.None, CultureInfo.InvariantCulture, out userID)) return null;
            return userID > 0 ? userID : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
