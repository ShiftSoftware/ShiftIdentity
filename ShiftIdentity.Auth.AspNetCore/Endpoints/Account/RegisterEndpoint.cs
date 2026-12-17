using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Mapping;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary><see cref="RegisterEndpoint{TAccount, TSession, TRequest, TResponse}"/> with the package's own request and answer.</summary>
public class RegisterEndpoint<TAccount, TSession> : RegisterEndpoint<TAccount, TSession, RegisterRequest, AccountResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>
/// Makes an account with a phone, an email or both, and a password, and signs it in when it may sign in already. The
/// account, its security state and its identifiers are saved in one transaction: all of them or none.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the package's checks, the request's extra fields mapped onto the
/// account, <see cref="FillAccountAsync"/>, the saves, <see cref="CanSignInAsync"/>, the session,
/// <see cref="OnRegisteredAsync"/>, <see cref="ToResponseAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
/// <typeparam name="TResponse">The account in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TRequest), Reverse = true, Rules = typeof(AuthConversions))]
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TResponse), Rules = typeof(AuthConversions))]
public class RegisterEndpoint<TAccount, TSession, TRequest, TResponse> : AuthEndpoint<TRequest, RegisterResponse<TResponse>>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : RegisterRequest
    where TResponse : AccountResponse, new()
{
    internal override IEnumerable<(Type Source, Type Destination)> RequiredMaps
    {
        get
        {
            if (typeof(TRequest) != typeof(RegisterRequest))
                yield return (typeof(TRequest), typeof(TAccount));

            if (typeof(TResponse) != typeof(AccountResponse))
                yield return (typeof(TAccount), typeof(TResponse));
        }
    }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<RegisterResponse<TResponse>>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var identifiers = ReadIdentifiers(request, services);

        CheckPassword(request.Password, identifiers, services);

        await services.CountRegistrationAsync(context);

        var account = services.Store.New();

        if (typeof(TRequest) != typeof(RegisterRequest))
            account = services.Mapper.Map(request, account);

        if (account is IPhoneAuthAccount phone)
            phone.Phone = identifiers.SingleOrDefault(x => x.Kind == AuthIdentifierKind.Phone)?.Value;

        if (account is IEmailAuthAccount email)
            email.Email = identifiers.SingleOrDefault(x => x.Kind == AuthIdentifierKind.Email)?.Value;

        var securityVersion = SetPassword(request.Password, account, identifiers, services);

        await FillAccountAsync(request, account, context);

        await SaveAsync(account, securityVersion, identifiers, services, context.CancellationToken);

        var tokens = await SignInAsync(request, account, services, context);

        await OnRegisteredAsync(request, account, context);

        return AuthEndpointResult<RegisterResponse<TResponse>>.Ok(new()
        {
            Account = await ToResponseAsync(account, context),
            Session = tokens is null ? null : SessionResponse.From(tokens),
        });
    }

    /// <summary>
    /// The host's own check, before anything else. Throw <see cref="AuthFailure.Exception"/> to refuse; a refusal here is not
    /// counted as an attempt.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// Sets the host's own columns that the request does not carry, after the request's fields were mapped and before the
    /// account is saved. The phone, the email and the password are the package's: leave them as they are, because the
    /// account signs in with the ones that were checked.
    /// </summary>
    protected virtual Task FillAccountAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for signing the new account in, after the account was saved. False: the account exists and the
    /// answer has no session.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>The host's own work after the account was saved, such as a welcome message.</summary>
    protected virtual Task OnRegisteredAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>Makes the account's answer. The base maps the host's extra fields; an override adds to it.</summary>
    protected virtual Task<TResponse> ToResponseAsync(TAccount account, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        return Task.FromResult(services.AnswerFor<TResponse>(account));
    }

    private static List<NewIdentifier> ReadIdentifiers(TRequest request, AccountServices<TAccount, TSession> services)
    {
        var identifiers = new List<NewIdentifier>();

        if (!string.IsNullOrWhiteSpace(request.Phone))
        {
            // An account without the column would lose the value without a word.
            if (!typeof(IPhoneAuthAccount).IsAssignableFrom(typeof(TAccount)))
                throw AuthAnswers.Refuse(AuthResultCode.IdentifierInvalid, nameof(request.Phone));

            var phone = services.Keys.Normalize(AuthIdentifierKind.Phone, request.Phone)
                ?? throw AuthAnswers.Refuse(AuthResultCode.IdentifierInvalid, nameof(request.Phone));

            identifiers.Add(new(AuthIdentifierKind.Phone, phone, nameof(request.Phone)));
        }

        if (!string.IsNullOrWhiteSpace(request.Email))
        {
            if (!typeof(IEmailAuthAccount).IsAssignableFrom(typeof(TAccount)))
                throw AuthAnswers.Refuse(AuthResultCode.IdentifierInvalid, nameof(request.Email));

            if (services.Keys.Normalize(AuthIdentifierKind.Email, request.Email) is null)
                throw AuthAnswers.Refuse(AuthResultCode.IdentifierInvalid, nameof(request.Email));

            identifiers.Add(new(AuthIdentifierKind.Email, request.Email.Trim(), nameof(request.Email)));
        }

        if (identifiers.Count == 0)
            throw AuthAnswers.Refuse(AuthResultCode.InvalidRequest);

        return identifiers;
    }

    // The rules only, which cost nothing, so a password that breaks one is not counted as an attempt.
    private static void CheckPassword(string password, List<NewIdentifier> identifiers, AccountServices<TAccount, TSession> services)
    {
        foreach (var identifier in identifiers)
        {
            if (services.Passwords.Policy.Validate(password, identifier.Value) is { } failure)
                throw AuthAnswers.Refuse(AuthResultCodes.Of(failure), nameof(RegisterRequest.Password));
        }
    }

    // The slow hash, before the transaction. Returns the security version the password raised.
    private static long SetPassword(
        string password,
        TAccount account,
        List<NewIdentifier> identifiers,
        AccountServices<TAccount, TSession> services)
    {
        var state = new AuthSecurityState();
        var withPassword = (IPasswordAuthAccount)account;

        var prepared = services.Passwords.Prepare(withPassword, state, identifiers[0].Value, password);

        if (prepared.Failure is { } failure)
            throw AuthAnswers.Refuse(AuthResultCodes.Of(failure), nameof(RegisterRequest.Password));

        services.Passwords.Set(prepared.Password!, withPassword, state);

        return state.SecurityVersion;
    }

    private static async Task SaveAsync(
        TAccount account,
        long securityVersion,
        List<NewIdentifier> identifiers,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            // Saved first: the rows below need the account's ID.
            await services.Store.AddAsync(account, cancellationToken);

            foreach (var identifier in identifiers)
            {
                var result = await services.Identifiers.SetAsync(account.ID, identifier.Kind, identifier.Value, verified: false, cancellationToken);

                if (AuthResultCodes.Of(result) is { } code)
                    throw AuthAnswers.Refuse(code, identifier.Field);
            }

            var state = await services.Security.LockAsync(account.ID, cancellationToken);

            state.SecurityVersion = securityVersion;

            try
            {
                await services.Security.SaveAsync(state, cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Off SQL Server nothing locks the identifier, so the second of two registrations at once fails here.
                throw AuthAnswers.Refuse(AuthResultCode.Conflict);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            // The transaction rolls back as it is disposed. The context still holds its rows as if they were saved.
            services.Db.ChangeTracker.Clear();

            throw;
        }
    }

    // Null when the account may not sign in yet. The account is complete by now, so a session that cannot be made is not
    // an error of the registration either: the person signs in.
    private async Task<AuthTokens?> SignInAsync(
        TRequest request,
        TAccount account,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        // Nothing has proven the phone or the email yet.
        if (services.Options.Password.VerifiedOnly)
            return null;

        if (!account.CanSignIn || !await CanSignInAsync(account, context))
            return null;

        try
        {
            var result = await services.Sessions.SignInAsync(account, request.DeviceID, context.CancellationToken);

            return result.Tokens;
        }
        catch (AuthSessionUnavailableException)
        {
            return null;
        }
    }

    private sealed record NewIdentifier(AuthIdentifierKind Kind, string Value, string Field);
}
