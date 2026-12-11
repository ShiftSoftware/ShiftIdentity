using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

/// <summary>Client identity is assigned by the host, never taken from a login payload.</summary>
public sealed record AuthenticationClient(string ID, string Audience, bool External = false);

public sealed record IdentityProofSnapshot(User User, UserSecurityState Security, AuthenticationPolicyState Policy);

/// <summary>Lookup evidence must be checked again in the transaction that issues a security link.</summary>
public sealed record SecurityEmailLookup(long UserID, string Key);

/// <summary>A locked unit exposes only the security transition's participating rows.</summary>
public sealed class IdentitySecurityTransaction(
    User user,
    UserSecurityState security,
    AuthenticationPolicyState policy,
    AuthenticationOperation? operation,
    Action<AuthenticationOperation> addOperation,
    Action<AuthenticationAuditEvent> addAudit,
    IReadOnlyList<AuthenticationOperation>? recoveryFamily = null,
    IReadOnlyList<AuthenticationOperation>? links = null,
    App? app = null)
{
    public User User { get; } = user;

    public UserSecurityState Security { get; } = security;

    public AuthenticationPolicyState Policy { get; } = policy;

    public AuthenticationOperation? Operation { get; } = operation;

    public App? App { get; } = app;

    public IReadOnlyList<AuthenticationOperation> RecoveryFamily { get; } = recoveryFamily ?? [];

    public IReadOnlyList<AuthenticationOperation> Links { get; } = links ?? [];

    public void AddOperation(AuthenticationOperation value) => addOperation(value);

    public void Audit(
        string outcome,
        DateTimeOffset now,
        Guid? operationID = null,
        long? actorUserID = null,
        string? verificationReference = null) =>
        addAudit(new()
        {
            UserID = User.ID,
            SecurityVersion = Security.SecurityVersion,
            OperationID = operationID,
            Outcome = outcome,
            CreatedAt = now,
            ActorUserID = actorUserID,
            VerificationReference = verificationReference,
        });
}

/// <summary>Owns the consistent proof snapshot and SQL admission transaction, not token policy.</summary>
public interface IIdentitySecurityStore
{
    Task<IdentityProofSnapshot?> ReadProofAsync(string username, AuthenticationClient client,
        CancellationToken cancellationToken);

    /// <summary>The user's proof snapshot, read in an admission of its own, for a user already found by an identifier.</summary>
    Task<IdentityProofSnapshot?> ReadProofAsync(long userID, AuthenticationClient client,
        CancellationToken cancellationToken);

    Task<AuthenticationOperation?> ReadOperationAsync(Guid id, CancellationToken cancellationToken);

    Task<SecurityEmailLookup?> ResolveSecurityEmailAsync(string identifier, CancellationToken cancellationToken);

    Task<bool> RecheckSecurityEmailAsync(SecurityEmailLookup lookup, CancellationToken cancellationToken);

    /// <summary>Range-locked duplicate check for a proposed username or email; call only inside admission.</summary>
    Task<bool> IdentifierInUseAsync(string value, long exceptUserID, CancellationToken cancellationToken);

    /// <summary>
    /// The username and email columns as the package's identifier lookup: a username by <c>User.Username</c>, an email by
    /// its lookup key, the in-use check by <see cref="IdentifierInUseAsync"/>. No phone identifiers.
    /// </summary>
    Auth.Identifiers.IAuthIdentifierLookup Identifiers { get; }

