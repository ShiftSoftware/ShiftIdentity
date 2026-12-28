using System.Security.Cryptography;
using System.Text;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>The count in memory in front of the request limits.</summary>
public sealed class IngressMemoryTests
{
    private const int Limit = 3;

    private static readonly DateTimeOffset Now = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    private readonly IngressMemory memory = new();
    private readonly SetClock clock = new();

    [Fact]
    public void It_lets_through_one_more_than_the_limit_so_that_the_database_records_the_refusal()
    {
        for (var i = 0; i <= Limit; i++)
            Assert.True(Allows(Key("one"), Limit));

        for (var i = 0; i < 10; i++)
            Assert.False(Allows(Key("one"), Limit));

        Assert.True(Allows(Key("another"), Limit));
    }

    [Fact]
    public void A_minute_after_the_first_request_the_database_is_asked_again()
    {
        UseUp(Key("one"));

        Assert.False(Allows(Key("one"), Limit, Now.AddMinutes(1).AddTicks(-1)));
        Assert.True(Allows(Key("one"), Limit, Now.AddMinutes(1)));
    }

    [Fact]
    public void It_says_that_a_key_is_refused_without_counting()
    {
        for (var i = 0; i <= Limit; i++)
        {
            Assert.False(memory.Refuses(Key("one"), Limit, clock));

            Allows(Key("one"), Limit);
        }

        Assert.True(memory.Refuses(Key("one"), Limit, clock));
        Assert.False(memory.Refuses(Key("another"), Limit, clock));

        clock.SetUtcNow(Now.AddMinutes(1));

        Assert.False(memory.Refuses(Key("one"), Limit, clock));
    }

    [Fact]
    public void A_clock_that_moved_back_leaves_it_to_the_database()
    {
        UseUp(Key("one"));

        Assert.True(Allows(Key("one"), Limit, Now.AddTicks(-1)));
    }

    [Fact]
    public void The_largest_limit_does_not_overflow()
    {
        for (var i = 0; i < 10; i++)
            Assert.True(Allows(Key("one"), int.MaxValue));
    }

    // An attacker decides how many addresses there are. Each one more must cost no memory.
    [Fact]
    public void More_addresses_than_places_take_no_more_memory_and_refuse_nobody()
    {
        var addresses = Enumerable.Range(0, IngressMemory.Capacity * 4).Select(x => Key(x.ToString())).ToArray();
        var refused = 0;

        // Once before the measurement, so that the runtime has made what it needs.
        Allows(Key("first"), Limit);

        var before = GC.GetAllocatedBytesForCurrentThread();

        foreach (var address in addresses)
        {
            if (!Allows(address, Limit))
                refused++;
        }

        // The runtime itself can take a few bytes on this thread. Anything kept for an address would be 24 bytes or more for each.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, addresses.Length - 1);
        Assert.Equal(0, refused);
    }

    [Fact]
    public void An_address_that_floods_stays_refused_while_many_others_come()
    {
        UseUp(Key("flood"));

        for (var i = 0; i < IngressMemory.Capacity * 4; i++)
            Allows(Key(i.ToString()), Limit);

        Assert.False(Allows(Key("flood"), Limit));
    }

    [Fact]
    public async Task Requests_at_the_same_moment_are_counted_one_by_one()
    {
        var key = Key("one");
        var allowed = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Enumerable.Range(0, 1000).Count(_ => memory.Allows(key, 100, clock)))));

        Assert.Equal(101, allowed.Sum());
    }

    // One request reads the time, and others come before it goes on.
    [Fact]
    public async Task A_request_that_was_held_up_does_not_look_like_a_clock_that_moved_back()
    {
        var key = Key("one");
        var holding = new HoldingClock();

        var held = Task.Run(() => memory.Allows(key, Limit, holding), TestContext.Current.CancellationToken);

        holding.Reading.Wait(TestContext.Current.CancellationToken);

        var others = Task.Run(() => Enumerable.Range(0, 20).Count(_ => memory.Allows(key, Limit, holding)), TestContext.Current.CancellationToken);

        // They either pass it or wait for it.
        await Task.WhenAny(others, Task.Delay(300, TestContext.Current.CancellationToken));

        holding.GoOn.Set();

        var allowed = (await held ? 1 : 0) + await others + Enumerable.Range(0, 20).Count(_ => memory.Allows(key, Limit, holding));

        Assert.Equal(Limit + 1, allowed);
    }

    private bool Allows(string key, int limit, DateTimeOffset? now = null)
    {
        clock.SetUtcNow(now ?? Now);

        return memory.Allows(key, limit, clock);
    }

    private void UseUp(string key)
    {
        for (var i = 0; i <= Limit; i++)
            Allows(key, Limit);
    }

    private static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed class SetClock : TimeProvider
    {
        private DateTimeOffset now = Now;

        public void SetUtcNow(DateTimeOffset value) => now = value;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class HoldingClock : TimeProvider
    {
        private int calls;

        public ManualResetEventSlim Reading { get; } = new();

        public ManualResetEventSlim GoOn { get; } = new();

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Increment(ref calls) > 1)
                return Now.AddTicks(1);

            Reading.Set();
            GoOn.Wait();

            return Now;
        }
    }
}
