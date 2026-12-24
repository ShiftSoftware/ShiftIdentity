using System.Security.Cryptography;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.Passwords;

/// <summary>Limits on password sign-in attempts, per identifier and per caller address, through the package's throttle.</summary>
public sealed class AuthPasswordThrottle
{
    /// <summary>The host's key for the bucket names (<see cref="AuthThrottleKeys"/>), so a bucket never holds a value in clear.</summary>
    public required byte[] Secret { get; init; }

    /// <summary>Attempts one identifier takes in a window, whoever makes them; null for no limit.</summary>
    public int? PerIdentifier { get; init; }

    /// <summary>Attempts one caller address makes in a window, on any identifier; null for no limit.</summary>
    public int? PerAddress { get; init; }

    /// <summary>How long a window lasts. Fifteen minutes by default.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(15);
}

/// <summary>How a host takes password sign-ins.</summary>
public sealed class AuthPasswordSignInOptions
{
    /// <summary>
    /// An email or a phone signs in only once the account has proven it holds it (D9). On by default. A username is
    /// never subject to it.
    /// </summary>
    public bool VerifiedOnly { get; set; } = true;

    /// <summary>The attempt limits; none when null. They need the throttle passed to <see cref="AuthPasswordSignIn"/>.</summary>
    public AuthPasswordThrottle? Throttle { get; set; }

    /// <summary>
    /// How an identifier becomes a throttle bucket. The host passes the phone settings it validates with when it takes
    /// phones.
    /// </summary>
    public AuthIdentifierKeys Keys { get; set; } = new();
}

/// <summary>What finding the account of a sign-in gave.</summary>
public enum AuthPasswordSignInStatus
{
    /// <summary>An account holds the identifier and may sign in with it.</summary>
    Found,

    /// <summary>
    /// No account holds it, or the email or phone is not verified. The two are one answer, so a sign-in never says
    /// which identifiers exist.
    /// </summary>
    NotFound,

    /// <summary>The identifier or the caller's address has used its attempts for the window.</summary>
    Throttled,
}

/// <summary>The account a sign-in is for, when one was found.</summary>
/// <param name="Status">What finding it gave.</param>
/// <param name="AccountID">The account, when <see cref="AuthPasswordSignInStatus.Found"/>.</param>
public sealed record AuthPasswordSignInStart(AuthPasswordSignInStatus Status, long? AccountID = null);

/// <summary>
/// A password checked against the hash an account had when it was read, outside the host's lock. It carries that hash
/// and salt so the check inside the lock knows the password was not changed meanwhile.
/// </summary>
public sealed class AuthPasswordCheck
{
    internal AuthPasswordCheck(long accountID, byte[] hash, byte[] salt, bool valid, AuthHashedPassword? upgrade)
    {
        AccountID = accountID;
        Hash = hash;
        Salt = salt;
        Valid = valid;
        Upgrade = upgrade;
    }

    /// <summary>The account the password was checked for.</summary>
    public long AccountID { get; }

    /// <summary>Whether the password matched.</summary>
    public bool Valid { get; }

    internal byte[] Hash { get; }

    internal byte[] Salt { get; }

    internal AuthHashedPassword? Upgrade { get; }
}

/// <summary>What the check inside the host's transaction decided.</summary>
public enum AuthPasswordAdmission
{
    /// <summary>The password is proven. The host goes on to its next step, and replaces an old hash (<see cref="AuthPasswordSignIn.Upgrade"/>).</summary>
    Proven,

    /// <summary>The account's password changed after it was read. Nothing was counted.</summary>
    Stale,

    /// <summary>The account may not sign in. Nothing was counted.</summary>
    CannotSignIn,

    /// <summary>The account's budget of wrong proofs is used, or the host holds it locked. Nothing was counted.</summary>
    Exhausted,

    /// <summary>The password is wrong; it was counted against the account's budget.</summary>
    WrongPassword,
}

