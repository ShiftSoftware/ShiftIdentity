namespace ShiftSoftware.ShiftIdentity.Auth.Tests;

/// <summary>A clock the test sets, given to the package through its internal <c>Clock</c> properties.</summary>
internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private long ticks = now.UtcTicks;

    public DateTimeOffset Now
    {
        get => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        set => Interlocked.Exchange(ref ticks, value.UtcTicks);
    }

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
}
