using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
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

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

internal static class AdmissionRules
{
    internal static SignedInContext? ReadSignedIn(IdentityAdmissionServices services, string? authorization) =>
        authorization is not null && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? services.Tokens.ValidateAccess(authorization[7..], services.Client)
            : null;

    internal static AuthenticationRefused? SignedInRefusal(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SignedInContext signedIn)
    {
        var proof = signedIn.Proof;

        var refusal = CommonRefusal(services, unit, proof.SecurityVersion, proof.PolicyRevision);

        if (refusal is not null)
            return refusal;

        if (services.Clock.GetUtcNow() >= signedIn.ExpiresAt)
            return Refuse(AuthenticationFailure.Expired);

        if (!Services.AuthService.AppSessionIsCurrent(unit, proof))
            return Refuse(AuthenticationFailure.ClientDenied);

        if (ProviderRefusal(services, proof.Provider) is { } providerRefusal)
            return providerRefusal;

        if (SignInMethodRefusal(services, unit.User, proof.Provider, proof.Tenant) is { } methodRefusal)
            return methodRefusal;

        return unit.Security.FactorGeneration != proof.FactorGeneration ||
            proof.Subject != services.HashIds.Encode<UserDTO>(unit.User.ID)
                ? Refuse(AuthenticationFailure.StaleOperation)
                : null;
    }

    internal static AuthenticationRefused? CommonRefusal(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        long version,
        long policy)
    {
        services.Observe?.Invoke("AdmissionLock");

        if (!unit.User.IsActive || unit.User.IsDeleted)
            return Refuse(AuthenticationFailure.AccountUnavailable);

        if (unit.Security.SecurityVersion != version || unit.Policy.Revision != policy)
            return Refuse(AuthenticationFailure.StaleOperation);

        if (services.Options.PolicyRevision != unit.Policy.Revision)
            return Refuse(AuthenticationFailure.Unavailable);

        return null;
    }

    /// <summary>
    /// The legacy refresh and temporary-step formats bind no version; this is the recorded one-time stamping
    /// exception, applied to the first presentation of a pre-cutover credential only.
    /// </summary>
    internal static AuthenticationRefused? LegacyCredentialRefusal(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit)
    {
        services.Observe?.Invoke("AdmissionLock");

        if (!unit.User.IsActive || unit.User.IsDeleted)
            return Refuse(AuthenticationFailure.AccountUnavailable);

        return services.Options.PolicyRevision != unit.Policy.Revision
            ? Refuse(AuthenticationFailure.Unavailable)
            : null;
    }

    internal static AuthenticationStep? LocalStep(
        IdentitySecurityTransaction unit,
        bool mfaSatisfied,
        bool ignorePasswordChange = false)
    {
        if (unit.User.RequireChangePassword && !ignorePasswordChange)
            return AuthenticationStep.PasswordChange;

        if (unit.Security.LocalMfaRecoveryRequired)
            return AuthenticationStep.MfaRecovery;

        if (MfaApplies(unit))
        {
            if (unit.Security.ProtectedTotpSecret is null && unit.Policy.MfaMandatory)
                return AuthenticationStep.NewMfa;

            if (unit.Security.ProtectedTotpSecret is not null && !mfaSatisfied)
                return AuthenticationStep.ExistingMfa;
        }

        if (unit.Policy.RequireVerifiedEmail &&
            !string.IsNullOrWhiteSpace(unit.User.Email) &&
            !unit.User.EmailVerified)
            return AuthenticationStep.EmailVerification;

        return null;
    }

    /// <summary>
    /// Whether the account uses MFA. An account that allows device sign-in never does, even where the host makes MFA
    /// mandatory: whoever signs a device in types the account's password on their phone and does not hold its
    /// authenticator. An authenticator it already has is kept, and applies again once device sign-in is turned off.
    /// A required recovery is an administrator's lock, not an MFA prompt, so it still applies.
    /// </summary>
    internal static bool MfaApplies(IdentitySecurityTransaction unit) => unit.Policy.MfaEnabled && !unit.User.AllowDeviceSignIn;

    /// <summary>The host requires an authenticator on every account that uses MFA, so none can be turned off.</summary>
    internal static bool MfaMandatory(IdentitySecurityTransaction unit) => MfaApplies(unit) && unit.Policy.MfaMandatory;

    /// <summary>
    /// A converted legacy session keeps only its former ordinary-session capability until the old credential's
    /// deadline. The marker is not MFA or freshness proof; sensitive flows continue to inspect those claims.
    /// </summary>
    internal static AuthenticationStep? ExistingSessionStep(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SessionProof proof,
        DateTimeOffset now) =>
        proof.LegacyCompatibilityExpiresAt is { } deadline && now < deadline
            ? null
            : SessionStep(services, unit, proof.Provider, proof.MfaSatisfied, proof.Tenant);

