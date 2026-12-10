using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Expiry-order and eviction coverage for <see cref="TtlCache{TKey, TValue, THasher}"/>: a new key that
/// meets a full cache first gets the slots of expired entries and only then evicts the live entry closest
/// to expiry, which with one time-to-live is the oldest write. Overwrites restart that order, and a
/// per-write time-to-live shorter than an earlier write's (an expiry that arrives out of write order) is
/// honoured too. Each test drives a <see cref="ManualTimeProvider"/>.
/// </summary>
public class TtlCacheEvictionTests
{
    private static (TtlCache<int, int, Int32WangHasher> Cache, ManualTimeProvider Clock) Cache(int capacity, long ttlTicks = 100)
    {
        var clock = new ManualTimeProvider();
        return (new TtlCache<int, int, Int32WangHasher>(capacity, TimeSpan.FromTicks(ttlTicks), clock), clock);
    }

    private static TimeSpan Ticks(long n) => TimeSpan.FromTicks(n);

    [Fact]
    public void WithOneTtl_AFullCache_ShouldEvictTheOldestWrite()
    {
        var (cache, clock) = Cache(3);
        cache[1] = 1; clock.Advance(1);
        cache[2] = 2; clock.Advance(1);
        cache[3] = 3; clock.Advance(1);
        cache[4] = 4; // evicts 1

        Assert.Equal(3, cache.Count);
        Assert.False(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(2));
        Assert.True(cache.ContainsKey(3));
        Assert.True(cache.ContainsKey(4));
    }

    [Fact]
    public void AnOverwrite_ShouldMoveItsEntryToTheBackOfTheEvictionOrder()
    {
        var (cache, clock) = Cache(3);
        cache[1] = 1; clock.Advance(1);
        cache[2] = 2; clock.Advance(1);
        cache[3] = 3; clock.Advance(1);
        cache[1] = 10; clock.Advance(1); // 1 is now the newest write; 2 the oldest
        cache[4] = 4;                    // evicts 2

        Assert.False(cache.ContainsKey(2));
        Assert.Equal(10, cache[1]);
        Assert.True(cache.ContainsKey(3));
        Assert.True(cache.ContainsKey(4));
    }

    [Fact]
    public void AnOverwriteOfTheNewestEntry_ShouldKeepTheOrder()
    {
        var (cache, clock) = Cache(2);
        cache[1] = 1; clock.Advance(1);
        cache[2] = 2; clock.Advance(1);
        cache[2] = 20; clock.Advance(1);
        cache[3] = 3; // evicts 1

        Assert.False(cache.ContainsKey(1));
        Assert.Equal(20, cache[2]);
    }

    [Fact]
    public void ReadsAndPeeks_ShouldNotChangeTheEvictionOrder()
    {
        var (cache, clock) = Cache(2);
        cache[1] = 1; clock.Advance(1);
        cache[2] = 2; clock.Advance(1);
        _ = cache[1];
        cache.TryGet(1, out _);
        cache.ContainsKey(1);
        cache.TryGetTimeToLive(1, out _);
        cache[3] = 3; // still evicts 1: reads are not uses

        Assert.False(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(2));
    }

    [Fact]
    public void AShorterPerWriteTtl_ShouldBeEvictedFirst()
    {
        var (cache, clock) = Cache(3);
        cache[1] = 1;                     // expires 100
        cache[2] = 2;                     // expires 100
        cache.AddOrUpdate(3, 3, Ticks(5)); // expires 5: earlier than the newest write
        clock.Advance(1);
        cache[4] = 4;                     // evicts 3, the closest to expiry, not 1

        Assert.False(cache.ContainsKey(3));
        Assert.True(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(2));
        Assert.True(cache.ContainsKey(4));
    }

    [Fact]
    public void ALongerPerWriteTtl_ShouldOutliveTheDefaultOnes()
    {
        var (cache, clock) = Cache(3);
        cache.AddOrUpdate(1, 1, Ticks(1_000));
        clock.Advance(1);
        cache[2] = 2;
        clock.Advance(1);
        cache[3] = 3;
        clock.Advance(1);
        cache[4] = 4; // evicts 2, whose expiry (101) is the earliest
        cache[5] = 5; // evicts 3

        Assert.True(cache.ContainsKey(1));
        Assert.False(cache.ContainsKey(2));
        Assert.False(cache.ContainsKey(3));
    }

    [Fact]
    public void EvictionAcrossBothOrders_ShouldAlwaysTakeTheEarliestExpiry()
    {
        // Expiries interleave between the in-order list and the out-of-order heap.
        var (cache, _) = Cache(6);
        cache.AddOrUpdate(1, 1, Ticks(50));
        cache.AddOrUpdate(2, 2, Ticks(60));
        cache.AddOrUpdate(3, 3, Ticks(20)); // heap
        cache.AddOrUpdate(4, 4, Ticks(70));
        cache.AddOrUpdate(5, 5, Ticks(40)); // heap
        cache.AddOrUpdate(6, 6, Ticks(65)); // heap

        int[] expectedOrder = [3, 5, 1, 2, 6, 4];
        int next = 100;
        foreach (int victim in expectedOrder)
        {
            Assert.True(cache.ContainsKey(victim));
            cache.AddOrUpdate(next++, 0, Ticks(1_000));
            Assert.False(cache.ContainsKey(victim));
        }
    }

