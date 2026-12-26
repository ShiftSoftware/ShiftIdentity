using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

// The answers of the ready-made endpoints for a user of the authority. The kinds and the fields are the package's; what is in
// them is the authority's own, which a client of ShiftIdentity reads.

/// <summary>A session of the authority: its tokens say more of the user than the package's.</summary>
internal sealed record AuthoritySessionAnswer : SignInAnswer
{
    protected override string GetKind() => "session";

    public new required TokenDTO Session { get; init; }
}

/// <summary>A step a user of the authority still owes.</summary>
internal sealed record AuthorityChallengeAnswer : SignInAnswer
{
    protected override string GetKind() => "challenge";

    public new required AuthenticationChallenge Challenge { get; init; }
}

/// <summary>
/// A change of the authenticator of a user of the authority. What comes after it is an outcome of the authority: a session with
/// its tokens, or a step that is still owed.
/// </summary>
internal sealed record AuthorityMfaChangedAnswer : MfaChangeAnswer
{
    protected override string GetKind() => "mfaChanged";

    public new required AuthOutcome Continuation { get; init; }

    public new bool PasswordAlsoChanged { get; init; }
}

/// <summary>A step of a change of the authenticator.</summary>
internal sealed record AuthorityMfaStepAnswer : MfaChangeAnswer
{
    protected override string GetKind() => "challenge";

    public new required AuthenticationChallenge Challenge { get; init; }
}

/// <summary>A new password of a user of the authority, with the session or the step that comes after it.</summary>
internal sealed record AuthorityPasswordChangedAnswer : PasswordChangeAnswer
{
    protected override string GetKind() => "passwordChanged";

    public new required AuthOutcome Continuation { get; init; }
}

/// <summary>A step of a password change.</summary>
internal sealed record AuthorityPasswordStepAnswer : PasswordChangeAnswer
{
    protected override string GetKind() => "challenge";

    public new required AuthenticationChallenge Challenge { get; init; }
}
