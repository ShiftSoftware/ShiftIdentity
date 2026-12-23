using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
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
internal sealed partial class AccountServices<TAccount, TSession>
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
        AuthThrottleSecret throttleSecret,
        AuthAnswers answers)
    {
        this.provider = provider;
        this.registration = registration;
        this.throttle = throttle;
        this.throttleSecret = throttleSecret;
        Answers = answers;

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

    /// <summary>The package's refusals, said in the request's language.</summary>
    public AuthAnswers Answers { get; }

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

    /// <summary>The authenticator's services; null while the host has it off.</summary>
    public MfaServices? Mfa => provider.GetService<MfaServices>();

    /// <summary>The phone and email codes; null while the host sends none.</summary>
    public CodeServices? Codes => provider.GetService<CodeServices>();

    /// <summary>The sign-in providers; null while the host has none on.</summary>
    public ProviderServices? Providers => provider.GetService<ProviderServices>();

    /// <summary>The values that carry a sign-in to its new password.</summary>
    public AuthPendingSteps NewPasswordSteps => provider.GetRequiredService<NewPasswordServices>().Steps;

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
            throw Answers.Refuse(AuthResultCode.TooManyAttempts);
    }

    /// <summary>The signed-in account of the request, its session still live and itself still allowed to sign in.</summary>
    public async Task<TAccount> SignedInAccountAsync(AuthEndpointContext context)
    {
        if (context.User.AccountID() is not { } accountID || context.User.SessionID() is not { } sessionID)
            throw Answers.Refuse(AuthResultCode.SessionUnknown);

        // The access token outlives a sign-out by its lifetime, so the session itself is asked.
        if (!await Sessions.IsLiveAsync(accountID, sessionID, context.CancellationToken))
            throw Answers.Refuse(AuthResultCode.SessionEnded);

        var account = await Store.FindAsync(accountID, context.CancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.SessionUnknown);

        if (!account.CanSignIn)
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        return account;
    }

    /// <summary>
    /// Locks the account's security state inside the open transaction and reads the account again, as both are now. Null
    /// when the account was removed since it was found.
    /// </summary>
    public async Task<AuthSecurityState?> LockAsync(TAccount account, CancellationToken cancellationToken)
    {
        var state = await Security.LockAsync(account.ID, cancellationToken);

        await Db.Entry(account).ReloadAsync(cancellationToken);

        return Db.Entry(account).State == EntityState.Detached ? null : state;
    }

    /// <summary>Saves the locked state with the rest of the change, and commits.</summary>
    public Task CommitAsync(IDbContextTransaction transaction, AuthSecurityState state, CancellationToken cancellationToken)
    {
        return CommitAsync(transaction, null, state, cancellationToken);
    }

    /// <summary>
    /// Saves the locked state with the rest of the change, and commits. A changed <paramref name="account"/> is saved through
    /// the account store, so the host's own repository sees it.
    /// </summary>
    public async Task CommitAsync(
        IDbContextTransaction transaction,
        TAccount? account,
        AuthSecurityState state,
        CancellationToken cancellationToken)
    {
        try
        {
            await SaveAsync(account, state, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            Db.ChangeTracker.Clear();

            throw Answers.Refuse(AuthResultCode.Conflict);
        }
    }

    /// <summary>
    /// Takes a code of the account's authenticator on its locked state: null when it was right, and the refusal otherwise.
    /// A wrong one is counted, and the caller saves the state either way.
    /// </summary>
    /// <param name="state">The account's state, locked, with an authenticator.</param>
    /// <param name="code">The code.</param>
    /// <param name="clearBudget">Whether a right code clears the count; false while the sign-in is not complete.</param>
    public AuthResultCode? AcceptCode(AuthSecurityState state, string code, bool clearBudget = true)
    {
        if (Budget.IsExhausted(state))
            return AuthResultCode.TooManyAttempts;

        if (!Mfa!.Authenticator.Accept(state, code, Mfa.Policy))
        {
            Budget.Fail(state);

            return AuthResultCode.CodeWrong;
        }

        if (clearBudget)
            Budget.Clear(state);

        return null;
    }

    /// <summary>
    /// Runs a change of the account's security for one of its sessions, and saves it. One that raises the security version
    /// signs out every other session. A refusal is thrown after what it counted was saved.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="sessionID">The session asking, which stays signed in.</param>
    /// <param name="change">Changes the locked state and answers null, or the refusal. It may run more than once.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>The account is read again under the lock, so the change may be on it too.</remarks>
    public async Task ChangeSecurityAsync(
        TAccount account,
        long sessionID,
        Func<AuthSecurityState, AuthResultCode?> change,
        CancellationToken cancellationToken)
    {
        AuthResultCode? refusal = null;

        var live = await Sessions.ChangeSecurityAsync(
            account.ID,
            sessionID,
            async token =>
            {
                var state = await LockAsync(account, token)
                    ?? throw Answers.Refuse(AuthResultCode.SessionUnknown);

                refusal = change(state);

                await SaveAsync(account, state, token);
            },
            cancellationToken);

        if (!live)
            throw Answers.Refuse(AuthResultCode.SessionEnded);

        if (refusal is not { } code)
            return;

        // The requests that end here name the same thing the same way.
        throw code switch
        {
            AuthResultCode.CodeWrong => Answers.Refuse(code, nameof(MfaActivateRequest.Code)),
            AuthResultCode.PasswordWrong => Answers.Refuse(code, nameof(ChangePasswordRequest.CurrentPassword)),
            AuthResultCode.PasswordSameAsCurrent => Answers.Refuse(code, nameof(ChangePasswordRequest.NewPassword)),
            _ => Answers.Refuse(code),
        };
    }

    private async Task SaveAsync(TAccount? account, AuthSecurityState state, CancellationToken cancellationToken)
    {
        if (account is not null && Db.Entry(account).State == EntityState.Modified)
            await Security.SaveAsync(state, token => Store.UpdateAsync(account, token), cancellationToken);
        else
            await Security.SaveAsync(state, cancellationToken);
    }

    /// <summary>
    /// A session for an account whose proofs were right. <paramref name="securityVersion"/> is the account's version they
    /// were right for.
    /// </summary>
    public async Task<(TSession Session, SessionResponse Tokens)> StartSessionAsync(
        TAccount account,
        string? deviceID,
        long securityVersion,
        CancellationToken cancellationToken)
    {
        var result = await Sessions.SignInAsync(account, deviceID, cancellationToken);

        if (AuthResultCodes.Of(result.Status) is { } refusal)
            throw Answers.Refuse(refusal);

        var session = result.Session!;

        // The session takes the account's version as it is now. One raised since the proofs were checked means the password
        // or the authenticator changed meanwhile, and the old ones must not sign in.
        if (session.SecurityVersion != securityVersion)
        {
            await Sessions.RevokeAsync(account.ID, session.ID, SessionRevokeReason.SecurityVersionChanged, cancellationToken);

            throw Answers.Refuse(AuthResultCode.Conflict);
        }

        return (session, SessionResponse.From(result.Tokens!));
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

    /// <summary>
    /// An ID in an answer, as the host encodes the account's everywhere else: by the view DTO of its repository. A session's
    /// is encoded the same way.
    /// </summary>
    public string Encode(long id)
    {
        if (registration.AccountStore.ViewType is { } view && provider.GetService<IHashIdService>() is { } hashIds)
            return hashIds.Encode(id, view);

        return id.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The ID that <see cref="Encode"/> made a text of, or null when it made no such text.</summary>
    public long? Decode(string text)
    {
        if (registration.AccountStore.ViewType is { } view && provider.GetService<IHashIdService>() is { } hashIds)
        {
            try
            {
                // A text that is not one of the host's hash IDs decodes to 0, which no row has.
                return hashIds.Decode(text, view) is > 0 and var decoded ? decoded : null;
            }
            catch (Exception exception) when (exception is FormatException or OverflowException)
            {
                return null;
            }
        }

        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }
}

/// <summary>The steps of a sign-in that ends with a new password. Registered only while passwords are on.</summary>
internal sealed record NewPasswordServices(AuthPendingSteps Steps);

/// <summary>The key the throttle's values are hashed with.</summary>
internal sealed record AuthThrottleSecret(byte[] Value);
