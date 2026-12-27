using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// How many passwords one network address may try, right or wrong, before each further one is refused without the slow
/// password check. One serves the whole host.
/// </summary>
/// <remarks>
/// It counts twice. The count in the database is the limit: every server of the host shares it, and a restart does not
/// clear it. The count in memory, of .NET's own rate limiter, stands in front of it: without it, every request of a flood
/// would still cost a database transaction and wait for the same lock with a connection of the pool, so the limit would
/// move the load from the processor to the database. With it, one server asks the database for one address at most once
/// more than the limit in each minute.
///
/// The count in memory lasts a minute and not the whole window, because it does not know when the window in the database
/// ends, nor whether the database could count. So it refuses an address at most a minute longer than the database does.
/// </remarks>
internal sealed class SignInLimit : IDisposable
{
    internal const int DefaultPerAddress = 100;

    internal static TimeSpan Window { get; } = TimeSpan.FromMinutes(15);

    internal static TimeSpan DefaultMemoryWindow { get; } = TimeSpan.FromMinutes(1);

    private readonly int perAddress;
    private readonly PartitionedRateLimiter<string> memory;

    internal SignInLimit(int perAddress, TimeSpan memoryWindow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(perAddress);

        this.perAddress = perAddress;

        // One more than the limit: the first try over it reaches the database, which records the refusal.
        var permits = perAddress == int.MaxValue ? perAddress : perAddress + 1;

        memory = PartitionedRateLimiter.Create<string, string>(address => RateLimitPartition.GetFixedWindowLimiter(
            address,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = memoryWindow,
                QueueLimit = 0,
            }));
    }

    /// <summary>Counts one try of <paramref name="address"/>, and says whether it may go on to the password check.</summary>
    internal async Task<bool> AllowsAsync(IdentityAdmissionServices services, string address, CancellationToken cancellationToken)
    {
        address = Counted(address);

        using (var lease = memory.AttemptAcquire(address))
        {
            if (!lease.IsAcquired)
                return false;
        }

        return await services.Store.ConsumeIngressAsync(
            AuthThrottleKeys.For(services.Options.OperationKey, "password-address", address),
            perAddress,
            Window,
            cancellationToken,
            refusalAudit: "SignInLimited");
    }

    /// <summary>
    /// What is counted for an address. An IPv6 address counts as its network, the first 64 bits: the smallest network a
    /// connection gets, whose owner could take a new address for each try. Some connections get more than one.
    /// </summary>
    internal static string Counted(string address)
    {
        if (!IPAddress.TryParse(address, out var ip))
            return address;

        if (ip.IsIPv4MappedToIPv6)
            return ip.MapToIPv4().ToString();

        if (ip.AddressFamily != AddressFamily.InterNetworkV6)
            return address;

        var network = ip.GetAddressBytes();

        network.AsSpan(8).Clear();

        return $"{new IPAddress(network)}/64";
    }

    public void Dispose() => memory.Dispose();
}
