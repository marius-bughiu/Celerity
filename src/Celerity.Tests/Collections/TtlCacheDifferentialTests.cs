using Celerity.Collections;
using Celerity.Hashing;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="TtlCache{TKey, TValue, THasher}"/> against a
/// reference built from one <see cref="Dictionary{TKey, TValue}"/> of value and expiry time. CsCheck
/// generates the capacity and a stream of operations (writes with the default or their own
/// time-to-live, adds, reads, removals, purges, clock moves and clears) and asserts after every
/// operation that the two agree on count, on which keys are live, on every live key's value and time
/// left, and on what enumeration yields.
///
/// <para>
/// The reference shares nothing with the cache's two-structure expiry order: it purges by scanning
/// every entry and evicts by scanning for the earliest expiry. Entries whose expiry times tie may be
/// evicted in any order, so when several tie the reference asks which of them the cache dropped,
/// and fails unless it dropped exactly one. Time-to-live values run from one tick to twelve, plus
/// <see cref="Timeout.InfiniteTimeSpan"/>, against a default of five, so writes land both in and out
/// of write order and the clock catches up with them often.
/// </para>
/// </summary>
public class TtlCacheDifferentialTests
{
    private const long Never = long.MaxValue;
    private const long DefaultTicks = 5;

    private sealed class OracleTtl(int capacity)
    {
        private readonly Dictionary<int, (int Value, long Expiry)> _map = new();

        public int Count => _map.Count;

        public bool IsLive(int key, long now, out int value, out long expiry)
        {
            if (_map.TryGetValue(key, out var e) && now < e.Expiry)
            {
                (value, expiry) = e;
                return true;
            }
            value = 0;
            expiry = 0;
            return false;
        }

        public IEnumerable<int> LiveKeys(long now) => _map.Where(p => now < p.Value.Expiry).Select(p => p.Key);

        public int Purge(long now)
        {
            var dead = _map.Where(p => p.Value.Expiry <= now).Select(p => p.Key).ToList();
            foreach (int k in dead)
                _map.Remove(k);
            return dead.Count;
        }

        // Applies a write after the cache has. `dropped` reports whether the cache no longer holds a key.
        public bool Write(int key, int value, long ticks, bool overwrite, long now, Func<int, bool> dropped)
        {
            Purge(now);
            long expiry = ticks == Never ? Never : now + ticks;
            if (_map.ContainsKey(key))
            {
                if (!overwrite)
                    return false;
                _map[key] = (value, expiry);
                return true;
            }

            if (_map.Count == capacity)
            {
                long earliest = _map.Values.Min(e => e.Expiry);
                var tied = _map.Where(p => p.Value.Expiry == earliest).Select(p => p.Key).ToList();
                int victim = tied.Single(dropped);
                _map.Remove(victim);
            }
            _map.Add(key, (value, expiry));
            return true;
        }

        public bool Remove(int key, long now)
        {
            Purge(now);
            return _map.Remove(key);
        }

        public void Clear() => _map.Clear();
    }

    private enum Op { Put, PutTtl, TryAdd, TryAddTtl, TryGet, Remove, RemoveExpired, Advance, Clear }

    // Weighted toward writes and clock moves, so entries expire, get evicted and get rewritten; clear is
    // rare, since it resets everything the script built up.
    private static readonly Gen<Op> GenKind =
        Gen.Int[0, 199].Select(n => n < 45 ? Op.Put
                                  : n < 85 ? Op.PutTtl
                                  : n < 100 ? Op.TryAdd
                                  : n < 115 ? Op.TryAddTtl
                                  : n < 135 ? Op.TryGet
                                  : n < 150 ? Op.Remove
                                  : n < 158 ? Op.RemoveExpired
                                  : n < 199 ? Op.Advance
                                  : Op.Clear);

    // 0 stands for an infinite time-to-live; 1..12 are ticks.
    private static readonly Gen<int> GenTtl = Gen.Int[0, 12];

    // The key span is the capacity plus a margin, so the cache fills and evicts. Key 0 is default(int),
    // kept in range so the default key stays covered.
    private static Gen<(int Capacity, List<(Op Kind, int Key, int Value, int Ttl)> Ops)> GenScript(int minCap, int maxCap, int maxOps)
        => Gen.Int[minCap, maxCap].SelectMany(cap =>
            Gen.Select(GenKind, Gen.Int[0, cap + Math.Max(4, cap / 4)], Gen.Int, GenTtl).List[0, maxOps]
               .Select(ops => (cap, ops)));

