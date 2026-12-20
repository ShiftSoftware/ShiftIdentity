using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Security.Cryptography;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>
/// Turns on the authenticator that <see cref="MfaSetupEndpoint{TAccount, TSession}"/> prepared, with its first code. This
/// device stays signed in and every other one signs in again, now with a code.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, the code, <see cref="OnActivatedAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
public class MfaActivateEndpoint<TAccount, TSession> : AuthEndpoint<MfaActivateRequest, MfaStatusResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<MfaStatusResponse>> HandleAsync(MfaActivateRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);
        var sessionID = context.User.SessionID()!.Value;

        await services.ChangeSecurityAsync(account, sessionID, state => Activate(request, sessionID, state, services), context.CancellationToken);

        await OnActivatedAsync(account, context);

        return AuthEndpointResult<MfaStatusResponse>.Ok(new() { Enabled = true });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(MfaActivateRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the authenticator was turned on, such as a message to the account.</summary>
    protected virtual Task OnActivatedAsync(TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    private static AuthResultCode? Activate(
        MfaActivateRequest request,
        long sessionID,
        AuthSecurityState state,
        AccountServices<TAccount, TSession> services)
    {
        var mfa = services.Mfa!;

        // Made for this session and for the account as it was: anything that changed since starts again.
        var secret = mfa.Steps.ReadSetup(
            request.Pending,
            new(state.AccountID, sessionID, state.SecurityVersion, state.FactorGeneration));

        if (secret is null)
            return AuthResultCode.StepExpired;

        try
        {
            if (services.Budget.IsExhausted(state))
                return AuthResultCode.TooManyAttempts;

            if (!mfa.Authenticator.VerifyPending(secret, request.Code, mfa.Policy, out var step))
            {
                services.Budget.Fail(state);

                return AuthResultCode.CodeWrong;
            }

            mfa.Authenticator.Activate(state, secret, step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        services.Budget.Clear(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return null;
    }
}
