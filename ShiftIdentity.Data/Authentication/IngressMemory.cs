using System.Globalization;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

/// <summary>
/// Counts requests in memory, in front of the count in the database (<see cref="IIdentitySecurityStore.ConsumeIngressAsync"/>).
/// One serves the whole host.
/// </summary>
/// <remarks>
/// The count in the database is the limit: every server of the host shares it, and a restart does not clear it. But without
/// this one, each request of a flood would cost a database transaction, also when it is refused. With it, one server asks the
/// database about one key once more than the limit in a minute, and not again. The one more is the refusal that the database
/// records.
///
/// Its memory never grows: it has a fixed number of places, about one megabyte, reserved when the host starts. An attacker
/// chooses how many addresses there are, so a count that kept every address would let the attacker use up the memory.
/// A key has four places it can take. When others have all four, it takes the one with the smallest count. The key that lost
/// its place is not refused and not let through because of that: its count here starts again, so the database is asked about it
/// more often, and the database, which has its full count, decides. With many thousand active keys that happens to some.
///
/// A count here lasts a minute and not the whole window, because this class does not know when the window in the database
/// ends, nor whether the database could count. So it refuses at most a minute longer than the database does.
/// </remarks>
internal sealed class IngressMemory
{
    internal const int Capacity = Groups * PlacesPerGroup;

    private const int Groups = 8192;
    private const int PlacesPerGroup = 4;

    internal static TimeSpan Window { get; } = TimeSpan.FromMinutes(1);

    private readonly Place[] places = new Place[Capacity];
    private readonly Lock gate = new();

    /// <summary>Counts one request of <paramref name="key"/>, and says whether the database is to be asked about it.</summary>
    /// <param name="key">A digest of <see cref="Auth.Throttling.AuthThrottleKeys"/>. Its secret keeps an attacker from choosing
    /// addresses that share the places of somebody else.</param>
    /// <param name="limit">The requests that the database allows in its window.</param>
    /// <param name="clock">The clock that the database's count reads.</param>
    internal bool Allows(string key, int limit, TimeProvider clock)
    {
        var id = IdOf(key);

        lock (gate)
        {
            var group = PlacesOf(id, clock, out var now);
            ref var smallest = ref group[0];

            foreach (ref var place in group)
            {
                if (place.Count > 0 && place.Key == id)
                {
                    if (place.Count > limit)
                        return false;

                    place.Count++;

                    return true;
                }

                if (place.Count < smallest.Count)
                    smallest = ref place;
            }

            smallest = new()
            {
                Key = id,
                Start = now,
                Count = 1,
            };

            return true;
        }
    }

    /// <summary>
    /// Whether <see cref="Allows"/> refuses <paramref name="key"/> now. Counts nothing. Whoever asks the database whether a
    /// limit is used up asks here first: the database does not know the requests that were refused here.
    /// </summary>
    internal bool Refuses(string key, int limit, TimeProvider clock)
    {
        var id = IdOf(key);

        lock (gate)
        {
            foreach (ref var place in PlacesOf(id, clock, out _))
            {
                if (place.Count > limit && place.Key == id)
                    return true;
            }

            return false;
        }
    }

    // Half of the digest is enough to tell the keys apart.
    private static UInt128 IdOf(string key) =>
        UInt128.Parse(key.AsSpan(0, 32), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    // Called inside the lock, and reads the time there: a time that was read before it can be older than the one of the
    // request before, which would look like a clock that moved back.
    private Span<Place> PlacesOf(UInt128 id, TimeProvider clock, out long now)
    {
        now = clock.GetUtcNow().UtcTicks;

        var group = places.AsSpan((int)(id % Groups) * PlacesPerGroup, PlacesPerGroup);

        foreach (ref var place in group)
        {
            // A clock that moved back ends a count too. The database decides then.
            if (now < place.Start || now >= place.Start + Window.Ticks)
                place = default;
        }

        return group;
    }

    private struct Place
    {
        public UInt128 Key;
        public long Start;
        public int Count;
    }
}
