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
        // All written at time 0: 30, 50 and 60 arrive in expiry order and go to the list; the other five
        // expire before an earlier write and go to the heap.
        var (cache, clock) = Cache(8);
        long[] ttls = [30, 10, 50, 20, 40, 5, 60, 15];
        for (int i = 0; i < ttls.Length; i++)
            cache.AddOrUpdate(i, i, Ticks(ttls[i]));

        // A purge stops at the first entry in expiry order that is still live, so at each expiry time it
        // removes the entry due then only if that entry comes first. ContainsKey could not tell: it reads one
        // entry's expiry, never the order.
        int remaining = ttls.Length;
        foreach (long t in ttls.Order())
        {
            clock.Now = t;
            Assert.Equal(1, cache.RemoveExpired());
            Assert.Equal(--remaining, cache.Count);
        }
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
        // List entries 0..7 (expiry 100..107), heap entries 8..15 (written at time 8 with time-to-live 8 down
        // to 1, so expiry 16 down to 9, all earlier than the list).
        for (int i = 0; i < 8; i++)
        {
            cache[i] = i;
            clock.Advance(1);
        }
        for (int i = 8; i < 16; i++)
            cache.AddOrUpdate(i, i, Ticks(16 - i));

        foreach (int key in new[] { 3, 0, 7, 11, 8, 15, 13 })
            Assert.True(cache.Remove(key));
        Assert.Equal(9, cache.Count);

        // The survivors still expire one at a time in expiry order: heap 14, 12, 10 and 9 at times 10, 12,
        // 14 and 15, then list 1, 2, 4, 5 and 6 at 101, 102, 104, 105 and 106. A purge stops at the first
        // live entry in that order, so each survivor goes at its own time only if the removals left it first,
        // and nothing goes at a removed entry's time.
        long[] due = [10, 12, 14, 15, 101, 102, 104, 105, 106];
        int remaining = 9;
        for (long t = 9; t <= 107; t++)
        {
            clock.Now = t;
            int expired = due.Contains(t) ? 1 : 0;
            Assert.Equal(expired, cache.RemoveExpired());
            remaining -= expired;
            Assert.Equal(remaining, cache.Count);
        }
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void RemovingFromTheMiddleOfTheHeap_ShouldMoveTheLastEntryUpWhenItExpiresSooner()
    {
        // One list entry expiring at 1,000, so every write below expires before the list's tail and goes to
        // the heap. Written in this order at time 0, the heap's array is [1, 10, 2, 11, 12, 4, 3].
        var (cache, clock) = Cache(8, ttlTicks: 1_000);
        cache[100] = 100;
        foreach (long ttl in new long[] { 1, 10, 2, 11, 12, 4, 3 })
            cache.AddOrUpdate((int)ttl, 0, Ticks(ttl));

        // Removing 11 leaves a hole under 10. The last entry, 3, fills it and has to move above 10; left below
        // it, 3 is out of reach of a purge that stops at 4.
        Assert.True(cache.Remove(11));
        Assert.Equal(7, cache.Count);

        clock.Now = 3;
        Assert.Equal(3, cache.RemoveExpired()); // 1, 2 and 3
        Assert.Equal(4, cache.Count);           // 4, 10, 12 and the list's 100
    }
}
