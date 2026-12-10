using System.Security.Cryptography;
using System.Text.Json;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Auth;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

public partial class AuthService
{
    // v2/app-code and the deployed api/Auth/AuthCode run this. The deployed address sends its DTO through
    // DeployedAppCodeRequest and answers with DeployedAppCode.
    internal static Task<AuthOutcome> CreateAppCodeAsync(IdentityAdmissionServices services, string? authorization,
        CreateAppCodeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (request is null || !ValidAppID(request.AppId) || !ValidAppChallenge(request.CodeChallenge) ||
            !RelativeReturnUrl(request.ReturnUrl)) return Refuse(AuthenticationFailure.InvalidRequest);
        var signedIn = ReadSignedIn(services, authorization);
        // Only the identity application's ordinary session may transfer its proof to a destination app.
        if (signedIn is null || signedIn.Proof.External) return Refuse(AuthenticationFailure.InvalidGrant);
        var destination = new AuthenticationClient(request.AppId, request.AppId, External: true);
        services.Observe?.Invoke("AppCodeProof");
        return await services.Store.AdmitAppAsync<AuthOutcome>(signedIn.Proof.UserID, services.Client, destination, unit =>
        {
            var refusal = SignedInRefusal(services, unit, signedIn);
            if (refusal is not null) return Task.FromResult<AuthOutcome>(refusal);
            if (!PublicApp(unit.App, destination)) return Task.FromResult<AuthOutcome>(Refuse(AuthenticationFailure.ClientDenied));
            var now = services.Clock.GetUtcNow();
            var next = ExistingSessionStep(services, unit, signedIn.Proof, now);
            if (next is not null) return Task.FromResult<AuthOutcome>(Restricted(next.Value, now));
            var expiresAt = now.AddMinutes(5);
            if (signedIn.Proof.LegacyCompatibilityExpiresAt is { } compatibilityDeadline && compatibilityDeadline < expiresAt)
                expiresAt = compatibilityDeadline;
            var op = new AuthenticationOperation
            {
                ID = Guid.NewGuid(), UserID = unit.User.ID, Purpose = AuthenticationOperationPurpose.AppExchange,
                State = AuthenticationOperationState.AwaitingAppExchange,
                SecurityVersion = signedIn.Proof.SecurityVersion, PolicyRevision = signedIn.Proof.PolicyRevision,
                FactorGeneration = signedIn.Proof.FactorGeneration, ClientID = destination.ID,
                Audience = destination.Audience, External = true, CodeChallenge = request.CodeChallenge,
                AppBinding = BindApp(unit.App!), SessionAuthenticatedAt = signedIn.Proof.AuthenticatedAt,
                SessionMfaSatisfied = signedIn.Proof.MfaSatisfied,
                SessionLegacyCompatibilityExpiresAt = signedIn.Proof.LegacyCompatibilityExpiresAt,
                SessionProvider = signedIn.Proof.Provider, SessionTenant = signedIn.Proof.Tenant,
                CreatedAt = now, ExpiresAt = expiresAt
            };
            unit.AddOperation(op);
            unit.Audit("AppCodeCreated", now, op.ID);
            return Task.FromResult<AuthOutcome>(new AppCodeIssued(
                op.ID,
                op.ExpiresAt,
                op.ClientID,
                unit.App!.DisplayName,
                unit.App.RedirectUri,
                request.ReturnUrl));
        }, ct);
    });

    // v2/app-code/token and the deployed api/Auth/TokenWithAppIdOnly run this. The deployed address sends its DTO
    // through DeployedExchangeRequest.
    internal static Task<AuthOutcome> ExchangeAppCodeAsync(IdentityAdmissionServices services,
        ExchangeAppCodeRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        // Keep the deployed Guid verifier and SHA-512 challenge. Hash its exact text, including its casing.
        if (request is null || request.Code == Guid.Empty || !ValidAppID(request.AppId) ||
            request.CodeVerifier is not { Length: > 0 and <= 128 } || !Guid.TryParse(request.CodeVerifier, out _))
            return Refuse(AuthenticationFailure.InvalidRequest);
        var reference = await services.Store.ReadOperationAsync(request.Code, ct);
        if (reference is null || reference.Purpose != AuthenticationOperationPurpose.AppExchange ||
            reference.ClientID != request.AppId || reference.Audience != request.AppId || !reference.External)
            return Refuse(AuthenticationFailure.InvalidGrant);
        var destination = new AuthenticationClient(reference.ClientID, reference.Audience, true);
        var targetServices = services with { Client = destination };
        services.Observe?.Invoke("AppExchangeProof");
        return await services.Store.AdmitAsync<AuthOutcome>(reference.UserID, reference.ID, destination, async unit =>
        {
            var op = unit.Operation;
            if (op is null || op.UserID != reference.UserID || op.Purpose != AuthenticationOperationPurpose.AppExchange ||
                op.ClientID != destination.ID || op.Audience != destination.Audience || !op.External ||
                op.State != AuthenticationOperationState.AwaitingAppExchange)
                return Refuse(AuthenticationFailure.InvalidGrant);
            var refusal = CommonRefusal(targetServices, unit, op.SecurityVersion, op.PolicyRevision);
            if (refusal is not null) return refusal;
            var now = services.Clock.GetUtcNow();
            if (now >= op.ExpiresAt) return Refuse(AuthenticationFailure.Expired);
            if (op.FactorGeneration != unit.Security.FactorGeneration || !PublicApp(unit.App, destination) ||
                op.AppBinding != BindApp(unit.App!) || op.SessionAuthenticatedAt is not { } authenticatedAt ||
                authenticatedAt > now || op.SessionMfaSatisfied is not { } mfa ||
                op.SessionLegacyCompatibilityExpiresAt is { } compatibilityDeadline && compatibilityDeadline <= now)
                return Refuse(AuthenticationFailure.StaleOperation);
            if (!ValidAppChallenge(op.CodeChallenge) || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(op.CodeChallenge), Convert.FromHexString(HashService.SHA512GenerateHash(request.CodeVerifier))))
            {
                op.FailedAttempts++;
                if (op.FailedAttempts >= 5)
                {
                    ClearAppCode(op, now);
                    op.State = AuthenticationOperationState.Locked;
                }
                unit.Audit("InvalidAppVerifier", now, op.ID);
                return Refuse(AuthenticationFailure.InvalidProof);
            }
            if (ProviderRefusal(targetServices, op.SessionProvider) is { } providerRefusal)
                return providerRefusal;
            if (SignInMethodRefusal(targetServices, unit.User, op.SessionProvider, op.SessionTenant) is { } method)
                return method;
            var next = SessionStep(targetServices, unit, op.SessionProvider, mfa, op.SessionTenant);
            var compatibility = op.SessionLegacyCompatibilityExpiresAt;
            if (compatibility is null && next is not null) return Restricted(next.Value, now);
            var proof = new SessionProof(op.UserID, op.SecurityVersion, op.PolicyRevision, op.FactorGeneration,
                mfa, authenticatedAt, destination.ID, destination.Audience, true,
                services.HashIds.Encode<UserDTO>(unit.User.ID), op.AppBinding, compatibility, op.SessionProvider, op.SessionTenant);
            ClearAppCode(op, now);
            unit.Audit("AppCodeExchanged", now, op.ID);
            // Transferring an existing session does not establish fresh authentication or clear proof failures.
            return await IssueAsync(targetServices, unit, proof, now, ct, freshAuthentication: false);
        }, ct);
    });

    /// <summary>
    /// The deployed api/Auth/Refresh. A signed refresh token refreshes as on v2/refresh; one of the old format goes through
    /// the bridge.
    /// </summary>
    internal static Task<AuthOutcome> RenewCompatibleSessionAsync(IdentityAdmissionServices services,
        RenewSessionRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
        {
            return Refuse(AuthenticationFailure.InvalidRequest);
        }

        var credential = services.Tokens.ReadRefresh(request.RefreshToken);

        if (credential is null)
        {
            return await ExchangeLegacyRefreshAsync(services, request, ct);
        }

        return await RenewSignedAsync(services, credential, request, ct);
    });

    /// <summary>
    /// v2/refresh. Refreshes the session the refresh token belongs to: an app's session as a session of the same app, and
    /// Identity's own session as Identity's own. It refuses a refresh token of the old format: only the deployed address
    /// exchanges those.
    /// </summary>
    internal static Task<AuthOutcome> RenewSignedSessionAsync(IdentityAdmissionServices services,
        RenewSessionRequest request, CancellationToken ct) => AtBoundary(async () =>
    {
        if (!Valid(request))
        {
            return Refuse(AuthenticationFailure.InvalidRequest);
        }

        var credential = services.Tokens.ReadRefresh(request.RefreshToken);

        if (credential is null)
        {
            return Refuse(AuthenticationFailure.InvalidGrant);
        }

        return await RenewSignedAsync(services, credential, request, ct);
    });

    /// <summary>
    /// A signed refresh token. With rotation off it renews as it always did, with or without a session in it (a token from
    /// a time with rotation on keeps working until it expires). With rotation on, a token that names a session refreshes
    /// that session; one without a session (issued before rotation was turned on, or while it was off) starts one, once.
    /// An expired token is refused; with rotation on, its session ends if it was not refreshed since.
    /// </summary>
    private static async Task<AuthOutcome> RenewSignedAsync(IdentityAdmissionServices services, SignedInContext credential,
        RenewSessionRequest request, CancellationToken ct)
    {
        var rotate = services.Options.RotateRefreshTokens;

        if (credential.ExpiresAt <= services.Clock.GetUtcNow())
        {
            return rotate && credential.SessionID is not null
                ? await EndExpiredSessionAsync(services, credential, ct)
                : Refuse(AuthenticationFailure.InvalidGrant);
        }

        if (!rotate)
        {
            return await RenewProvenSessionAsync(services, credential.Proof, request, ct);
        }

        if (credential.SessionID is not null)
        {
            return await RefreshSessionAsync(services, credential, ct);
        }

        return await AdoptSignedSessionAsync(services, credential, request.RefreshToken, ct);
    }

    // A refresh request names no app, so the app comes from the signed token. Identity's own session stays bound to
    // this authority. An app's session carries its own signed destination and app binding, and RenewSessionAsync
    // checks both again against the app as it is now.
    private static async Task<AuthOutcome> RenewProvenSessionAsync(IdentityAdmissionServices services, SessionProof proof,
        RenewSessionRequest request, CancellationToken ct)
    {
        var client = new AuthenticationClient(proof.ClientID, proof.Audience, proof.External);

        if (proof.AppBinding is null && client != services.Client)
        {
            return Refuse(AuthenticationFailure.InvalidGrant);
        }

        return await RenewSessionAsync(services with { Client = client }, request, ct);
    }

    // The deployed addresses keep their request and answer shapes. These turn them into the v2 shapes and back.
    internal static CreateAppCodeRequest DeployedAppCodeRequest(GenerateAuthCodeDTO dto) =>
        new(dto.AppId, dto.CodeChallenge, dto.ReturnUrl);

    internal static ExchangeAppCodeRequest DeployedExchangeRequest(GenerateExternalTokenWithAppIdOnlyDTO dto) =>
        new(dto.AppId, dto.AuthCode, dto.CodeVerifier);

    internal static AuthCodeModel DeployedAppCode(AppCodeIssued issued) => new()
    {
        Code = issued.Code,
        AppId = issued.AppId,
        AppDisplayName = issued.AppDisplayName,
        RedirectUri = issued.RedirectUri,
        ReturnUrl = issued.ReturnUrl!,
        Expire = issued.ExpiresAt.UtcDateTime,
    };

    internal static bool AppSessionIsCurrent(IdentitySecurityTransaction unit, SessionProof proof) =>
        proof.AppBinding is null || (PublicApp(unit.App, new(proof.ClientID, proof.Audience, proof.External)) &&
            proof.AppBinding == BindApp(unit.App!));

    private static bool PublicApp(App? app, AuthenticationClient client) =>
        app is not null && !app.IsDeleted && app.AppSecret is null && app.AppId == client.ID &&
        client.External && client.Audience == app.AppId;

    // Bind the database identity as well as the configured redirect. Reusing an AppId cannot reuse its codes.
    private static string BindApp(App app) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { app.ID, app.AppId, app.RedirectUri })));

    private static bool ValidAppID(string? value) => value is { Length: > 0 and <= 255 } && !string.IsNullOrWhiteSpace(value);
    private static bool ValidAppChallenge(string? value) => value is { Length: 128 } && value.All(char.IsAsciiHexDigit);
    // Ask the parser for a RELATIVE Uri rather than refusing an absolute one: on Unix, Uri reads a leading '/' as an
    // absolute file path, so "/orders" would count as absolute there and every relative return URL would be refused.
    // A relative request is answered the same way on every platform, and anything carrying a scheme or an authority
    // ("https://outside.invalid", "javascript:...") is refused as CannotCreateRelative.
    private static bool RelativeReturnUrl(string? value) => value is null || (value.Length <= 4000 &&
        !value.Any(char.IsControl) && !value.Contains('\\') && !value.StartsWith("//", StringComparison.Ordinal) &&
        Uri.TryCreate(value, UriKind.Relative, out _));

    private static void ClearAppCode(AuthenticationOperation op, DateTimeOffset now)
    {
        op.State = AuthenticationOperationState.Completed; op.CompletedAt = now;
        op.CodeChallenge = ""; op.HandleDigest = []; op.AppBinding = null;
        op.SessionAuthenticatedAt = null; op.SessionMfaSatisfied = null;
        op.SessionLegacyCompatibilityExpiresAt = null; op.SessionProvider = null; op.SessionTenant = null;
    }
}
