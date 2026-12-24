using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Mapping;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="MeEndpoint{TAccount, TSession, TResponse}"/> with the package's own answer.</summary>
public class MeEndpoint<TAccount, TSession> : MeEndpoint<TAccount, TSession, AccountResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Answers the signed-in account. Only the fields of <typeparamref name="TResponse"/> leave the server: the view DTO of the
/// host's own repository may carry columns meant for staff.
/// </summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, <see cref="ToResponseAsync"/>.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TResponse">The account in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TResponse), Rules = typeof(AuthConversions))]
public class MeEndpoint<TAccount, TSession, TResponse> : AuthEndpoint<AuthNoRequest, AccountAnswer<TResponse>>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TResponse : AccountResponse, new()
{
    internal override IEnumerable<(Type Source, Type Destination)> RequiredMaps
    {
        get
        {
            if (typeof(TResponse) != typeof(AccountResponse))
                yield return (typeof(TAccount), typeof(TResponse));
        }
    }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AccountAnswer<TResponse>>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(context);

        var account = await services.SignedInAccountAsync(context);

        return AuthEndpointResult<AccountAnswer<TResponse>>.Ok(new() { Account = await ToResponseAsync(account, context) });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>Makes the answer. The base maps the host's extra fields; an override adds to it.</summary>
    protected virtual Task<TResponse> ToResponseAsync(TAccount account, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        return Task.FromResult(services.AnswerFor<TResponse>(account));
    }
}
