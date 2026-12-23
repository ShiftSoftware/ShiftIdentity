using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;

/// <summary><see cref="SendCodeEndpoint{TAccount, TSession, TRequest}"/> with the package's own request.</summary>
public class SendCodeEndpoint<TAccount, TSession> : SendCodeEndpoint<TAccount, TSession, SendCodeRequest>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Sends a code to a phone or an email, to sign in or to register. The answer never says whether an account has it: a
/// sign-in code for nobody is counted, answered and not sent, and a register code is always sent, because only its holder
/// reads it.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the account, <see cref="MessageContextOf"/>, the code,
/// <see cref="OnSentAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public class SendCodeEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, CodeSentResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : SendCodeRequest
{
    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<CodeSentResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var to = services.ReadDestination(request);

        var (purpose, deliver) = request.Purpose == CodePurpose.Register
            ? (AuthCodePurposes.Register, true)
            : (AuthCodePurposes.SignIn, await services.FindHolderAsync(to, context.CancellationToken) is not null);

        var sent = await services.Codes!.SendAsync(
            to,
            purpose,
            deliver,
            MessageContextOf(request, context),
            AccountServices<TAccount, TSession>.AddressOf(context),
            context.CancellationToken);

        await OnSentAsync(request, context);

        // 202: the request was taken. Whether a code went out is not said.
        return AuthEndpointResult<CodeSentResponse>.Ok(sent, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as a send.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>What the host's code provider gets with the code, as the message's <c>Context</c>: a language, a channel.</summary>
    protected virtual object? MessageContextOf(TRequest request, AuthEndpointContext context) => null;

    /// <summary>The host's own work after the send. It runs for a phone or an email no account has, too.</summary>
    protected virtual Task OnSentAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;
}
