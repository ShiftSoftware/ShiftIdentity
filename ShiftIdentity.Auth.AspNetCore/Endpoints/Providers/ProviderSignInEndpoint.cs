using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;

/// <summary>
/// Signs in with an ID token an app got from the provider itself. The account is the one this person signed in to with the
/// provider before; else the one that has the email the provider verified, linked to the person now; else a new one, unless
/// the host turned that off.
/// </summary>
/// <remarks>
/// <para>
/// The steps, in order: <see cref="CheckAsync"/>, the token, the account (a new one: <see cref="FillAccountAsync"/> and
/// <see cref="OnRegisteredAsync"/>), <see cref="CanSignInAsync"/>, the session, <see cref="OnSignedInAsync"/>.
/// </para>
/// <para>
/// The token must carry the request's nonce, which ties it to one sign-in of the app. A host that also wants each token to
/// work once hands the nonce out itself and checks it in <see cref="CheckAsync"/>.
/// </para>
/// </remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TRequest">The request: the package's, or the host's with its own fields.</typeparam>
public abstract class ProviderSignInEndpoint<TAccount, TSession, TRequest> : AuthEndpoint<TRequest, SignInResponse>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TRequest : ProviderSignInRequest
{
    private protected ProviderSignInEndpoint()
    {
    }

    private protected abstract AuthProvider Provider { get; }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(TRequest request, AuthEndpointContext context)
    {
        var services = context.Services.GetRequiredService<AccountServices<TAccount, TSession>>();
        var requireMfa = services.Options.Providers.RequireMfa;

        await CheckAsync(request, context);

        var identity = await services.Providers!.ReadAsync(Provider, request, context.CancellationToken);
        var email = EmailOf(identity, services);

        var (account, state) = await FindAsync(identity, email, services, context.CancellationToken)
            ?? await RegisterAsync(request, identity, email, services, context);

        if (!await CanSignInAsync(account, context))
            throw context.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (services.NextStep(account, state, request.DeviceID, requireMfa) is { } step)
            return AuthEndpointResult<SignInResponse>.Ok(step);

        var (session, tokens) = await services.StartSessionAsync(account, request.DeviceID, state.SecurityVersion, context.CancellationToken);

        await OnSignedInAsync(request, account, session, context);

        return AuthEndpointResult<SignInResponse>.Ok(new()
        {
            Step = SignInStep.SignedIn,
            Session = tokens,
        });
    }

    /// <summary>
    /// The host's own check, before the token is read: that it gave this nonce to the app, for a host that hands them out.
    /// Throw <see cref="AuthFailure.Exception"/> to refuse.
    /// </summary>
    protected virtual Task CheckAsync(TRequest request, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// Sets the host's own columns of a new account, before it is saved. Its email is set already when the provider verified
    /// one: leave it as it is.
    /// </summary>
    protected virtual Task FillAccountAsync(TRequest request, ProviderIdentity identity, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>The host's own work after a new account was saved, such as a welcome message.</summary>
    protected virtual Task OnRegisteredAsync(TRequest request, TAccount account, AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>
    /// The host's own rule for the account, before a session is made or the next step is asked for. False refuses with
    /// <see cref="AuthResultCode.SignInNotAllowed"/>; a new account exists by then.
    /// </summary>
    protected virtual Task<bool> CanSignInAsync(TAccount account, AuthEndpointContext context) => Task.FromResult(true);

    /// <summary>
    /// The host's own work after the session was saved. A sign-in with another step ends in that step's endpoint, which has
    /// this one too.
    /// </summary>
    protected virtual Task OnSignedInAsync(TRequest request, TAccount account, TSession session, AuthEndpointContext context) => Task.CompletedTask;

    // Only an email the provider vouches for reaches an account: anyone can put another person's address into a profile.
    private static AuthDestination? EmailOf(ProviderIdentity identity, AccountServices<TAccount, TSession> services)
    {
        if (!identity.EmailVerified || !typeof(IEmailAuthAccount).IsAssignableFrom(typeof(TAccount)))
            return null;

        return services.Keys.Normalize(AuthIdentifierKind.Email, identity.Email) is null
            ? null
            : new(AuthIdentifierKind.Email, identity.Email!, nameof(ProviderSignInRequest.IdToken));
    }

    // The account this person signed in to before, or the one with the email, linked now. Null when there is neither.
    private async Task<(TAccount Account, AuthSecurityState State)?> FindAsync(
        ProviderIdentity identity,
        AuthDestination? email,
        AccountServices<TAccount, TSession> services,
        CancellationToken cancellationToken)
    {
        var known = await services.Db.Set<AuthProviderLink>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Provider == Provider && x.TenantID == identity.Directory && x.ObjectID == identity.Subject,
                cancellationToken);

        TAccount? account;

        if (known is not null)
        {
            // The host's own filters hide it, a deleted one for example. It is not free for a new account either.
            account = await services.Store.FindAsync(known.AccountID, cancellationToken)
                ?? throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);
        }
        else
        {
            account = email is null
                ? null
                : await services.FindHolderAsync(email, cancellationToken);
        }

        if (account is null)
            return null;

        await using var transaction = await services.Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await services.LockAsync(account, cancellationToken)
            ?? throw services.Answers.Refuse(AuthResultCode.Conflict);

        if (!account.CanSignIn)
            throw services.Answers.Refuse(AuthResultCode.SignInNotAllowed);

        var link = await AuthProviderLinks.ReadForUpdateAsync(
            services.Db,
            Provider,
            identity.Directory,
            identity.Subject,
            cancellationToken);

        if (link is not null && link.HoldsFor(account.ID))
        {
            link.LastUsedAt = DateTimeOffset.UtcNow;
        }
        else if (link is null && known is null && await services.ProveAsync(account, state, email!, cancellationToken))
        {
            services.Db.Add(NewLink(account, identity));
        }
        else
        {
            // Linked, unlinked or changed since it was read.
            throw services.Answers.Refuse(AuthResultCode.Conflict);
        }

        if (services.IsComplete(account, state, services.Options.Providers.RequireMfa))
            services.Budget.Clear(state);

        await services.CommitAsync(transaction, account, state, cancellationToken);

        return (account, state);
    }

    private async Task<(TAccount Account, AuthSecurityState State)> RegisterAsync(
        TRequest request,
        ProviderIdentity identity,
        AuthDestination? email,
        AccountServices<TAccount, TSession> services,
        AuthEndpointContext context)
    {
        if (!services.Options.Providers.CreateAccounts)
            throw context.Answers.Refuse(AuthResultCode.NotFound);

        await services.CountRegistrationAsync(context);

        var account = services.Store.New();

        if (email is not null)
            ((IEmailAuthAccount)account).Email = email.Value;

        await FillAccountAsync(request, identity, account, context);

        var state = await services.AddAccountAsync(
            account,
            securityVersion: 0,
            email is null ? [] : [new(email, Verified: true)],
            () => services.Db.Add(NewLink(account, identity)),
            context.CancellationToken);

        await OnRegisteredAsync(request, account, context);

        return (account, state);
    }

    private AuthProviderLink NewLink(TAccount account, ProviderIdentity identity)
    {
        var now = DateTimeOffset.UtcNow;

        return new()
        {
            ID = Guid.CreateVersion7(),
            AccountID = account.ID,
            Provider = Provider,
            TenantID = identity.Directory,
            ObjectID = identity.Subject,
            Email = identity.EmailVerified ? identity.Email : null,
            PersonalAccount = identity.PersonalAccount,
            CreatedAt = now,
            LastUsedAt = now,
        };
    }
}
