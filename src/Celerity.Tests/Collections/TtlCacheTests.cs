using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// API coverage for <see cref="TtlCache{TKey, TValue, THasher}"/>: construction and its validation,
/// reads that treat an expired entry as absent without changing anything, the write family and its
/// per-write time-to-live, removal, <see cref="TtlCache{TKey, TValue, THasher}.RemoveExpired"/>,
/// <see cref="TtlCache{TKey, TValue, THasher}.Clear"/>, the default and <c>null</c> keys, and the
/// conversions between <see cref="TimeSpan"/> and clock ticks at their limits. Expiry is driven by a
/// <see cref="ManualTimeProvider"/>, on which one clock tick is one <see cref="TimeSpan"/> tick.
/// </summary>
public class TtlCacheTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromTicks(10);

    private static (TtlCache<int, string, Int32WangHasher> Cache, ManualTimeProvider Clock) Cache(
        int capacity = 4, long ttlTicks = 10)
    {
        var clock = new ManualTimeProvider();
        return (new TtlCache<int, string, Int32WangHasher>(capacity, TimeSpan.FromTicks(ttlTicks), clock), clock);
    }

    // ---- construction ---------------------------------------------------------------------------

    [Fact]
    public void Constructor_ShouldExposeCapacityTtlAndClock()
    {
        var clock = new ManualTimeProvider();
        var cache = new TtlCache<int, string, Int32WangHasher>(8, Ten, clock);

        Assert.Equal(8, cache.Capacity);
        Assert.Equal(0, cache.Count);
        Assert.Equal(Ten, cache.DefaultTimeToLive);
        Assert.Same(clock, cache.TimeProvider);
    }

    [Fact]
    public void Constructor_WithoutAClock_ShouldUseTheSystemClock()
    {
        var cache = new TtlCache<int, string, Int32WangHasher>(4, TimeSpan.FromHours(1));
        Assert.Same(TimeProvider.System, cache.TimeProvider);

        cache[1] = "a";
        Assert.True(cache.TryGet(1, out string? value));
        Assert.Equal("a", value);
        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.InRange(left, TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
    }

    [Fact]
    public void Constructor_WithTheSystemClockPassedExplicitly_ShouldReportIt()
    {
        var cache = new TtlCache<int, string, Int32WangHasher>(4, Ten, TimeProvider.System);
        Assert.Same(TimeProvider.System, cache.TimeProvider);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_ShouldThrow_WhenCapacityIsBelowOne(int capacity)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new TtlCache<int, int, Int32WangHasher>(capacity, Ten));
        Assert.Equal("capacity", ex.ParamName);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-20_000L)] // -2 ms: negative, and not the infinite sentinel
    public void Constructor_ShouldThrow_WhenTheTtlIsNotPositive(long ticks)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new TtlCache<int, int, Int32WangHasher>(4, TimeSpan.FromTicks(ticks), new ManualTimeProvider()));
        Assert.Equal("defaultTimeToLive", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenTheClockIsNull()
    {
        var ex = Assert.Throws<ArgumentNullException>(
            () => new TtlCache<int, int, Int32WangHasher>(4, Ten, null!));
        Assert.Equal("timeProvider", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldCheckTheClockBeforeTheCapacity()
    {
        Assert.Throws<ArgumentNullException>(() => new TtlCache<int, int, Int32WangHasher>(0, Ten, null!));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Constructor_ShouldThrow_WhenTheClockFrequencyIsNotPositive(long frequency)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new TtlCache<int, int, Int32WangHasher>(4, Ten, new ManualTimeProvider(frequency: frequency)));
        Assert.Equal("timeProvider", ex.ParamName);
    }

    // ---- reads ----------------------------------------------------------------------------------

    [Fact]
    public void Reads_ShouldSeeALiveEntry_AndTreatAnExpiredOneAsAbsent()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";

        clock.Advance(9); // one tick before expiry
        Assert.True(cache.TryGet(1, out string? value));
        Assert.Equal("a", value);
        Assert.True(cache.ContainsKey(1));
        Assert.Equal("a", cache[1]);

        clock.Advance(1); // exactly at expiry: no longer live
        Assert.False(cache.TryGet(1, out value));
        Assert.Null(value);
        Assert.False(cache.ContainsKey(1));
        Assert.Throws<KeyNotFoundException>(() => cache[1]);
        Assert.False(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.Zero, left);

        // Reads change nothing: the expired entry is still resident until a write.
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Reads_ShouldMiss_ForAKeyNeverWritten()
    {
        var (cache, _) = Cache();
        cache[1] = "a";

        Assert.False(cache.TryGet(2, out string? value));
        Assert.Null(value);
        Assert.False(cache.ContainsKey(2));
        Assert.Throws<KeyNotFoundException>(() => cache[2]);
        Assert.False(cache.TryGetTimeToLive(2, out TimeSpan left));
        Assert.Equal(TimeSpan.Zero, left);
    }

    [Fact]
    public void TryGetTimeToLive_ShouldReportTheTimeLeft()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        clock.Advance(3);

        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.FromTicks(7), left);
    }

    [Fact]
    public void TryGetTimeToLive_ShouldRoundUp_SoALiveEntryNeverReportsZero()
    {
        // 3 clock ticks a second: one clock tick is a third of a second, 3,333,333.3 TimeSpan ticks.
        var clock = new ManualTimeProvider(frequency: 3);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, TimeSpan.FromSeconds(1), clock);
        cache[1] = 1;
        clock.Advance(2);

        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.FromTicks(3_333_334), left);
    }

    [Fact]
    public void TryGetTimeToLive_ShouldReportInfinite_ForAnEntryThatNeverExpires()
    {
        var (cache, clock) = Cache();
        cache.AddOrUpdate(1, "a", Timeout.InfiniteTimeSpan);
        clock.Advance(long.MaxValue / 2);

        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(Timeout.InfiniteTimeSpan, left);
        Assert.True(cache.ContainsKey(1));
    }

    // ---- time conversions at their limits ---------------------------------------------------------

    [Fact]
    public void InfiniteDefaultTtl_ShouldNeverExpire()
    {
        var clock = new ManualTimeProvider();
        var cache = new TtlCache<int, int, Int32WangHasher>(4, Timeout.InfiniteTimeSpan, clock);
        cache[1] = 1;
        clock.Now = long.MaxValue - 1;

        Assert.True(cache.ContainsKey(1));
        Assert.Equal(0, cache.RemoveExpired());
        Assert.Equal(Timeout.InfiniteTimeSpan, cache.DefaultTimeToLive);
    }

    [Theory]
    [InlineData(long.MaxValue)]           // TimeSpan.MaxValue: about 9.2e20 clock ticks
    [InlineData(184_467_440_737_095_517)] // about 584 years: 2^64 + 84 clock ticks
    public void ATtlTooLongForTheClock_ShouldBeTreatedAsInfinite(long timeSpanTicks)
    {
        // Neither fits in a long at a nanosecond clock. Cut to 64 bits, the second would be 84 ticks and
        // expire almost at once; the first would be -100, which the overflow check on the expiry also catches.
        TimeSpan ttl = TimeSpan.FromTicks(timeSpanTicks);
        var clock = new ManualTimeProvider(frequency: 1_000_000_000);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, ttl, clock);
        cache[1] = 1;                 // the default time-to-live
        cache.AddOrUpdate(2, 2, ttl); // the same, named by the write
        clock.Advance(84);

        foreach (int key in new[] { 1, 2 })
        {
            Assert.True(cache.TryGetTimeToLive(key, out TimeSpan left));
            Assert.Equal(Timeout.InfiniteTimeSpan, left);
        }
    }

    [Fact]
    public void AnExpiryPastTheEndOfTheClock_ShouldSaturateToNever()
    {
        var clock = new ManualTimeProvider(start: long.MaxValue - 5);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, Ten, clock);
        cache[1] = 1; // long.MaxValue - 5 + 10 overflows

        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(Timeout.InfiniteTimeSpan, left);
    }

    [Fact]
    public void AnExpiryOnANegativeClock_ShouldNotBeMistakenForOverflow()
    {
        var clock = new ManualTimeProvider(start: -100);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, Ten, clock);
        cache[1] = 1;

        clock.Advance(9);
        Assert.True(cache.ContainsKey(1));
        clock.Advance(1);
        Assert.False(cache.ContainsKey(1));
    }

    [Fact]
    public void TheTimeLeft_ShouldSaturateAtTimeSpanMaxValue()
    {
        // One clock tick a second: TimeSpan.MaxValue is ~9.2e11 ticks, finite, and converting it back
        // rounds up past TimeSpan.MaxValue.Ticks.
        var clock = new ManualTimeProvider(frequency: 1);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, TimeSpan.MaxValue, clock);
        cache[1] = 1;

        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.MaxValue, left);
    }

    [Fact]
    public void ASubTickTtl_ShouldRoundUpToOneClockTick()
    {
        // 1 TimeSpan tick on a 1 kHz clock is a ten-thousandth of a clock tick; it must still live for one.
        var clock = new ManualTimeProvider(frequency: 1_000);
        var cache = new TtlCache<int, int, Int32WangHasher>(4, TimeSpan.FromTicks(1), clock);
        cache[1] = 1;

        Assert.True(cache.ContainsKey(1));
        clock.Advance(1);
        Assert.False(cache.ContainsKey(1));
    }

    // ---- writes ---------------------------------------------------------------------------------

    [Fact]
    public void AddOrUpdate_ShouldOverwrite_AndRestartTheTtl()
    {
        var (cache, clock) = Cache();
        cache.AddOrUpdate(1, "a");
        clock.Advance(8);
        cache.AddOrUpdate(1, "b");

        Assert.Equal(1, cache.Count);
        Assert.Equal("b", cache[1]);
        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(Ten, left);

        clock.Advance(9);
        Assert.Equal("b", cache[1]);
        clock.Advance(1);
        Assert.False(cache.ContainsKey(1));
    }

    [Fact]
    public void AddOrUpdate_WithATtl_ShouldUseIt()
    {
        var (cache, clock) = Cache();
        cache.AddOrUpdate(1, "a", TimeSpan.FromTicks(3));
        cache.AddOrUpdate(2, "b", TimeSpan.FromTicks(30));

        clock.Advance(3);
        Assert.False(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(2));
        clock.Advance(26);
        Assert.True(cache.ContainsKey(2));
        clock.Advance(1);
        Assert.False(cache.ContainsKey(2));
    }

    [Fact]
    public void Indexer_Set_ShouldUseTheDefaultTtl()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        cache[1] = "b";

        Assert.Equal("b", cache[1]);
        clock.Advance(10);
        Assert.False(cache.ContainsKey(1));
    }

    [Fact]
    public void TryAdd_ShouldRefuseALiveKey_AndLeaveItUnchanged()
    {
        var (cache, clock) = Cache();
        Assert.True(cache.TryAdd(1, "a"));
        clock.Advance(5);

        Assert.False(cache.TryAdd(1, "b"));
        Assert.False(cache.TryAdd(1, "c", TimeSpan.FromTicks(100)));
        Assert.Equal("a", cache[1]);
        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.FromTicks(5), left);
    }

    [Fact]
    public void TryAdd_ShouldAcceptAnExpiredKey()
    {
        var (cache, clock) = Cache();
        cache.TryAdd(1, "a");
        clock.Advance(10);

        Assert.True(cache.TryAdd(1, "b", TimeSpan.FromTicks(4)));
        Assert.Equal("b", cache[1]);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan left));
        Assert.Equal(TimeSpan.FromTicks(4), left);
    }

    [Fact]
    public void Add_ShouldThrow_ForALiveKey()
    {
        var (cache, _) = Cache();
        cache.Add(1, "a");
        cache.Add(2, "b", TimeSpan.FromTicks(3));

        Assert.Throws<ArgumentException>(() => cache.Add(1, "x"));
        Assert.Throws<ArgumentException>(() => cache.Add(2, "y", Ten));
        Assert.Equal("a", cache[1]);
        Assert.Equal("b", cache[2]);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public void PerWriteTtl_ShouldBeValidated_BeforeAnythingChanges(long ticks)
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        clock.Advance(10); // 1 has expired; a write that got as far as purging would remove it
        var ttl = TimeSpan.FromTicks(ticks);

        Assert.Equal("timeToLive", Assert.Throws<ArgumentOutOfRangeException>(() => cache.AddOrUpdate(2, "b", ttl)).ParamName);
        Assert.Equal("timeToLive", Assert.Throws<ArgumentOutOfRangeException>(() => cache.TryAdd(2, "b", ttl)).ParamName);
        Assert.Equal("timeToLive", Assert.Throws<ArgumentOutOfRangeException>(() => cache.Add(2, "b", ttl)).ParamName);

        Assert.Equal(1, cache.Count);
        Assert.False(cache.ContainsKey(2));
    }

    [Fact]
    public void Writes_ShouldPurgeExpiredEntries()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        cache[2] = "b";
        clock.Advance(10);
        Assert.Equal(2, cache.Count); // expired, but resident until a write

        cache[3] = "c";
        Assert.Equal(1, cache.Count);
    }

    // ---- removal --------------------------------------------------------------------------------

    [Fact]
    public void Remove_ShouldReturnTheValue_OfALiveEntry()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        cache[2] = "b";

        Assert.True(cache.Remove(1, out string? value));
        Assert.Equal("a", value);
        Assert.True(cache.Remove(2));
        Assert.Equal(0, cache.Count);

        Assert.False(cache.Remove(1, out value));
        Assert.Null(value);
        Assert.False(cache.Remove(3));
    }

    [Fact]
    public void Remove_ShouldTreatAnExpiredKeyAsAbsent_AndPurgeIt()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        clock.Advance(10);

        Assert.False(cache.Remove(1, out string? value));
        Assert.Null(value);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void RemovedSlots_ShouldBeReused()
    {
        var (cache, _) = Cache(capacity: 2);
        for (int round = 0; round < 10; round++)
        {
            cache[round] = "x";
            cache[round + 100] = "y";
            Assert.True(cache.Remove(round));
            Assert.True(cache.Remove(round + 100));
        }
        Assert.Equal(0, cache.Count);
        cache[1] = "a";
        cache[2] = "b";
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void RemoveExpired_ShouldRemoveOnlyExpiredEntries_AndCountThem()
    {
        var (cache, clock) = Cache(capacity: 8);
        cache[1] = "a";                                // expires at 10
        cache.AddOrUpdate(2, "b", TimeSpan.FromTicks(4)); // expires at 4, in the heap
        cache.AddOrUpdate(3, "c", TimeSpan.FromTicks(20)); // expires at 20
        Assert.Equal(0, cache.RemoveExpired());

        clock.Advance(10);
        Assert.Equal(2, cache.RemoveExpired());
        Assert.Equal(1, cache.Count);
        Assert.True(cache.ContainsKey(3));
        Assert.Equal(0, cache.RemoveExpired());
    }

    [Fact]
    public void Clear_ShouldEmptyTheCache_AndLeaveItUsable()
    {
        var (cache, _) = Cache(capacity: 3);
        cache[1] = "a";
        cache.AddOrUpdate(2, "b", TimeSpan.FromTicks(2));
        cache[3] = "c";

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.False(cache.ContainsKey(1));
        Assert.False(cache.ContainsKey(2));

        cache[4] = "d";
        cache[5] = "e";
        cache[6] = "f";
        cache[7] = "g"; // full again: evicts 4
        Assert.Equal(3, cache.Count);
        Assert.False(cache.ContainsKey(4));
        Assert.True(cache.ContainsKey(7));
    }

    [Fact]
    public void Clear_OnAnEmptyCache_ShouldDoNothing()
    {
        var (cache, _) = Cache();
        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void RemovedValues_ShouldNotBeRetained()
    {
        var clock = new ManualTimeProvider();
        var cache = new TtlCache<int, object, Int32WangHasher>(4, Ten, clock);
        WeakReference removed = Fill(cache, 1);
        WeakReference expired = Fill(cache, 2);
        cache.Remove(1);
        clock.Advance(10);
        cache.RemoveExpired();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(removed.IsAlive);
        Assert.False(expired.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Fill(TtlCache<int, object, Int32WangHasher> cache, int key)
    {
        var value = new object();
        cache[key] = value;
        return new WeakReference(value);
    }

    // ---- keys -----------------------------------------------------------------------------------

    [Fact]
    public void TheDefaultKey_ShouldBeAnOrdinaryKey()
    {
        var (cache, clock) = Cache();
        cache[0] = "zero";
        Assert.True(cache.ContainsKey(0));
        Assert.Equal("zero", cache[0]);

        clock.Advance(10);
        Assert.False(cache.ContainsKey(0));
        Assert.True(cache.TryAdd(0, "again"));
        Assert.True(cache.Remove(0));
    }

    [Fact]
    public void ANullKey_ShouldNeverReachTheHasher()
    {
        var clock = new ManualTimeProvider();
        var cache = new TtlCache<string, int, NullRejectingStringHasher>(4, Ten, clock);
        cache[null!] = 1;
        cache["a"] = 2;

        Assert.True(cache.TryGet(null!, out int value));
        Assert.Equal(1, value);
        Assert.True(cache.TryGetTimeToLive(null!, out _));
        Assert.True(cache.Remove(null!));
        Assert.False(cache.ContainsKey(null!));
        Assert.Equal(2, cache["a"]);
    }

    [Fact]
    public void CollidingKeys_ShouldStayDistinct()
    {
        var clock = new ManualTimeProvider();
        var cache = new TtlCache<int, int, CacheCollidingHasher>(16, Ten, clock);
        for (int i = 0; i < 16; i++)
            cache[i] = i * 10;
        for (int i = 0; i < 16; i++)
            Assert.Equal(i * 10, cache[i]);

        Assert.True(cache.Remove(7));
        Assert.False(cache.ContainsKey(7));
        Assert.Equal(80, cache[8]);
    }
}
