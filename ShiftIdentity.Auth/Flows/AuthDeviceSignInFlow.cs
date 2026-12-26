using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>What <see cref="AuthDeviceSignInFlow{TRow}"/> did.</summary>
public enum AuthDeviceSignInStatus
{
    /// <summary>What was asked for is done.</summary>
    Done = 1,

    /// <summary>The host has no such device, or no longer: the kind that asks now, or the one of the code.</summary>
    UnknownClient = 2,

    /// <summary>No device sign-in has this code, or it was used.</summary>
    UnknownCode = 3,

    /// <summary>The caller's address has used its requests for the window.</summary>
    TooManyRequests = 4,

    /// <summary>The time of the code passed. This is said once; after it the code is an unknown one.</summary>
    Expired = 5,

    /// <summary>The code was approved or denied already.</summary>
    AlreadyDecided = 6,

    /// <summary>Nobody has decided yet. The device polls again after its interval.</summary>
    Pending = 7,

    /// <summary>The device polled before its interval passed, which is longer now.</summary>
    SlowDown = 8,

    /// <summary>The code was denied. The device stops.</summary>
    Denied = 9,

    /// <summary>A rule of the host's own refused the account; the host knows which.</summary>
    Refused = 10,

    /// <summary>No free code was found. The device asks again.</summary>
    Unavailable = 11,
}

/// <summary>What a device is told when it asks for its codes.</summary>
/// <param name="Status">Whether it got them.</param>
/// <param name="DeviceCode">The secret code it polls with. It is never shown, and never part of an address.</param>
/// <param name="UserCode">The code it shows, as <c>XXXX-XXXX</c>.</param>
public sealed record AuthDeviceSignInStart(AuthDeviceSignInStatus Status, string DeviceCode = "", string UserCode = "");

/// <summary>A device sign-in as its public code found it.</summary>
/// <param name="Status">Whether the code found one that can go on.</param>
/// <param name="Row">The row; null with another status than <see cref="AuthDeviceSignInStatus.Done"/>.</param>
/// <param name="UserCode">The code, as <c>XXXX-XXXX</c>.</param>
/// <param name="ClientName">The name the host gave this kind of device.</param>
public sealed record AuthDeviceSignInLookup<TRow>(AuthDeviceSignInStatus Status, TRow? Row = null, string UserCode = "", string ClientName = "")
    where TRow : class, IAuthDeviceSignIn;

/// <summary>What an approval records of the account, as it is locked now.</summary>
/// <param name="AccountID">The account.</param>
/// <param name="SecurityVersion">Its security version.</param>
/// <param name="FactorGeneration">The generation of its authenticator.</param>
/// <param name="AuthenticatedAt">When the person who approves proved the account.</param>
public sealed record AuthDeviceApproval(long AccountID, long SecurityVersion, long FactorGeneration, DateTimeOffset AuthenticatedAt);

