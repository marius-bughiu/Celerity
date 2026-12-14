using System.Collections;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Enumeration coverage for <see cref="TtlCache{TKey, TValue, THasher}"/>: the struct enumerator yields
/// exactly the entries live when it was created, through every interface; reads and overwrites leave
/// it valid, while inserts, evictions, removals and the purge a write runs first invalidate it.
/// </summary>
public class TtlCacheEnumerationTests
{
    private static (TtlCache<int, string, Int32WangHasher> Cache, ManualTimeProvider Clock) Cache(int capacity = 8)
    {
        var clock = new ManualTimeProvider();
        return (new TtlCache<int, string, Int32WangHasher>(capacity, TimeSpan.FromTicks(10), clock), clock);
    }

    private static Dictionary<int, string?> Drain(TtlCache<int, string, Int32WangHasher> cache)
    {
        var seen = new Dictionary<int, string?>();
        foreach (var pair in cache)
            seen.Add(pair.Key, pair.Value);
        return seen;
    }

    [Fact]
    public void Enumeration_ShouldYieldEveryLiveEntryOnce()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        cache[2] = "b";
        cache.AddOrUpdate(3, "c", TimeSpan.FromTicks(2));

        var seen = Drain(cache);
        Assert.Equal(3, seen.Count);
        Assert.Equal("a", seen[1]);
        Assert.Equal("b", seen[2]);
        Assert.Equal("c", seen[3]);
    }

    [Fact]
    public void Enumeration_ShouldSkipExpiredAndFreeSlots()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        cache.AddOrUpdate(2, "b", TimeSpan.FromTicks(3));
        cache[3] = "c";
        cache[4] = "d";
        cache.Remove(3);
        clock.Advance(3); // 2 expires but stays resident

        var seen = Drain(cache);
        Assert.Equal(new[] { 1, 4 }, seen.Keys.Order());
        Assert.Equal(3, cache.Count);
    }

    [Fact]
    public void Enumeration_OfAnEmptyCache_ShouldYieldNothing()
    {
        var (cache, _) = Cache();
        Assert.Empty(Drain(cache));
    }

    [Fact]
    public void Enumeration_ShouldUseTheTimeTheEnumeratorWasCreated()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        clock.Advance(10); // 1 expires after the enumerator was taken

        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current.Key);
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void AnExhaustedEnumerator_ShouldStayExhausted()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
        Assert.Equal(default, enumerator.Current);
        enumerator.Dispose();
    }

    [Fact]
    public void Reset_ShouldRestartTheEnumeration()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        cache[2] = "b";
        var enumerator = cache.GetEnumerator();
        while (enumerator.MoveNext()) { }

        enumerator.Reset();
        int count = 0;
        while (enumerator.MoveNext())
            count++;
        Assert.Equal(2, count);
    }

    [Fact]
    public void TheInterfaceEnumerators_ShouldYieldTheSameEntries()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        cache[2] = "b";

        IEnumerable<KeyValuePair<int, string?>> generic = cache;
        Assert.Equal(Drain(cache), generic.ToDictionary(p => p.Key, p => p.Value));

        IEnumerator nonGeneric = ((IEnumerable)cache).GetEnumerator();
        var keys = new List<int>();
        while (nonGeneric.MoveNext())
            keys.Add(((KeyValuePair<int, string?>)nonGeneric.Current!).Key);
        Assert.Equal(new[] { 1, 2 }, keys.Order());
    }

    [Fact]
    public void ReadsAndOverwrites_ShouldLeaveAnEnumeratorValid()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        cache[2] = "b";
        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        _ = cache[1];
        cache.TryGet(2, out _);
        cache.ContainsKey(3);
        cache.TryGetTimeToLive(1, out _);
        cache.RemoveExpired();                         // nothing expired
        cache[1] = "a2";                               // overwrite with the default TTL
        cache.AddOrUpdate(2, "b2", TimeSpan.FromTicks(1)); // overwrite moving into expiry order's heap
        Assert.False(cache.TryAdd(1, "x"));            // refused add
        Assert.False(cache.Remove(9));                 // missing key

        // None of that invalidated the enumerator: it still advances and resets.
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
        enumerator.Reset();
        Assert.True(enumerator.MoveNext());

        cache.Clear();                                 // not a no-op: invalidates
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void AnOverwrite_ShouldBeVisibleToALiveEnumerator()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        cache[1] = "b";

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current.Value);
    }

    [Fact]
    public void AnInsert_ShouldInvalidateAnEnumerator()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        cache[2] = "b";

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
        Assert.Contains("Collection was modified", ex.Message);
        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    [Fact]
    public void AnEviction_ShouldInvalidateAnEnumerator()
    {
        var (cache, _) = Cache(capacity: 1);
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        cache[2] = "b";

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void ARemoval_ShouldInvalidateAnEnumerator()
    {
        var (cache, _) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        cache.Remove(1);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Theory]
    [InlineData("overwrite")]
    [InlineData("refused add")]
    [InlineData("removal of a missing key")]
    public void ThePurgeAWriteRuns_ShouldInvalidateAnEnumerator(string write)
    {
        var (cache, clock) = Cache();
        cache[1] = "a";                                   // expires at 10
        cache.AddOrUpdate(2, "b", TimeSpan.FromTicks(3)); // expires at 3
        var enumerator = cache.GetEnumerator();           // both live
        clock.Advance(5);                                 // 2 has expired, 1 has not

        // None of these writes inserts, evicts or removes a live entry, which on its own leaves an enumerator
        // valid (ReadsAndOverwrites_ShouldLeaveAnEnumeratorValid). The purge each runs first, which removes 2,
        // is the only thing here that can invalidate it.
        switch (write)
        {
            case "overwrite":
                cache[1] = "a2";
                break;
            case "refused add":
                Assert.False(cache.TryAdd(1, "x"));
                break;
            default:
                Assert.False(cache.Remove(9));
                break;
        }

        Assert.Equal(1, cache.Count);
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void RemoveExpired_ShouldInvalidateAnEnumerator_WhenItRemovesAnEntry()
    {
        var (cache, clock) = Cache();
        cache[1] = "a";
        var enumerator = cache.GetEnumerator();
        clock.Advance(10);

        Assert.Equal(1, cache.RemoveExpired());
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }
}
