namespace Edvaniq.Testing;

// A clock that stands still until a test moves it. Starts at the real time, so tokens it stamps are valid elsewhere.
public sealed class TestTime : TimeProvider
{
    private long ticks = System.GetUtcNow().UtcTicks;

    // MySQL keeps microseconds, a finer time never equals what comes back
    public override DateTimeOffset GetUtcNow()
    {
        var now = Interlocked.Read(ref ticks);
        return new(now - now % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
}