using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;
using Celerity.Hashing;

// TtlCache<int, int, ...> vs the time-to-live cache a caller writes today when the BCL offers none: a
// Dictionary of (value, expiry) plus a PriorityQueue of expiries that says what to drop next. The queue
// cannot change a priority, so every write pushes an entry and an overwrite leaves the old one behind as a
// stale entry, skipped when it reaches the top. TtlCache appends each write to a write-ordered list (with one
// time-to-live, every write) and relinks an overwritten entry in place, so nothing goes stale; its heap for
// out-of-order expiries is unused by these arms. Both sides read the same clock the same number of times per
// operation, drop expired entries before every write, and evict the entry closest to expiry when a new key
// meets a full cache.
//
// Put, Get and GetMissing run on the system clock with a one-hour time-to-live, so nothing expires: Put is
// eviction churn (a stream of fresh keys into a warm cache), Get and GetMissing are hits and misses on a
// warm one. The warm set is min(Capacity, ItemCount) keys, as in LruCacheBenchmark, so at ItemCount 1,000
// the first 24 Puts fill free slots and the other 976 evict; both sides run the same sequence. GetMissing
// probes the next ItemCount keys of a pool of 2^20 distinct keys that are never inserted, from a cursor
// that wraps, so its order repeats only about every million probes: on an Apple M4 the branch predictor
// learned a replayed 1,000-key batch, which measured as a tie. Each arm has its own cursor over the same
// pool. Refresh overwrites resident keys, the write a session or token cache makes on every renewal; it is
// where the hand-roll's queue grows. Expire starts each iteration from an empty cache on a manual clock that
// advances one tick per write, with a time-to-live of half the capacity (512 ticks), so the cache never
// fills: it peaks at 512 of its 1,024 slots. The first 512 writes only insert, and each later write expires
// exactly one older entry instead of evicting (488 of the 1,000 writes at ItemCount 1,000, 99,488 of
// 100,000). The baseline is named `Dictionary_*` so the dashboard classifies it as the BCL reference.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class TtlCacheBenchmark
{
    private const int Capacity = 1024;
    private const int MissPoolSize = 1 << 20;
    private static readonly TimeSpan LongTtl = TimeSpan.FromHours(1);

    // On the manual clock one tick is one TimeSpan tick, so this is half the capacity in ticks.
    private static readonly TimeSpan ShortTtl = TimeSpan.FromTicks(Capacity / 2);

    private int[] hitKeys = null!;      // keys resident in a warm cache (the whole capacity window)
    private int[] missPool = null!;     // distinct keys never inserted, probed ItemCount at a time
    private int[] churnKeys = null!;    // a long stream of fresh keys that forces continuous eviction
    private int[] refreshKeys = null!;  // resident keys in a shuffled order, overwritten one by one

    private int dictionaryMissCursor;
    private int ttlMissCursor;

    private TtlCache<int, int, Int32WangHasher> ttl = null!;
    private DictionaryTtlCache classic = null!;
    private ManualClock clock = null!;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        int warm = Math.Min(Capacity, ItemCount);
        hitKeys = new int[warm];
        churnKeys = new int[ItemCount];
        refreshKeys = new int[ItemCount];

        var rand = new Random(42);
        for (int i = 0; i < warm; i++)
            hitKeys[i] = i + 1; // 1..warm
        for (int i = 0; i < ItemCount; i++)
        {
            // This draw used to fill a replayed miss stream. It stays so refreshKeys keep the sequence the
            // published Refresh figures were measured on.
            _ = rand.Next(int.MaxValue / 2, int.MaxValue);
            // Disjoint from the warm set and all distinct, so an insert can only evict, never update.
            // Same shape as LruCacheBenchmark, so the two stay directly comparable.
            churnKeys[i] = warm + 1 + i;
            refreshKeys[i] = hitKeys[rand.Next(warm)];
        }

        // At least int.MaxValue / 2, far above every key any arm inserts, so every probe misses.
        var missRand = new Random(43);
        var drawn = new HashSet<int>(MissPoolSize);
        missPool = new int[MissPoolSize];
        for (int i = 0; i < MissPoolSize;)
        {
            int key = missRand.Next(int.MaxValue / 2, int.MaxValue);
            if (drawn.Add(key))
                missPool[i++] = key;
        }

        ttl = WarmTtl();
        classic = WarmClassic();
    }

    // Where this invocation's ItemCount misses start in the pool. Moves the cursor one batch on, back to the
    // start before a batch would run past the end.
    private int NextMissBatch(ref int cursor)
    {
        int start = cursor;
        cursor = start + ItemCount > MissPoolSize - ItemCount ? 0 : start + ItemCount;
        return start;
    }

    private TtlCache<int, int, Int32WangHasher> WarmTtl()
    {
        var cache = new TtlCache<int, int, Int32WangHasher>(Capacity, LongTtl);
        foreach (int k in hitKeys)
            cache.AddOrUpdate(k, k);
        return cache;
    }

    private DictionaryTtlCache WarmClassic()
    {
        var cache = new DictionaryTtlCache(Capacity, LongTtl, TimeProvider.System);
        foreach (int k in hitKeys)
            cache.Set(k, k);
        return cache;
    }

    // Put and Refresh mutate the cache, so each rebuilds a warm one per iteration: Put always churns a
    // full window, and Refresh always starts from a queue holding one entry per key.
    [IterationSetup(Targets = new[] { nameof(Dictionary_Put), nameof(Dictionary_Refresh) })]
    public void ResetClassic() => classic = WarmClassic();

    [IterationSetup(Targets = new[] { nameof(TtlCache_Put), nameof(TtlCache_Refresh) })]
    public void ResetTtl() => ttl = WarmTtl();

    // Expire starts from an empty cache on a fresh manual clock each iteration.
    [IterationSetup(Target = nameof(Dictionary_Expire))]
    public void ResetClassicForExpire()
    {
        clock = new ManualClock();
        classic = new DictionaryTtlCache(Capacity, ShortTtl, clock);
    }

    [IterationSetup(Target = nameof(TtlCache_Expire))]
    public void ResetTtlForExpire()
    {
        clock = new ManualClock();
        ttl = new TtlCache<int, int, Int32WangHasher>(Capacity, ShortTtl, clock);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Put")]
    public void Dictionary_Put()
    {
        foreach (int k in churnKeys)
            classic.Set(k, k);
    }

    [Benchmark]
    [BenchmarkCategory("Put")]
    public void TtlCache_Put()
    {
        foreach (int k in churnKeys)
            ttl.AddOrUpdate(k, k);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Get")]
    public long Dictionary_Get()
    {
        long acc = 0;
        foreach (int k in hitKeys)
            if (classic.TryGet(k, out int v)) acc += v;
        return acc;
    }

    [Benchmark]
    [BenchmarkCategory("Get")]
    public long TtlCache_Get()
    {
        long acc = 0;
        foreach (int k in hitKeys)
            if (ttl.TryGet(k, out int v)) acc += v;
        return acc;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("GetMissing")]
    public int Dictionary_GetMissing()
    {
        int misses = 0;
        foreach (int k in missPool.AsSpan(NextMissBatch(ref dictionaryMissCursor), ItemCount))
            if (!classic.TryGet(k, out _)) misses++;
        return misses;
    }

    [Benchmark]
    [BenchmarkCategory("GetMissing")]
    public int TtlCache_GetMissing()
    {
        int misses = 0;
        foreach (int k in missPool.AsSpan(NextMissBatch(ref ttlMissCursor), ItemCount))
            if (!ttl.TryGet(k, out _)) misses++;
        return misses;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Refresh")]
    public void Dictionary_Refresh()
    {
        foreach (int k in refreshKeys)
            classic.Set(k, k);
    }

    [Benchmark]
    [BenchmarkCategory("Refresh")]
    public void TtlCache_Refresh()
    {
        foreach (int k in refreshKeys)
            ttl.AddOrUpdate(k, k);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Expire")]
    public void Dictionary_Expire()
    {
        ManualClock c = clock;
        foreach (int k in churnKeys)
        {
            c.Advance();
            classic.Set(k, k);
        }
    }

    [Benchmark]
    [BenchmarkCategory("Expire")]
    public void TtlCache_Expire()
    {
        ManualClock c = clock;
        foreach (int k in churnKeys)
        {
            c.Advance();
            ttl.AddOrUpdate(k, k);
        }
    }

    // A clock that moves only when told to, one TimeSpan tick at a time.
    private sealed class ManualClock : TimeProvider
    {
        private long _now;

        public void Advance() => _now++;

        public override long GetTimestamp() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    // The hand-roll: a Dictionary of (value, expiry) and a PriorityQueue of (key, expiry). The queue cannot
    // update or remove an entry, so an overwrite leaves the old one queued; an entry is stale when the
    // dictionary no longer holds that key with that expiry, and is skipped when it reaches the top.
    private sealed class DictionaryTtlCache
    {
        private readonly Dictionary<int, (int Value, long Expiry)> _map;
        private readonly PriorityQueue<int, long> _queue;
        private readonly int _capacity;
        private readonly long _ttlTicks;
        private readonly TimeProvider? _clock;

        public DictionaryTtlCache(int capacity, TimeSpan timeToLive, TimeProvider clock)
        {
            _capacity = capacity;
            _map = new Dictionary<int, (int, long)>(capacity);
            _queue = new PriorityQueue<int, long>(capacity);
            _clock = ReferenceEquals(clock, TimeProvider.System) ? null : clock;
            _ttlTicks = (long)Math.Ceiling(timeToLive.Ticks * (double)clock.TimestampFrequency / TimeSpan.TicksPerSecond);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private long Now() => _clock is null ? Stopwatch.GetTimestamp() : _clock.GetTimestamp();

        public bool TryGet(int key, out int value)
        {
            if (_map.TryGetValue(key, out var entry) && Now() < entry.Expiry)
            {
                value = entry.Value;
                return true;
            }
            value = 0;
            return false;
        }

        public void Set(int key, int value)
        {
            long now = Now();
            while (_queue.TryPeek(out int k, out long expiry) && expiry <= now)
            {
                _queue.Dequeue();
                if (_map.TryGetValue(k, out var e) && e.Expiry == expiry)
                    _map.Remove(k);
            }

            long expires = now + _ttlTicks;
            ref var slot = ref CollectionsMarshal.GetValueRefOrNullRef(_map, key);
            if (Unsafe.IsNullRef(ref slot))
            {
                if (_map.Count == _capacity)
                    EvictOne();
                _map.Add(key, (value, expires));
            }
            else
            {
                slot = (value, expires);
            }
            _queue.Enqueue(key, expires);
        }

        // Drops the live entry closest to expiry, discarding stale queue entries on the way.
        private void EvictOne()
        {
            while (_queue.TryDequeue(out int k, out long expiry))
            {
                if (_map.TryGetValue(k, out var e) && e.Expiry == expiry)
                {
                    _map.Remove(k);
                    return;
                }
            }
        }
    }
}
