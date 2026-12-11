using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

public sealed class ProofBudgetTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private sealed class State : IAuthSecurityState
    {
        public long SecurityVersion { get; set; } = 1;

        public int FailedProofs { get; set; }

        public DateTimeOffset? FailureWindowStart { get; set; }
    }

    private static (AuthProofBudget Budget, TestClock Clock) Create(AuthProofBudgetOptions? options = null)
    {
        var clock = new TestClock(Start);
        var budget = new AuthProofBudget(options) { Clock = clock };

        return (budget, clock);
    }

    [Fact]
    public void Ten_wrong_proofs_in_fifteen_minutes_use_the_budget_until_the_window_ends()
    {
        var (budget, clock) = Create();
        var state = new State();

        for (var i = 0; i < 9; i++)
        {
            budget.Fail(state);
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.False(budget.IsExhausted(state));

        budget.Fail(state);

        Assert.True(budget.IsExhausted(state));
        Assert.Equal(10, state.FailedProofs);
        Assert.Equal(Start, state.FailureWindowStart);

        clock.Now = Start.AddMinutes(15).AddTicks(-1);
        Assert.True(budget.IsExhausted(state));

        clock.Now = Start.AddMinutes(15);
        Assert.False(budget.IsExhausted(state));
    }

    [Fact]
    public void A_wrong_proof_after_the_window_starts_a_new_one()
    {
        var (budget, clock) = Create();
        var state = new State();

        budget.Fail(state);
        budget.Fail(state);

        clock.Advance(TimeSpan.FromMinutes(15));
        budget.Fail(state);

        Assert.Equal(1, state.FailedProofs);
        Assert.Equal(Start.AddMinutes(15), state.FailureWindowStart);
    }

    [Fact]
    public void Clearing_resets_the_count_and_the_window()
    {
        var (budget, _) = Create();
        var state = new State();

        for (var i = 0; i < 10; i++)
            budget.Fail(state);

        budget.Clear(state);

        Assert.False(budget.IsExhausted(state));
        Assert.Equal(0, state.FailedProofs);
        Assert.Null(state.FailureWindowStart);
    }

    [Fact]
    public void A_count_without_a_window_is_not_exhausted()
    {
        var (budget, _) = Create();
        var state = new State { FailedProofs = 50 };

        Assert.False(budget.IsExhausted(state));
    }

    [Fact]
    public void The_host_sets_the_limit_and_the_window()
    {
        var options = new AuthProofBudgetOptions
        {
            MaximumFailures = 3,
            Window = TimeSpan.FromMinutes(5),
        };

        var (budget, clock) = Create(options);
        var state = new State();

        budget.Fail(state);
        budget.Fail(state);
        Assert.False(budget.IsExhausted(state));

        budget.Fail(state);
        Assert.True(budget.IsExhausted(state));

        options.MaximumFailures = 100;
        Assert.True(budget.IsExhausted(state));

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(budget.IsExhausted(state));
    }

    [Fact]
    public void A_limit_or_window_that_allows_nothing_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuthProofBudget(new() { MaximumFailures = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuthProofBudget(new() { Window = TimeSpan.Zero }));
    }
}
