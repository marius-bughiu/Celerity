namespace Celerity.Tests.Collections;

/// <summary>
/// A <see cref="TimeProvider"/> whose clock moves only when a test moves it, for the
/// <see cref="Celerity.Collections.TtlCache{TKey, TValue, THasher}"/> suites. By default one timestamp
/// tick is one <see cref="TimeSpan"/> tick, so <c>TimeSpan.FromTicks(n)</c> is <c>n</c> clock ticks.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly long _frequency;

    public ManualTimeProvider(long start = 0, long frequency = TimeSpan.TicksPerSecond)
    {
        Now = start;
        _frequency = frequency;
    }

    /// <summary>The current timestamp; tests may set it directly.</summary>
    public long Now { get; set; }

    public void Advance(long ticks) => Now += ticks;

    public override long GetTimestamp() => Now;

    public override long TimestampFrequency => _frequency;
}
