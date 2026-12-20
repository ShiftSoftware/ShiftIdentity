using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ShiftSoftware.ShiftIdentity.Auth.Validation;

namespace Microsoft.Extensions.DependencyInjection;

public static class AuthBearerRegistration
{
    /// <summary>
    /// Registers the bearer scheme under <see cref="JwtBearerDefaults.AuthenticationScheme"/> ("Bearer"), as
    /// <c>AddJwtBearer</c> does. A host that checks tokens from a second issuer names that scheme with the other
    /// overload, because two schemes cannot share a name.
    /// </summary>
    /// <param name="builder">The host's authentication builder.</param>
    /// <param name="configure">The issuer, keys and audience to accept.</param>
    /// <param name="configureBearer">Anything else of the bearer handler, such as its events.</param>
    public static AuthenticationBuilder AddShiftAuthBearer(this AuthenticationBuilder builder,
        Action<AuthTokenValidationOptions> configure, Action<JwtBearerOptions>? configureBearer = null) =>
        builder.AddShiftAuthBearer(JwtBearerDefaults.AuthenticationScheme, configure, configureBearer);

    /// <summary>
    /// Registers a bearer scheme named <paramref name="scheme"/> that checks access tokens as
    /// <see cref="AuthTokenValidation.CreateParameters"/> describes.
    /// </summary>
    /// <remarks>
    /// The scheme never becomes the default here: a host that accepts tokens from more than one issuer keeps the
    /// default it chose and names this scheme where it wants it. (ASP.NET Core itself uses a scheme as the default
    /// when it is the only one registered.)
    /// <para>
    /// Without an issuer this call does not throw, so design-time tools (<c>dotnet ef</c>) can build the host. The host
    /// stops when it starts, and the scheme refuses every token.
    /// </para>
    /// </remarks>
    /// <param name="builder">The host's authentication builder.</param>
    /// <param name="scheme">The scheme name, unique on the host.</param>
    /// <param name="configure">The issuer, keys and audience to accept.</param>
    /// <param name="configureBearer">Anything else of the bearer handler, such as its events.</param>
    /// <exception cref="InvalidOperationException">No public key, or a key that is not a Base64 PKCS#1 RSA public key.</exception>
    public static AuthenticationBuilder AddShiftAuthBearer(this AuthenticationBuilder builder, string scheme,
        Action<AuthTokenValidationOptions> configure, Action<JwtBearerOptions>? configureBearer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AuthTokenValidationOptions();
        configure(options);

        // Built now, so a malformed key stops the registration, not the first request. A missing issuer stops the host
        // when it starts, so design-time tools can still run the registrations.
        var parameters = AuthTokenValidation.CreateAtRegistration(builder.Services, scheme, options);

        return builder.AddJwtBearer(scheme, o =>
        {
            o.TokenValidationParameters = parameters;
            configureBearer?.Invoke(o);
        });
    }
}
