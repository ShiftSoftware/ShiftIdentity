using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// What phone codes and email codes do alike: the stored code, its single use, its expiry and attempts, the resend wait and
/// the send limits. <see cref="PhoneCodes"/> and <see cref="EmailCodes"/> name the rows and deliver.
/// </summary>
internal sealed class OneTimeCodes
{
    private const string LockPrefix = "AuthChallenge:";
    private const int ConflictRetries = 3;

    private readonly DbContext db;
    private readonly OneTimeCodeNames names;
    private readonly AuthCodeOptions options;

    public OneTimeCodes(DbContext db, OneTimeCodeNames names, AuthCodeOptions options)
    {
        options.Validate(names);

        if (db.Model.FindEntityType(typeof(AuthChallenge)) is null)
            throw new InvalidOperationException(names.Title + " need the code table in the context's model: call ConfigureAuthChallenges.");

        if (db.Model.FindEntityType(typeof(AuthThrottleBucket)) is null)
            throw new InvalidOperationException(names.Title + " count sends in the throttle table: call ConfigureAuthThrottle.");

        this.db = db;
        this.names = names;
        this.options = options;
    }

    public TimeProvider Clock { get; set; } = TimeProvider.System;

    public async Task<PhoneCodeSendResult> SendAsync(OneTimeCodeRequest request, CancellationToken cancellationToken)
    {
        var key = KeyOf(request.Purpose, request.Destination);

        EnsureIdle();

        var now = Clock.GetUtcNow();

        try
        {
            // A resend inside the wait is refused before it costs any of the number's or the address's budget.
            var last = await db.Set<AuthChallenge>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Key == key, cancellationToken);

            if (last is not null && Waiting(last, now))
                return new(PhoneCodeSendStatus.ResendTooSoon, last.ResendAfter);

            if (!await WithinSendLimitsAsync(request, cancellationToken))
                return new(PhoneCodeSendStatus.TooManySends);

            var code = request.ProviderMakesCode ? null : NewCode();
            var hash = HashOf(request, key, code);
            var expiresAt = now + options.Lifetime;
            var resendAfter = now + options.ResendWait;

            PhoneCodeSendResult? refused;

            try
            {
                refused = await ChangeAsync<PhoneCodeSendResult?>(key, challenge =>
                {
                    // Another send stored a code since the read above.
                    if (challenge is not null && Waiting(challenge, now))
                        return (false, new PhoneCodeSendResult(PhoneCodeSendStatus.ResendTooSoon, challenge.ResendAfter));

                    if (challenge is null)
                    {
                        challenge = new AuthChallenge { Key = key };
                        db.Add(challenge);
                    }

                    challenge.CodeHash = hash;
                    challenge.SentAt = now;
                    challenge.ResendAfter = resendAfter;
                    challenge.ExpiresAt = expiresAt;
                    challenge.Attempts = 0;
                    challenge.UsedAt = null;

                    return (true, (PhoneCodeSendResult?)null);
                }, cancellationToken);
            }
            catch (DbUpdateException e) when (IsConflict(e))
            {
                return new(PhoneCodeSendStatus.ResendTooSoon, resendAfter);
            }

            if (refused is not null)
                return refused;

            if (request.Deliver is not { } deliver)
                return new(PhoneCodeSendStatus.Sent, resendAfter, expiresAt);

            bool sent;

            try
            {
                sent = await deliver(code, expiresAt);
            }
            catch
            {
                await LiftResendWaitAsync(key, now);
                throw;
            }

            if (!sent)
            {
                await LiftResendWaitAsync(key, now);

                return new(PhoneCodeSendStatus.SendFailed, now);
            }

            return new(PhoneCodeSendStatus.Sent, resendAfter, expiresAt);
        }
        catch (Exception e) when (IsUnavailable(e))
        {
            throw names.Unavailable(e);
        }
    }

    /// <param name="purpose">What the code was sent for.</param>
    /// <param name="destination">Where it was sent.</param>
    /// <param name="code">The code as typed.</param>
    /// <param name="askProvider">Asks the provider, when it checks its own codes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<PhoneCodeCheckResult> CheckAsync(
        string purpose,
        string destination,
        string code,
        Func<string, Task<bool>>? askProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);

        var key = KeyOf(purpose, destination);
        var entered = code.Trim();

        EnsureIdle();

        var now = Clock.GetUtcNow();

        try
        {
            // The attempt is counted and saved before the code is compared, so checks running at once cannot try more
            // codes than the limit allows.
            var (refused, counted) = await CountAttemptAsync(key, now, cancellationToken);

            if (refused is not null)
                return refused;

            var right = counted!.CodeHash is { } hash
                ? CryptographicOperations.FixedTimeEquals(Hash(key, entered), hash)
                : askProvider is not null && await askProvider(entered);

            if (!right)
                return new(PhoneCodeCheckStatus.Wrong, Math.Max(0, options.MaxAttempts - counted.Attempts));

            try
            {
                return await ChangeAsync<PhoneCodeCheckResult>(key, challenge =>
                {
                    // A new code was sent meanwhile, or a check running at the same time used this one.
                    if (challenge is null || challenge.SentAt != counted.SentAt || challenge.UsedAt is not null)
                        return (false, new PhoneCodeCheckResult(PhoneCodeCheckStatus.NoCode));

                    challenge.UsedAt = now;

                    return (true, new PhoneCodeCheckResult(PhoneCodeCheckStatus.Accepted));
                }, cancellationToken);
            }
            catch (DbUpdateException e) when (IsConflict(e))
            {
                return new(PhoneCodeCheckStatus.NoCode);
            }
        }
        catch (Exception e) when (IsUnavailable(e))
        {
            throw names.Unavailable(e);
        }
    }

    private async Task<(PhoneCodeCheckResult? Refused, Counted? Counted)> CountAttemptAsync(string key, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ChangeAsync<(PhoneCodeCheckResult?, Counted?)>(key, challenge =>
                {
                    if (challenge is null || challenge.UsedAt is not null)
                        return (false, Refuse(PhoneCodeCheckStatus.NoCode));

                    if (now >= challenge.ExpiresAt)
                        return (false, Refuse(PhoneCodeCheckStatus.Expired));

                    if (challenge.Attempts >= options.MaxAttempts)
                        return (false, Refuse(PhoneCodeCheckStatus.TooManyAttempts));

                    challenge.Attempts++;

                    return (true, ((PhoneCodeCheckResult?)null, new Counted(challenge.SentAt, challenge.CodeHash, challenge.Attempts)));
                }, cancellationToken);
            }
            catch (DbUpdateException e) when (IsConflict(e) && attempt < ConflictRetries)
            {
                // Another check counted its attempt first (only off SQL Server, where there is no lock): read again.
            }
        }

        static (PhoneCodeCheckResult?, Counted?) Refuse(PhoneCodeCheckStatus status) => (new PhoneCodeCheckResult(status), null);
    }

    private async Task<bool> WithinSendLimitsAsync(OneTimeCodeRequest request, CancellationToken cancellationToken)
    {
        var throttle = new AuthThrottle(db)
        {
            Clock = Clock,
        };

        // The address first: a caller spraying many numbers is stopped before it costs any of them its budget.
        if (request.Address is { } address)
        {
            var addressKey = AuthThrottleKeys.For(options.Secret, names.AddressSendScope, address);

            if (!await throttle.ConsumeAsync(addressKey, options.SendsPerAddress, options.SendWindow, cancellationToken))
                return false;
        }

        var destinationKey = AuthThrottleKeys.For(options.Secret, names.SendScope, request.Destination);

        return await throttle.ConsumeAsync(destinationKey, names.SendsPerDestination, options.SendWindow, cancellationToken);
    }

    // The code was not delivered: the person may ask for a new one at once. The code stays valid, in case the provider
    // delivered it after all.
    private async Task LiftResendWaitAsync(string key, DateTimeOffset sentAt)
    {
        try
        {
            await ChangeAsync<int>(key, challenge =>
            {
                if (challenge is null || challenge.SentAt != sentAt || challenge.UsedAt is not null)
                    return (false, 0);

                challenge.ResendAfter = challenge.SentAt;

                return (true, 0);
            }, CancellationToken.None);
        }
        catch (DbUpdateException e) when (IsConflict(e))
        {
            // A new code or a check changed the row meanwhile: its own state stands.
        }
    }

    /// <summary>
    /// Reads the row of <paramref name="key"/> in a transaction of its own, under the row's lock on SQL Server, and saves
    /// it when <paramref name="change"/> says so. Nothing it reads stays tracked.
    /// </summary>
    private async Task<T> ChangeAsync<T>(string key, Func<AuthChallenge?, (bool Save, T Result)> change, CancellationToken cancellationToken)
    {
        var before = AuthDatabase.Tracked(db);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            await AuthDatabase.LockAsync(db, LockPrefix + key, cancellationToken);

            var challenge = await db.Set<AuthChallenge>().SingleOrDefaultAsync(x => x.Key == key, cancellationToken);
            var (save, result) = change(challenge);

            if (!save)
                return result;

            foreach (var entry in db.ChangeTracker.Entries<AuthChallenge>())
                AuthDatabase.SetRowVersion(db, entry.Entity, nameof(AuthChallenge.RowVersion));

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return result;
        }
        finally
        {
            AuthDatabase.DetachNew(db, before);
        }
    }

    private void EnsureIdle()
    {
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException(names.Title + " save on their own: call them on a context with no pending changes.");

        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException(names.Title + " save in transactions of their own: call them outside a transaction.");
    }

    private string KeyOf(string purpose, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        if (purpose.Length > PhoneCodes.MaxPurposeLength)
            throw new ArgumentException($"A purpose has at most {PhoneCodes.MaxPurposeLength} characters.", nameof(purpose));

        return AuthThrottleKeys.For(options.Secret, names.Prefix + purpose, destination);
    }

    private string NewCode() => RandomNumberGenerator.GetString("0123456789", options.CodeLength);

    // Null: the provider answers the check. A send that delivers nothing gets random bytes, the digest of no code.
    private byte[]? HashOf(OneTimeCodeRequest request, string key, string? code)
    {
        if (request.Deliver is null)
            return RandomNumberGenerator.GetBytes(32);

        return code is null ? null : Hash(key, code);
    }

    // Keyed by the row, so a digest copied to another row (another destination or purpose) matches nothing there.
    private byte[] Hash(string key, string code) =>
        HMACSHA256.HashData(options.Secret, Encoding.UTF8.GetBytes(names.Prefix + key + ":" + code));

    // A resend waits until ResendAfter unless the code was used; a clock that moved back waits too.
    private static bool Waiting(AuthChallenge challenge, DateTimeOffset now) =>
        challenge.UsedAt is null && (now < challenge.ResendAfter || now < challenge.SentAt);

    // A write that lost to another writer of the same row. On SQL Server the lock prevents it except for a row version
    // conflict; elsewhere a second create of the same key fails on the primary key, which is the same race.
    private bool IsConflict(DbUpdateException e) => e is DbUpdateConcurrencyException || !AuthDatabase.IsSqlServer(db);

    // Conflicts a call handles are caught where they happen; any database failure that reaches the top is unavailability.
    private static bool IsUnavailable(Exception e) => e is DbException or DbUpdateException or AuthThrottleUnavailableException;

    private sealed record Counted(DateTimeOffset SentAt, byte[]? CodeHash, int Attempts);
}

