using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared device sign-in with what is the authority's own: its table and store, the user's admission around the session,
/// the rules of the user form (<see cref="Data.Entities.User.AllowDeviceSignIn"/>), the policy and the provider pinned with the
/// approval, and the audit rows. One is made for each request.
/// </summary>
/// <param name="services">The authority's services.</param>
/// <param name="canSignIn">The endpoint's own rule for the user of a poll.</param>
internal sealed class IdentityDeviceSignInFlow(IdentityAdmissionServices services, Func<Data.Entities.User, Task<bool>>? canSignIn = null)
    : AuthDeviceSignInFlow<DeviceAuthorization>(OptionsOf(services), services.Options.OperationKey)
{
    private IdentitySecurityTransaction? unit;

    /// <summary>What the admission of a poll answered: the session, or why the user may not have it.</summary>
    internal AuthOutcome? Answer { get; private set; }

    protected override DateTimeOffset Now => services.Clock.GetUtcNow();

    /// <summary>
    /// Approves a code for the user of an admission, whose password was typed on the phone. Null when it is approved, else the
    /// refusal; <paramref name="approved"/> gets the row and the device's name.
    /// </summary>
    internal async Task<AuthenticationRefused?> ApproveAsync(AuthDeviceSignInLookup<DeviceAuthorization> found, IdentitySecurityTransaction unit,
        DateTimeOffset provenAt, DateTimeOffset now, Action<AuthDeviceSignInLookup<DeviceAuthorization>> approved, CancellationToken cancellationToken)
    {
        var result = await ApproveAsync(
            found,
            new AuthDeviceApproval(unit.User.ID, unit.Security.SecurityVersion, unit.Security.FactorGeneration, provenAt),
            now,
            cancellationToken);

        if (result.Row is not { } row)
            return RefusalOf(result.Status);

        row.PolicyRevision = unit.Policy.Revision;
        row.MfaSatisfied = false;
        row.SessionProvider = null;

        approved(result);

        return null;
    }

    /// <summary>What the phone and the start are told. A poll says it with the error codes of OAuth.</summary>
    internal static AuthenticationRefused RefusalOf(AuthDeviceSignInStatus status) => Refuse(status switch
    {
        AuthDeviceSignInStatus.UnknownClient => AuthenticationFailure.ClientDenied,
        AuthDeviceSignInStatus.UnknownCode => AuthenticationFailure.InvalidGrant,
        AuthDeviceSignInStatus.TooManyRequests => AuthenticationFailure.AttemptsExhausted,
        AuthDeviceSignInStatus.Expired => AuthenticationFailure.Expired,
        AuthDeviceSignInStatus.AlreadyDecided => AuthenticationFailure.StaleOperation,
        _ => AuthenticationFailure.Unavailable,
    });

    protected override void OnStarted(DeviceAuthorization row) => row.Audience = services.Client.Audience;

    protected override bool IsOwn(DeviceAuthorization row) => row.Audience == services.Client.Audience;

    protected override Task<bool> AddAsync(DeviceAuthorization row, CancellationToken cancellationToken) =>
        services.Store.AddDeviceAuthorizationAsync(row, cancellationToken);

    protected override Task<DeviceAuthorization?> ReadAsync(Guid id, CancellationToken cancellationToken) =>
        services.Store.ReadDeviceAuthorizationAsync(id, cancellationToken);

    protected override async Task<DeviceAuthorization?> FindAsync(byte[] userCodeDigest, CancellationToken cancellationToken)
    {
        var row = await services.Store.FindDeviceAuthorizationAsync(userCodeDigest, cancellationToken);

        if (row?.UserCodeDigest is not null)
            services.Observe?.Invoke("DeviceUserCode");

        return row;
    }

    protected override async Task<DeviceAuthorization?> LockAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await services.Store.LockDeviceAuthorizationAsync(id, cancellationToken);

        services.Observe?.Invoke("DeviceLocked");

        return row;
    }

    protected override Task<TResult> ChangeAsync<TResult>(Guid id, Func<DeviceAuthorization?, TResult> change, CancellationToken cancellationToken) =>
        services.Store.AdmitDeviceAuthorizationAsync(id, change, cancellationToken);

    protected override Task<bool> CountAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken) =>
        services.Store.ConsumeIngressAsync(key, limit, window, cancellationToken);

    protected override Task<bool> IsUsedUpAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken) =>
        services.Store.IngressExhaustedAsync(key, limit, window, cancellationToken);

    protected override Task<AuthDeviceSignInStatus> AdmitAsync(long accountID, Func<Task<AuthDeviceSignInStatus>> collect, CancellationToken cancellationToken)
    {
        services.Observe?.Invoke("DeviceProof");

        return services.Store.AdmitAsync(
            accountID,
            null,
            services.Client,
            locked =>
            {
                unit = locked;

                return collect();
            },
            cancellationToken);
    }

    protected override async Task<bool> CanIssueAsync(DeviceAuthorization row, CancellationToken cancellationToken)
    {
        Answer = RefusalFor(row);

        if (Answer is null && canSignIn is not null && !await canSignIn(unit!.User))
            Answer = Refuse(AuthenticationFailure.AccountUnavailable);

        return Answer is null;
    }

    protected override async Task IssueAsync(DeviceAuthorization row, CancellationToken cancellationToken)
    {
        var user = unit!.User;
        var now = Now;

        // The session dates from the password typed on the phone, on this host's own client. The approval already counted that
        // password, so the failure counters stay as they are.
        var proof = new SessionProof(
            user.ID,
            unit.Security.SecurityVersion,
            unit.Policy.Revision,
            unit.Security.FactorGeneration,
            row.MfaSatisfied!.Value,
            row.AuthenticatedAt!.Value,
            services.Client.ID,
            services.Client.Audience,
            services.Client.External,
            services.HashIds.Encode<UserDTO>(user.ID),
            Provider: row.SessionProvider);

        Answer = await AdmissionRules.IssueAsync(services, unit, proof, now, cancellationToken, freshAuthentication: false);

        unit.Audit("DeviceSessionIssued", now, row.ID);
    }

    // The account is still active and on the version, policy and factors that were pinned at the approval.
    private AuthenticationRefused? RefusalFor(DeviceAuthorization row)
    {
        if (row.PolicyRevision is not { } policy || row.MfaSatisfied is not { } mfa)
            return Refuse(AuthenticationFailure.InvalidGrant);

        if (CommonRefusal(services, unit!, row.SecurityVersion!.Value, policy) is { } refusal)
            return refusal;

        // An administrator can take device sign-in away between the approval and the device's next poll.
        if (!unit!.User.AllowDeviceSignIn)
            return Refuse(AuthenticationFailure.DeviceSignInNotAllowed);

        if (unit.Security.FactorGeneration != row.FactorGeneration)
            return Refuse(AuthenticationFailure.StaleOperation);

        if (ProviderRefusal(services, row.SessionProvider) is { } provider)
            return provider;

        if (SignInMethodRefusal(services, unit.User, row.SessionProvider, null) is not null)
            return Refuse(AuthenticationFailure.AccessDenied);

        // The device's session must be able to renew, so the account owes no step. It owed none at the approval either.
        return SessionStep(services, unit, row.SessionProvider, mfa) is null
            ? null
            : Refuse(AuthenticationFailure.StaleOperation);
    }

    private static AuthDeviceSignInOptions? OptionsOf(IdentityAdmissionServices services)
    {
        if (services.Device is not { } device)
            return null;

        var limits = services.DeliveryLimits;

        return new()
        {
            Clients = device.Clients,
            VerificationUri = device.VerificationUri,
            Lifetime = TimeSpan.FromSeconds(device.LifetimeSeconds),
            Interval = device.IntervalSeconds,
            StartsPerAddress = limits.DeviceAuthorizationsPerIpPer15Minutes,
            LookupsPerAddress = limits.DeviceLookupsPerIpPer15Minutes,
            UnknownUserCodesPerAddress = limits.DeviceLookupFailuresPerIpPer15Minutes,
            UnknownDeviceCodesPerAddress = limits.DeviceUnknownCodesPerIpPer15Minutes,
        };
    }
}
