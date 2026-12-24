using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="SignInEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class SignInEndpoint<TAccount, TSession> : SignInEndpoint<TAccount, TSession, SignInRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Signs an account in with a phone, an email or a username, and its password. An unknown name, an account without a
/// password and a wrong password are one answer, after the same work.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the attempt limits, the password, <see cref="CanSignInAsync"/>, the
/// session, <see cref="OnSignedInAsync"/>. An account that owes a new password gets no session here: the answer is the step
/// <see cref="AuthOperationStep.PasswordChange"/> with a handle, and
/// <see cref="ChangePasswordCompleteEndpoint{TAccount, TSession, TRequest}"/> takes the password. One with an authenticator is
/// answered <see cref="AuthOperationStep.ExistingMfa"/> the same way, and
/// <see cref="MfaSignInEndpoint{TAccount, TSession, TRequest}"/> takes its code.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class SignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : SignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInAnswer>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var (account, state) = await ProveAsync(request, services, context);

        // Before every answer, so no later step starts for an account the host refuses.
        if (!await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (services.NextStep(account, state, request.CodeChallenge, request.DeviceID) is { } step)
            return AuthEndpointResult<SignInAnswer>.Ok(step);

        var (session, answer) = await services.StartSessionAsync(
            account,
            request.DeviceID,
            state.SecurityVersion,
            null,
            context.CancellationToken);

        await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInAnswer>.Ok(answer);
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for an account whose password was right, before a session is made or the next step is asked for.
    /// False refuses with <see cref="AuthResultCode.SignInNotAllowed"/>.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>
    /// The host's own work after the session was saved. A sign-in with another step ends in that step's endpoint, which has
    /// this one too.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    // The account whose password was right, and the security state it was right for.
    private static async Task<(TAccount Account, AuthSecurityState State)> ProveAsync(
        TRequest request,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        var flow = new AccountPasswordLoginFlow<TAccount, TSession>(services);
        var username = request.Username.Trim();

        var status = await flow.ProveAsync(
            KindOf(username),
            username,
            request.Password,
            AccountServices<TAccount, TSession>.AddressOf(context),
            context.CancellationToken);

        if (AuthResultCodes.Of(status) is { } refusal)
            throw context.Answers.Refuse(refusal);

        return flow.Proven;
    }

    // An email has an @. A phone has digits and the signs numbers are written with. Anything else is a username, which a
    // host gives its accounts through AuthIdentifiers.
    private static AuthIdentifierKind KindOf(string identifier)
    {
        if (identifier.Contains('@'))
            return AuthIdentifierKind.Email;

        return identifier.Any(char.IsDigit) && identifier.All(x => char.IsDigit(x) || char.IsWhiteSpace(x) || "+-().".Contains(x))
            ? AuthIdentifierKind.Phone
            : AuthIdentifierKind.Username;
    }
}