    /// <summary>
    /// The step a session's proof still owes. A local proof owes every local step. A provider proof never owes the
    /// password change or the verified-email gate (the provider verified the email), and owes the authenticator only
    /// where the host's settings for that provider ask for Shift MFA. A Microsoft proof from a trusted tenant that
    /// enforces its own MFA owes nothing.
    /// </summary>
    internal static AuthenticationStep? SessionStep(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        Core.Authentication.SignInProvider? provider,
        bool mfaSatisfied,
        string? tenant = null)
    {
        if (provider is null)
            return LocalStep(unit, mfaSatisfied);

        if (TenantSkipsShiftMfa(services, provider, tenant))
            return null;

        if (services.Provider(provider.Value) is not { RequireShiftMfa: true })
            return null;

        if (unit.Security.LocalMfaRecoveryRequired)
            return AuthenticationStep.MfaRecovery;

        if (!MfaApplies(unit))
            return null;

        if (unit.Security.ProtectedTotpSecret is null)
            return unit.Policy.MfaMandatory ? AuthenticationStep.NewMfa : null;

        return mfaSatisfied ? null : AuthenticationStep.ExistingMfa;
    }

    /// <summary>
    /// The trusted tenant an account must sign in through: the one its email's domain is held to. The built-in
    /// administrator (the protected account the host seeds) is never held to one, so emergency access never depends on
    /// Microsoft or on its email.
    /// </summary>
    internal static TrustedMicrosoftTenant? RequiredTenant(IdentityAdmissionServices services, Data.Entities.User user) =>
        user.IsProtected ? null : services.TrustedTenants.ForEmail(user.Email);

    /// <summary>
    /// Refuses a proof the account may not use: a password (or any local proof) for an account held to a trusted tenant,
    /// or a provider proof from anywhere but that tenant. Null when the proof is allowed.
    /// </summary>
    internal static AuthenticationRefused? SignInMethodRefusal(
        IdentityAdmissionServices services,
        Data.Entities.User user,
        Core.Authentication.SignInProvider? provider,
        string? tenant)
    {
        if (RequiredTenant(services, user) is not { } required)
            return null;

        if (provider is null)
            return Refuse(AuthenticationFailure.PasswordSignInDisabled);

        return provider == Core.Authentication.SignInProvider.Microsoft && tenant == required.ID
            ? null
            : Refuse(AuthenticationFailure.ProviderNotAllowedForAccount);
    }

    /// <summary>A Microsoft proof from a trusted tenant that enforces its own MFA: never asked for the Shift authenticator.</summary>
    internal static bool TenantSkipsShiftMfa(
        IdentityAdmissionServices services,
        Core.Authentication.SignInProvider? provider,
        string? tenant) =>
        provider == Core.Authentication.SignInProvider.Microsoft &&
        services.TrustedTenants.Find(tenant) is { SkipMfa: true };

    /// <summary>A provider session ends when the host turns that provider off.</summary>
    internal static AuthenticationRefused? ProviderRefusal(
        IdentityAdmissionServices services,
        Core.Authentication.SignInProvider? provider) =>
        provider is null || services.Provider(provider.Value) is not null
            ? null
            : Refuse(AuthenticationFailure.ClientDenied);

    // A step that continues a provider sign-in (its operation carries the provider) issues a provider session.
    internal static SessionProof Proof(
        IdentitySecurityTransaction unit,
        IdentityAdmissionServices services,
        bool mfa,
        DateTimeOffset now) =>
        new(
            unit.User.ID,
            unit.Security.SecurityVersion,
            unit.Policy.Revision,
            unit.Security.FactorGeneration,
            mfa,
            now,
            services.Client.ID,
            services.Client.Audience,
            services.Client.External,
            services.HashIds.Encode<UserDTO>(unit.User.ID),
            Provider: unit.Operation?.SessionProvider,
            Tenant: unit.Operation?.SessionTenant);

    /// <summary>
    /// Answers a proof the admission accepted with tokens. With rotation on, the device's session starts, and
    /// <paramref name="replaces"/> (the session of the device asking) ends. With rotation off, the refresh token is the
    /// signed one and nothing is stored; a session left from a time with rotation on that the device asking held ends.
    /// A fresh authentication clears the failure count and is audited.
    /// </summary>
    internal static async Task<AuthOutcome> IssueAsync(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SessionProof proof,
        DateTimeOffset now,
        CancellationToken ct,
        bool freshAuthentication = true,
        long? replaces = null)
    {
        if (freshAuthentication)
        {
            unit.Security.FailedProofs = 0;
            unit.Security.FailureWindowStart = null;
            unit.Audit("SessionIssued", now);
        }

        if (services.Options.RotateRefreshTokens)
            return await new AdmissionSessions(services, unit, now).SignInAsync(proof, replaces, ct);

        if (replaces is { } previous)
            await services.Sessions.RevokeAsync(unit.User.ID, previous, Auth.Sessions.SessionRevokeReason.SignedInAgain, ct);

        return Issue(services, unit, proof, now);
    }

