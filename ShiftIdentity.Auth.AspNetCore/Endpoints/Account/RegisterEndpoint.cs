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
/// Makes an account with a phone, an email or both, and signs it in when it may sign in already. It takes a password while
/// the host signs in with passwords, and a code that proves the phone or the email: optional with a password, required
/// without one. The account, its security state and its identifiers are saved in one transaction: all of them or none.
/// </summary>
/// <remarks>
/// The steps, in order: <see cref="CheckAsync"/>, the package's checks, the code, the request's extra fields mapped onto the
/// account, <see cref="FillAccountAsync"/>, the saves, <see cref="CanSignInAsync"/>, the session,
/// <see cref="OnRegisteredAsync"/>, <see cref="ToResponseAsync"/>.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
/// <typeparam name="TResponse">The account in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TRequest), Reverse = true, Rules = typeof(AuthConversions))]
[ShiftMapperDeclaresMap(nameof(TAccount), nameof(TResponse), Rules = typeof(AuthConversions))]
public class RegisterEndpoint<TAccount, TSession, TRequest, TResponse> : AuthEndpoint<TRequest, RegisteredAnswer<TResponse>>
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
    public override async Task<AuthEndpointResult<RegisteredAnswer<TResponse>>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();

        await CheckAsync(request, context);

        var identifiers = ReadIdentifiers(request, services);

        CheckProofs(request, identifiers, services);

        await services.CountRegistrationAsync(context);

        var proven = await CheckCodeAsync(request.Code, identifiers, services, context.CancellationToken);

        var account = services.Store.New();

        if (typeof(TRequest) != typeof(RegisterRequest))
            account = services.Mapper.Map(request, account);

        if (account is IPhoneAuthAccount phone)
            phone.Phone = identifiers.SingleOrDefault(x => x.Kind == AuthIdentifierKind.Phone)?.Value;

        if (account is IEmailAuthAccount email)
            email.Email = identifiers.SingleOrDefault(x => x.Kind == AuthIdentifierKind.Email)?.Value;

        var securityVersion = services.Options.Password.Enabled
            ? SetPassword(request.Password!, account, services)
            : 0;

        await FillAccountAsync(request, account, context);

        await services.AddAccountAsync(
            account,
            securityVersion,
            [.. identifiers.Select(x => new NewIdentifier(x, Verified: x == proven))],
            add: null,
            context.CancellationToken);

        var tokens = await SignInAsync(request, account, proven is not null, services, context);

        await OnRegisteredAsync(request, account, context);

        return AuthEndpointResult<RegisteredAnswer<TResponse>>.Ok(new()
        {
            Account = await ToResponseAsync(account, context),
            Session = tokens is null ? null : await services.TokensOfAsync(account, tokens, context.CancellationToken),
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

    private static List<AuthDestination> ReadIdentifiers(TRequest request, AccountServices<TAccount, TSession> services)
    {
        var identifiers = new List<AuthDestination>();

        if (!string.IsNullOrWhiteSpace(request.Phone))
            identifiers.Add(services.ReadPhone(request.Phone, nameof(request.Phone)));

        if (!string.IsNullOrWhiteSpace(request.Email))
            identifiers.Add(services.ReadEmail(request.Email, nameof(request.Email)));

        if (identifiers.Count == 0)
            throw services.Answers.Refuse(AuthResultCode.InvalidRequest);

        return identifiers;
    }

    // The checks that cost nothing, so a request that fails one is not counted as an attempt.
    private static void CheckProofs(TRequest request, List<AuthDestination> identifiers, AccountServices<TAccount, TSession> services)
    {
        var takesPassword = services.Options.Password.Enabled;
        var hasCode = !string.IsNullOrWhiteSpace(request.Code);

        // One the host does not take is refused and not dropped: the person would believe the account has it.
        if (takesPassword != !string.IsNullOrEmpty(request.Password))
            throw services.Answers.Refuse(AuthResultCode.InvalidRequest, nameof(request.Password));

        if (takesPassword)
            services.RequireGoodPassword(request.Password!, [.. identifiers.Select(x => x.Value)], nameof(request.Password));

        // Without a password the code is the only proof there is.
        if (!takesPassword && !hasCode)
            throw services.Answers.Refuse(AuthResultCode.InvalidRequest, nameof(request.Code));

        if (hasCode && !identifiers.Any(x => services.Sends(x.Kind)))
            throw services.Answers.Refuse(AuthResultCode.InvalidRequest, nameof(request.Code));
    }

    // The phone or the email the code proves, or null without one. A wrong code stays counted, and there is no account then.
    private static async Task<AuthDestination?> CheckCodeAsync(
        string? code,
        List<AuthDestination> identifiers,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var refusal = AuthResultCode.CodeNotSent;

        // The phone first, then the email: the next is asked only when none was sent to the one before.
        foreach (var identifier in identifiers.Where(x => services.Sends(x.Kind)))
        {
            var result = await services.Codes!.CheckAsync(identifier, AuthCodePurposes.Register, code, cancellationToken);

            if (result is null)
                return identifier;

            refusal = result.Value;

            if (refusal != AuthResultCode.CodeNotSent)
                break;
        }

        throw services.Answers.Refuse(refusal, nameof(RegisterRequest.Code));
    }

    // The slow hash, before the transaction. Returns the security version the password raised.
    private static long SetPassword(string password, TAccount account, AccountServices<TAccount, TSession> services)
    {
        var state = new AuthSecurityState();
        var prepared = services.PreparePassword(account, state, password);

        if (prepared.Failure is { } failure)
            throw services.Answers.Refuse(AuthResultCodes.Of(failure), nameof(RegisterRequest.Password));

        services.Passwords.Set(prepared.Password!, (IPasswordAuthAccount)account, state);

        return state.SecurityVersion;
    }

    // Null when the account may not sign in yet. The account is complete by now, so a session that cannot be made is not
    // an error of the registration either: the person signs in.
    private async Task<AuthTokens?> SignInAsync(
        TRequest request,
        TAccount account,
        bool proven,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        if (!proven && services.Options.Password.VerifiedOnly)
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
}
