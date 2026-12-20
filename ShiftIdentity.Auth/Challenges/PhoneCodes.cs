using Microsoft.EntityFrameworkCore;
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

    private readonly IPhoneCodeProvider provider;
    private readonly OneTimeCodes codes;

    /// <param name="db">The host's context, whose model has the code table and the throttle table.</param>
    /// <param name="provider">Delivers the codes, and checks them when it makes its own.</param>
    /// <param name="options">The limits and the secret.</param>
    /// <exception cref="InvalidOperationException">An option is out of range, or the model lacks a table.</exception>
    public PhoneCodes(DbContext db, IPhoneCodeProvider provider, PhoneCodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);

        this.provider = provider;

        codes = new(db, options.Names, options);
    }

    /// <summary>Where the time comes from: the system clock, unless a test sets a clock of its own.</summary>
    internal TimeProvider Clock
    {
        get => codes.Clock;
        set => codes.Clock = value;
    }

    /// <summary>
    /// Sends a new code for <see cref="PhoneCodeRequest.Purpose"/> to <see cref="PhoneCodeRequest.Phone"/>; the code sent
    /// before it for the same purpose stops being accepted.
    /// </summary>
    /// <exception cref="PhoneCodeUnavailableException">The database could not be read or written.</exception>
    public Task<PhoneCodeSendResult> SendAsync(PhoneCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Task<bool> Deliver(string? code, DateTimeOffset expiresAt)
        {
            var message = new PhoneCodeMessage(request.Purpose, request.Phone, code, expiresAt) { Context = request.Context };

            return provider.SendAsync(message, cancellationToken);
        }

        return codes.SendAsync(
            new(request.Purpose, request.Phone, request.Address, provider.ChecksCodes, request.Deliver ? Deliver : null),
            cancellationToken);
    }

    /// <summary>
    /// Checks <paramref name="code"/> against the last code sent to <paramref name="phone"/> for
    /// <paramref name="purpose"/>. Every check counts as an attempt, the right one included; an accepted code is used and
    /// never accepted again.
    /// </summary>
    /// <exception cref="PhoneCodeUnavailableException">The database could not be read or written.</exception>
    public Task<PhoneCodeCheckResult> CheckAsync(string purpose, string phone, string code, CancellationToken cancellationToken)
    {
        return codes.CheckAsync(
            purpose,
            phone,
            code,
            provider.ChecksCodes ? entered => provider.CheckAsync(purpose, phone, entered, cancellationToken) : null,
            cancellationToken);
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
}