    [Fact]
    public void AFullCacheWithExpiredEntries_ShouldDropThemInsteadOfEvicting()
    {
        var (cache, clock) = Cache(3, ttlTicks: 10);
        cache.AddOrUpdate(1, 1, Ticks(1_000));
        cache[2] = 2;
        cache[3] = 3;
        clock.Advance(10); // 2 and 3 expire

        cache[4] = 4;
        Assert.Equal(2, cache.Count);
        Assert.True(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(4));
    }

    [Fact]
    public void EntriesShouldExpireInExpiryOrder_WhateverTheWriteOrder()
    {
        var (cache, clock) = Cache(8);
        long[] ttls = [30, 10, 50, 20, 40, 5, 60, 15];
        for (int i = 0; i < ttls.Length; i++)
            cache.AddOrUpdate(i, i, Ticks(ttls[i]));

        long previous = 0;
        foreach (long t in ttls.Order())
        {
            clock.Advance(t - previous);
            previous = t;
            for (int i = 0; i < ttls.Length; i++)
                Assert.Equal(ttls[i] > t, cache.ContainsKey(i));
        }
        Assert.Equal(8, cache.RemoveExpired());
    }

    [Fact]
    public void ShorteningAndLengtheningAnEntrysTtl_ShouldReorderIt()
    {
        var (cache, clock) = Cache(4);
        cache.AddOrUpdate(1, 1, Ticks(10));
        cache.AddOrUpdate(2, 2, Ticks(20));
        cache.AddOrUpdate(3, 3, Ticks(30));
        cache.AddOrUpdate(4, 4, Ticks(40));

        cache.AddOrUpdate(4, 4, Ticks(5));   // now first to expire (moves into the heap)
        cache.AddOrUpdate(1, 1, Ticks(100)); // now last (moves to the list's end)
        cache.AddOrUpdate(4, 4, Ticks(25));  // within the heap, later than before

        clock.Advance(20);
        Assert.False(cache.ContainsKey(2));
        Assert.True(cache.ContainsKey(4));
        clock.Advance(5);
        Assert.False(cache.ContainsKey(4));
        Assert.True(cache.ContainsKey(3));
        clock.Advance(5);
        Assert.False(cache.ContainsKey(3));
        Assert.True(cache.ContainsKey(1));
        Assert.Equal(3, cache.RemoveExpired());
    }

    [Fact]
    public void CountNeverExceedsCapacity()
    {
        var (cache, clock) = Cache(4, ttlTicks: 7);
        var rand = new Random(3);
        for (int i = 0; i < 2_000; i++)
        {
            if (rand.Next(3) == 0)
                cache.AddOrUpdate(rand.Next(20), i, Ticks(rand.Next(1, 15)));
            else
                cache[rand.Next(20)] = i;
            clock.Advance(rand.Next(2));
            Assert.InRange(cache.Count, 0, 4);
        }
    }

    [Fact]
    public void CapacityOne_ShouldHoldTheLatestKey()
    {
        var (cache, clock) = Cache(1);
        cache[1] = 1;
        cache.AddOrUpdate(2, 2, Ticks(3));
        Assert.False(cache.ContainsKey(1));
        Assert.Equal(2, cache[2]);

        clock.Advance(3);
        Assert.False(cache.ContainsKey(2));
        cache[3] = 3;
        Assert.Equal(1, cache.Count);
        Assert.Equal(3, cache[3]);
    }

    [Fact]
    public void RemovingFromTheMiddleOfEitherOrder_ShouldKeepTheRestInOrder()
    {
        var (cache, clock) = Cache(16);
        // List entries 0..7 (expiry 100..107), heap entries 8..15 (expiry 8..1, all earlier than the list).
        for (int i = 0; i < 8; i++)
        {
            cache[i] = i;
            clock.Advance(1);
        }
        for (int i = 8; i < 16; i++)
            cache.AddOrUpdate(i, i, Ticks(16 - i));

        foreach (int key in new[] { 3, 0, 7, 11, 8, 15, 13 })
            Assert.True(cache.Remove(key));

        // The survivors still expire in expiry order: heap 14 (2), 12 (4), 10 (6), 9 (7) relative to
        // time 8, then the list.
        int[] heapSurvivors = [14, 12, 10, 9];
        long[] heapExpiry = [10, 12, 14, 15];
        for (int i = 0; i < heapSurvivors.Length; i++)
        {
            clock.Now = heapExpiry[i];
            Assert.False(cache.ContainsKey(heapSurvivors[i]));
            for (int j = i + 1; j < heapSurvivors.Length; j++)
                Assert.True(cache.ContainsKey(heapSurvivors[j]));
        }

        clock.Now = 101;
        Assert.False(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(2));
        Assert.Equal(5, cache.RemoveExpired()); // the four heap entries and 1
        Assert.Equal(4, cache.Count);           // 2, 4, 5, 6
    }
}
