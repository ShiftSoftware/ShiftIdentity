using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.Azure.Functions.AspNetCore.Authorization.Extensions;
using ShiftSoftware.ShiftIdentity.Auth.Validation;
using ShiftSoftware.ShiftIdentity.Data.Replication;

namespace Microsoft.Azure.Functions.Worker;

public static class IFunctionsWorkerApplicationBuilderExtension
{
    public static IFunctionsWorkerApplicationBuilder AddShiftIdentity(this IFunctionsWorkerApplicationBuilder builder, string tokenIssuer, string tokenRSAPublicKeyBase64, bool validateTokenLifeTime = true) =>
        builder.AddShiftIdentity(tokenIssuer, [tokenRSAPublicKeyBase64], validateTokenLifeTime);

    /// <summary>
    /// Accepts ShiftIdentity's access tokens signed with any of <paramref name="tokenRSAPublicKeysBase64"/> (Base64
    /// PKCS#1): the issuer's current key, and while keys rotate the next or the previous one. A token is checked
    /// against the key its <c>kid</c> names, or against every key when it has none or names another. The checks are
    /// <see cref="AuthTokenValidation.CreateParameters"/>'s (RS256, issuer, lifetime with no skew on expiry and five
    /// minutes on <c>nbf</c>, no audience); <paramref name="validateTokenLifeTime"/> false skips the lifetime check.
    /// Without an issuer this call does not throw, so design-time tools can build the host, but the host stops when it
    /// starts.
    /// </summary>
    /// <exception cref="InvalidOperationException">No public key, or a key that is not a Base64 PKCS#1 RSA public key.</exception>
    public static IFunctionsWorkerApplicationBuilder AddShiftIdentity(this IFunctionsWorkerApplicationBuilder builder, string tokenIssuer, IEnumerable<string> tokenRSAPublicKeysBase64, bool validateTokenLifeTime = true)
    {
        ArgumentNullException.ThrowIfNull(tokenRSAPublicKeysBase64);

        var options = new AuthTokenValidationOptions
        {
            Issuer = tokenIssuer,
        };

        foreach (var publicKey in tokenRSAPublicKeysBase64)
            options.PublicKeysBase64.Add(publicKey);

        if (options.PublicKeysBase64.Count == 0)
            throw new InvalidOperationException("AddShiftIdentity needs at least one public key of the token issuer.");

        // The token rules are the validation package's, the same an ASP.NET Core service uses.
        var parameters = AuthTokenValidation.CreateAtRegistration(builder.Services, JwtBearerDefaults.AuthenticationScheme, options);

        if (!validateTokenLifeTime)
        {
            // The lifetime check reads these two, so turning them off skips it.
            parameters.ValidateLifetime = false;
            parameters.RequireExpirationTime = false;
        }

        builder.AddAuthentication().AddJwtBearer(parameters);

        // The ShiftMapper mapper the identity catch-up replication (Replication/IdentityCatchUpReplicationExtensions)
        // maps through: ReplicateAllAsync and the per-entity ReplicateXAsync calls pass no mapping delegates, so the
        // CosmosDBReplication service resolves IMapper for every document. Registered here, with identity, so a
        // Functions host that hosts identity never has to remember it. A host that does not replicate pays nothing —
        // the registration is a factory, and nothing is built until something replicates. Idempotent.
        builder.Services.AddShiftIdentityReplicationMapper();

        return builder;
    }
}