/// <summary>
/// Password sign-in in three calls, so the slow hash never runs while the host holds its lock: find the account
/// (<see cref="FindAsync"/>), check the password against the hash the host read (<see cref="Check"/>), and, inside the
/// host's transaction with the account and its security state locked, decide (<see cref="Admit"/>). The host keeps its
/// own answers and steps around them, and issues through sessions; a sign-in that completes clears the budget
/// (<see cref="AuthProofBudget.Clear"/>) when the host issues, not here, because a further step (a code) still counts
/// against it.
/// </summary>
public sealed class AuthPasswordSignIn
{
    private const string IdentifierScope = "password-identifier";
    private const string AddressScope = "password-address";

    private readonly IAuthIdentifierLookup identifiers;
    private readonly AuthProofBudget budget;
    private readonly AuthThrottle? throttle;
    private readonly AuthPasswordSignInOptions options;

    /// <param name="identifiers">Finds the account of an identifier: the package's table or the host's own.</param>
    /// <param name="budget">The account's budget of wrong proofs.</param>
    /// <param name="options">The host's choices; the defaults when null.</param>
    /// <param name="throttle">The throttle on the host's context, needed when the options set limits.</param>
    public AuthPasswordSignIn(
        IAuthIdentifierLookup identifiers,
        AuthProofBudget budget,
        AuthPasswordSignInOptions? options = null,
        AuthThrottle? throttle = null)
    {
        ArgumentNullException.ThrowIfNull(identifiers);
        ArgumentNullException.ThrowIfNull(budget);

        options ??= new();

        if (options.Throttle is { } limits)
        {
            if (throttle is null)
                throw new ArgumentException("Attempt limits need the throttle.", nameof(throttle));

            if (limits.Secret is not { Length: >= 32 })
                throw new ArgumentException("The throttle secret must be at least 32 bytes.", nameof(options));
        }

        this.identifiers = identifiers;
        this.budget = budget;
        this.throttle = throttle;
        this.options = options;
    }

    /// <summary>
    /// Finds the account the identifier belongs to. With limits set, the attempt is counted first, against the identifier
    /// and the caller's address, whether an account holds the identifier or not. Called outside a transaction.
    /// </summary>
    /// <param name="kind">What the identifier is.</param>
    /// <param name="identifier">The identifier as the person typed it.</param>
    /// <param name="address">The caller's address, for the per-address limit; null when the host has none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="AuthThrottleUnavailableException">The throttle could not be read or written.</exception>
    public async Task<AuthPasswordSignInStart> FindAsync(
        AuthIdentifierKind kind,
        string identifier,
        string? address,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identifier);

        if (!await WithinLimitsAsync(kind, identifier, address, cancellationToken))
            return new(AuthPasswordSignInStatus.Throttled);

        var match = await identifiers.FindAsync(kind, identifier, cancellationToken);

        if (match is null)
            return new(AuthPasswordSignInStatus.NotFound);

        if (options.VerifiedOnly && kind != AuthIdentifierKind.Username && !match.Verified)
            return new(AuthPasswordSignInStatus.NotFound);