/// <summary>One send, whatever it is sent by.</summary>
/// <param name="Purpose">What the code is for.</param>
/// <param name="Destination">The number or the address, as it is counted.</param>
/// <param name="Address">The caller's address, or null to count none.</param>
/// <param name="ProviderMakesCode">Whether the provider makes and checks its own codes.</param>
/// <param name="Deliver">Delivers the code; null: the send is counted and answered, and nothing is delivered.</param>
internal sealed record OneTimeCodeRequest(
    string Purpose,
    string Destination,
    string? Address,
    bool ProviderMakesCode,
    Func<string?, DateTimeOffset, Task<bool>>? Deliver);

/// <summary>How one kind of code names its rows, its budgets and its errors. The names are stored; never change them.</summary>
/// <param name="Title">The kind, as an error message starts.</param>
/// <param name="Prefix">What its rows' keys and its codes' digests start with.</param>
/// <param name="SendScope">The budget of one destination.</param>
/// <param name="AddressSendScope">The budget of one caller address.</param>
/// <param name="SendsPerDestination">The codes one destination may be sent in a window.</param>
/// <param name="Unavailable">The exception for a database failure.</param>
internal sealed record OneTimeCodeNames(
    string Title,
    string Prefix,
    string SendScope,
    string AddressSendScope,
    int SendsPerDestination,
    Func<Exception, Exception> Unavailable);
