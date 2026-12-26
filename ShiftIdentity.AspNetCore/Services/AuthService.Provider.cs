using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

// The provider proved an account; the browser completes with this handle and its verifier. Never a v2 wire outcome.
internal sealed record ProviderProven(string Handle) : AuthOutcome;

// A confirmation popup's return: proven (no failure) or why not. The popup's page reports it; never a v2 wire outcome.
internal sealed record ProviderConfirmationReturned(AuthenticationFailure? Failure) : AuthOutcome;

public partial class AuthService
{
    /// <summary>Starts a provider sign-in for the login screen's challenge. Nothing is stored until the provider returns.</summary>
    internal static AuthOutcome StartProviderSignIn(IdentityAdmissionServices services, SignInProvider provider,
        StartProviderSignInRequest request, string redirectUri)
    {
        if (services.Provider(provider) is not { } signIn) return Refuse(AuthenticationFailure.ClientDenied);
        if (!Valid(request) || !OperationCredential.IsChallenge(request.CodeChallenge)) return Refuse(AuthenticationFailure.InvalidRequest);

        return new ProviderRedirect(new IdentityProviderRedirectFlow(services).Start(
            signIn,
            request.CodeChallenge,
            SecurityEmailTemplate.WellFormedLanguage(request.Language),
            redirectUri));
    }

