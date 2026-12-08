using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>
/// Sends one-time codes to phone numbers and checks them: a code per number and purpose, accepted once, until it
/// expires or has had its attempts; a resend wait per number and purpose; send limits per number and per caller address.
/// The rows live in the host's database (<see cref="AuthChallengeModel.ConfigureAuthChallenges"/> and
/// <see cref="AuthThrottleModel.ConfigureAuthThrottle"/>), so every instance of the host applies the same limits.
/// </summary>
/// <remarks>
/// Each call saves in transactions of its own, so the context must have no pending changes and no open transaction, and
/// nothing the call reads stays tracked. The code is stored before it is sent, so a code that arrives is always one the
/// package knows; a send that fails lifts the resend wait so the person may ask again at once.
/// </remarks>
public sealed class PhoneCodes
{
    /// <summary>The longest purpose name.</summary>
    public const int MaxPurposeLength = 64;

    private const string LockPrefix = "AuthChallenge:";
    private const string PhoneSendScope = "phone-code-send";
    private const string AddressSendScope = "phone-code-send-address";
    private const int ConflictRetries = 3;

    private readonly DbContext db;
    private readonly IPhoneCodeProvider provider;
    private readonly PhoneCodeOptions options;

    /// <param name="db">The host's context, whose model has the code table and the throttle table.</param>
    /// <param name="provider">Delivers the codes, and checks them when it makes its own.</param>
    /// <param name="options">The limits and the secret.</param>
    /// <exception cref="InvalidOperationException">An option is out of range, or the model lacks a table.</exception>
    public PhoneCodes(DbContext db, IPhoneCodeProvider provider, PhoneCodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);

        options.Validate();

        if (db.Model.FindEntityType(typeof(AuthChallenge)) is null)
            throw new InvalidOperationException("Phone codes need the code table in the context's model: call ConfigureAuthChallenges.");

        if (db.Model.FindEntityType(typeof(AuthThrottleBucket)) is null)
            throw new InvalidOperationException("Phone codes count sends in the throttle table: call ConfigureAuthThrottle.");

        this.db = db;
        this.provider = provider;
        this.options = options;
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets a clock of its own.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// Sends a new code for <see cref="PhoneCodeRequest.Purpose"/> to <see cref="PhoneCodeRequest.Phone"/>; the code sent
    /// before it for the same purpose stops being accepted.
    /// </summary>
    /// <exception cref="PhoneCodeUnavailableException">The database could not be read or written.</exception>
    public async Task<PhoneCodeSendResult> SendAsync(PhoneCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var key = KeyOf(request.Purpose, request.Phone);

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

            var code = provider.ChecksCodes ? null : NewCode();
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

                    challenge.CodeHash = code is null ? null : Hash(key, code);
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

            var message = new PhoneCodeMessage(request.Purpose, request.Phone, code, expiresAt) { Context = request.Context };
            bool sent;

            try
            {
                sent = await provider.SendAsync(message, cancellationToken);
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
            throw new PhoneCodeUnavailableException("Phone codes unavailable.", e);
        }
    }

    /// <summary>
    /// Checks <paramref name="code"/> against the last code sent to <paramref name="phone"/> for
    /// <paramref name="purpose"/>. Every check counts as an attempt, the right one included; an accepted code is used and
    /// never accepted again.
    /// </summary>
    /// <exception cref="PhoneCodeUnavailableException">The database could not be read or written.</exception>
    public async Task<PhoneCodeCheckResult> CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);

        var key = KeyOf(purpose, phone);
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
                : provider.ChecksCodes && await provider.CheckAsync(purpose, phone, entered, cancellationToken);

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
            throw new PhoneCodeUnavailableException("Phone codes unavailable.", e);
        }
    }

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> rows whose code expired and whose resend wait ended before
    /// <paramref name="cutoff"/>, oldest first, and returns how many it deleted. A row that got a new code meanwhile is kept.
    /// </summary>
    public static async Task<int> DeleteExpiredAsync(DbContext db, DateTimeOffset cutoff, CancellationToken cancellationToken, int batchSize = 100)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var challenges = db.Set<AuthChallenge>();

        var old = await challenges
            .Where(x => x.ExpiresAt < cutoff && x.ResendAfter < cutoff)
            .OrderBy(x => x.ExpiresAt)
            .Select(x => x.Key)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (old.Count == 0)
            return 0;

        return await challenges
            .Where(x => old.Contains(x.Key) && x.ExpiresAt < cutoff && x.ResendAfter < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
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

    private async Task<bool> WithinSendLimitsAsync(PhoneCodeRequest request, CancellationToken cancellationToken)
    {
        var throttle = new AuthThrottle(db)
        {
            Clock = Clock,
        };

        // The address first: a caller spraying many numbers is stopped before it costs any number its budget.
        if (request.Address is { Length: > 0 } address)
        {
            var addressKey = AuthThrottleKeys.For(options.Secret, AddressSendScope, address);

            if (!await throttle.ConsumeAsync(addressKey, options.SendsPerAddress, options.SendWindow, cancellationToken))
                return false;
        }

        var phoneKey = AuthThrottleKeys.For(options.Secret, PhoneSendScope, request.Phone);

        return await throttle.ConsumeAsync(phoneKey, options.SendsPerPhone, options.SendWindow, cancellationToken);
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
            throw new InvalidOperationException("Phone codes save on their own: call them on a context with no pending changes.");

        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Phone codes save in transactions of their own: call them outside a transaction.");
    }

    private string KeyOf(string purpose, string phone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);

        if (purpose.Length > MaxPurposeLength)
            throw new ArgumentException($"A purpose has at most {MaxPurposeLength} characters.", nameof(purpose));

        return AuthThrottleKeys.For(options.Secret, "phone-code:" + purpose, phone);
    }

    private string NewCode() => RandomNumberGenerator.GetString("0123456789", options.CodeLength);

    // Keyed by the row, so a digest copied to another row (another number or purpose) matches nothing there.
    private byte[] Hash(string key, string code) =>
        HMACSHA256.HashData(options.Secret, Encoding.UTF8.GetBytes("phone-code:" + key + ":" + code));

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
