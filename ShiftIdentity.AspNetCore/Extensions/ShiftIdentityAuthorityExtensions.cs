using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Data;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.TypeAuth.Core;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class ShiftIdentityAuthorityServiceCollectionExtensions
    {
        /// <summary>
        /// Registers the identity authority for this host: the SQL security store on the host's scoped
        /// <c>ShiftIdentityDbContext</c>, the admission services, the operation credential scheme and policies, the
        /// startup job that readies the policy and client rows, the factor visitor and the maintenance loop, and the
        /// repository authority behind the legacy administrator writers. <c>AddShiftIdentityDashboard</c> calls this
        /// when <c>ShiftIdentityConfiguration.Authority.Enabled</c> is true; call it directly only from a host that
        /// registers the dashboard services another way. Requires the host's <c>IHashIdService</c>. The configuration
        /// is validated here, so a misconfigured host fails at startup rather than at the first login.
        /// </summary>
        public static IServiceCollection AddShiftIdentityAuthority(this IServiceCollection services, ShiftIdentityConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);
            if (services.Any(x => x.ServiceType == typeof(IdentityAuthorityRegistration))) return services;
            var registration = IdentityAuthorityRegistration.Create(configuration);
            services.AddSingleton(registration);
            services.TryAddSingleton(configuration);
            services.TryAddScoped<ISecurityEmailSink, HostSecurityEmailSink>();

            // One for the whole host: it remembers the addresses between requests.
            services.AddSingleton<IngressMemory>();

            services.AddScoped<IIdentitySecurityStore>(sp => new SqlIdentitySecurityStore(sp.GetRequiredService<ShiftIdentityDbContext>())
            {
                Memory = sp.GetRequiredService<IngressMemory>(),
            });

            if (registration.SignInsPerAddress > 0)
                services.AddSingleton(new SignInLimit(registration.SignInsPerAddress));

            // A new session keeps the request's User-Agent, to name the device in the list.
            services.AddHttpContextAccessor();

            if (registration.MicrosoftReady(configuration.Authority.Microsoft) && configuration.Authority.Microsoft is { } microsoft)
            {
                var tokens = new MicrosoftTokenClient(
                    new(microsoft.ClientId!, microsoft.ClientSecret!),
                    new HttpClient { Timeout = TimeSpan.FromSeconds(10) });

                services.AddSingleton(new MicrosoftSignIn(microsoft, configuration.FrontEndUrl, tokens));
            }

            if (registration.GoogleReady(configuration.Authority.Google) && configuration.Authority.Google is { } google)
            {
                var tokens = new GoogleTokenClient(
                    new(google.ClientId!, google.ClientSecret!),
                    new HttpClient { Timeout = TimeSpan.FromSeconds(10) });

                services.AddSingleton(new GoogleSignIn(google, configuration.FrontEndUrl, tokens));
            }

            services.AddScoped(sp =>
            {
                var current = sp.GetRequiredService<IdentityAuthorityRegistration>();
                var clock = sp.GetService<TimeProvider>() ?? TimeProvider.System;
                var options = current.Options;
                return new IdentityAdmissionServices(sp.GetRequiredService<IIdentitySecurityStore>(), current.Client, options, clock,
                    sp.GetRequiredService<IHashIdService>(), sp.GetRequiredService<IdentityMaterialProtector>(),
                    new AdmissionTokenCodec(options, clock))
                {
                    // Resolved when a security email is sent, not here: a host sender that cannot be built without a
                    // connection or setting must fail that send only, never sign-in or anything else these services run.
                    EmailSink = sp.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ISecurityEmailSink))
                        ? new DeferredSecurityEmailSink(sp) : null,
                    EmailVerificationRedirectUrl = configuration.EmailVerificationRedirectUrl,
                    LegacyRefreshTokens = new LegacyRefreshTokenCodec(configuration.RefreshToken, clock),
                    Microsoft = sp.GetService<MicrosoftSignIn>(),
                    Google = sp.GetService<GoogleSignIn>(),
                    Device = current.Device,
                    ProofLimit = current.ProofLimit,
                    SignInLimit = sp.GetService<SignInLimit>(),
                    TrustedTenants = current.TrustedTenants,
                    UserAgent = sp.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Headers.UserAgent.ToString(),
                    ActionTrees = sp.GetService<ITypeAuthService>()?.GetRegisteredActionTrees() is { Length: > 0 } trees ? trees : [typeof(ShiftIdentityActions)]
                };
            });
            // Hosted services start in registration order: the policy and client rows must exist before the factor
            // visitor admits the first user.
            services.AddHostedService<IdentityAuthorityStartup>();
            services.AddIdentityAdmissionAuthentication();
            return services;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    public static class ShiftIdentityAuthorityEndpointRouteBuilderExtensions
    {
        /// <summary>
        /// Maps the authority's routes under <c>api/identity/v2</c> when this host registered the authority; maps
        /// nothing otherwise. The signed-in device routes are mapped only while <c>RotateRefreshTokens</c> is on.
        /// <c>MapShiftIdentityDashboard</c> calls this.
        /// </summary>
        public static IEndpointRouteBuilder MapShiftIdentityAuthority(this IEndpointRouteBuilder endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            if (endpoints.ServiceProvider.GetService<IdentityAuthorityRegistration>() is { } registration)
                endpoints.MapIdentityAdmissionEndpoints(registration.Options.RotateRefreshTokens);
            return endpoints;
        }
    }
}
