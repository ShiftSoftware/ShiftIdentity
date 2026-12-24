using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// Sets a new password with the code <see cref="ForgotPasswordEndpoint{TAccount, TSession}"/> sent, and signs every device
/// out. The person then signs in with it; an authenticator stays on and still asks for its code.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the password's rules, the code, the new password,
/// <see cref="OnResetAsync"/>. The code proves the phone or the email, as a sign-in with a code does.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ResetPasswordEndpoint<TAccount, TSession> : AuthEndpoint<ResetPasswordRequest, ReturnToLoginAnswer>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<ReturnToLoginAnswer>> HandleAsync(ResetPasswordRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var from = services.ReadDestination(request);

        // Before the code, which works once: a password that breaks a rule does not cost the person a new one.
        services.RequireGoodPassword(request.NewPassword, [from.Value], nameof(request.NewPassword));

        var account = await services.AcceptSentCodeAsync(from, AuthCodePurposes.ResetPassword, request.Code, context.CancellationToken);

        // The slow hash, before the lock.
        var read = await services.Security.ReadAsync(account.ID, context.CancellationToken);
        var prepared = services.PreparePassword(account, read, request.NewPassword);

        await SetAsync(account, from, prepared, request.NewPassword, services, context.CancellationToken);

        await OnResetAsync(request, account, context);

        return AuthEndpointResult<ReturnToLoginAnswer>.Ok(new());
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here does not
    /// use the code.
    /// </summary>
    protected virtual Task CheckAsync(ResetPasswordRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the new password was saved, such as a message to the account.</summary>
    protected virtual Task OnResetAsync(ResetPasswordRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static async Task SetAsync(
        TAccount account,
        AuthDestination from,
        AuthNewPassword prepared,
        string newPassword,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        var password = prepared.Password ?? Again(prepared, account, newPassword, services.Answers);

        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken)
            ?? throw services.Answers.Refuse(AuthResultCode.Conflict);

        var withPassword = (IPasswordAuthAccount)account;

        if (!account.CanSignIn)
            throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (!services.Passwords.IsCurrent(prepared, withPassword, state)
            || !await services.ProveAsync(account, state, from, cancellationToken))
        {
            throw services.Answers.Refuse(AuthResultCode.Conflict);
        }

        services.Passwords.Set(password, withPassword, state);

        // Left as it is with an authenticator: cleared, the count of wrong codes would start again with every reset.
        if (services.IsComplete(account, state))
            services.Budget.Clear(state);

        await services.CommitAsync(transaction, account, state, cancellationToken);
    }

    // Someone who "forgot" the password and types the same one again gets in with it. An account that owes a new password
    // needs another one.
    private static AuthHashedPassword Again(AuthNewPassword prepared, TAccount account, string newPassword, AuthAnswers answers)
    {
        var failure = prepared.Failure!.Value;

        if (failure == AuthPasswordFailure.SameAsCurrent && !AccountServices<TAccount, TSession>.MustChangePassword(account))
            return AuthPasswordHash.Create(newPassword);

        throw answers.Refuse(AuthResultCodes.Of(failure), nameof(ResetPasswordRequest.NewPassword));
    }
}