    /// <summary>Both tokens signed, the refresh token carrying the sign-in, as before sessions: nothing is stored.</summary>
    internal static SessionIssued Issue(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SessionProof proof,
        DateTimeOffset now) =>
        new(services.Tokens.Issue(Decision(services, unit, proof, now)));

    /// <summary>What a session's access token says about the user, from the user as the admission locked it.</summary>
    internal static IssuanceDecision Decision(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        SessionProof proof,
        DateTimeOffset now)
    {
        var user = unit.User;

        // The subject travels once, as "sub" (the codec writes it with the session's common claims). A deployed
        // resource server validates with the framework's bearer registration, whose default inbound mapping turns
        // "sub" into the name-identifier claim, exactly as it turns the legacy token's "nameid"; a second copy here
        // would reach the deployed profile route as two name identifiers and break its Single read.
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.GivenName, user.FullName),
            new(ShiftIdentityClaims.ExternalToken, proof.External ? "true" : "false"),
        };

        // Required as in the legacy token: region, company and branch drive data-level access downstream (some host
        // filters are skipped when a claim is absent), and the application never saves a user without them. A missing
        // one throws here and the admission transaction rolls back, so the user gets no session. The country is
        // optional; the loaded branch's city is not.
        claims.Add(new(
            ShiftEntity.Core.Constants.CompanyIdClaim,
            services.HashIds.Encode<CompanyDTO>(user.CompanyID!.Value)));

        claims.Add(new(
            ShiftEntity.Core.Constants.RegionIdClaim,
            services.HashIds.Encode<RegionDTO>(user.RegionID!.Value)));

        claims.Add(new(
            ShiftEntity.Core.Constants.CompanyBranchIdClaim,
            services.HashIds.Encode<CompanyBranchDTO>(user.CompanyBranchID!.Value)));

        if (user.CountryID is { } country)
            claims.Add(new(ShiftEntity.Core.Constants.CountryIdClaim, services.HashIds.Encode<CountryDTO>(country)));

        if (user.CompanyBranch is { } companyBranch)
        {
            claims.Add(new(
                ShiftEntity.Core.Constants.CityIdClaim,
                services.HashIds.Encode<CityDTO>(companyBranch.CityID!.Value)));
        }

        claims.Add(new(ShiftEntity.Core.Constants.CompanyTypeClaim, user.Company?.CompanyType.ToString() ?? ""));

        foreach (var team in user.TeamUsers)
            claims.Add(new(ShiftEntity.Core.Constants.TeamIdsClaim, services.HashIds.Encode<TeamDTO>(team.TeamID)));

        if (user.Email is not null)
            claims.Add(new(ClaimTypes.Email, user.Email));

        if (user.Phone is not null)
            claims.Add(new(ClaimTypes.MobilePhone, user.Phone));

        // The administrator cover check (review F16) reads the same trees.
        foreach (var tree in Data.UserCover.HeldTrees(user))
            claims.Add(new(TypeAuthClaimTypes.AccessTree, tree));

        return new(
            proof,
            user.Username,
            user.FullName,
            claims.AsReadOnly(),
            now,
            user.Email,
            user.Phone,
            user.Signature,
            user.Company?.CompanyType);
    }

    internal static bool BudgetExhausted(UserSecurityState security, DateTimeOffset now) =>
        security.FailedProofs >= 10 &&
        security.FailureWindowStart is { } start &&
        now < start.AddMinutes(15);

    internal static void FailedProof(UserSecurityState security, DateTimeOffset now)
    {
        if (security.FailureWindowStart is not { } start || now >= start.AddMinutes(15))
        {
            security.FailureWindowStart = now;
            security.FailedProofs = 0;
        }

        security.FailedProofs++;
    }

    internal static bool Valid(object? value) =>
        value is not null &&
        Validator.TryValidateObject(value, new ValidationContext(value), new List<ValidationResult>(), true);

    internal static AuthenticationRefused Refuse(AuthenticationFailure failure) => new(failure);

    internal static ChallengeRequired Restricted(AuthenticationStep step, DateTimeOffset now) =>
        new(new(step, null, now.AddMinutes(5)));

    internal static async Task<AuthOutcome> AtBoundary(Func<Task<AuthOutcome>> action)
    {
        try
        {
            return await action();
        }
        catch (IdentitySecurityConflictException)
        {
            return Refuse(AuthenticationFailure.StaleOperation);
        }
        catch (IdentitySecurityUnavailableException)
        {
            return Refuse(AuthenticationFailure.Unavailable);
        }
        catch (ShiftSoftware.ShiftIdentity.Auth.Sessions.AuthSessionUnavailableException)
        {
            return Refuse(AuthenticationFailure.Unavailable);
        }
        catch (CryptographicException)
        {
            return Refuse(AuthenticationFailure.Unavailable);
        }
        catch (OperationCanceledException)
        {
            return Refuse(AuthenticationFailure.Unavailable);
        }
    }
}