    /// <summary>
    /// The provider's return. A verified email that matches an existing active account (or that account's earlier link)
    /// proves the account: the link is recorded, the email marked verified and a completion handle bound to the login
    /// screen's challenge is created. No session is issued here; the browser completes with its verifier.
    /// </summary>
    internal static Task<AuthOutcome> ProviderCallbackAsync(IdentityAdmissionServices services, SignInProvider provider,
        string? code, string? state, string? error, string redirectUri, CancellationToken ct) => AtBoundary(async () =>
    {
        if (services.Provider(provider) is not { } signIn) return Refuse(AuthenticationFailure.ClientDenied);
        var flow = new IdentityProviderRedirectFlow(services);
        if (flow.Read((AuthProvider)provider, state) is not { } payload) return Refuse(AuthenticationFailure.InvalidGrant);
        // A popup that confirms an administrator returns to its own page, never to the login screen.
        if (payload.Confirmation is { } confirmation)
            return await AccountSecurityService.ProviderConfirmationCallbackAsync(services, signIn, flow, payload, confirmation, code, error, redirectUri, ct);
        var (identity, failure) = await flow.ProveAsync(signIn, payload, code, error, redirectUri, ct);
        if (identity is null) return Refuse(failure);
        var key = RecoveryContact.Key(identity.Email!);
        var userID = await services.Store.FindProviderUserAsync(provider, identity.Directory, identity.Subject, key, ct);
        if (userID is null) return Refuse(AuthenticationFailure.ProviderAccountNotFound);
        // A Microsoft session carries its account's tenant, which the trusted-tenant rules read.
        var tenant = identity.SessionTenant(provider);
        SecurityEmail? notice = null;
        var outcome = await services.Store.AdmitAsync<AuthOutcome>(userID.Value, null, services.Client, async unit =>
        {
            if (!unit.User.IsActive || unit.User.IsDeleted) return Refuse(AuthenticationFailure.AccountUnavailable);
            if (unit.Policy.Revision != services.Options.PolicyRevision) return Refuse(AuthenticationFailure.Unavailable);
            if (!RecoveryContact.LookupMatches(unit.User, unit.Security) || unit.Security.EmailLookupKey is not { } accountKey)
                return Refuse(AuthenticationFailure.ProviderAccountNotFound);
            // An account held to a trusted tenant takes only that tenant's Microsoft accounts: nothing else is linked to it.
            if (SignInMethodRefusal(services, unit.User, provider, tenant) is { } method)
            {
                unit.Audit("ProviderRefusedForAccount", services.Clock.GetUtcNow());
                return method;
            }
            var link = await services.Store.ReadProviderLinkAsync(provider, identity.Directory, identity.Subject, ct);
            var admittedAt = services.Clock.GetUtcNow();
            if (link is not null && link.HoldsFor(unit.User.ID, accountKey))
            {
                link.LastUsedAt = admittedAt;
                link.PersonalAccount = identity.PersonalAccount;
            }
            else
            {
                // First sign-in of this identity to this account, or its link went stale with an email change: the email
                // the provider verified must be the account's own. A stale row is reused, so the identity stays unique.
                if (accountKey != key) return Refuse(AuthenticationFailure.ProviderAccountNotFound);
                if (link is null)
                {
                    link = new AuthProviderLink
                    {
                        ID = Guid.NewGuid(),
                        Provider = (AuthProvider)provider,
                        TenantID = identity.Directory,
                        ObjectID = identity.Subject,
                    };

                    services.Store.AddProviderLink(link);
                }

                link.AccountID = unit.User.ID;
                link.EmailLookupKey = accountKey;
                link.Email = identity.Email;
                link.PersonalAccount = identity.PersonalAccount;
                link.CreatedAt = admittedAt;
                link.LastUsedAt = admittedAt;

                unit.Audit("ProviderLinked", admittedAt);
                notice = new SecurityEmail(link.ID, unit.User.Email!.Trim(),
                    (provider == SignInProvider.Google ? "Google" : "Microsoft") + " sign-in linked to your account", "",
                    AuthenticationOperationPurpose.ProviderLogin, admittedAt)
                {
                    UserID = services.HashIds.Encode<Core.DTOs.User.UserDTO>(unit.User.ID), Username = unit.User.Username,
                    FullName = unit.User.FullName, ProviderAccount = identity.Email, Provider = provider,
                    Language = payload.Language
                };
            }
            // Signing in with the provider as this address proves its owner has it, as completing a verification link does.
            unit.User.EmailVerified = true;
            RecoveryContact.RecordOwnership(unit.User, unit.Security, RecoveryEmailProvenance.OwnershipVerification);
            var credential = OperationCredential.Create(services.Options.OperationKey);
            var op = new AuthenticationOperation
            {
                ID = credential.ID, UserID = unit.User.ID, Purpose = AuthenticationOperationPurpose.ProviderLogin,
                State = AuthenticationOperationState.AwaitingProviderCompletion,
                SecurityVersion = unit.Security.SecurityVersion, FactorGeneration = unit.Security.FactorGeneration,
                PolicyRevision = unit.Policy.Revision, ClientID = services.Client.ID, Audience = services.Client.Audience,
                External = services.Client.External, HandleDigest = credential.Digest, CodeChallenge = payload.Challenge,
                CreatedAt = admittedAt, ExpiresAt = admittedAt.AddMinutes(5), PasswordProvenAt = admittedAt,
                SessionProvider = provider, SessionTenant = tenant
            };
            unit.AddOperation(op);
            unit.Audit("ProviderProven", admittedAt, op.ID);
            return new ProviderProven(credential.Handle);
        }, ct);
        if (outcome is ProviderProven && notice is not null) await NotifyProviderLinkAsync(services, notice);
        return outcome;
    });