        return new(AuthPasswordSignInStatus.Found, match.AccountID);
    }

    /// <summary>
    /// Checks the password against the account as the host read it, outside its lock, and prepares a new hash when the
    /// stored one is of an older form. An account without a password (an empty hash) is a wrong password. A refusal takes the
    /// same hashing work for every account (<see cref="CheckPassword"/>).
    /// </summary>
    public AuthPasswordCheck Check(IPasswordAuthAccount account, string? password)
    {
        ArgumentNullException.ThrowIfNull(account);

        var valid = CheckPassword(account, password);
        var upgrade = valid && AuthPasswordHash.NeedsUpgrade(account.PasswordHash) ? AuthPasswordHash.Create(password!) : null;

        return new(
            account.ID,
            [.. account.PasswordHash],
            [.. account.Salt],
            valid,
            upgrade);
    }

    /// <summary>
    /// Whether the password is the account's, for a host that needs no more than that. A refusal takes the hashing work of
    /// today's hash, also for an account without a password and for a hash of an older form, which is fast to check. Without
    /// it, those would be answered sooner than an account that does not exist (<see cref="CheckNoAccount"/>).
    /// </summary>
    public static bool CheckPassword(IPasswordAuthAccount account, string? password)
    {
        ArgumentNullException.ThrowIfNull(account);

        var valid = AuthPasswordHash.Verify(password, account.Salt, account.PasswordHash);

        if (!valid && (account.PasswordHash.Length == 0 || AuthPasswordHash.NeedsUpgrade(account.PasswordHash)))
            AuthPasswordHash.Spend(password);

        return valid;
    }

    /// <summary>
    /// The hashing work of <see cref="Check"/> for a sign-in that found no account, so its time does not say that the
    /// identifier is unknown. The host answers as it does a wrong password.
    /// </summary>
    public static void CheckNoAccount(string? password)
    {
        AuthPasswordHash.Spend(password);
    }

    /// <summary>
    /// Decides the sign-in inside the host's transaction, on the account and its security state as the host locked them.
    /// A wrong password is counted on <paramref name="state"/>, which the host saves with the rest of its change, also
    /// when it refuses the sign-in.
    /// </summary>
    /// <param name="check">The check made outside the lock.</param>
    /// <param name="account">The account, locked.</param>
    /// <param name="state">The account's security state, locked.</param>
    /// <param name="lockedByHost">A lock of the host's own on the account (an older counter); refused as exhausted, not counted.</param>
    public AuthPasswordAdmission Admit(
        AuthPasswordCheck check,
        IPasswordAuthAccount account,
        IAuthSecurityState state,
        bool lockedByHost = false)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(state);

        if (account.ID != check.AccountID)
            throw new ArgumentException("The check was made for another account.", nameof(account));

        if (!CryptographicOperations.FixedTimeEquals(check.Hash, account.PasswordHash) ||
            !CryptographicOperations.FixedTimeEquals(check.Salt, account.Salt))
            return AuthPasswordAdmission.Stale;

        if (!account.CanSignIn)
            return AuthPasswordAdmission.CannotSignIn;

        if (budget.IsExhausted(state) || lockedByHost)
            return AuthPasswordAdmission.Exhausted;

        if (!check.Valid)
        {
            budget.Fail(state);

            return AuthPasswordAdmission.WrongPassword;
        }

        return AuthPasswordAdmission.Proven;
    }

    /// <summary>
    /// Replaces a hash of an older form with the one <see cref="Check"/> prepared, once the host knows the sign-in goes on
    /// (its own checks after <see cref="Admit"/> can still refuse it). False when there was nothing to replace.
    /// </summary>
    public bool Upgrade(AuthPasswordCheck check, IPasswordAuthAccount account)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(account);

        if (account.ID != check.AccountID)
            throw new ArgumentException("The check was made for another account.", nameof(account));

        if (!check.Valid || check.Upgrade is not { } upgrade)
            return false;

        account.PasswordHash = upgrade.Hash;
        account.Salt = upgrade.Salt;

        return true;
    }

    // Both buckets count every attempt, so a refusal says nothing about whether the identifier exists.
    private async Task<bool> WithinLimitsAsync(
        AuthIdentifierKind kind,
        string identifier,
        string? address,
        CancellationToken cancellationToken)
    {
        if (options.Throttle is not { } limits)
            return true;

        var within = true;

        if (limits.PerAddress is { } perAddress && !string.IsNullOrWhiteSpace(address))
        {
            var key = AuthThrottleKeys.For(limits.Secret, AddressScope, address.Trim());

            within &= await throttle!.ConsumeAsync(key, perAddress, limits.Window, cancellationToken);
        }

        if (limits.PerIdentifier is { } perIdentifier && options.Keys.Normalize(kind, identifier) is { } normalized)
        {
            var key = AuthThrottleKeys.For(limits.Secret, IdentifierScope, normalized);

            within &= await throttle!.ConsumeAsync(key, perIdentifier, limits.Window, cancellationToken);
        }

        return within;
    }
}
