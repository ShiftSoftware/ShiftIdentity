using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftSoftware.ShiftEntity.Core.Phones;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Model;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using System.Security.Cryptography;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the ready-made auth endpoints.</summary>
public static class ShiftAuthServiceCollectionExtensions
{
    /// <summary>
    /// Registers the ready-made auth endpoints for <typeparamref name="TAccount"/> and its sessions, the services they work
    /// through, the authentication scheme of their access tokens, and their tables in the context's model; map them with
    /// <c>app.MapShiftAuthEndpoints&lt;TAccount, TSession&gt;()</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The context is named once, here: every service the endpoints use gets the request's one instance of it, so a
    /// request is one unit of work. It is needed even when the host has one context, because <c>AddDbContext&lt;T&gt;()</c>
    /// registers <typeparamref name="TDbContext"/>, not <see cref="DbContext"/>.
    /// </para>
    /// <para>
    /// The tables and the columns of an account on <see cref="AuthAccount{T}"/> are configured inside the
    /// <c>base.OnModelCreating</c> of a <see cref="ShiftDbContext"/>. A context that is not one, or that is built outside the
    /// host's services, calls the <c>ConfigureAuth…</c> methods itself.
    /// </para>
    /// <para>
    /// The account store is chosen when first needed: the class named with
    /// <see cref="ShiftAuthOptions{TAccount}.UseAccountStore{TStore}"/>; else the host's own ShiftRepository for the account;
    /// else, for a ShiftEntity account, a plain ShiftRepository; else the EF store.
    /// </para>
    /// </remarks>
    /// <typeparam name="TDbContext">The host's context, whose model has the account and the package's tables.</typeparam>
    /// <typeparam name="TAccount">The host's account entity: one on <see cref="AuthAccount{T}"/>, or one that implements the interfaces.</typeparam>
    /// <typeparam name="TSession">The host's session entity.</typeparam>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">Sets the issuer and the keys, and changes what the endpoints use.</param>
    public static ShiftAuthEndpointsBuilder AddShiftAuthEndpoints<TDbContext, TAccount, TSession>(
        this IServiceCollection services,
        Action<ShiftAuthOptions<TAccount>>? configure = null)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(x => x.ServiceType == typeof(ShiftAuthRegistration)))
            throw new InvalidOperationException("AddShiftAuthEndpoints is called once per host.");

        var options = new ShiftAuthOptions<TAccount>();

        configure?.Invoke(options);

        options.Sessions.UseSecurityState<AuthSecurityState>();

        var accountStore = new AccountStoreSelection(services, typeof(TDbContext), typeof(TAccount), options.AccountStoreType);

        var registration = new ShiftAuthRegistration(typeof(TDbContext), typeof(TAccount), typeof(TSession), accountStore)
        {
            Scheme = options.Scheme,
            RequireReady = provider => RequireReady<TDbContext, TAccount, TSession>(provider, options),
        };

        services.AddSingleton(registration);
        services.AddSingleton(options);
        services.AddSingleton<IModelBuildingContributor>(new ShiftAuthModelContributor<TDbContext, TAccount, TSession>(options.Tables));

        AddServices<TDbContext, TAccount, TSession>(services, options);
        AddScheme(services, options);
        AddEndpoints<TAccount, TSession>(registration, options);

        return new ShiftAuthEndpointsBuilder(services, registration);
    }

    // Level 2, every service on the request's one context. The keys are read when first needed, so a design-time tool
    // runs this without them.
    private static void AddServices<TDbContext, TAccount, TSession>(IServiceCollection services, ShiftAuthOptions<TAccount> options)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        // The host's own call sets the region and the format, before or after this one.
        services.AddShiftPhoneNumbers();

        services.TryAddSingleton(_ => new SigningKeyRing(options.SigningKeys));
        services.AddSingleton(_ => ThrottleSecretOf(options));
        services.TryAddSingleton(x => new AuthIdentifierKeys(x.GetRequiredService<IPhoneNumberService>()));
        services.TryAddSingleton(_ => new AuthPasswords(options.Password.Policy));
        services.TryAddSingleton(_ => new AuthProofBudget(options.Password.Budget));

        services.AddScoped(x => (IAuthAccountStore<TAccount>)x.GetRequiredService<ShiftAuthRegistration>().AccountStore.Create(x));
        services.AddScoped(x => new AuthSessions<TSession, TAccount>(x.GetRequiredService<TDbContext>(), x.GetRequiredService<SigningKeyRing>(), options.Sessions));
        services.AddScoped(x => new AuthIdentifiers(x.GetRequiredService<TDbContext>(), x.GetRequiredService<AuthIdentifierKeys>()));
        services.AddScoped(x => new AuthAccountSecurity(x.GetRequiredService<TDbContext>()));
        services.AddScoped(x => new AuthThrottle(x.GetRequiredService<TDbContext>()));

        services.AddScoped(x => new AuthPasswordSignIn(
            x.GetRequiredService<AuthIdentifiers>(),
            x.GetRequiredService<AuthProofBudget>(),
            new()
            {
                VerifiedOnly = options.Password.VerifiedOnly,
                Keys = x.GetRequiredService<AuthIdentifierKeys>(),
                Throttle = new()
                {
                    Secret = x.GetRequiredService<AuthThrottleSecret>().Value,
                    PerIdentifier = options.Throttle.SignInsPerIdentifier,
                    PerAddress = options.Throttle.SignInsPerAddress,
                    Window = options.Throttle.Window,
                },
            },
            x.GetRequiredService<AuthThrottle>()));

        if (options.Mfa.Enabled)
            services.AddSingleton(_ => new MfaServices(options.Mfa));

        services.AddScoped<AccountServices<TAccount, TSession>>();
    }

    // The scheme of the access tokens. Its parameters are built when first needed, as the keys are.
    private static void AddScheme<TAccount>(IServiceCollection services, ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        services.AddAuthentication().AddJwtBearer(options.Scheme, _ => { });
        services.AddAuthorization();

        services.AddOptions<JwtBearerOptions>(options.Scheme).Configure<SigningKeyRing>((bearer, keys) =>
        {
            var validation = keys.CreateValidationOptions(options.Sessions.Issuer, options.Sessions.Audience);

            bearer.TokenValidationParameters = AuthTokenValidation.CreateParameters(validation);
        });
    }

    private static void AddEndpoints<TAccount, TSession>(ShiftAuthRegistration registration, ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        var endpoints = registration.Endpoints;

        if (options.Password.Enabled)
        {
            endpoints.Add(new(AuthEndpoints.Register, AuthEndpointGroups.Account, HttpMethods.Post, "register",
                typeof(RegisterEndpoint<TAccount, TSession>)));

            endpoints.Add(new(AuthEndpoints.SignIn, AuthEndpointGroups.Account, HttpMethods.Post, "login",
                typeof(SignInEndpoint<TAccount, TSession>)));
        }

        endpoints.Add(new(AuthEndpoints.Refresh, AuthEndpointGroups.Account, HttpMethods.Post, "refresh",
            typeof(RefreshEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.SignOut, AuthEndpointGroups.Account, HttpMethods.Post, "logout",
            typeof(SignOutEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.Me, AuthEndpointGroups.Account, HttpMethods.Get, "me",
            typeof(MeEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.UpdateMe, AuthEndpointGroups.Account, HttpMethods.Put, "me",
            typeof(UpdateMeEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
            OnlyWhenReplaced = true,
        });

        if (options.Mfa.Enabled)
            AddMfaEndpoints<TAccount, TSession>(endpoints);
    }

    private static void AddMfaEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.SignInMfa, AuthEndpointGroups.Account, HttpMethods.Post, "login/mfa",
            typeof(MfaSignInEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.MfaStatus, AuthEndpointGroups.Mfa, HttpMethods.Get, "mfa",
            typeof(MfaStatusEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.MfaSetup, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/setup",
            typeof(MfaSetupEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.MfaActivate, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/activate",
            typeof(MfaActivateEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.MfaTurnOff, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/turn-off",
            typeof(MfaTurnOffEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });
    }

    // Everything that would otherwise fail at the first request: the account for the methods that are on, the tables, then
    // the settings, which the services check as they are created.
    private static void RequireReady<TDbContext, TAccount, TSession>(IServiceProvider provider, ShiftAuthOptions<TAccount> options)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount
        where TSession : AuthSession<TSession>, new()
    {
        if (options.Password.Enabled && !typeof(IPasswordAuthAccount).IsAssignableFrom(typeof(TAccount)))
        {
            throw new InvalidOperationException(
                $"Sign-in with a password is on, but {typeof(TAccount).Name} does not implement {nameof(IPasswordAuthAccount)}. " +
                $"Derive it from AuthAccount<{typeof(TAccount).Name}>, implement the interface, or turn the method off with " +
                $"AddShiftAuthEndpoints(o => o.Password.Enabled = false).");
        }

        if (options.Mfa.Enabled && !options.Password.Enabled)
        {
            throw new InvalidOperationException(
                "Mfa is on but sign-in with a password is off: an authenticator code is the step after the password. Turn one " +
                "of the two around in AddShiftAuthEndpoints.");
        }

        if (options.Sessions.HostTransactions)
        {
            throw new InvalidOperationException(
                "The auth endpoints open their own transactions: leave HostTransactions on Sessions off. It is for a host that " +
                "calls the session service from its own code.");
        }

        var model = provider.GetRequiredService<TDbContext>().Model;

        (Type Entity, string Call)[] tables =
        [
            (typeof(TSession), "ConfigureAuthSessions"),
            (typeof(AuthIdentifier), "ConfigureAuthIdentifiers"),
            (typeof(AuthSecurityState), "ConfigureAuthSecurityStates"),
            (typeof(AuthThrottleBucket), "ConfigureAuthThrottle"),
        ];

        var missing = tables
            .Where(x => model.FindEntityType(x.Entity) is null)
            .Select(x => $"{x.Entity.Name} ({x.Call})")
            .ToList();

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The model of {typeof(TDbContext).Name} lacks these auth tables: {string.Join(", ", missing)}. A ShiftDbContext " +
                $"gets them in its base.OnModelCreating, when the context is created from the host's services; any other context " +
                $"calls the methods named here in its OnModelCreating.");
        }

        _ = provider.GetRequiredService<AuthSessions<TSession, TAccount>>();
        _ = provider.GetRequiredService<AuthPasswordSignIn>();

        if (options.Mfa.Enabled)
            _ = provider.GetRequiredService<MfaServices>();
    }

    // From the refresh token key, so a host keeps one secret less. A purpose of its own keeps the two apart.
    private static AuthThrottleSecret ThrottleSecretOf<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        if (options.Throttle.Secret is { } secret)
            return new(secret);

        return new(HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            options.Sessions.RefreshTokenKey ?? [],
            32,
            info: "ShiftIdentity.Auth.AspNetCore:throttle"u8.ToArray()));
    }
}