    /// <summary>
    /// Completes a provider sign-in on the login screen that started it (its verifier). Issues the session, or continues
    /// into the Shift MFA step where the host's provider settings ask for one.
    /// </summary>
    internal static Task<AuthOutcome> CompleteProviderSignInAsync(IdentityAdmissionServices services,
        CompleteProviderSignInRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request)) return Refuse(AuthenticationFailure.InvalidRequest);
        var reference = await AdmissionOperations.ReadAsync(services, request.Handle, AuthenticationOperationPurpose.ProviderLogin, ct);
        if (reference is null) return Refuse(AuthenticationFailure.InvalidGrant);
        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, services.Client, async unit =>
        {
            var refusal = AdmissionOperations.Check(services, unit, reference, request.CodeVerifier,
                AuthenticationOperationPurpose.ProviderLogin, AuthenticationOperationState.AwaitingProviderCompletion);
            if (refusal is not null) return refusal;
            var op = unit.Operation!;
            if (op.SessionProvider is null) return Refuse(AuthenticationFailure.InvalidGrant);
            if (ProviderRefusal(services, op.SessionProvider) is { } providerRefusal) return providerRefusal;
            if (SignInMethodRefusal(services, unit.User, op.SessionProvider, op.SessionTenant) is { } method) return method;
            var now = services.Clock.GetUtcNow();
            var challenge = op.CodeChallenge;
            var provenAt = op.PasswordProvenAt!.Value;
            var provider = op.SessionProvider;
            var tenant = op.SessionTenant;
            var step = SessionStep(services, unit, provider, false, tenant);
            AdmissionOperations.Finish(op, now);
            unit.User.UserLog ??= new Data.Entities.UserLog();
            unit.User.UserLog.LastSeen = now;
            return step switch
            {
                null => await IssueAsync(services, unit, Proof(unit, services, false, provenAt), now, ct),
                // The step runs from the provider's proof, as a password sign-in's step runs from its password proof.
                AuthenticationStep.ExistingMfa => AdmissionOperations.Create(services, unit, AuthenticationOperationPurpose.Login,
                    AuthenticationOperationState.AwaitingMfa, challenge, provenAt, provenAt.AddMinutes(5), passwordProvenAt: provenAt,
                    sessionProvider: provider, sessionTenant: tenant),
                AuthenticationStep.NewMfa => AdmissionOperations.Create(services, unit, AuthenticationOperationPurpose.MfaEnrollment,
                    AuthenticationOperationState.AwaitingNewFactor, challenge, provenAt, provenAt.AddMinutes(10), passwordProvenAt: provenAt,
                    prepareNewFactor: true, sessionProvider: provider, sessionTenant: tenant),
                { } other => Restricted(other, now)
            };
        }, ct);
    });

    /// <summary>
    /// The provider accounts that can sign in to the signed-in account, or, with <paramref name="userKey"/>, to that
    /// user for an operator who can read users. Only links the account's current email still holds are listed: a stale
    /// link signs in nothing.
    /// </summary>
    internal static Task<AuthOutcome> ReadProviderLinksAsync(IdentityAdmissionServices services, string? authorization,
        string? userKey, CancellationToken ct) => AtBoundary(async () =>
    {
        var signedIn = ReadSignedIn(services, authorization);
        if (signedIn is null || signedIn.Proof.External) return Refuse(AuthenticationFailure.InvalidGrant);
        long target = signedIn.Proof.UserID;
        if (userKey is not null)
        {
            try { target = services.HashIds.Decode<Core.DTOs.User.UserDTO>(userKey); }
            catch (Exception e) when (e is ArgumentException or FormatException or OverflowException) { target = 0; }
            if (target <= 0) return Refuse(AuthenticationFailure.InvalidRequest);
        }
        string? emailKey = null;
        var refusal = await services.Store.AdmitAdminAsync<AuthenticationRefused?>(signedIn.Proof.UserID, target, services.Client, (actor, unit) =>
        {
            var refused = target == signedIn.Proof.UserID ? SignedInRefusal(services, actor, signedIn)
                : AccountSecurityService.ActorRefusal(services, actor, signedIn,
                    permissions => permissions.CanRead(Core.ShiftIdentityActions.Users), requireRecent: false);
            emailKey = unit.Security.EmailLookupKey;
            return Task.FromResult(refused);
        }, ct);
        if (refusal is not null) return refusal;
        var links = await services.Store.ReadProviderLinksAsync(target, ct);
        return new ProviderLinksRead(links.Where(x => emailKey is not null && x.EmailLookupKey == emailKey)
            .Select(x => new ProviderLinkView((SignInProvider)x.Provider, x.Email ?? "", x.PersonalAccount, x.CreatedAt, x.LastUsedAt))
            .ToList());
    });

    // A notice, not a grant: best effort after the commit, bounded like any handoff, and never a reason to refuse the sign-in.
    private static async Task NotifyProviderLinkAsync(IdentityAdmissionServices services, SecurityEmail notice)
    {
        if (services.EmailSink is not { } sink) return;
        using var budget = new CancellationTokenSource(services.DeliveryLimits.HandoffTimeoutMilliseconds);
        try { await sink.DeliverAsync(notice, budget.Token).WaitAsync(budget.Token); }
        catch (Exception) { services.Observe?.Invoke("ProviderNoticeUnconfirmed"); }
    }
}
