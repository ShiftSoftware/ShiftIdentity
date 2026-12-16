using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.IdentityModel.Tokens;
using ShiftSoftware.ShiftIdentity.AspNetCore;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authorization;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services;
using ShiftSoftware.ShiftIdentity.AspNetCore.Services.Interfaces;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authorization;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.DTOs.App;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using ShiftSoftware.ShiftIdentity.Data.IRepositories;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftwareLocalization.Identity;
using System.Security.Cryptography;


namespace Microsoft.Extensions.DependencyInjection;

public static class IMvcBuilderExtensions
{
    public static IMvcBuilder AddShiftIdentity(this IMvcBuilder builder, string tokenIssuer, string tokenRSAPublicKeyBase64,
        Type? localizationResource = null) =>
        builder.AddShiftIdentity(tokenIssuer, o =>
        {
            o.PublicKeysBase64.Add(tokenRSAPublicKeyBase64);
            o.LocalizationResource = localizationResource;
        });

    /// <summary>
    /// Accepts ShiftIdentity's access tokens under the "Bearer" scheme (<see cref="JwtBearerDefaults.AuthenticationScheme"/>).
    /// </summary>
    /// <remarks>
    /// A token is checked against the key its <c>kid</c> names; a token without <c>kid</c> against every listed key.
    /// List the next or the previous key besides the current one while keys rotate. The checks are
    /// <c>AuthTokenValidation.CreateParameters</c>'s (RS256, issuer, lifetime with no skew on expiry and five minutes
    /// on <c>nbf</c>, no audience); a token that expired gets the <c>IS-TOKEN-EXPIRED: true</c> response header.
    /// Without an issuer this call does not throw, so design-time tools (<c>dotnet ef</c>) can build the host, but the
    /// host stops when it starts. The identity authority checks its own settings when it is registered.
    /// </remarks>
    /// <exception cref="InvalidOperationException">No public key, or a key that is not a Base64 PKCS#1 RSA public key.</exception>
    public static IMvcBuilder AddShiftIdentity(this IMvcBuilder builder, string tokenIssuer, Action<ShiftIdentityBearerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var options = new ShiftIdentityBearerOptions();
        configure(options);

        if (options.PublicKeysBase64.Count == 0)
            throw new InvalidOperationException("AddShiftIdentity needs at least one public key of the token issuer.");

        var authentication = options.UseAsDefaultScheme
            ? builder.Services.AddAuthentication(a =>
            {
                a.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                a.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            : builder.Services.AddAuthentication();

        // The token rules are the validation package's, the same a service that only checks tokens uses.
        authentication.AddShiftAuthBearer(
            token =>
            {
                token.Issuer = tokenIssuer;
                token.Clock = options.Clock;

                foreach (var key in options.PublicKeysBase64)
                    token.PublicKeysBase64.Add(key);
            },
            bearer => bearer.Events = new JwtBearerEvents { OnAuthenticationFailed = MarkExpired });

        builder.Services.AddAuthorization();

        builder.AddMvcOptions(o => o.Filters.Add(new AuthorizeFilter()));

        // Register localizer
        var localizationResource = options.LocalizationResource ?? typeof(Resource);
        builder.Services.AddTransient(x => new ShiftIdentityLocalizer(x, localizationResource));

        return builder;
    }

    /// <summary>Tells the client its token expired (rather than being refused for another reason), so it refreshes.</summary>
    private static Task MarkExpired(AuthenticationFailedContext context)
    {
        if (context.Exception is SecurityTokenExpiredException)
            context.Response.Headers["IS-TOKEN-EXPIRED"] = "true";

        return Task.CompletedTask;
    }

    /// <summary>
    /// Wires up "step-up" authorization: a second authentication scheme for temporary (purpose-bound,
    /// pre-login) tokens, plus one authorization policy per <see cref="AuthPurpose"/> purpose so a
    /// single endpoint can serve both the enforced pre-login flow (temporary token) and the voluntary
    /// logged-in flow (access token). Annotate such endpoints with <c>[StepUp(AuthPurpose.X)]</c>.
    /// <para>
    /// Call this from identity-server hosts only (it depends on <see cref="TokenService"/> and the
    /// refresh-token key). Consumers that merely validate access tokens do not need it.
    /// </para>
    /// </summary>
    public static IMvcBuilder AddStepUpAuthorization(this IMvcBuilder builder)
    {
        // Temporary tokens are signed with the refresh-token key, so the default access-token bearer
        // scheme can't validate them. Add a dedicated scheme that does (reads the same Bearer header).
        builder.Services
            .AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TemporaryTokenAuthenticationHandler>(
                ShiftIdentityAuthenticationSchemes.TemporaryToken, configureOptions: null);

        builder.Services.AddSingleton<IAuthorizationHandler, StepUpAuthorizationHandler>();

        builder.Services.AddAuthorization(options =>
        {
            // One policy per (purpose, allowAccessToken) combination. Adding a future flow just means
            // adding an AuthPurpose value — its policies are registered here automatically.
            //   allowAccessToken = true  → sensitive operation: full internal token OR matching purpose.
            //   allowAccessToken = false → pre-login completion: matching purpose token ONLY.
            foreach (var purpose in Enum.GetValues<AuthPurpose>())
            {
                if (purpose == AuthPurpose.None)
                    continue;

                foreach (var allowAccessToken in new[] { true, false })
                {
                    options.AddPolicy(StepUpPolicy.For(purpose, allowAccessToken), policy =>
                    {
                        policy.AddAuthenticationSchemes(
                            JwtBearerDefaults.AuthenticationScheme,
                            ShiftIdentityAuthenticationSchemes.TemporaryToken);
                        policy.RequireAuthenticatedUser();
                        policy.AddRequirements(new StepUpRequirement(purpose, allowAccessToken));
                    });
                }
            }
        });

        return builder;
    }

    /// <summary>
    /// Registers <see cref="AuthService"/> and the services it composes — token issuance, auth codes,
    /// password hashing, and TOTP. The identity-server host (<c>AddShiftIdentityDashboard</c>) calls this, so a
    /// dependency added to <see cref="AuthService"/>'s constructor is registered in one place.
    /// </summary>
    public static IServiceCollection AddShiftIdentityAuthCoreServices(this IServiceCollection services)
    {
        services.AddSingleton<AuthCodeStoreService>();
        services.AddScoped<AuthCodeService>();
        services.AddScoped<AuthService>();
        services.AddScoped<TokenService>();
        services.AddScoped<TotpService>();
        services.AddScoped<HashService>();

        return services;
    }
}
