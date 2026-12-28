using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// How many passwords one network address may try, right or wrong, before each further one is refused without the slow
/// password check.
/// </summary>
internal sealed class SignInLimit
{
    internal const int DefaultPerAddress = 100;

    internal static TimeSpan Window { get; } = TimeSpan.FromMinutes(15);

    private readonly int perAddress;

    internal SignInLimit(int perAddress)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perAddress);

        this.perAddress = perAddress;
    }

    /// <summary>Counts one try of <paramref name="address"/>, and says whether it may go on to the password check.</summary>
    /// <param name="services">The authority's services.</param>
    /// <param name="address">The address, from <see cref="RequestAddress"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal Task<bool> AllowsAsync(IdentityAdmissionServices services, string address, CancellationToken cancellationToken) =>
        services.Store.ConsumeIngressAsync(
            AuthThrottleKeys.For(services.Options.OperationKey, "password-address", address),
            perAddress,
            Window,
            cancellationToken,
            refusalAudit: "SignInLimited");
}
