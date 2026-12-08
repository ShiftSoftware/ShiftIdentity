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
    /// </remarks>
    /// <param name="builder">The host's authentication builder.</param>
    /// <param name="scheme">The scheme name, unique on the host.</param>
    /// <param name="configure">The issuer, keys and audience to accept.</param>
    /// <param name="configureBearer">Anything else of the bearer handler, such as its events.</param>
    public static AuthenticationBuilder AddShiftAuthBearer(this AuthenticationBuilder builder, string scheme,
        Action<AuthTokenValidationOptions> configure, Action<JwtBearerOptions>? configureBearer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new AuthTokenValidationOptions();
        configure(options);

        // Built now, so a missing issuer or a malformed key stops the host at startup, not at the first request.
        var parameters = AuthTokenValidation.CreateParameters(options);

        return builder.AddJwtBearer(scheme, o =>
        {
            o.TokenValidationParameters = parameters;
            configureBearer?.Invoke(o);
        });
    }
}
