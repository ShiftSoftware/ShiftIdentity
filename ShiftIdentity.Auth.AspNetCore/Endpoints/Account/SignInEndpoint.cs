using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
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
/// session, <see cref="OnSignedInAsync"/>. An account with an authenticator gets no session here: the answer is
/// <see cref="SignInStep.Mfa"/> with a pending value, and <see cref="MfaSignInEndpoint{TAccount, TSession, TRequest}"/>
/// finishes the sign-in.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class SignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : SignInRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var (account, check) = await FindAsync(request, services, context);

        var state = await AdmitAsync(account, check, services, context.CancellationToken);

        // Before every answer, so no later step starts for an account the host refuses.
        if (!await CanSignInAsync(account, context))
            throw AuthAnswers.Refuse(AuthResultCode.SignInNotAllowed);

        if (services.Mfa is { } mfa && state.HasAuthenticator)
        {
            return AuthEndpointResult<SignInResponse>.Ok(new()
            {
                Step = SignInStep.Mfa,
                Pending = mfa.Steps.WriteSignIn(new(account.ID, state.SecurityVersion, state.FactorGeneration, request.DeviceID)),
            });
        }

        if (((IPasswordAuthAccount)account).RequireChangePassword)
            return AuthEndpointResult<SignInResponse>.Ok(new() { Step = SignInStep.ChangePassword });

        var (session, tokens) = await services.StartSessionAsync(account, request.DeviceID, state.SecurityVersion, context.CancellationToken);

        await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInResponse>.Ok(new()
        {
            Step = SignInStep.SignedIn,
            Session = tokens,
        });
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
    /// The host's own work after the session was saved. A sign-in that takes a code ends in
    /// <see cref="MfaSignInEndpoint{TAccount, TSession, TRequest}"/>, which has this step too.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    private static async Task<(TAccount Account, AuthPasswordCheck Check)> FindAsync(
        TRequest request,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        var start = await services.PasswordSignIn.FindAsync(
            KindOf(request.Identifier),
            request.Identifier,
            AccountServices<TAccount, TSession>.AddressOf(context),
            context.CancellationToken);

        if (start.Status == AuthPasswordSignInStatus.Throttled)
            throw AuthAnswers.Refuse(AuthResultCode.TooManyAttempts);

        var account = start.AccountID is { } accountID
            ? await services.Store.FindAsync(accountID, context.CancellationToken)
            : null;

        if (account is null)
        {
            AuthPasswordSignIn.CheckNoAccount(request.Password);

            throw AuthAnswers.Refuse(AuthResultCode.InvalidCredentials);
        }

        // The slow hash, before the lock.
        return (account, services.PasswordSignIn.Check((IPasswordAuthAccount)account, request.Password));
    }

    // Decides on the account as it is under the lock, and saves the count of a wrong password before refusing it.
    // Returns the security state the password was right for.
    private static async Task<AuthSecurityState> AdmitAsync(
        TAccount account,
        AuthPasswordCheck check,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken)
            ?? throw AuthAnswers.Refuse(AuthResultCode.InvalidCredentials);

        var withPassword = (IPasswordAuthAccount)account;
        var admission = services.PasswordSignIn.Admit(check, withPassword, state);

        if (admission == AuthPasswordAdmission.Proven)
        {
            services.PasswordSignIn.Upgrade(check, withPassword);

            // The count is cleared by a sign-in that is complete. Cleared by the password alone, whoever knows it could try
            // codes without end.
            var needsCode = services.Mfa is not null && state.HasAuthenticator;

            if (!needsCode && !withPassword.RequireChangePassword)
                services.Budget.Clear(state);
        }

        await services.CommitAsync(transaction, state, cancellationToken);

        // That an account is blocked is for someone who knows its password.
        if (admission == AuthPasswordAdmission.CannotSignIn && !check.Valid)
            throw AuthAnswers.Refuse(AuthResultCode.InvalidCredentials);

        if (AuthResultCodes.Of(admission) is { } refusal)
            throw AuthAnswers.Refuse(refusal);

        return state;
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
