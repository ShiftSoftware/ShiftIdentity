using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using System.Security.Cryptography;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

// Turning the authenticator off, and adding or replacing one, which ShiftIdentity and the ready-made endpoints share, and the
// steps a host of its own overrides.
public sealed partial class AuthenticatorTests
{
    private AuthProofBudget Budget() => new() { Clock = clock };

    private State Enrolled()
    {
        var state = new State { AccountID = 42 };

        Authenticator().Activate(state, Secret, step: 0);

        return state;
    }

    [Fact]
    public void A_right_code_turns_it_off_raises_the_version_and_clears_the_count()
    {
        var flow = new AuthAuthenticatorFlow(Authenticator(), Budget());
        var state = Enrolled();

        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.TurnOff(state, Code(Secret, TimeSpan.FromMinutes(5)), Policy));
        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.TurnOff(state, null, Policy));
        Assert.Equal((2, 1L, 1L, true), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration, state.ProtectedTotpSecret is not null));

        Assert.Equal(AuthAuthenticatorStatus.Accepted, flow.TurnOff(state, Code(Secret), Policy));
        Assert.Equal((0, null, 2L, 2L), (state.FailedProofs, state.FailureWindowStart, state.SecurityVersion, state.FactorGeneration));
        Assert.Equal((null, null, 0), (state.ProtectedTotpSecret, state.LastAcceptedTotpStep, state.TotpProtectionVersion));

        // There is none now, which costs nothing.
        Assert.Equal(AuthAuthenticatorStatus.NotEnrolled, flow.TurnOff(state, Code(Secret), Policy));
        Assert.Equal((0, 2L, 2L), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration));
    }

    [Fact]
    public void A_code_that_was_used_turns_nothing_off()
    {
        var state = Enrolled();
        var code = Code(Secret);

        Assert.True(Authenticator().Accept(state, code, Policy));
        Assert.Equal(AuthAuthenticatorStatus.WrongCode, new AuthAuthenticatorFlow(Authenticator(), Budget()).TurnOff(state, code, Policy));
        Assert.Equal((1, 1L), (state.FailedProofs, state.SecurityVersion));
    }

    [Fact]
    public void An_account_without_attempts_is_refused_before_its_code_is_used()
    {
        var flow = new AuthAuthenticatorFlow(Authenticator(), Budget());
        var state = Enrolled();

        for (var i = 0; i < 10; i++)
            Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.TurnOff(state, "wrong", Policy));

        var used = state.LastAcceptedTotpStep;

        Assert.Equal(AuthAuthenticatorStatus.TooManyAttempts, flow.TurnOff(state, Code(Secret), Policy));
        Assert.Equal((10, used), (state.FailedProofs, state.LastAcceptedTotpStep));

        clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(AuthAuthenticatorStatus.Accepted, flow.TurnOff(state, Code(Secret), Policy));
    }

    [Fact]
    public void A_code_works_once_and_clears_the_count_only_when_it_completes()
    {
        var flow = new AuthAuthenticatorFlow(Authenticator(), Budget());
        var state = Enrolled();

        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.AcceptCode(state, "wrong", Policy, completes: true));
        Assert.Equal(AuthAuthenticatorStatus.Accepted, flow.AcceptCode(state, Code(Secret), Policy, completes: false));
        Assert.Equal(1, state.FailedProofs);

        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.AcceptCode(state, Code(Secret), Policy, completes: true));
        Assert.Equal(2, state.FailedProofs);

        clock.Advance(TimeSpan.FromMinutes(1));

        // The authenticator and the sessions stay.
        Assert.Equal(AuthAuthenticatorStatus.Accepted, flow.AcceptCode(state, Code(Secret), Policy, completes: true));
        Assert.Equal((0, 1L, 1L, true), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration, state.ProtectedTotpSecret is not null));
    }

    [Fact]
    public void A_new_authenticator_is_proven_with_what_the_account_has()
    {
        Assert.Equal(AuthOperationStep.Password, AuthAuthenticatorFlow.FirstStep(new State(), replace: false));
        Assert.Null(AuthAuthenticatorFlow.FirstStep(new State(), replace: true));

        Assert.Equal(AuthOperationStep.ExistingMfa, AuthAuthenticatorFlow.FirstStep(Enrolled(), replace: true));
        Assert.Null(AuthAuthenticatorFlow.FirstStep(Enrolled(), replace: false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void The_first_code_makes_a_new_authenticator_the_accounts(bool replace, bool withNewPassword)
    {
        var flow = new AuthAuthenticatorFlow(Authenticator(), Budget());
        var state = replace ? Enrolled() : new State { AccountID = 42 };
        var generation = state.FactorGeneration;
        var old = state.ProtectedTotpSecret;
        var (setup, secret) = Pending();

        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.Activate(state, setup, "step", Code(Secret), Policy, withNewPassword));
        Assert.Equal((1, 1L, generation, old), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration, state.ProtectedTotpSecret));

        Assert.Equal(AuthAuthenticatorStatus.Accepted, flow.Activate(state, setup, "step", Code(secret), Policy, withNewPassword));
        Assert.Equal(secret, Authenticator().ReadActive(state));

        // The new password raises the version, when one comes with it.
        Assert.Equal((0, withNewPassword ? 1L : 2L, generation + 1), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration));

        // The code is used up.
        Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.AcceptCode(state, Code(secret), Policy, completes: true));
    }

    [Fact]
    public void A_new_authenticator_needs_an_attempt_left_and_its_own_secret()
    {
        var flow = new AuthAuthenticatorFlow(Authenticator(), Budget());
        var state = new State { AccountID = 42 };
        var (setup, secret) = Pending();

        Assert.ThrowsAny<CryptographicException>(() => flow.Activate(state, setup, "another step", Code(secret), Policy));
        Assert.ThrowsAny<CryptographicException>(() => flow.Activate(state, null, "step", Code(secret), Policy));

        for (var i = 0; i < 10; i++)
            Assert.Equal(AuthAuthenticatorStatus.WrongCode, flow.Activate(state, setup, "step", null, Policy));

        Assert.Equal(AuthAuthenticatorStatus.TooManyAttempts, flow.Activate(state, setup, "step", Code(secret), Policy));
        Assert.Equal((10, 1L, 0L, null), (state.FailedProofs, state.SecurityVersion, state.FactorGeneration, state.ProtectedTotpSecret));
    }

    private (byte[] ProtectedSecret, byte[] Secret) Pending()
    {
        var setup = Authenticator().Prepare("alice", "step", Policy);

        return (setup.ProtectedSecret, Authenticator().ReadPending(setup.ProtectedSecret, "step"));
    }

    [Fact]
    public void A_host_overrides_the_steps_and_their_order_stays()
    {
        var flow = new HostFlow(Authenticator(), Budget());
        var state = Enrolled();

        flow.TurnOff(state, "wrong", Policy);
        flow.TurnOff(state, Code(Secret), Policy);

        // The host kept the count, and its own removal ran before the version was raised.
        Assert.Equal(["attempts 0", "wrong 1", "attempts 1", "clear", "remove at 1"], flow.Steps);
        Assert.Equal((1, 2L), (state.FailedProofs, state.SecurityVersion));

        flow.Steps.Clear();

        var (setup, secret) = Pending();

        flow.Activate(state, setup, "step", "wrong", Policy);
        flow.Activate(state, setup, "step", Code(secret), Policy);

        Assert.Equal(["attempts 1", "wrong first 2", "attempts 2", "clear"], flow.Steps);
        Assert.Equal((2, 3L), (state.FailedProofs, state.SecurityVersion));

        flow.Locked = true;
        state = Enrolled();

        Assert.Equal(AuthAuthenticatorStatus.TooManyAttempts, flow.TurnOff(state, Code(Secret), Policy));
        Assert.NotNull(state.ProtectedTotpSecret);
    }

    private sealed class HostFlow(AuthAuthenticator authenticator, AuthProofBudget budget) : AuthAuthenticatorFlow(authenticator, budget)
    {
        public List<string> Steps { get; } = [];

        public bool Locked { get; set; }

        protected override bool HasUsedAttempts(IAuthenticatorState state)
        {
            Steps.Add("attempts " + state.FailedProofs);

            return Locked || base.HasUsedAttempts(state);
        }

        protected override void OnWrongCode(IAuthenticatorState state) => Steps.Add("wrong " + state.FailedProofs);

        protected override void OnWrongFirstCode(IAuthenticatorState state) => Steps.Add("wrong first " + state.FailedProofs);

        protected override void ClearAttempts(IAuthenticatorState state) => Steps.Add("clear");

        protected override void Remove(IAuthenticatorState state)
        {
            Steps.Add("remove at " + state.SecurityVersion);

            base.Remove(state);
        }
    }
}
