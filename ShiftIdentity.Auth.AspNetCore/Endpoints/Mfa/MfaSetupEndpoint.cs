using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Makes a new authenticator secret for the signed-in account, once the caller has proven again who they are: with the
/// password, or, when the account has an authenticator already, with a code of it. An access token alone, which a thief may
/// hold, adds no authenticator.
/// </summary>
/// <remarks>
/// <para>The steps, in order: <see cref="CheckAsync"/>, the account, the password or the code, <see cref="AccountNameOf"/>.</para>
/// <para>
/// The account does not change here. The answer carries the secret to the app, and a pending value that
/// <see cref="MfaActivateEndpoint{TAccount, TSession}"/> takes with the first code.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaSetupEndpoint<TAccount, TSession> : AuthEndpoint<MfaSetupRequest, MfaSetupResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaSetupResponse>> HandleAsync(MfaSetupRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();
        var mfa = services.Mfa!;

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);

        // The slow hash, before the lock.
        var check = string.IsNullOrEmpty(request.Password)
            ? null
            : services.PasswordSignIn.Check((IPasswordAuthAccount)account, request.Password);

        var state = await ProveAsync(request, account, check, services, context.CancellationToken);

        var setup = mfa.Steps.PrepareSetup(
            new(account.ID, context.User.SessionID()!.Value, state.SecurityVersion, state.FactorGeneration),
            AccountNameOf(account),
            mfa.Policy);

        return AuthEndpointResult<MfaSetupResponse>.Ok(MfaSetupResponse.From(setup));
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(MfaSetupRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The account's name in the authenticator app, under the host's: its email, else its phone, else its ID.</summary>
    protected virtual string AccountNameOf(TAccount account)
    {
        if ((account as IEmailAuthAccount)?.Email is { Length: > 0 } email)
            return email;

        if ((account as IPhoneAuthAccount)?.Phone is { Length: > 0 } phone)
            return phone;

        return account.ID.ToString(CultureInfo.InvariantCulture);
    }

    // Under the lock, and the count of a wrong proof saved before refusing it. Returns the state the proof was right for.
    private static async Task<AuthSecurityState> ProveAsync(
        MfaSetupRequest request,
        TAccount account,
        AuthPasswordCheck? check,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken)
            ?? throw services.Answers.Refuse(AuthResultCode.SessionUnknown);

        var (refusal, field) = state.HasAuthenticator
            ? (CheckCode(request.Code, state, services), nameof(MfaSetupRequest.Code))
            : (CheckPassword(check, account, state, services), nameof(MfaSetupRequest.Password));

        await services.CommitAsync(transaction, state, cancellationToken);

        return refusal switch
        {
            null => state,
            AuthResultCode.InvalidRequest or AuthResultCode.CodeWrong or AuthResultCode.PasswordWrong => throw services.Answers.Refuse(refusal.Value, field),
            _ => throw services.Answers.Refuse(refusal.Value),
        };
    }

    private static AuthResultCode? CheckCode(string? code, AuthSecurityState state, AccountServices<TAccount, TSession> services)
    {
        if (string.IsNullOrEmpty(code))
            return AuthResultCode.InvalidRequest;

        return services.AcceptCode(state, code);
    }

    private static AuthResultCode? CheckPassword(
        AuthPasswordCheck? check,
        TAccount account,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        if (check is null)
            return AuthResultCode.InvalidRequest;

        var admission = services.PasswordSignIn.Admit(check, (IPasswordAuthAccount)account, state);

        if (admission == AuthPasswordAdmission.WrongPassword)
            return AuthResultCode.PasswordWrong;

        if (admission == AuthPasswordAdmission.Proven)
            services.Budget.Clear(state);

        return AuthResultCodes.Of(admission);
    }
}
