using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>
/// What the account endpoints share: the level 2 services, all on the request's one context, and the few steps more than
/// one endpoint takes. Created once per request.
/// </summary>
internal sealed partial class AccountServices<TAccount, TSession> : AuthEndpointHost<TAccount, TSession>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
{
    private const string RegistrationScope = "register-address";
    private const string ProviderClaim = "idp";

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
        AuthOperations operations,
        AuthAnswers answers)
    {
        this.provider = provider;
        this.registration = registration;
        this.throttle = throttle;
        this.throttleSecret = throttleSecret;
        Answers = answers;
        Operations = operations;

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

    /// <summary>The handles that carry a caller from one request to the next.</summary>
    public AuthOperations Operations { get; }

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

    /// <summary>The steps of a password change; the host may have its own.</summary>
    public AuthPasswordChangeFlow PasswordChange => provider.GetRequiredService<AuthPasswordChangeFlow>();

    /// <summary>The authenticator's services; null while the host has it off.</summary>
    public MfaServices? Mfa => provider.GetService<MfaServices>();

    /// <summary>The phone and email codes; null while the host sends none.</summary>
    public CodeServices? Codes => provider.GetService<CodeServices>();

    /// <summary>The sign-in providers; null while the host has none on.</summary>
    public ProviderServices? Providers => provider.GetService<ProviderServices>();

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

    /// <inheritdoc/>
    public override async Task<AuthCaller<TAccount>> SignedInAsync(AuthEndpointContext context)
    {
        var account = await SignedInAccountAsync(context);

        return new(new(account.ID, context.User.SessionID())) { Account = account };
    }

    /// <inheritdoc/>
    public override async Task<IReadOnlyList<TSession>> DevicesAsync(AuthCaller<TAccount> caller, CancellationToken cancellationToken)
    {
        return await Sessions.ListAsync(caller.Device.AccountID, cancellationToken);
    }

    /// <inheritdoc/>
    public override AuthSessionHooks<TSession, TAccount> HooksFor(string refreshToken, Action<TAccount>? found = null)
    {
        return SessionHooks(ProviderOf(refreshToken), found);
    }

    /// <inheritdoc/>
    public override async Task<SignInAnswer> SessionAnswerAsync(TAccount? account, AuthTokens? tokens, CancellationToken cancellationToken)
    {
        return new() { Session = await TokensOfAsync(account!, tokens!, cancellationToken) };
    }

    /// <inheritdoc/>
    public override SignInAnswer HeldAnswer() => new() { Challenge = OwedPasswordStep() };

    /// <inheritdoc/>
    public override AuthChallengeStep? OwedStep(AuthCaller<TAccount> caller) => OwesPassword(caller.Account) ? OwedPasswordStep() : null;

    /// <inheritdoc/>
    public override async Task<MfaStatusAnswer> MfaStatusAsync(AuthCaller<TAccount> caller, CancellationToken cancellationToken)
    {
        var state = await Security.ReadAsync(caller.Device.AccountID, cancellationToken);

        return new() { Enrolled = state.HasAuthenticator };
    }

    /// <inheritdoc/>
    public override async Task<MfaChangeAnswer> TurnOffMfaAsync(AuthCaller<TAccount> caller, string code, CancellationToken cancellationToken)
    {
        var flow = provider.GetRequiredService<AuthAuthenticatorFlow>();

        var (_, answer) = await ChangeSecurityAsync(
            caller.Account,
            caller.Device.SessionID!.Value,
            state => AuthResultCodes.Of(flow.TurnOff(state, code, Mfa!.Policy)),
            cancellationToken);

        return new() { Continuation = answer };
    }

    /// <inheritdoc/>
    public override Exception Refuse(AuthResultCode code) => Answers.Refuse(code);

    /// <inheritdoc/>
    public override async Task<Exception> RefuseEndedAsync(long accountID, SessionRevokeReason? reason, CancellationToken cancellationToken)
    {
        return Answers.Refuse(await EndedAsync(accountID, reason, cancellationToken));
    }

    /// <summary>The signed-in account of the request, its session still live and itself still allowed to sign in.</summary>
    public async Task<TAccount> SignedInAccountAsync(AuthEndpointContext context)
    {
        if (context.User.AccountID() is not { } accountID || context.User.SessionID() is not { } sessionID)
            throw Answers.Refuse(AuthResultCode.SessionUnknown);

        var account = await Store.FindAsync(accountID, context.CancellationToken);

        if (account is not { CanSignIn: true })
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        // The access token outlives a sign-out by its lifetime, so the session itself is asked.
        var session = await Sessions.ReadStateAsync(accountID, sessionID, context.CancellationToken);

        if (!session.Live)
            throw Answers.Refuse(await EndedAsync(accountID, session.Reason, context.CancellationToken));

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
        var flow = provider.GetRequiredService<AuthAuthenticatorFlow>();

        return AuthResultCodes.Of(flow.AcceptCode(state, code, Mfa!.Policy, completes: clearBudget));
    }

    /// <summary>Makes the new authenticator of an operation the account's, with its first code, and answers null or the refusal.</summary>
    /// <param name="state">The account's state, locked.</param>
    /// <param name="code">The code.</param>
    /// <param name="operation">The operation, with the new secret.</param>
    public AuthResultCode? ActivateAuthenticator(AuthSecurityState state, string code, AuthOperation operation)
    {
        var flow = provider.GetRequiredService<AuthAuthenticatorFlow>();

        return AuthResultCodes.Of(flow.Activate(state, operation.NewSecret, MfaServices.PurposeOf(operation), code, Mfa!.Policy));
    }

    /// <summary>
    /// Runs a change of the account's security for one of its sessions, and saves it. It raises the security version, which
    /// signs out every device, and the one asking gets a new session. A refusal is thrown after what it counted was saved.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="sessionID">The session asking.</param>
    /// <param name="change">Changes the locked state and answers null, or the refusal. It may run more than once.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>The account is read again under the lock, so the change may be on it too.</remarks>
    public async Task<(TSession Session, SignInAnswer Answer)> ChangeSecurityAsync(
        TAccount account,
        long sessionID,
        Func<AuthSecurityState, AuthResultCode?> change,
        CancellationToken cancellationToken)
    {
        AuthResultCode? refusal = null;

        var result = await Sessions.ChangeSecurityAsync(
            account.ID,
            sessionID,
            async token =>
            {
                var state = await LockAsync(account, token)
                    ?? throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

                refusal = change(state);

                await SaveAsync(account, state, token);
            },
            SessionHooks(provider: null),
            cancellationToken);

        if (!result.Live)
            throw Answers.Refuse(await EndedAsync(account.ID, result.Reason, cancellationToken));

        if (refusal is { } code)
            throw RefuseProof(code);

        // A change that raised no version leaves the session as it is, and has no new tokens to answer.
        var tokens = result.Tokens ?? throw new InvalidOperationException("The change did not raise the security version.");

        return (result.Session!, new() { Session = await TokensOfAsync(account, tokens, cancellationToken) });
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
    /// were right for, and <paramref name="provider"/> the provider that proved the person, if one did.
    /// </summary>
    public async Task<(TSession Session, SignInAnswer Answer)> StartSessionAsync(
        TAccount account,
        string? deviceID,
        long securityVersion,
        AuthProvider? provider,
        CancellationToken cancellationToken)
    {
        var result = await Sessions.SignInAsync(account, deviceID, SessionHooks(provider), cancellationToken);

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

        return (session, new() { Session = await TokensOfAsync(account, result.Tokens!, cancellationToken) });
    }

    /// <summary>A session's tokens as they are answered, with the account a screen shows.</summary>
    public async Task<SessionTokens> TokensOfAsync(TAccount account, AuthTokens tokens, CancellationToken cancellationToken)
    {
        var now = Operations.Now;

        return new()
        {
            Token = tokens.AccessToken,
            TokenLifeTimeInSeconds = SecondsUntil(tokens.AccessTokenExpiresAt),
            RefreshToken = tokens.RefreshToken,
            RefreshTokenLifeTimeInSeconds = tokens.RefreshTokenExpiresAt is { } end ? SecondsUntil(end) : null,
            UserData = await UserOfAsync(account, cancellationToken),
        };

        long SecondsUntil(DateTimeOffset at) => (long)Math.Round((at - now).TotalSeconds);
    }

    private async Task<SessionUser> UserOfAsync(TAccount account, CancellationToken cancellationToken)
    {
        var identifiers = await Identifiers.ListAsync(account.ID, cancellationToken);

        var email = (account as IEmailAuthAccount)?.Email;
        var phone = (account as IPhoneAuthAccount)?.Phone;

        var user = new SessionUser
        {
            ID = Encode(account.ID),
            Username = identifiers.FirstOrDefault(x => x.Kind == AuthIdentifierKind.Username)?.Key ?? email ?? phone ?? "",
        };

        if (!string.IsNullOrEmpty(email))
            user.Emails = [new(email, IsVerified(AuthIdentifierKind.Email, email))];

        if (!string.IsNullOrEmpty(phone))
            user.Phones = [new(phone, IsVerified(AuthIdentifierKind.Phone, phone))];

        return Options.UserData?.Invoke(account, user) ?? user;

        bool IsVerified(AuthIdentifierKind kind, string value)
        {
            var key = Keys.Normalize(kind, value);

            return identifiers.Any(x => x.Kind == kind && x.Key == key && x.Verified);
        }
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
    /// The account's ID in an answer, as the host encodes it everywhere else: by the view DTO of its repository.
    /// </summary>
    private string Encode(long id)
    {
        if (registration.AccountStore.ViewType is { } view && provider.GetService<IHashIdService>() is { } hashIds)
            return hashIds.Encode(id, view);

        return id.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>The key the throttle's values are hashed with.</summary>
internal sealed record AuthThrottleSecret(byte[] Value);
