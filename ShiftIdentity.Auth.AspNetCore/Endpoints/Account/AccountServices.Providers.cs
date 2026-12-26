using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// Sign-in with Google and Microsoft, for the package's own accounts: by redirect, and with an ID token an app got itself.
internal sealed partial class AccountServices<TAccount, TSession>
{
    private const string ReturnScope = "provider-return-address";

    /// <inheritdoc/>
    public override string StartProvider(AuthProvider provider, StartProviderSignInRequest request, AuthEndpointContext context)
    {
        return new AccountProviderRedirectFlow(RedirectsTo(provider), Operations).Start(
            provider,
            request.CodeChallenge,
            CallbackOf(provider, context));
    }

    /// <inheritdoc/>
    public override async Task<string> ReturnFromProviderAsync(AuthProvider provider, AuthProviderCallback returned, AuthEndpointContext context)
    {
        var services = RedirectsTo(provider);
        var flow = new AccountProviderRedirectFlow(services, Operations);

        if (flow.Read(provider, returned.State) is not { } state)
            return Failed(AuthFailureCode.InvalidGrant);

        if (await CountReturnAsync(context) is { } refusal)
            return Failed(refusal);

        var result = await flow.RedeemAsync(
            services.TokensOf(provider),
            state,
            returned.Code,
            returned.Error,
            CallbackOf(provider, context),
            context.CancellationToken);

        if (result.Fault is { } fault)
            services.LogUnavailable(provider, fault);

        if (result.Identity is not { } identity)
        {
            return Failed(result.Status switch
            {
                AuthProviderReturnStatus.Expired => AuthFailureCode.Expired,
                AuthProviderReturnStatus.Unavailable => AuthFailureCode.Unavailable,
                _ => AuthFailureCode.InvalidGrant,
            });
        }

        var handle = services.Write(new(
            provider,
            identity.Directory,
            identity.Subject,
            identity.Email,
            identity.EmailVerified,
            identity.PersonalAccount,
            state.Challenge,
            Operations.Now + ProviderProof.Lifetime));

        return AuthProviderAddresses.WithHandle(services.ReturnUri, provider, handle);

        string Failed(AuthFailureCode code) => AuthProviderAddresses.WithFailure(services.ReturnUri, provider, code.ToString());
    }

    /// <inheritdoc/>
    public override async Task<AuthSignInResult<TAccount, TSession>> CompleteProviderAsync(
        CompleteProviderSignInRequest request,
        AuthProviderSteps<TAccount> steps,
        AuthEndpointContext context)
    {
        if (Providers!.Read(request.Handle) is not { } proof || !AuthOperations.IsProvenBy(proof.CodeChallenge, request.CodeVerifier))
            throw Answers.Refuse(AuthResultCode.StepUnknown);

        if (Operations.Now >= proof.ExpiresAt)
            throw Answers.Refuse(AuthResultCode.StepExpired);

        return await SignInWithProviderAsync(
            proof.Provider,
            proof.Identity,
            nameof(request.Handle),
            proof.CodeChallenge,
            request.DeviceID,
            steps,
            context);
    }

    /// <summary>
    /// Signs in the person a provider vouches for: the account they signed in to with it before, or the one with the verified
    /// email, linked now, or a new one. Then the step it owes, or its session.
    /// </summary>
    /// <param name="signedInWith">The provider.</param>
    /// <param name="identity">The person.</param>
    /// <param name="field">The field of the request that says who the person is, for a refusal about it.</param>
    /// <param name="codeChallenge">The challenge that a next step is proven with.</param>
    /// <param name="deviceID">The device's own ID, or null.</param>
    /// <param name="steps">The endpoint's own steps.</param>
    /// <param name="context">The endpoint's context.</param>
    public async Task<AuthSignInResult<TAccount, TSession>> SignInWithProviderAsync(
        AuthProvider signedInWith,
        ProviderIdentity identity,
        string field,
        string codeChallenge,
        string? deviceID,
        AuthProviderSteps<TAccount> steps,
        AuthEndpointContext context)
    {
        var email = EmailOf(identity, field);

        var (account, state) = await FindLinkedAsync(signedInWith, identity, email, context.CancellationToken)
            ?? await RegisterLinkedAsync(signedInWith, identity, email, steps, context);

        if (!await steps.CanSignIn(account))
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        if (NextStep(account, state, codeChallenge, deviceID, signedInWith) is { } step)
            return new(step);

        var (session, answer) = await StartSessionAsync(account, deviceID, state.SecurityVersion, signedInWith, context.CancellationToken);

        return new(answer, account, session);
    }

    // A host's own route may name a provider that is not on.
    private ProviderServices RedirectsTo(AuthProvider provider)
    {
        return Providers is { } services && services.Redirects(provider)
            ? services
            : throw Answers.Refuse(AuthResultCode.NotFound);
    }

