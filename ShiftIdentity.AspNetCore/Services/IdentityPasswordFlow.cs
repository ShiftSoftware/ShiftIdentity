using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using static ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.AdmissionRules;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The shared password check with what is the authority's own: the user's admission around the decision, with its checks and
/// the audit row in it, the user's lock-out and the time limit, and what follows a right password in the same transaction.
/// The login and the approval of a screen's sign-in derive from it. One is made for each request.
/// </summary>
/// <param name="services">The authority's services.</param>
/// <param name="startedAt">When the request came; it has five minutes from it.</param>
/// <param name="auditID">What the audit row of a wrong password names, when the password is for something that has an ID.</param>
/// <param name="proceed">
/// Answers a right password inside the admission, with when it was proven and the time of the admission.
/// </param>
internal abstract class IdentityPasswordFlow(
    IdentityAdmissionServices services,
    DateTimeOffset startedAt,
    Guid? auditID,
    Func<IdentitySecurityTransaction, DateTimeOffset, DateTimeOffset, Task<AuthOutcome>> proceed)
    : AuthPasswordLoginFlow<User>(services.PasswordSignIn, services.ProofBudget)
{
    private IdentityProofSnapshot? snapshot;
    private IdentitySecurityTransaction? unit;
    private DateTimeOffset now;

    // What the admission answered itself: a refusal, or what follows a right password.
    private AuthOutcome? answer;

    protected IdentityAdmissionServices Services => services;

    protected IdentitySecurityTransaction Unit => unit!;

    protected DateTimeOffset Now => now;

    internal async Task<AuthOutcome> RunAsync(string username, string password, string address, CancellationToken cancellationToken)
    {
        if (services.SignInLimit is { } limit && !await limit.AllowsAsync(services, address, cancellationToken))
            return Refuse(AuthenticationFailure.AttemptsExhausted);

        // The address is counted already, so the shared check gets none.
        var status = await ProveAsync(AuthIdentifierKind.Username, username, password, null, cancellationToken);

        return answer ?? Refuse(status switch
        {
            AuthPasswordLoginStatus.CannotSignIn => AuthenticationFailure.AccountUnavailable,
            AuthPasswordLoginStatus.TooManyAttempts => AuthenticationFailure.AttemptsExhausted,
            AuthPasswordLoginStatus.Stale => AuthenticationFailure.StaleOperation,
            _ => AuthenticationFailure.InvalidProof,
        });
    }

    protected override async Task<User?> ReadAsync(long accountID, CancellationToken cancellationToken)
    {
        snapshot = await services.Store.ReadProofAsync(accountID, services.Client, cancellationToken);

        return snapshot?.User;
    }

    protected override async Task<AuthPasswordLoginStatus> AdmitAsync(User account,
        Func<User, IAuthSecurityState, AuthPasswordLoginStatus> decide, CancellationToken cancellationToken)
    {
        var provenAt = services.Clock.GetUtcNow();

        services.Observe?.Invoke("PasswordProof");

        return await services.Store.AdmitAsync(account.ID, null, services.Client, async locked =>
        {
            unit = locked;
            now = services.Clock.GetUtcNow();

            answer = CommonRefusal(services, unit, snapshot!.Security.SecurityVersion, snapshot.Policy.Revision);

            if (answer is null && snapshot.Security.FactorGeneration != unit.Security.FactorGeneration)
                answer = Refuse(AuthenticationFailure.StaleOperation);

            if (answer is not null)
                return AuthPasswordLoginStatus.Refused;

            var status = decide(unit.User, unit.Security);

            if (status == AuthPasswordLoginStatus.Proven)
                answer = await proceed(unit, provenAt, now);

            return status;
        }, cancellationToken);
    }

    // The counter the direct issuer (an Azure Functions login) keeps is ShiftIdentity's own lock.
    protected override bool IsLocked(User account) => account.LockDownUntil > now.UtcDateTime;

    protected override void OnWrongPassword(User account) => unit!.Audit("InvalidPassword", now, auditID);

    protected override bool MayGoOn(User account)
    {
        answer = now >= startedAt.AddMinutes(5)
            ? Refuse(AuthenticationFailure.Expired)
            : MethodRefusal(account);

        return answer is null;
    }

    /// <summary>Refuses a way of signing in before anything is changed on the user; null when it may go on.</summary>
    protected virtual AuthenticationRefused? MethodRefusal(User account) => null;
}
