using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Mapping;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// Holds the place of <c>PUT me</c> until the host says which fields an account may change. Replace it with a class over
/// <see cref="UpdateMeEndpoint{TAccount, TSession, TRequest, TResponse}"/>, or, when the host has a repository for the
/// account, over <see cref="UpdateMeEndpoint{TAccount, TSession, TRequest, TView, TResponse}"/>. Not mapped before that.
/// </summary>
public class UpdateMeEndpoint<TAccount, TSession> : UpdateMeEndpoint<TAccount, TSession, UpdateAccountRequest, AccountResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Changes the signed-in account: the fields of <typeparamref name="TRequest"/>, and no others, go onto it and it is saved.
/// For a host without a repository of its own for the account.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the account, the fields, <see cref="FillAccountAsync"/>, the save,
/// <see cref="OnUpdatedAsync"/>, <see cref="ToResponseAsync"/>. The phone, the email and the password never change here.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The host's request: the fields an account may change on itself.</typeparam>
/// <typeparam name="TResponse">The account in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TRequest), Reverse = true, Rules = typeof(AuthConversions))]
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TResponse), Rules = typeof(AuthConversions))]
public class UpdateMeEndpoint<TAccount, TSession, TRequest, TResponse> : AuthEndpoint<TRequest, AccountAnswer<TResponse>>, IUpdatesAccount
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : UpdateAccountRequest
    where TResponse : AccountResponse, new()
{
    Type? IUpdatesAccount.ViewType => ViewType;

    private protected virtual Type? ViewType => null;

    internal override IEnumerable<(Type Source, Type Destination)> RequiredMaps
    {
        get
        {
            yield return (typeof(TRequest), ViewType ?? typeof(TAccount));

            if (typeof(TResponse) != typeof(AccountResponse))
                yield return (typeof(TAccount), typeof(TResponse));
        }
    }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<AccountAnswer<TResponse>>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var account = await services.SignedInAccountAsync(context);
        var owned = OwnedMembers.Of(account);

        await ApplyAsync(request, account, services.Store, services.Mapper);

        // Whatever a map or the host's upsert did: changing these needs the checks their own endpoints make.
        owned.PutBack(account);

        await FillAccountAsync(request, account, context);

        await services.Store.UpdateAsync(account, context.CancellationToken);

        await OnUpdatedAsync(request, account, context);

        return AuthEndpointResult<AccountAnswer<TResponse>>.Ok(new() { Account = await ToResponseAsync(account, context) });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>Sets the host's own columns that follow from the change, after the request's fields and before the save.</summary>
    protected virtual Task FillAccountAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after the account was saved.</summary>
    protected virtual Task OnUpdatedAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>Makes the answer. The base maps the host's extra fields; an override adds to it.</summary>
    protected virtual Task<TResponse> ToResponseAsync(TAccount account, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        return Task.FromResult(services.AnswerFor<TResponse>(account));
    }

    /// <summary>Puts the request's fields onto the account. The caller saves.</summary>
    private protected virtual Task ApplyAsync(TRequest request, TAccount account, IAuthAccountStore<TAccount> store, IMapper mapper)
    {
        mapper.Map(request, account);

        return Task.CompletedTask;
    }

    private sealed record OwnedMembers(string? Phone, string? Email, byte[]? Hash, byte[]? Salt, bool RequireChangePassword)
    {
        public static OwnedMembers Of(TAccount account)
        {
            var password = account as IPasswordAuthAccount;

            return new(
                (account as IPhoneAuthAccount)?.Phone,
                (account as IEmailAuthAccount)?.Email,
                password?.PasswordHash,
                password?.Salt,
                password?.RequireChangePassword ?? false);
        }

        public void PutBack(TAccount account)
        {
            if (account is IPhoneAuthAccount phone)
                phone.Phone = Phone;

            if (account is IEmailAuthAccount email)
                email.Email = Email;

            if (account is IPasswordAuthAccount password)
            {
                password.PasswordHash = Hash!;
                password.Salt = Salt!;
                password.RequireChangePassword = RequireChangePassword;
            }
        }
    }
}

/// <summary>
/// Changes the signed-in account through the host's own repository for it: the account is read into the repository's view
/// DTO, the fields of <typeparamref name="TRequest"/>, and no others, go onto that, and the repository's <c>UpsertAsync</c>
/// writes it back, so the host's own code in it runs.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The host's request: the fields an account may change on itself.</typeparam>
/// <typeparam name="TView">The view DTO of the host's repository.</typeparam>
/// <typeparam name="TResponse">The account in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TView), nameof(TRequest), Reverse = true, Rules = typeof(AuthConversions))]
public class UpdateMeEndpoint<TAccount, TSession, TRequest, TView, TResponse> : UpdateMeEndpoint<TAccount, TSession, TRequest, TResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : UpdateAccountRequest
    where TView : class
    where TResponse : AccountResponse, new()
{
    private protected override Type? ViewType => typeof(TView);

    private protected override async Task ApplyAsync(TRequest request, TAccount account, IAuthAccountStore<TAccount> store, IMapper mapper)
    {
        // Checked when the endpoints were mapped.
        var repository = (IAccountUpsert<TAccount, TView>)store;

        var view = await repository.ViewAsync(account);

        mapper.Map(request, view);

        await repository.UpsertAsync(account, view);
    }
}

/// <summary>What the mapping reads off an endpoint that changes the account.</summary>
internal interface IUpdatesAccount
{
    /// <summary>The view DTO it writes through, or null when it writes the account itself.</summary>
    Type? ViewType { get; }
}
