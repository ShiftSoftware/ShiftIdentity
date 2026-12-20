using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;

/// <summary>
/// Changes the signed-in account's password, with the current one. This device stays signed in and every other one signs in
/// again. An account without a password is answered as one with a wrong one: it sets its first with the forgot and reset
/// endpoints.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the passwords, <see cref="OnChangedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class ChangePasswordEndpoint<TAccount, TSession> : AuthEndpoint<ChangePasswordRequest, AuthNoResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AuthNoResponse>> HandleAsync(ChangePasswordRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);

        services.RequireGoodPassword(
            request.NewPassword,
            AccountServices<TAccount, TSession>.NamesOf(account),
            nameof(request.NewPassword));

        // The slow hashes, before the lock.
        var read = await services.Security.ReadAsync(account.ID, context.CancellationToken);
        var check = services.PasswordSignIn.Check((IPasswordAuthAccount)account, request.CurrentPassword);
        var prepared = services.PreparePassword(account, read, request.NewPassword);

        await services.ChangeSecurityAsync(
            account,
            context.User.SessionID()!.Value,
            state => Change(account, check, prepared, state, services),
            context.CancellationToken);

        await OnChangedAsync(request, account, context);

        return new();
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(ChangePasswordRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the new password was saved, such as a message to the account.</summary>
    protected virtual Task OnChangedAsync(ChangePasswordRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static AuthResultCode? Change(
        TAccount account,
        AuthPasswordCheck check,
        AuthNewPassword prepared,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        var withPassword = (IPasswordAuthAccount)account;
        var admission = services.PasswordSignIn.Admit(check, withPassword, state);

        if (admission == AuthPasswordAdmission.WrongPassword)
            return AuthResultCode.PasswordWrong;

        if (AuthResultCodes.Of(admission) is { } refusal)
            return refusal;

        services.Budget.Clear(state);

        // Only now that the current password was right: that the new one is the same says what it is.
        if (prepared.Failure is { } failure)
            return AuthResultCodes.Of(failure);

        return services.Passwords.Set(prepared, withPassword, state) ? null : AuthResultCode.Conflict;
    }
}
