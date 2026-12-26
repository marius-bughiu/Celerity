using Celerity.Collections;
using Celerity.Hashing;
using static Celerity.Tests.Collections.ReentrantCallbackHarness;

namespace Celerity.Tests.Collections;

/// <summary>
/// The bounded caches and <see cref="TopKSketch{T, THasher}"/> when their own hasher, a key's <c>Equals</c> or the
/// clock changes them (#763). They share one key index, so they had the same faults: a key stored twice, another key's
/// value returned, or an <see cref="IndexOutOfRangeException"/>. A callback that only uses an entry, and so moves it in
/// the eviction order, is no change: every key keeps its slot.
/// </summary>
public class CacheReentrantCallbackTests
{
    public static TheoryData<string, int> Caches
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (string cache in new[] { "Lru", "Sieve", "Lfu", "TinyLfu", "Ttl", "TopK" })
            {
                data.Add(cache, 4); // full, so an add evicts
                data.Add(cache, 9);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Caches))]
    public void CallbackThatChangesTheCache_ClassKeys(string cache, int capacity)
    {
        Assert.True(Run(() => Create<ClassKey, OneChainHasher<ClassKey>>(cache, capacity), true, hashesBeforeReading: true) > 0);
        Assert.True(Run(() => Create<ClassKey, SpreadHasher<ClassKey>>(cache, capacity), true, hashesBeforeReading: true) > 0);
    }

    [Theory]
    [MemberData(nameof(Caches))]
    public void CallbackThatChangesTheCache_StructKeys(string cache, int capacity)
    {
        Assert.True(Run(() => Create<StructKey, OneChainHasher<StructKey>>(cache, capacity), false, hashesBeforeReading: true) > 0);
        Assert.True(Run(() => Create<StructKey, SpreadHasher<StructKey>>(cache, capacity), false, hashesBeforeReading: true) > 0);
    }

    // The clock runs after the search. The answer must still be about the key that was asked for.
    [Fact]
    public void TtlCache_ClockThatReplacesTheEntry_DoesNotReturnAnotherKeysValue()
    {
        var clock = new ChangingClock();
        var cache = new TtlCache<int, int, Int32Murmur3Hasher>(4, TimeSpan.FromSeconds(10), clock);

        void Arm()
        {
            cache.Clear();
            cache.Add(1, 10, TimeSpan.FromSeconds(5));
            clock.OnRead = () =>
            {
                cache.Remove(1);
                cache.Add(99, 990, TimeSpan.FromSeconds(20));
            };
        }

        Arm();
        Assert.True(cache.TryGet(1, out int value));
        Assert.Equal(10, value);

        Arm();
        Assert.True(cache.TryGetTimeToLive(1, out TimeSpan timeToLive));
        Assert.Equal(TimeSpan.FromSeconds(5), timeToLive);

        // Key 1 expires during the read, and its slot goes to a key that lives longer.
        Arm();
        clock.Advance = TimeSpan.FromSeconds(6);
        Assert.False(cache.ContainsKey(1));
        Assert.True(cache.ContainsKey(99));

        Arm();
        clock.Advance = TimeSpan.FromSeconds(6);
        Assert.False(cache.TryGet(1, out value));
        Assert.Equal(0, value);
    }

    // The clock may write to the very variable the caller passed as `out`.
    [Fact]
    public void TtlCache_ClockThatUsesTheCallersOutVariable_DoesNotReplaceTheAnswer()
    {
        var clock = new ChangingClock();
        var cache = new TtlCache<int, int, Int32Murmur3Hasher>(4, TimeSpan.FromSeconds(10), clock);
        cache.Add(1, 10);
        cache.Add(99, 990);

        int shared = 0;
        clock.OnRead = () => cache.TryGet(99, out shared);

        Assert.True(cache.TryGet(1, out shared));
        Assert.Equal(10, shared);
    }

    private sealed class ChangingClock : TimeProvider
    {
        private long _now;

        public Action? OnRead { get; set; }

        public TimeSpan Advance { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            Action? action = OnRead;
            OnRead = null;
            action?.Invoke();
            if (action is not null)
            {
                _now += Advance.Ticks;
                Advance = TimeSpan.Zero;
            }
            return _now;
        }
    }

    private static Subject Create<TKey, THasher>(string cache, int capacity)
        where TKey : IKey<TKey>
        where THasher : struct, IHashProvider<TKey>
    {
        switch (cache)
        {
            case "Lru":
                {
                    var c = new LruCache<TKey, int, THasher>(capacity);
                    return OfCache(c, () => c.Count, c.TryAdd, c.Add, c.AddOrUpdate, k => c[k], k => (c.TryGet(k, out int v), v),
                        c.ContainsKey, k => c.TryPeek(k, out int v) ? v : -1, k => (c.Remove(k, out int v), v), c.Clear);
                }
            case "Sieve":
                {
                    var c = new SieveCache<TKey, int, THasher>(capacity);
                    return OfCache(c, () => c.Count, c.TryAdd, c.Add, c.AddOrUpdate, k => c[k], k => (c.TryGet(k, out int v), v),
                        c.ContainsKey, k => c.TryPeek(k, out int v) ? v : -1, k => (c.Remove(k, out int v), v), c.Clear);
                }
            case "Lfu":
                {
                    var c = new LfuCache<TKey, int, THasher>(capacity);
                    return OfCache(c, () => c.Count, c.TryAdd, c.Add, c.AddOrUpdate, k => c[k], k => (c.TryGet(k, out int v), v),
                        c.ContainsKey, k => c.TryPeek(k, out int v) ? v : -1, k => (c.Remove(k, out int v), v), c.Clear,
                        k => (c.TryGetFrequency(k, out long f), f));
                }
            case "TinyLfu":
                {
                    var c = new TinyLfuCache<TKey, int, THasher>(capacity);
                    return OfCache(c, () => c.Count, c.TryAdd, c.Add, c.AddOrUpdate, k => c[k], k => (c.TryGet(k, out int v), v),
                        c.ContainsKey, k => c.TryPeek(k, out int v) ? v : -1, k => (c.Remove(k, out int v), v), c.Clear,
                        k => c.GetFrequencyEstimate(k));
                }
            case "Ttl":
                {
                    var c = new TtlCache<TKey, int, THasher>(capacity, TimeSpan.FromSeconds(10), new ManualTimeProvider());
                    return OfCache(c, () => c.Count, c.TryAdd, c.Add, c.AddOrUpdate, k => c[k], k => (c.TryGet(k, out int v), v),
                        c.ContainsKey, k => (c.TryGetTimeToLive(k, out TimeSpan t), t), k => (c.Remove(k, out int v), v), c.Clear);
                }
            default:
                return OfSketch(new TopKSketch<TKey, THasher>(capacity));
        }
    }

    private static Subject OfCache<TKey>(
        IEnumerable<KeyValuePair<TKey, int>> entries,
        Func<int> count,
        Func<TKey, int, bool> tryAdd,
        Action<TKey, int> add,
        Action<TKey, int> addOrUpdate,
        Func<TKey, object?> get,
        Func<TKey, object?> tryGet,
        Func<TKey, bool> contains,
        Func<TKey, object?> peek,
        Func<TKey, object?> remove,
        Action clear,
        Func<TKey, object?>? frequency = null)
        where TKey : IKey<TKey>
    {
        for (int id = 1; id <= 4; id++)
            add(TKey.Create(id), id * 10);
        tryGet(TKey.Create(2));

        var operations = new List<(string, Func<object?>)>();
        foreach (int id in new[] { 0, 1, 3, 4, 50 })
        {
            // Created up front: a class key made of id 0 is not null, so it is hashed like any other.
            TKey key = TKey.Create(id);
            operations.Add(($"TryAdd({id})", () => tryAdd(key, 7)));
            operations.Add(($"Add({id})", () => { add(key, 7); return null; }));
            operations.Add(($"AddOrUpdate({id})", () => { addOrUpdate(key, 7); return null; }));
            operations.Add(($"this[{id}]", () => get(key)));
            operations.Add(($"TryGet({id})", () => tryGet(key)));
            operations.Add(($"ContainsKey({id})", () => contains(key)));
            operations.Add(($"peek({id})", () => peek(key)));
            operations.Add(($"Remove({id})", () => remove(key)));
            if (frequency is not null)
                operations.Add(($"frequency({id})", () => frequency(key)));
        }

        return new Subject(
            () => $"{count()}: {string.Join(", ", entries.Select(e => $"{e.Key}={e.Value} {peek(e.Key)} {frequency?.Invoke(e.Key)} {contains(e.Key)}").ToArray())}",
            () =>
            {
                for (int id = 70; id < 80; id++)
                    tryAdd(TKey.Create(id), id);
            },
            [.. operations],
            [
                ("add 50", true, () => tryAdd(TKey.Create(50), 500)),
                ("add 60", true, () => tryAdd(TKey.Create(60), 600)),
                ("remove 1", true, () => remove(TKey.Create(1))),
                ("replace 3 by 60", true, () => { remove(TKey.Create(3)); tryAdd(TKey.Create(60), 600); }),
                ("clear", true, clear),
                ("clear and refill", true, () => { clear(); add(TKey.Create(3), 33); add(TKey.Create(1), 11); }),
                ("read 1", false, () => tryGet(TKey.Create(1))),
                ("overwrite 3", false, () => addOrUpdate(TKey.Create(3), 333)),
            ]);
    }

    private static Subject OfSketch<TKey, THasher>(TopKSketch<TKey, THasher> sketch)
        where TKey : IKey<TKey>
        where THasher : struct, IHashProvider<TKey>
    {
        for (int id = 1; id <= 4; id++)
            sketch.Add(TKey.Create(id), id);

        object Estimate(TKey key) => (sketch.TryGetCount(key, out long count, out long error), count, error);

        var operations = new List<(string, Func<object?>)>();
        foreach (int id in new[] { 0, 1, 3, 4, 50 })
        {
            TKey key = TKey.Create(id);
            operations.Add(($"Add({id})", () => { sketch.Add(key, 2); return null; }));
            operations.Add(($"TryGetCount({id})", () => Estimate(key)));
        }

        return new Subject(
            () => $"{sketch.Count} {sketch.TotalCount}: "
                + string.Join(", ", sketch.GetTopK().Select(e => $"{e.Element}={e.Count}-{e.Error} {Estimate(e.Element)}").ToArray()),
            () =>
            {
                for (int id = 70; id < 80; id++)
                    sketch.Add(TKey.Create(id));
            },
            [.. operations],
            [
                ("add 50", true, () => sketch.Add(TKey.Create(50))),
                ("add 60", true, () => sketch.Add(TKey.Create(60), 9)),
                ("clear", true, sketch.Clear),
                ("clear and refill", true, () => { sketch.Clear(); sketch.Add(TKey.Create(3)); sketch.Add(TKey.Create(1)); }),
                ("count 3 again", false, () => sketch.Add(TKey.Create(3), 5)),
                ("look up 1", false, () => Estimate(TKey.Create(1))),
            ]);
    }
}