    // The address registered at the provider: the host's setting, or where the callback endpoint is mapped, whatever its route.
    private string CallbackOf(AuthProvider signedInWith, AuthEndpointContext context)
    {
        if (Providers!.RedirectUriOf(signedInWith) is { } configured)
            return configured;

        var callback = provider.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .FirstOrDefault(x => x.Metadata.GetMetadata<ShiftAuthEndpointMetadata>()?.Name == AuthEndpoints.ProviderCallback)
            ?? throw new InvalidOperationException("Sign-in by redirect needs the ProviderCallback endpoint, or a RedirectUri on the provider.");

        // The values of the current route fill what a host's prefix may have.
        var values = new RouteValueDictionary(context.HttpContext.Request.RouteValues)
        {
            [AuthEndpointContext.ProviderValue] = AuthProviderAddresses.NameOf(signedInWith),
        };

        var path = provider.GetRequiredService<TemplateBinderFactory>().Create(callback.RoutePattern).BindValues(values)
            ?? throw new InvalidOperationException("The route of the ProviderCallback endpoint has a value the request does not have. Set a RedirectUri on the provider.");

        return AuthProviderAddresses.CallbackOf(context.HttpContext.Request, path);
    }

    // Each good state costs a request to the provider. A refusal goes to the app's page, as every other one of the return.
    private async Task<AuthFailureCode?> CountReturnAsync(AuthEndpointContext context)
    {
        if (Options.Throttle.ProviderReturnsPerAddress is not { } limit || AddressOf(context) is not { } address)
            return null;

        try
        {
            var key = AuthThrottleKeys.For(throttleSecret.Value, ReturnScope, address);

            return await throttle.ConsumeAsync(key, limit, Options.Throttle.Window, context.CancellationToken)
                ? null
                : AuthFailureCode.AttemptsExhausted;
        }
        catch (AuthThrottleUnavailableException)
        {
            return AuthFailureCode.Unavailable;
        }
    }

    // Only an email the provider vouches for reaches an account: anyone can put another person's address into a profile.
    private AuthDestination? EmailOf(ProviderIdentity identity, string field)
    {
        if (!identity.EmailVerified || !typeof(IEmailAuthAccount).IsAssignableFrom(typeof(TAccount)))
            return null;

        return Keys.Normalize(AuthIdentifierKind.Email, identity.Email) is null
            ? null
            : new(AuthIdentifierKind.Email, identity.Email!, field);
    }

    // The account this person signed in to before, or the one with the email, linked now. Null when there is neither.
    private async Task<(TAccount Account, AuthSecurityState State)?> FindLinkedAsync(
        AuthProvider signedInWith,
        ProviderIdentity identity,
        AuthDestination? email,
        CancellationToken cancellationToken)
    {
        var known = await Db.Set<AuthProviderLink>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Provider == signedInWith && x.TenantID == identity.Directory && x.ObjectID == identity.Subject,
                cancellationToken);

        TAccount? account;

        if (known is not null)
        {
            // The host's own filters hide it, a deleted one for example. It is not free for a new account either.
            account = await Store.FindAsync(known.AccountID, cancellationToken)
                ?? throw Answers.Refuse(AuthResultCode.SignInNotAllowed);
        }
        else
        {
            account = email is null
                ? null
                : await FindHolderAsync(email, cancellationToken);
        }

        if (account is null)
            return null;

        await using var transaction = await Db.Database.BeginTransactionAsync(cancellationToken);

        var state = await LockAsync(account, cancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.Conflict);

        if (!account.CanSignIn)
            throw Answers.Refuse(AuthResultCode.SignInNotAllowed);

        var link = await AuthProviderLinks.ReadForUpdateAsync(
            Db,
            signedInWith,
            identity.Directory,
            identity.Subject,
            cancellationToken);

        if (link is not null && link.HoldsFor(account.ID))
        {
            link.LastUsedAt = DateTimeOffset.UtcNow;
        }
        else if (link is null && known is null && await ProveAsync(account, state, email!, cancellationToken))
        {
            Db.Add(NewLink(signedInWith, account, identity));
        }
        else
        {
            // Linked, unlinked or changed since it was read.
            throw Answers.Refuse(AuthResultCode.Conflict);
        }

        if (IsComplete(account, state, signedInWith))
            Budget.Clear(state);

        await CommitAsync(transaction, account, state, cancellationToken);

        return (account, state);
    }

    private async Task<(TAccount Account, AuthSecurityState State)> RegisterLinkedAsync(
        AuthProvider signedInWith,
        ProviderIdentity identity,
        AuthDestination? email,
        AuthProviderSteps<TAccount> steps,
        AuthEndpointContext context)
    {
        if (!Options.Providers.CreateAccounts)
            throw Answers.Refuse(AuthResultCode.NotFound);

        await CountRegistrationAsync(context);

        var account = Store.New();

        if (email is not null)
            ((IEmailAuthAccount)account).Email = email.Value;

        await steps.Fill(identity, account);

        var state = await AddAccountAsync(
            account,
            securityVersion: 0,
            email is null ? [] : [new(email, Verified: true)],
            () => Db.Add(NewLink(signedInWith, account, identity)),
            context.CancellationToken);

        await steps.Registered(account);

        return (account, state);
    }

    private static AuthProviderLink NewLink(AuthProvider signedInWith, TAccount account, ProviderIdentity identity)
    {
        var now = DateTimeOffset.UtcNow;

        return new()
        {
            ID = Guid.CreateVersion7(),
            AccountID = account.ID,
            Provider = signedInWith,
            TenantID = identity.Directory,
            ObjectID = identity.Subject,
            Email = identity.EmailVerified ? identity.Email : null,
            PersonalAccount = identity.PersonalAccount,
            CreatedAt = now,
            LastUsedAt = now,
        };
    }
}
