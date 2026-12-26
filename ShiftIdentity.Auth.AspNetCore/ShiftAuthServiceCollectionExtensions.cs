using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ShiftSoftware.ShiftEntity.Core.Phones;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Providers;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Model;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using ShiftSoftware.ShiftIdentity.Auth.Tokens;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using System.Security.Cryptography;
using System.Text;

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
        options.Sessions.Claims = new ContractClaims<TAccount>(options.Sessions.Claims);

        var accountStore = new AccountStoreSelection(services, typeof(TDbContext), typeof(TAccount), options.AccountStoreType);

        var registration = new ShiftAuthRegistration(typeof(TDbContext), typeof(TAccount), typeof(TSession), accountStore)
        {
            Scheme = options.Scheme,
            RequireReady = provider => RequireReady<TDbContext, TAccount, TSession>(provider, options),
        };

        services.AddSingleton(registration);
        services.AddSingleton(options);
        services.AddSingleton(_ => new ShiftAuthLocalizer(options.LocalizationResource));
        services.AddSingleton<AuthAnswers>();
        services.AddSingleton<IModelBuildingContributor>(new ShiftAuthModelContributor<TDbContext, TAccount, TSession>(
            options.Tables,
            options.Providers.Enabled,
            options.DeviceSignIn.Enabled));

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
        services.AddSingleton(_ => OperationsOf(options));
        services.TryAddSingleton(x => new AuthIdentifierKeys(x.GetRequiredService<IPhoneNumberService>()));
        services.TryAddSingleton(_ => new AuthPasswords(options.Password.Policy));
        services.TryAddSingleton(_ => new AuthProofBudget(options.Password.Budget));

        services.AddScoped(x => (IAuthAccountStore<TAccount>)x.GetRequiredService<ShiftAuthRegistration>().AccountStore.Create(x));
        services.AddScoped(x => new AuthSessions<TSession, TAccount>(x.GetRequiredService<TDbContext>(), x.GetRequiredService<SigningKeyRing>(), options.Sessions));
        services.TryAddScoped<AuthRefreshFlow<TAccount, TSession>>();
        services.TryAddScoped<AuthSignOutFlow<TAccount, TSession>>();
        services.TryAddScoped<AuthDevicesFlow<TAccount, TSession>>();
        services.TryAddScoped<AuthPasswordChangeFlow>();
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
        {
            services.AddSingleton(_ => new MfaServices(options.Mfa));

            // A flow of the host's own takes the authenticator of the host's keys from the services.
            services.TryAddSingleton(x => x.GetRequiredService<MfaServices>().Authenticator);
            services.TryAddScoped(x => new AuthAuthenticatorFlow(x.GetRequiredService<MfaServices>().Authenticator, x.GetRequiredService<AuthProofBudget>()));
        }

        if (options.Codes.Enabled)
            AddCodes<TDbContext, TAccount>(services, options);

        if (options.Providers.Enabled)
        {
            services.AddHttpClient(ShiftAuthProviderOptions.HttpClientName);

            services.AddSingleton(x => new ProviderServices(
                options.Providers,
                options.Sessions.Issuer,
                ProtectorOf(options),
                x.GetRequiredService<IHttpClientFactory>(),
                x.GetRequiredService<ILogger<ProviderServices>>(),
                x.GetRequiredService<AuthAnswers>()));
        }

        if (options.DeviceSignIn.Enabled)
        {
            services.AddSingleton(_ => new DeviceSignInServices(options.DeviceSignIn.Build(options.Throttle.Window), DeriveKey(options, "device-codes")));
            services.AddScoped(x => new AuthDeviceSignIns(x.GetRequiredService<TDbContext>()));
        }

        services.AddScoped<AccountServices<TAccount, TSession>>();
        services.AddScoped<AuthEndpointHost<TAccount, TSession>>(x => x.GetRequiredService<AccountServices<TAccount, TSession>>());
    }

    // PhoneCodes and EmailCodes are there for the host's own endpoints too, under the same limits.
    private static void AddCodes<TDbContext, TAccount>(IServiceCollection services, ShiftAuthOptions<TAccount> options)
        where TDbContext : DbContext
        where TAccount : class, IAuthAccount
    {
        var codes = options.Codes;

        if (codes.PhoneProvider is { } phoneProvider)
        {
            services.AddScoped(x => new PhoneCodes(
                x.GetRequiredService<TDbContext>(),
                (IPhoneCodeProvider)ActivatorUtilities.GetServiceOrCreateInstance(x, phoneProvider),
                WithSecret(codes.Phone, options)));
        }

        if (codes.EmailProvider is { } emailProvider)
        {
            services.AddScoped(x => new EmailCodes(
                x.GetRequiredService<TDbContext>(),
                (IEmailCodeProvider)ActivatorUtilities.GetServiceOrCreateInstance(x, emailProvider),
                WithSecret(codes.Email, options)));
        }

        services.AddScoped(x => new CodeServices(
            codes.PhoneProvider is null ? null : x.GetRequiredService<PhoneCodes>(),
            codes.EmailProvider is null ? null : x.GetRequiredService<EmailCodes>(),
            x.GetRequiredService<ILogger<CodeServices>>(),
            x.GetRequiredService<AuthAnswers>()));
    }

    // The scheme of the access tokens, whose parameters are built when first needed, as the keys are, and the one of the
    // handles.
    private static void AddScheme<TAccount>(IServiceCollection services, ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        services.AddAuthentication()
            .AddJwtBearer(options.Scheme, _ => { })
            .AddScheme<AuthenticationSchemeOptions, OperationAuthenticationHandler>(
                OperationAuthenticationHandler.SchemeOf(options.Scheme),
                _ => { });

        // ASP.NET Core takes a host's only scheme as its default, and here there are two. The access tokens' stays the
        // default of a host that has no other scheme and named none.
        services.PostConfigure<AuthenticationOptions>(x =>
        {
            var named = x.DefaultScheme ?? x.DefaultAuthenticateScheme ?? x.DefaultChallengeScheme;

            if (named is null && x.Schemes.Count() == 2)
                x.DefaultScheme = options.Scheme;
        });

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

        if (options.Password.Enabled || options.Codes.Enabled)
        {
            endpoints.Add(new(AuthEndpoints.Register, AuthEndpointGroups.Account, HttpMethods.Post, "register",
                typeof(RegisterEndpoint<TAccount, TSession>)));
        }

        if (options.Password.Enabled)
        {
            endpoints.Add(new(AuthEndpoints.SignIn, AuthEndpointGroups.Account, HttpMethods.Post, "login",
                typeof(SignInEndpoint<TAccount, TSession>)));

            AddStepEndpoints<TAccount, TSession>(endpoints, withMfa: options.Mfa.Enabled);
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

        if (options.Codes.Enabled)
            AddCodeEndpoints<TAccount, TSession>(endpoints);

        if (options.Password.Enabled)
            AddPasswordEndpoints<TAccount, TSession>(endpoints, withCodes: options.Codes.Enabled);

        // Without rotation every copy of a refresh token looks like the one device it was given to, so a list of devices would
        // say less than a person reads in it.
        if (options.Sessions.RotateRefreshTokens)
            AddSessionEndpoints<TAccount, TSession>(endpoints);

        AddProviderEndpoints<TAccount, TSession>(endpoints, options.Providers);

        if (options.Mfa.Enabled)
            AddMfaEndpoints<TAccount, TSession>(endpoints);

        if (options.DeviceSignIn.Enabled)
            AddDeviceEndpoints<TAccount, TSession>(endpoints, options.Password.Enabled, options.DeviceSignIn.SignedInApproval);
    }

    private static void AddDeviceEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints, bool byPassword, bool bySignedIn)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.StartDevice, AuthEndpointGroups.Devices, HttpMethods.Post, "device/authorize",
            typeof(StartDeviceEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.PollDevice, AuthEndpointGroups.Devices, HttpMethods.Post, "device/token",
            typeof(PollDeviceEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.Device, AuthEndpointGroups.Devices, HttpMethods.Get, "device/{userCode}",
            typeof(DeviceEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.DenyDevice, AuthEndpointGroups.Devices, HttpMethods.Post, "device/deny",
            typeof(DenyDeviceEndpoint<TAccount, TSession>)));

        if (byPassword)
        {
            endpoints.Add(new(AuthEndpoints.ApproveDevice, AuthEndpointGroups.Devices, HttpMethods.Post, "device/approve",
                typeof(ApproveDeviceEndpoint<TAccount, TSession>)));
        }

        if (bySignedIn)
        {
            endpoints.Add(new(AuthEndpoints.ApproveDeviceSignedIn, AuthEndpointGroups.Devices, HttpMethods.Post, "device/approve-signed-in",
                typeof(ApproveDeviceSignedInEndpoint<TAccount, TSession>))
            {
                SignedIn = true,
            });
        }
    }

    // The steps a sign-in can ask for, all in the group of the sign-in.
    private static void AddStepEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints, bool withMfa)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.ChangePasswordComplete, AuthEndpointGroups.Account, HttpMethods.Post, "password-change/complete",
            typeof(ChangePasswordCompleteEndpoint<TAccount, TSession>))
        {
            Continues = [AuthOperationPurpose.PasswordChange],
        });

        if (withMfa)
        {
            endpoints.Add(new(AuthEndpoints.SignInMfa, AuthEndpointGroups.Account, HttpMethods.Post, "login/mfa",
                typeof(MfaSignInEndpoint<TAccount, TSession>))
            {
                Continues = [AuthOperationPurpose.Login],
            });

            endpoints.Add(new(AuthEndpoints.ChangePasswordMfa, AuthEndpointGroups.Account, HttpMethods.Post, "password-change/mfa",
                typeof(ChangePasswordMfaEndpoint<TAccount, TSession>))
            {
                Continues = [AuthOperationPurpose.PasswordChange],
            });
        }

        endpoints.Add(new(AuthEndpoints.CancelOperation, AuthEndpointGroups.Account, HttpMethods.Post, "operations/cancel",
            typeof(CancelOperationEndpoint<TAccount, TSession>))
        {
            Continues = Enum.GetValues<AuthOperationPurpose>(),
        });
    }

    private static void AddCodeEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.SendCode, AuthEndpointGroups.Codes, HttpMethods.Post, "codes/send",
            typeof(SendCodeEndpoint<TAccount, TSession>))
        {
            SuccessStatus = StatusCodes.Status202Accepted,
        });

        endpoints.Add(new(AuthEndpoints.SignInCode, AuthEndpointGroups.Codes, HttpMethods.Post, "login/code",
            typeof(CodeSignInEndpoint<TAccount, TSession>)));
    }

    private static void AddPasswordEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints, bool withCodes)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        if (withCodes)
        {
            endpoints.Add(new(AuthEndpoints.ForgotPassword, AuthEndpointGroups.Password, HttpMethods.Post, "password/forgot",
                typeof(ForgotPasswordEndpoint<TAccount, TSession>))
            {
                SuccessStatus = StatusCodes.Status202Accepted,
            });

            endpoints.Add(new(AuthEndpoints.ResetPassword, AuthEndpointGroups.Password, HttpMethods.Post, "password/reset",
                typeof(ResetPasswordEndpoint<TAccount, TSession>)));
        }

        endpoints.Add(new(AuthEndpoints.ChangePassword, AuthEndpointGroups.Password, HttpMethods.Post, "password-change",
            typeof(ChangePasswordEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.ChangePasswordProof, AuthEndpointGroups.Password, HttpMethods.Post, "password-change/password",
            typeof(ChangePasswordProofEndpoint<TAccount, TSession>))
        {
            Continues = [AuthOperationPurpose.PasswordChange],
        });
    }

    private static void AddSessionEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.Sessions, AuthEndpointGroups.Sessions, HttpMethods.Get, "sessions",
            typeof(SessionsEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.SignOutSession, AuthEndpointGroups.Sessions, HttpMethods.Post, "sessions/sign-out",
            typeof(SignOutSessionEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.SignOutOthers, AuthEndpointGroups.Sessions, HttpMethods.Post, "sessions/sign-out-others",
            typeof(SignOutOthersEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });
    }

    private static void AddProviderEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints, ShiftAuthProviderOptions options)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        if (options.Google.Enabled)
        {
            endpoints.Add(new(AuthEndpoints.SignInGoogle, AuthEndpointGroups.Providers, HttpMethods.Post, "providers/google",
                typeof(GoogleSignInEndpoint<TAccount, TSession>)));
        }

        if (options.Microsoft.Enabled)
        {
            endpoints.Add(new(AuthEndpoints.SignInMicrosoft, AuthEndpointGroups.Providers, HttpMethods.Post, "providers/microsoft",
                typeof(MicrosoftSignInEndpoint<TAccount, TSession>)));
        }

        // Only the names of the providers that are on: any other address is not there.
        var redirects = new List<string>();

        if (options.Google is { Enabled: true, Redirect: true })
            redirects.Add($"^{AuthProviderAddresses.NameOf(AuthProvider.Google)}$");

        if (options.Microsoft is { Enabled: true, Redirect: true })
            redirects.Add($"^{AuthProviderAddresses.NameOf(AuthProvider.Microsoft)}$");

        if (redirects.Count == 0)
            return;

        var provider = $"providers/{{{AuthEndpointContext.ProviderValue}:regex({string.Join('|', redirects)})}}";

        endpoints.Add(new(AuthEndpoints.StartProviderSignIn, AuthEndpointGroups.Providers, HttpMethods.Post, provider + "/start",
            typeof(StartProviderSignInEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.ProviderCallback, AuthEndpointGroups.Providers, HttpMethods.Get, provider + "/callback",
            typeof(ProviderCallbackEndpoint<TAccount, TSession>)));

        endpoints.Add(new(AuthEndpoints.CompleteProviderSignIn, AuthEndpointGroups.Providers, HttpMethods.Post, provider + "/complete",
            typeof(CompleteProviderSignInEndpoint<TAccount, TSession>)));
    }

    private static void AddMfaEndpoints<TAccount, TSession>(AuthEndpointRegistry endpoints)
        where TAccount : class, IAuthAccount, new()
        where TSession : AuthSession<TSession>, new()
    {
        endpoints.Add(new(AuthEndpoints.MfaStatus, AuthEndpointGroups.Mfa, HttpMethods.Get, "mfa",
            typeof(MfaStatusEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.MfaStart, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/start",
            typeof(MfaStartEndpoint<TAccount, TSession>))
        {
            SignedIn = true,
        });

        endpoints.Add(new(AuthEndpoints.MfaPassword, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/password",
            typeof(MfaPasswordEndpoint<TAccount, TSession>))
        {
            Continues = [AuthOperationPurpose.MfaEnrollment],
        });

        endpoints.Add(new(AuthEndpoints.MfaExisting, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/existing",
            typeof(MfaExistingEndpoint<TAccount, TSession>))
        {
            Continues = [AuthOperationPurpose.MfaReplacement],
        });

        endpoints.Add(new(AuthEndpoints.MfaConfirm, AuthEndpointGroups.Mfa, HttpMethods.Post, "mfa/confirm",
            typeof(MfaConfirmEndpoint<TAccount, TSession>))
        {
            Continues = [AuthOperationPurpose.MfaEnrollment, AuthOperationPurpose.MfaReplacement],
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
        // A resource without texts stops the host here, not at the first refusal.
        _ = provider.GetRequiredService<ShiftAuthLocalizer>();

        if (options.Password.Enabled && !typeof(IPasswordAuthAccount).IsAssignableFrom(typeof(TAccount)))
        {
            throw new InvalidOperationException(
                $"Sign-in with a password is on, but {typeof(TAccount).Name} does not implement {nameof(IPasswordAuthAccount)}. " +
                $"Derive it from AuthAccount<{typeof(TAccount).Name}>, implement the interface, or turn the method off with " +
                $"AddShiftAuthEndpoints(o => o.Password.Enabled = false).");
        }

        if (options.Codes.PhoneProvider is not null && !typeof(IPhoneAuthAccount).IsAssignableFrom(typeof(TAccount)))
            throw NoColumnFor<TAccount>("phone", nameof(IPhoneAuthAccount));

        if (options.Codes.EmailProvider is not null && !typeof(IEmailAuthAccount).IsAssignableFrom(typeof(TAccount)))
            throw NoColumnFor<TAccount>("email", nameof(IEmailAuthAccount));

        if (options.Mfa.Enabled && !options.Password.Enabled)
        {
            throw new InvalidOperationException(
                "Mfa is on but sign-in with a password is off: an authenticator code is the step after the password. Turn one " +
                "of the two around in AddShiftAuthEndpoints.");
        }

        if (options.DeviceSignIn is { Enabled: true, SignedInApproval: false } && !options.Password.Enabled)
        {
            throw new InvalidOperationException(
                "DeviceSignIn is on, but nobody could approve a device: sign-in with a password is off, and so is SignedInApproval. " +
                "Turn one of the two on in AddShiftAuthEndpoints.");
        }

        if (options.Sessions.HostTransactions)
        {
            throw new InvalidOperationException(
                "The auth endpoints open their own transactions: leave HostTransactions on Sessions off. It is for a host that " +
                "calls the session service from its own code.");
        }

        var model = provider.GetRequiredService<TDbContext>().Model;

        List<(Type Entity, string Call)> tables =
        [
            (typeof(TSession), "ConfigureAuthSessions"),
            (typeof(AuthIdentifier), "ConfigureAuthIdentifiers"),
            (typeof(AuthSecurityState), "ConfigureAuthSecurityStates"),
            (typeof(AuthThrottleBucket), "ConfigureAuthThrottle"),
        ];

        if (options.Codes.Enabled)
            tables.Add((typeof(AuthChallenge), "ConfigureAuthChallenges"));

        if (options.Providers.Enabled)
            tables.Add((typeof(AuthProviderLink), "ConfigureAuthProviderLinks"));

        if (options.DeviceSignIn.Enabled)
            tables.Add((typeof(AuthDeviceSignIn), "ConfigureAuthDeviceSignIns"));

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
        _ = provider.GetRequiredService<AuthOperations>();

        if (options.Mfa.Enabled)
            _ = provider.GetRequiredService<MfaServices>();

        if (options.Codes.Enabled)
            _ = provider.GetRequiredService<CodeServices>();

        if (options.Providers.Enabled)
            _ = provider.GetRequiredService<ProviderServices>();

        if (options.DeviceSignIn.Enabled)
            _ = provider.GetRequiredService<DeviceSignInServices>();
    }

    private static InvalidOperationException NoColumnFor<TAccount>(string kind, string contract)
    {
        return new(
            $"Codes by {kind} are on, but {typeof(TAccount).Name} does not implement {contract}. " +
            $"Derive it from AuthAccount<{typeof(TAccount).Name}>, implement the interface, or leave those codes out of " +
            $"AddShiftAuthEndpoints.");
    }

    private static AuthThrottleSecret ThrottleSecretOf<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        return new(options.Throttle.Secret ?? DeriveKey(options, "throttle"));
    }

    private static TOptions WithSecret<TOptions, TAccount>(TOptions codes, ShiftAuthOptions<TAccount> options)
        where TOptions : AuthCodeOptions
        where TAccount : class, IAuthAccount
    {
        if (codes.Secret is not { Length: > 0 })
            codes.Secret = DeriveKey(options, "codes");

        return codes;
    }

    private static AuthOperations OperationsOf<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        if (options.Password.StepLifetime <= TimeSpan.Zero)
            throw new InvalidOperationException("Password needs a StepLifetime above zero.");

        return new(ProtectorOf(options));
    }

    // Encrypts what a client holds between two requests.
    private static AuthMaterialProtector ProtectorOf<TAccount>(ShiftAuthOptions<TAccount> options)
        where TAccount : class, IAuthAccount
    {
        const string keyID = "operations";

        var keys = new Dictionary<string, string>
        {
            [keyID] = Convert.ToBase64String(DeriveKey(options, keyID)),
        };

        return new(keyID, keys);
    }

    // From the refresh token key, so a host keeps one secret and not one for each use. A purpose of its own keeps them apart.
    private static byte[] DeriveKey<TAccount>(ShiftAuthOptions<TAccount> options, string purpose)
        where TAccount : class, IAuthAccount
    {
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            options.Sessions.RefreshTokenKey ?? [],
            32,
            info: Encoding.UTF8.GetBytes("ShiftIdentity.Auth.AspNetCore:" + purpose));
    }
}