    [Fact]
    public void TtlCache_ShouldMatch_AReferenceTtlCache_AtSmallCapacities()
        => RunAgainstOracle<Int32WangHasher>(GenScript(1, 8, 300), iter: 80);

    [Fact]
    public void TtlCache_ShouldMatch_AReferenceTtlCache_AtLargerCapacities()
        => RunAgainstOracle<Int32WangHasher>(GenScript(20, 40, 1_200), iter: 25);

    // Every key shares one chain of the key index, so lookups, evictions and removals all walk it.
    [Fact]
    public void TtlCache_ShouldMatch_AReferenceTtlCache_WhenEveryKeyCollides()
        => RunAgainstOracle<CacheCollidingHasher>(GenScript(1, 12, 300), iter: 40);

    private static void RunAgainstOracle<THasher>(
        Gen<(int Capacity, List<(Op Kind, int Key, int Value, int Ttl)> Ops)> gen, int iter)
        where THasher : struct, IHashProvider<int>
    {
        gen.Sample(script =>
        {
            int capacity = script.Capacity;
            int keySpan = capacity + Math.Max(4, capacity / 4) + 1;
            var clock = new ManualTimeProvider();
            var cache = new TtlCache<int, int, THasher>(capacity, TimeSpan.FromTicks(DefaultTicks), clock);
            var oracle = new OracleTtl(capacity);
            Func<int, bool> dropped = k => !cache.ContainsKey(k);

            foreach (var (kind, key, value, ttl) in script.Ops)
            {
                long ticks = ttl == 0 ? Never : ttl;
                TimeSpan span = ttl == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(ttl);
                long now = clock.Now;

                switch (kind)
                {
                    case Op.Put:
                        cache.AddOrUpdate(key, value);
                        Assert.True(oracle.Write(key, value, DefaultTicks, overwrite: true, now, dropped));
                        break;

                    case Op.PutTtl:
                        cache.AddOrUpdate(key, value, span);
                        Assert.True(oracle.Write(key, value, ticks, overwrite: true, now, dropped));
                        break;

                    case Op.TryAdd:
                    {
                        bool added = cache.TryAdd(key, value);
                        Assert.Equal(oracle.Write(key, value, DefaultTicks, overwrite: false, now, dropped), added);
                        break;
                    }

                    case Op.TryAddTtl:
                    {
                        bool added = cache.TryAdd(key, value, span);
                        Assert.Equal(oracle.Write(key, value, ticks, overwrite: false, now, dropped), added);
                        break;
                    }

                    case Op.TryGet:
                    {
                        bool expected = oracle.IsLive(key, now, out int expectedValue, out _);
                        Assert.Equal(expected, cache.TryGet(key, out int actualValue));
                        Assert.Equal(expected ? expectedValue : 0, actualValue);
                        break;
                    }

                    case Op.Remove:
                    {
                        bool expected = oracle.IsLive(key, now, out int expectedValue, out _);
                        Assert.Equal(expected, cache.Remove(key, out int actualValue));
                        Assert.Equal(expected ? expectedValue : 0, actualValue);
                        Assert.Equal(expected, oracle.Remove(key, now));
                        break;
                    }

                    case Op.RemoveExpired:
                        Assert.Equal(oracle.Purge(now), cache.RemoveExpired());
                        break;

                    case Op.Advance:
                        clock.Advance(value & 3);
                        break;

                    case Op.Clear:
                        cache.Clear();
                        oracle.Clear();
                        break;
                }

                // Full-state agreement after every operation.
                now = clock.Now;
                Assert.Equal(oracle.Count, cache.Count);
                Assert.True(cache.Count <= capacity);

                for (int k = 0; k < keySpan; k++)
                {
                    bool live = oracle.IsLive(k, now, out int expectedValue, out long expiry);
                    Assert.Equal(live, cache.ContainsKey(k));
                    Assert.Equal(live, cache.TryGet(k, out int actualValue));
                    Assert.Equal(live ? expectedValue : 0, actualValue);
                    Assert.Equal(live, cache.TryGetTimeToLive(k, out TimeSpan left));
                    TimeSpan expectedLeft = !live ? TimeSpan.Zero
                        : expiry == Never ? Timeout.InfiniteTimeSpan
                        : TimeSpan.FromTicks(expiry - now);
                    Assert.Equal(expectedLeft, left);
                }

                var enumerated = new Dictionary<int, int>();
                foreach (var pair in cache)
                    enumerated.Add(pair.Key, pair.Value);
                Assert.Equal(oracle.LiveKeys(now).Order(), enumerated.Keys.Order());
            }
        }, iter: iter);
    }
}