/// <summary>
/// Device sign-in (the OAuth 2.0 device authorization grant, RFC 8628), for every kind of host: the device asks for its codes
/// and polls, a person looks the shown code up and approves or denies it, and the device collects a session once.
/// ShiftIdentity's own sign-in and the ready-made endpoints both run it.
/// </summary>
/// <remarks>
/// <para>
/// The host derives from it for its table, its transaction and its accounts, one for each request. How the person who approves
/// proves the account is the host's too: it calls <see cref="ApproveAsync"/> in the transaction that has the account locked.
/// </para>
/// <para>
/// Every change of a row is made on the locked row. Where the account is locked too, it is locked first.
/// </para>
/// </remarks>
/// <typeparam name="TRow">The host's row type.</typeparam>
public abstract class AuthDeviceSignInFlow<TRow>
    where TRow : class, IAuthDeviceSignIn, new()
{
    // RFC 8628 adds 5 seconds for each early poll. The interval stops growing at a minute.
    private const int SlowDownSeconds = 5;
    private const int LongestInterval = 60;

    private readonly AuthDeviceSignInOptions? options;
    private readonly AuthDeviceCodes codes;
    private readonly byte[] key;

    /// <param name="options">The host's devices and limits; null while it has device sign-in off, which refuses every call.</param>
    /// <param name="key">A key of the host's that no client knows, for the codes' digests and the addresses.</param>
    protected AuthDeviceSignInFlow(AuthDeviceSignInOptions? options, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);

        this.options = options;
        this.key = key;

        codes = new(key);
    }

    /// <summary>The host's devices and limits; null while it has device sign-in off.</summary>
    public AuthDeviceSignInOptions? Options => options;

    /// <summary>The time now.</summary>
    protected abstract DateTimeOffset Now { get; }

    /// <summary>Gives a device its two codes.</summary>
    /// <param name="clientID">The kind of device that asks, as it says.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInStart> StartAsync(string clientID, string address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clientID);
        ArgumentNullException.ThrowIfNull(address);

        if (options is null || !options.Clients.ContainsKey(clientID))
            return new(AuthDeviceSignInStatus.UnknownClient);

        var now = Now;

        if (!await CountAsync(KeyOf("device-authorize", address), options.StartsPerAddress, options.Window, cancellationToken))
            return new(AuthDeviceSignInStatus.TooManyRequests);

        // A user code must be unique among the rows that still have one. A collision is rare; draw again.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var id = Guid.NewGuid();
            var (deviceCode, digest) = codes.CreateDeviceCode(id);
            var userCode = AuthDeviceUserCode.Create();

            var row = new TRow
            {
                ID = id,
                DeviceCodeDigest = digest,
                UserCodeDigest = codes.DigestOf(userCode),
                ClientID = clientID,
                State = AuthDeviceSignInState.Pending,
                CreatedAt = now,
                ExpiresAt = now + options.Lifetime,
                Interval = options.Interval,
            };

            OnStarted(row);

            if (await AddAsync(row, cancellationToken))
                return new(AuthDeviceSignInStatus.Done, deviceCode, AuthDeviceUserCode.Format(userCode));
        }

        return new(AuthDeviceSignInStatus.Unavailable);
    }

    /// <summary>
    /// The device's poll. <see cref="AuthDeviceSignInStatus.Done"/> once a session was issued for it, by
    /// <see cref="IssueAsync"/>. Only a device code polls: anything else, the shown code too, is an unknown one.
    /// </summary>
    /// <param name="deviceCode">The code the device sent.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInStatus> PollAsync(string deviceCode, string address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (options is null)
            return AuthDeviceSignInStatus.UnknownCode;

        var now = Now;
        TRow? found = null;

        if (codes.TryReadDeviceCode(deviceCode, out var id, out var digest))
            found = await ReadAsync(id, cancellationToken);

        if (found is null || !AuthDeviceCodes.Matches(found.DeviceCodeDigest, digest))
        {
            // A device with its own code never comes here, so this slows none of them.
            return await CountAsync(KeyOf("device-token", address), options.UnknownDeviceCodesPerAddress, options.Window, cancellationToken)
                ? AuthDeviceSignInStatus.UnknownCode
                : AuthDeviceSignInStatus.TooManyRequests;
        }

        if (found.State != AuthDeviceSignInState.Approved)
        {
            // No account is involved yet, so the row alone is locked. Null: it was approved in the meantime, and the poll goes on.
            var waiting = await ChangeAsync(id, row => Wait(row, digest, now), cancellationToken);

            if (waiting is { } status)
                return status;
        }

        return await CollectAsync(id, digest, cancellationToken);
    }

    /// <summary>What a person sees of a code before deciding: the device that asks, and where it stands.</summary>
    /// <param name="userCode">The code as the person typed it.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInLookup<TRow>> LookUpAsync(string? userCode, string address, CancellationToken cancellationToken)
    {
        var found = await FindAsync(userCode, address, cancellationToken);

        if (found.Row is not { } read)
            return found;

        return await ChangeAsync(read.ID, row => Recheck(found, row, Now), cancellationToken);
    }

    /// <summary>
    /// Refuses a code. It needs no sign-in: whoever sees the code may deny it, and the device then asks for a new one.
    /// </summary>
    /// <param name="userCode">The code as the person typed it.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInLookup<TRow>> DenyAsync(string? userCode, string address, CancellationToken cancellationToken)
    {
        var found = await FindAsync(userCode, address, cancellationToken);

        if (found.Row is not { } read)
            return found;

        return await ChangeAsync(
            read.ID,
            row =>
            {
                var current = RequirePending(Recheck(found, row, Now));

                if (current.Row is { } pending)
                    pending.State = AuthDeviceSignInState.Denied;

                return current;
            },
            cancellationToken);
    }

    /// <summary>
    /// Finds a code for an approval, before the account is proven. Every request counts for its address, and a code that
    /// matches nothing counts again, against a smaller limit.
    /// </summary>
    /// <param name="userCode">The code as the person typed it.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInLookup<TRow>> FindAsync(string? userCode, string address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (options is null)
            return new(AuthDeviceSignInStatus.UnknownClient);

        if (!await CountAsync(KeyOf("device-lookup", address), options.LookupsPerAddress, options.Window, cancellationToken))
            return new(AuthDeviceSignInStatus.TooManyRequests);

        var failures = KeyOf("device-lookup-failure", address);

        if (await IsUsedUpAsync(failures, options.UnknownUserCodesPerAddress, options.Window, cancellationToken))
            return new(AuthDeviceSignInStatus.TooManyRequests);

        var normalized = AuthDeviceUserCode.Normalize(userCode);

        var row = normalized is null
            ? null
            : await FindAsync(codes.DigestOf(normalized), cancellationToken);

        if (row?.UserCodeDigest is null)
        {
            await CountAsync(failures, options.UnknownUserCodesPerAddress, options.Window, cancellationToken);

            return new(AuthDeviceSignInStatus.UnknownCode);
        }

        return new(AuthDeviceSignInStatus.Done, row, AuthDeviceUserCode.Format(normalized!));
    }

    /// <summary>
    /// Gives the device an account. The host calls it in its own transaction, with the account locked, proven and allowed, and
    /// saves the row with it.
    /// </summary>
    /// <param name="found">What <see cref="FindAsync(string?, string, CancellationToken)"/> found.</param>
    /// <param name="approval">The account as it is now. The device gets its session only while the account stays so.</param>
    /// <param name="now">The time of the host's transaction.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthDeviceSignInLookup<TRow>> ApproveAsync(AuthDeviceSignInLookup<TRow> found, AuthDeviceApproval approval, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(approval);

        var locked = await LockAsync(found.Row!.ID, cancellationToken);
        var current = RequirePending(Recheck(found, locked, now));

        if (current.Row is { } row)
        {
            row.State = AuthDeviceSignInState.Approved;
            row.AccountID = approval.AccountID;
            row.SecurityVersion = approval.SecurityVersion;
            row.FactorGeneration = approval.FactorGeneration;
            row.AuthenticatedAt = approval.AuthenticatedAt;
            row.ApprovedAt = now;
        }

        return current;
    }

    /// <summary>Saves a new row. False when another row has its user code now.</summary>
    protected abstract Task<bool> AddAsync(TRow row, CancellationToken cancellationToken);

    /// <summary>The row as it is now, not locked; null when there is none.</summary>
    protected abstract Task<TRow?> ReadAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The row with this digest of a user code, not locked; null when there is none.</summary>
    protected abstract Task<TRow?> FindAsync(byte[] userCodeDigest, CancellationToken cancellationToken);

    /// <summary>Locks the row inside the open transaction and reads it as it is now; null when it is gone.</summary>
    protected abstract Task<TRow?> LockAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Locks one row in a transaction of its own, calls <paramref name="change"/> with it, or with null when it is gone, and
    /// saves it whatever the answer is.
    /// </summary>
    protected abstract Task<TResult> ChangeAsync<TResult>(Guid id, Func<TRow?, TResult> change, CancellationToken cancellationToken);

    /// <summary>
    /// Counts one request against a limit of <see cref="AuthThrottle"/>, in a transaction of its own. False when the limit is
    /// used up.
    /// </summary>
    protected abstract Task<bool> CountAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>Whether a limit is used up, without counting.</summary>
    protected abstract Task<bool> IsUsedUpAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the account in the host's transaction, calls <paramref name="collect"/>, and saves whatever it answers, all of it
    /// or nothing.
    /// </summary>
    protected abstract Task<AuthDeviceSignInStatus> AdmitAsync(long accountID, Func<Task<AuthDeviceSignInStatus>> collect,
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether the locked account may still have the session: it may sign in, it is as it was at the approval
    /// (<see cref="IAuthDeviceSignIn.SecurityVersion"/>, <see cref="IAuthDeviceSignIn.FactorGeneration"/>), it owes no step, and
    /// the host's own rules. False answers <see cref="AuthDeviceSignInStatus.Refused"/>, and the code stays as it is.
    /// </summary>
    protected abstract Task<bool> CanIssueAsync(TRow row, CancellationToken cancellationToken);

    /// <summary>
    /// Issues the session of the locked account, in the open transaction, and keeps it for the host's answer. A host whose
    /// sessions are saved in a transaction of their own does nothing here, and issues it once the poll answered
    /// <see cref="AuthDeviceSignInStatus.Done"/>: the code is used up by then, so it gives one session at the most.
    /// </summary>
    protected abstract Task IssueAsync(TRow row, CancellationToken cancellationToken);

    /// <summary>The host's own fields of a new row.</summary>
    protected virtual void OnStarted(TRow row)
    {
    }

    /// <summary>Whether the row is of this host, besides its kind of device.</summary>
    protected virtual bool IsOwn(TRow row) => true;

    // The account named by the approval is locked first and the row second, and both are checked again. One transaction issues
    // the session and uses the code up.
    private async Task<AuthDeviceSignInStatus> CollectAsync(Guid id, byte[] digest, CancellationToken cancellationToken)
    {
        var approved = await ReadAsync(id, cancellationToken);

        if (approved?.AccountID is not { } accountID)
            return AuthDeviceSignInStatus.UnknownCode;

        return await AdmitAsync(
            accountID,
            async () =>
            {
                var row = await LockAsync(id, cancellationToken);

                if (row is null || !AuthDeviceCodes.Matches(row.DeviceCodeDigest, digest) || !IsApprovedFor(row, accountID))
                    return AuthDeviceSignInStatus.UnknownCode;

                if (Now >= row.ExpiresAt)
                {
                    End(row, AuthDeviceSignInState.Expired);

                    return AuthDeviceSignInStatus.Expired;
                }

                if (NameOf(row) is null)
                    return AuthDeviceSignInStatus.UnknownClient;

                if (!await CanIssueAsync(row, cancellationToken))
                    return AuthDeviceSignInStatus.Refused;

                await IssueAsync(row, cancellationToken);

                End(row, AuthDeviceSignInState.Consumed);

                return AuthDeviceSignInStatus.Done;
            },
            cancellationToken);
    }

    private static bool IsApprovedFor(TRow row, long accountID) => row is
    {
        State: AuthDeviceSignInState.Approved,
        SecurityVersion: not null,
        FactorGeneration: not null,
        AuthenticatedAt: not null,
    } && row.AccountID == accountID;

    // Before the approval a poll changes the row alone. Null when it is approved.
    private static AuthDeviceSignInStatus? Wait(TRow? row, byte[] digest, DateTimeOffset now)
    {
        if (row is null || !AuthDeviceCodes.Matches(row.DeviceCodeDigest, digest))
            return AuthDeviceSignInStatus.UnknownCode;

        switch (row.State)
        {
            case AuthDeviceSignInState.Approved:
                return null;

            case AuthDeviceSignInState.Denied:
                return AuthDeviceSignInStatus.Denied;

            case AuthDeviceSignInState.Pending when now >= row.ExpiresAt:
                End(row, AuthDeviceSignInState.Expired);

                return AuthDeviceSignInStatus.Expired;

            case AuthDeviceSignInState.Pending when row.LastPolledAt is { } last && now < last.AddSeconds(row.Interval):
                row.Interval = Math.Min(row.Interval + SlowDownSeconds, LongestInterval);
                row.LastPolledAt = now;

                return AuthDeviceSignInStatus.SlowDown;

            case AuthDeviceSignInState.Pending:
                row.LastPolledAt = now;

                return AuthDeviceSignInStatus.Pending;

            default:
                return AuthDeviceSignInStatus.UnknownCode;
        }
    }

    // On the locked row: it still has this code, and its kind of device is one the host still has. One whose time passed
    // expires here.
    private AuthDeviceSignInLookup<TRow> Recheck(AuthDeviceSignInLookup<TRow> found, TRow? row, DateTimeOffset now)
    {
        if (row is null || !AuthDeviceCodes.Matches(row.UserCodeDigest, found.Row!.UserCodeDigest!))
            return new(AuthDeviceSignInStatus.UnknownCode);

        if (NameOf(row) is not { } name)
            return new(AuthDeviceSignInStatus.UnknownClient);

        if (row.State is AuthDeviceSignInState.Pending or AuthDeviceSignInState.Approved && now >= row.ExpiresAt)
            End(row, AuthDeviceSignInState.Expired);

        return new(AuthDeviceSignInStatus.Done, row, found.UserCode, name);
    }

    private static AuthDeviceSignInLookup<TRow> RequirePending(AuthDeviceSignInLookup<TRow> current)
    {
        if (current.Row is not { State: not AuthDeviceSignInState.Pending } row)
            return current;

        return new(row.State == AuthDeviceSignInState.Expired
            ? AuthDeviceSignInStatus.Expired
            : AuthDeviceSignInStatus.AlreadyDecided);
    }

    private string? NameOf(TRow row) => IsOwn(row) ? options?.Clients.GetValueOrDefault(row.ClientID) : null;

    private static void End(TRow row, AuthDeviceSignInState state)
    {
        row.State = state;
        row.DeviceCodeDigest = null;
        row.UserCodeDigest = null;
    }

    private string KeyOf(string scope, string address) => AuthThrottleKeys.For(key, scope, address);
}