    /// <summary>
    /// Counts one request, now, against the bucket <paramref name="key"/>. Returns false when the bucket is full. When
    /// <paramref name="refusalAudit"/> is given, the first refused request in a window writes one audit row with that
    /// outcome, in the same transaction. The row names no user and does not contain the key.
    /// </summary>
    Task<bool> ConsumeIngressAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken,
        string? refusalAudit = null);

    Task<T> AdmitAsync<T>(long userID, Guid? operationID, AuthenticationClient client,
        Func<IdentitySecurityTransaction, Task<T>> transition, CancellationToken cancellationToken);

    /// <summary>Serializes a one-time legacy refresh exchange and exposes its completed tombstone on replay.</summary>
    Task<T> AdmitLegacyRefreshAsync<T>(long userID, byte[] credentialDigest, AuthenticationClient client,
        Func<IdentitySecurityTransaction, Task<T>> transition, CancellationToken cancellationToken);

    /// <summary>
    /// Serializes the exchange of one pre-cutover credential of the given legacy purpose and exposes the row bound
    /// to its digest, whether still pending, locked or the completed tombstone.
    /// </summary>
    Task<T> AdmitLegacyCredentialAsync<T>(long userID, AuthenticationOperationPurpose purpose, byte[] credentialDigest,
        AuthenticationClient client, Func<IdentitySecurityTransaction, Task<T>> transition, CancellationToken cancellationToken);

    /// <summary>Locks both source and destination Apps before the user when transferring an admitted session.</summary>
    Task<T> AdmitAppAsync<T>(long userID, AuthenticationClient source, AuthenticationClient destination,
        Func<IdentitySecurityTransaction, Task<T>> transition, CancellationToken cancellationToken);

    Task<T> AdmitAdminAsync<T>(long actorID, long userID, AuthenticationClient client,
        Func<IdentitySecurityTransaction, IdentitySecurityTransaction, Task<T>> transition, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the policy, the App and the given users (ascending ID order) inside the caller's already open
    /// transaction and returns their units. Rows the caller already tracks are reused, so the admitted changes and
    /// the caller's own edits reach the database in the caller's single flush. Nothing is committed here.
    /// </summary>
    Task<IReadOnlyDictionary<long, IdentitySecurityTransaction>> AdmitWithinAsync(IEnumerable<long> userIDs,
        AuthenticationClient client, CancellationToken cancellationToken);

    /// <summary>
    /// The account a provider identity reaches: its link's account while that account keeps the linked email, otherwise
    /// the one non-deleted account with the email lookup key. Evidence only; admission checks it again.
    /// </summary>
    Task<long?> FindProviderUserAsync(SignInProvider provider, string tenantID, string objectID, string? emailLookupKey,
        CancellationToken cancellationToken);

    /// <summary>The provider identity's link, locked for change. Call only inside admission.</summary>
    Task<AuthProviderLink?> ReadProviderLinkAsync(SignInProvider provider, string tenantID, string objectID,
        CancellationToken cancellationToken);

    /// <summary>Adds a link in the open admission; the transition's commit writes it.</summary>
    void AddProviderLink(AuthProviderLink link);

    /// <summary>Removes a link in the open admission; the transition's commit writes it.</summary>
    void RemoveProviderLink(AuthProviderLink link);

    /// <summary>An account's provider links, for display.</summary>
    Task<IReadOnlyList<AuthProviderLink>> ReadProviderLinksAsync(long userID, CancellationToken cancellationToken);

    /// <summary>
    /// True when the bucket <paramref name="key"/> has reached <paramref name="limit"/> in its current window. A read only:
    /// unlike <see cref="ConsumeIngressAsync"/> it counts nothing, so a caller can check a failure budget before it tries.
    /// </summary>
    Task<bool> IngressExhaustedAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>Adds a pending device sign-in in its own transaction. False when its user code is already in use (draw another).</summary>
    Task<bool> AddDeviceAuthorizationAsync(DeviceAuthorization authorization, CancellationToken cancellationToken);

    /// <summary>A device sign-in by its ID, for evidence only; admission reads it again under its lock.</summary>
    Task<DeviceAuthorization?> ReadDeviceAuthorizationAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The device sign-in that holds this user code digest, for evidence only.</summary>
    Task<DeviceAuthorization?> FindDeviceAuthorizationAsync(byte[] userCodeDigest, CancellationToken cancellationToken);

    /// <summary>
    /// The device sign-in, locked for change. Call only inside admission, after the account's lock; the admission's
    /// commit writes its changes.
    /// </summary>
    Task<DeviceAuthorization?> LockDeviceAuthorizationAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// A change to one device sign-in alone, under its lock and in a transaction of its own. For the steps that involve
    /// no account yet: a poll before approval, and expiry.
    /// </summary>
    Task<T> AdmitDeviceAuthorizationAsync<T>(Guid id, Func<DeviceAuthorization?, T> transition,
        CancellationToken cancellationToken);

    /// <summary>
    /// The users' signed-in devices on this store's context. Every change runs inside an admission's transaction, after
    /// its locks (<see cref="AuthSessionOptions{TAccount}.HostTransactions"/>), so the user's lock is always taken
    /// before the session lock. One instance per store: the first call's settings stay.
    /// </summary>
    AuthSessions<UserSession, User> Sessions(SigningKeyRing keys, AuthSessionOptions<User> options, TimeProvider clock);

    /// <summary>The display names of the apps with these client IDs (AppId), for the device list; a removed app is missing.</summary>
    Task<IReadOnlyDictionary<string, string>> ReadAppNamesAsync(IReadOnlyCollection<string> clientIDs,
        CancellationToken cancellationToken);

    /// <summary>
    /// The record of a refresh token issued without a session that was used with rotation on, tracked, inside an
    /// admission; null when the token was never used.
    /// </summary>
    Task<UsedRefreshToken?> FindUsedRefreshTokenAsync(byte[] tokenDigest, CancellationToken cancellationToken);

    /// <summary>Records such a token as used, saved with the admission.</summary>
    void AddUsedRefreshToken(UsedRefreshToken token);
}

public sealed class IdentitySecurityUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class IdentitySecurityConflictException(string message, Exception? inner = null) : Exception(message, inner);
