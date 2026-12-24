using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Operations;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Mfa;

/// <summary>The authenticator's level 2 services, over the host's keys. Registered only while the host has it on.</summary>
internal sealed class MfaServices
{
    public MfaServices(ShiftAuthMfaOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AppName))
            throw new InvalidOperationException("Mfa is on but has no AppName: the name an authenticator app shows for the account.");

        if (!options.Keys.ContainsKey(options.ActiveKeyId))
        {
            throw new InvalidOperationException(
                "Mfa is on but has no active key: put a key of 32 random bytes, in Base64, into Keys and its ID into ActiveKeyId.");
        }

        if (options.StepLifetime <= TimeSpan.Zero)
            throw new InvalidOperationException("Mfa needs a StepLifetime above zero.");

        var protector = new AuthMaterialProtector(options.ActiveKeyId, options.Keys.AsReadOnly());

        Policy = options.Policy;
        Authenticator = new(protector, options.AppName);
    }

    public AuthTotpPolicy Policy { get; }

    public AuthAuthenticator Authenticator { get; }

    /// <summary>
    /// What the secret of a new authenticator is protected for until its first code: the account as it was when it asked.
    /// </summary>
    public static string PurposeOf(AuthOperation operation)
    {
        return FormattableString.Invariant(
            $"New.v1:{operation.AccountID}:{operation.SecurityVersion}:{operation.FactorGeneration}");
    }
}
