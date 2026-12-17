using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// What the account endpoints share: the level 2 services, all on the request's one context, and the few steps more than
/// one endpoint takes. Created once per request.
/// </summary>
internal sealed class AccountServices<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private const string RegistrationScope = "register-address";

    private readonly IServiceProvider provider;
    private readonly ShiftAuthRegistration registration;
    private readonly AuthThrottle throttle;
    private readonly AuthThrottleSecret throttleSecret;

    public AccountServices(
        IServiceProvider provider,
        ShiftAuthRegistration registration,
        ShiftAuthOptions<TAccount> options,
        IAuthAccountStore<TAccount> store,
        AuthSessions<TSession, TAccount> sessions,
        AuthIdentifiers identifiers,
        AuthIdentifierKeys keys,
        AuthAccountSecurity security,
        AuthPasswords passwords,
        AuthPasswordSignIn passwordSignIn,
        AuthProofBudget budget,
        AuthThrottle throttle,
        AuthThrottleSecret throttleSecret)
    {
        this.provider = provider;
        this.registration = registration;
        this.throttle = throttle;
        this.throttleSecret = throttleSecret;

        Db = (DbContext)provider.GetRequiredService(registration.DbContextType);
        Options = options;
        Store = store;
        Sessions = sessions;
        Identifiers = identifiers;
        Keys = keys;
        Security = security;
        Passwords = passwords;
        PasswordSignIn = passwordSignIn;
        Budget = budget;
    }

    public DbContext Db { get; }

    public ShiftAuthOptions<TAccount> Options { get; }

    public IAuthAccountStore<TAccount> Store { get; }

    public AuthSessions<TSession, TAccount> Sessions { get; }

    public AuthIdentifiers Identifiers { get; }

    public AuthIdentifierKeys Keys { get; }

    public AuthAccountSecurity Security { get; }

    public AuthPasswords Passwords { get; }

    public AuthPasswordSignIn PasswordSignIn { get; }

    public AuthProofBudget Budget { get; }

    // Asked for only when a host extended a type: without that there is nothing to map and the host may have no mapper.
    public IMapper Mapper => provider.GetRequiredService<IMapper>();

    /// <summary>The caller's address, as ASP.NET Core sees it.</summary>
    public static string? AddressOf(AuthEndpointContext context)
    {
        return context.HttpContext.Connection.RemoteIpAddress?.ToString();
    }

    /// <summary>Counts one registration against the caller's address. The count stays whatever happens next.</summary>
    public async Task CountRegistrationAsync(AuthEndpointContext context)
    {
        if (Options.Throttle.RegistrationsPerAddress is not { } limit || AddressOf(context) is not { } address)
            return;

        var key = AuthThrottleKeys.For(throttleSecret.Value, RegistrationScope, address);

        if (!await throttle.ConsumeAsync(key, limit, Options.Throttle.Window, context.CancellationToken))
            throw AuthAnswers.Refuse(AuthResultCode.TooManyAttempts);
    }

    /// <summary>The signed-in account of the request, its session still live and itself still allowed to sign in.</summary>
    public async Task<TAccount> SignedInAccountAsync(AuthEndpointContext context)
    {
        if (context.User.AccountID() is not { } accountID || context.User.SessionID() is not { } sessionID)
            throw AuthAnswers.Refuse(AuthResultCode.SessionUnknown);

        // The access token outlives a sign-out by its lifetime, so the session itself is asked.
        if (!await Sessions.IsLiveAsync(accountID, sessionID, context.CancellationToken))
            throw AuthAnswers.Refuse(AuthResultCode.SessionEnded);

        var account = await Store.FindAsync(accountID, context.CancellationToken)
            ?? throw AuthAnswers.Refuse(AuthResultCode.SessionUnknown);

        if (!account.CanSignIn)
            throw AuthAnswers.Refuse(AuthResultCode.SignInNotAllowed);

        return account;
    }

    /// <summary>The answer for the account: the host's extra fields from its map, then the package's own from the interfaces.</summary>
    public TResponse AnswerFor<TResponse>(TAccount account)
        where TResponse : AccountResponse, new()
    {
        var response = typeof(TResponse) == typeof(AccountResponse)
            ? new TResponse()
            : Mapper.Map<TAccount, TResponse>(account);

        response.ID = Encode(account.ID);
        response.Phone = (account as IPhoneAuthAccount)?.Phone;
        response.Email = (account as IEmailAuthAccount)?.Email;

        return response;
    }

    // As the host encodes the account's ID everywhere else: by the view DTO of its repository.
    private string Encode(long id)
    {
        if (registration.AccountStore.ViewType is { } view && provider.GetService<IHashIdService>() is { } hashIds)
            return hashIds.Encode(id, view);

        return id.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>The key the throttle's values are hashed with.</summary>
internal sealed record AuthThrottleSecret(byte[] Value);
