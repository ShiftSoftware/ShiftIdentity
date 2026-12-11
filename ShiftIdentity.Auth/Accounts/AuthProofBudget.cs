namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>How many wrong proofs an account takes in a window before every proof is refused until the window ends.</summary>
public sealed class AuthProofBudgetOptions
{
    /// <summary>The wrong proofs a window allows. Ten by default.</summary>
    public int MaximumFailures { get; set; } = 10;

    /// <summary>How long a window lasts, from its first wrong proof. Fifteen minutes by default.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// An account's budget of wrong proofs (a password, a code), kept on its security state
/// (<see cref="IAuthSecurityState.FailedProofs"/>, <see cref="IAuthSecurityState.FailureWindowStart"/>). The host calls it
/// inside the transaction that holds the state row, and saves the row with the rest of its change.
/// </summary>
public sealed class AuthProofBudget
{
    private readonly AuthProofBudgetOptions options;

    /// <param name="options">The limit and the window; the defaults when null.</param>
    public AuthProofBudget(AuthProofBudgetOptions? options = null)
    {
        options ??= new();

        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaximumFailures, 1, nameof(options.MaximumFailures));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Window, TimeSpan.Zero, nameof(options.Window));

        this.options = new()
        {
            MaximumFailures = options.MaximumFailures,
            Window = options.Window,
        };
    }

    /// <summary>
    /// Where the time comes from: the system clock, unless a test sets its own or ShiftIdentity passes on its clock.
    /// </summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Whether the account has used its budget in the current window, so a proof is refused unchecked.</summary>
    public bool IsExhausted(IAuthSecurityState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var now = Clock.GetUtcNow();

        return state.FailedProofs >= options.MaximumFailures
            && state.FailureWindowStart is { } start
            && now < start + options.Window;
    }

    /// <summary>Counts a wrong proof, starting a new window when there is none or the last one has ended.</summary>
    public void Fail(IAuthSecurityState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var now = Clock.GetUtcNow();

        if (state.FailureWindowStart is not { } start || now >= start + options.Window)
        {
            state.FailureWindowStart = now;
            state.FailedProofs = 0;
        }

        state.FailedProofs++;
    }

    /// <summary>Clears the count after a proof that succeeded.</summary>
    public void Clear(IAuthSecurityState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        state.FailedProofs = 0;
        state.FailureWindowStart = null;
    }
}
