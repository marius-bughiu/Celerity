using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that throws partway through a write must leave a bounded cache exactly as it was (#718's class).
///
/// <para>
/// <see cref="LruCache{TKey, TValue, THasher}"/>, <see cref="SieveCache{TKey, TValue, THasher}"/> and
/// <see cref="LfuCache{TKey, TValue, THasher}"/> used to hash an inserted key twice: once to look it up, and
/// again to file it in the key index, after the insert had already evicted a victim or taken a free slot. A
/// throw on that second call lost the victim for good, or left <c>Count</c> one above the entries behind it,
/// without invalidating live enumerators. <see cref="TinyLfuCache{TKey, TValue, THasher}"/> and
/// <see cref="TtlCache{TKey, TValue, THasher}"/> already hashed once; they run here as controls.
/// </para>
///
/// <para>
/// The driver runs a seeded script of reads and writes. It attempts each call with the hasher armed to throw
/// on its 1st, 2nd, 3rd, … call until one attempt completes. A twin of the same type, built with the same
/// hasher but driven only by the calls that completed, with the hasher disarmed, is the model. After a failed
/// attempt the cache must equal the twin: <c>Count</c>, the enumeration in order, every key's value, and the
/// frequency state the eviction policy reads. A live enumerator taken before the attempt must either be
/// invalidated or go on to yield exactly the twin's entries. Every call must also make at most one hasher
/// call, so it has nothing left to fail once it starts changing the cache.
/// </para>
/// </summary>
public class CacheThrowingHasherTests
{
    private const int Capacity = 8;
    private const int KeySpan = 30;
    private const int Steps = 600;

    // A uniform view of one cache. Peek reads a key without counting a use. Extra is the per-key state an
    // operation can change beyond the value, or null: LfuCache's frequency, TinyLfuCache's sketch estimate,
    // TtlCache's remaining time to live.
    private sealed class Probe
    {
        public required Func<int> Count { get; init; }
        public required IEnumerable Enumerable { get; init; }
        public required Func<int, (bool Found, int Value)> Peek { get; init; }
        public Func<int, long>? Extra { get; init; }
        public required Action Clear { get; init; }
        public required Action<int, int> TryAdd { get; init; }
        public required Action<int, int> Add { get; init; }
        public required Action<int, int> AddOrUpdate { get; init; }
        public required Action<int, int> IndexerSet { get; init; }
        public required Action<int> IndexerGet { get; init; }
        public required Action<int> TryGet { get; init; }
        public required Action<int> Remove { get; init; }
        public required Action<int> RemoveWithValue { get; init; }
    }

    public static TheoryData<string> Caches => ["LruCache", "SieveCache", "LfuCache", "TinyLfuCache", "TtlCache"];

    private static Probe Create(string name) => name switch
    {
        "LruCache" => ForLru(new LruCache<int, int, ArmableIntHasher>(Capacity)),
        "SieveCache" => ForSieve(new SieveCache<int, int, ArmableIntHasher>(Capacity)),
        "LfuCache" => ForLfu(new LfuCache<int, int, ArmableIntHasher>(Capacity)),
        "TinyLfuCache" => ForTinyLfu(new TinyLfuCache<int, int, ArmableIntHasher>(Capacity)),
        "TtlCache" => ForTtl(new TtlCache<int, int, ArmableIntHasher>(Capacity, TimeSpan.FromSeconds(10), new ManualTimeProvider())),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static Probe ForLru(LruCache<int, int, ArmableIntHasher> c) => new()
    {
        Count = () => c.Count,
        Enumerable = c,
        Peek = key => (c.TryPeek(key, out int value), value),
        Clear = c.Clear,
        TryAdd = (key, value) => c.TryAdd(key, value),
        Add = (key, value) => AddOrDuplicate(() => c.Add(key, value)),
        AddOrUpdate = c.AddOrUpdate,
        IndexerSet = (key, value) => c[key] = value,
        IndexerGet = key => GetOrMissing(() => c[key]),
        TryGet = key => c.TryGet(key, out _),
        Remove = key => c.Remove(key),
        RemoveWithValue = key => c.Remove(key, out _),
    };

    private static Probe ForSieve(SieveCache<int, int, ArmableIntHasher> c) => new()
    {
        Count = () => c.Count,
        Enumerable = c,
        Peek = key => (c.TryPeek(key, out int value), value),
        Clear = c.Clear,
        TryAdd = (key, value) => c.TryAdd(key, value),
        Add = (key, value) => AddOrDuplicate(() => c.Add(key, value)),
        AddOrUpdate = c.AddOrUpdate,
        IndexerSet = (key, value) => c[key] = value,
        IndexerGet = key => GetOrMissing(() => c[key]),
        TryGet = key => c.TryGet(key, out _),
        Remove = key => c.Remove(key),
        RemoveWithValue = key => c.Remove(key, out _),
    };

    private static Probe ForLfu(LfuCache<int, int, ArmableIntHasher> c) => new()
    {
        Count = () => c.Count,
        Enumerable = c,
        Peek = key => (c.TryPeek(key, out int value), value),
        Extra = key => c.TryGetFrequency(key, out long frequency) ? frequency : -1,
        Clear = c.Clear,
        TryAdd = (key, value) => c.TryAdd(key, value),
        Add = (key, value) => AddOrDuplicate(() => c.Add(key, value)),
        AddOrUpdate = c.AddOrUpdate,
        IndexerSet = (key, value) => c[key] = value,
        IndexerGet = key => GetOrMissing(() => c[key]),
        TryGet = key => c.TryGet(key, out _),
        Remove = key => c.Remove(key),
        RemoveWithValue = key => c.Remove(key, out _),
    };

    private static Probe ForTinyLfu(TinyLfuCache<int, int, ArmableIntHasher> c) => new()
    {
        Count = () => c.Count,
        Enumerable = c,
        Peek = key => (c.TryPeek(key, out int value), value),
        Extra = key => c.GetFrequencyEstimate(key),
        Clear = c.Clear,
        TryAdd = (key, value) => c.TryAdd(key, value),
        Add = (key, value) => AddOrDuplicate(() => c.Add(key, value)),
        AddOrUpdate = c.AddOrUpdate,
        IndexerSet = (key, value) => c[key] = value,
        IndexerGet = key => GetOrMissing(() => c[key]),
        TryGet = key => c.TryGet(key, out _),
        Remove = key => c.Remove(key),
        RemoveWithValue = key => c.Remove(key, out _),
    };

    // The clock never moves, so no entry expires and no write purges: the cache evicts by expiry order alone.
    // Its reads change nothing, so TryGet is its peek.
    private static Probe ForTtl(TtlCache<int, int, ArmableIntHasher> c) => new()
    {
        Count = () => c.Count,
        Enumerable = c,
        Peek = key => (c.TryGet(key, out int value), value),
        Extra = key => c.TryGetTimeToLive(key, out TimeSpan ttl) ? ttl.Ticks : -1,
        Clear = c.Clear,
        TryAdd = (key, value) => c.TryAdd(key, value),
        Add = (key, value) => AddOrDuplicate(() => c.Add(key, value)),
        AddOrUpdate = c.AddOrUpdate,
        IndexerSet = (key, value) => c[key] = value,
        IndexerGet = key => GetOrMissing(() => c[key]),
        TryGet = key => c.TryGet(key, out _),
        Remove = key => c.Remove(key),
        RemoveWithValue = key => c.Remove(key, out _),
    };

    // Add on a resident key and the indexer getter on a missing one throw by contract; those calls complete.
    private static void AddOrDuplicate(Action add)
    {
        try
        {
            add();
        }
        catch (ArgumentException)
        {
        }
    }

    private static void GetOrMissing(Func<int> get)
    {
        try
        {
            _ = get();
        }
        catch (KeyNotFoundException)
        {
        }
    }

    // One step of the script: a call and the key and value it uses. Writes outnumber the rest, so the cache is
    // usually full and most inserts evict.
    private static Action<Probe> PickStep(Random random, int step, out string what)
    {
        int key = random.Next(KeySpan);
        int value = step * 100 + key;
        int roll = random.Next(100);
        if (roll == 99)
        {
            what = "Clear()";
            return p => p.Clear();
        }

        (string name, Action<Probe> act) = roll switch
        {
            < 15 => ("TryAdd", (Action<Probe>)(p => p.TryAdd(key, value))),
            < 25 => ("Add", p => p.Add(key, value)),
            < 40 => ("AddOrUpdate", p => p.AddOrUpdate(key, value)),
            < 50 => ("IndexerSet", p => p.IndexerSet(key, value)),
            < 60 => ("IndexerGet", p => p.IndexerGet(key)),
            < 72 => ("TryGet", p => p.TryGet(key)),
            < 84 => ("Remove", p => p.Remove(key)),
            _ => ("RemoveWithValue", p => p.RemoveWithValue(key)),
        };
        what = $"{name}({key})";
        return act;
    }

    private static List<KeyValuePair<int, int>> Entries(IEnumerable enumerable) =>
        enumerable.Cast<KeyValuePair<int, int>>().ToList();

    private static string Show(IEnumerable<KeyValuePair<int, int>> entries) =>
        string.Join(" ", entries.Select(e => $"{e.Key}:{e.Value}"));

    // Runs with the hasher disarmed: the lookups below call it too.
    private static void AssertSameAsTwin(Probe cache, Probe twin, string context)
    {
        Assert.True(cache.Count() == twin.Count(), $"{context}: Count {cache.Count()}, expected {twin.Count()}");

        var actual = Entries(cache.Enumerable);
        var expected = Entries(twin.Enumerable);
        Assert.True(expected.SequenceEqual(actual), $"{context}: enumerated [{Show(actual)}], expected [{Show(expected)}]");

        for (int key = 0; key < KeySpan; key++)
        {
            var found = cache.Peek(key);
            var wanted = twin.Peek(key);
            Assert.True(found == wanted, $"{context}: peek of {key} gave {found}, expected {wanted}");
            if (cache.Extra is { } extra)
            {
                long got = extra(key);
                long want = twin.Extra!(key);
                Assert.True(got == want, $"{context}: per-key state of {key} is {got}, expected {want}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Caches))]
    public void ThrowingHasher_LeavesTheCacheAsItWas(string name)
    {
        Probe cache = Create(name);
        Probe twin = Create(name);
        var random = new Random(20261215);
        int failures = 0;

        for (int step = 0; step < Steps; step++)
        {
            Action<Probe> act = PickStep(random, step, out string what);

            for (int n = 1; ; n++)
            {
                IEnumerator? live = null;
                object? first = null;
                if (cache.Count() > 0)
                {
                    live = cache.Enumerable.GetEnumerator();
                    Assert.True(live.MoveNext());
                    first = live.Current;
                }

                HasherCountdown.Arm(n);
                bool threw = false;
                int calls;
                try
                {
                    act(cache);
                }
                catch (ArmedHasherException)
                {
                    threw = true;
                }
                finally
                {
                    calls = HasherCountdown.Disarm();
                }

                try
                {
                    if (threw)
                    {
                        failures++;
                        string context = $"step {step}: {what} threw on hasher call {n}";
                        AssertSameAsTwin(cache, twin, context);

                        // Nothing changed, so the enumerator may be invalidated or not; if it is not, it must go
                        // on to yield exactly the entries it would have.
                        if (live is not null)
                        {
                            var walked = new List<KeyValuePair<int, int>> { (KeyValuePair<int, int>)first! };
                            bool invalidated = false;
                            try
                            {
                                while (live.MoveNext())
                                    walked.Add((KeyValuePair<int, int>)live.Current);
                            }
                            catch (InvalidOperationException)
                            {
                                invalidated = true;
                            }

                            var expected = Entries(twin.Enumerable);
                            Assert.True(invalidated || expected.SequenceEqual(walked),
                                $"{context}: the live enumerator walked [{Show(walked)}], expected [{Show(expected)}]");
                        }

                        continue;
                    }
                }
                finally
                {
                    (live as IDisposable)?.Dispose();
                }

                act(twin);
                AssertSameAsTwin(cache, twin, $"step {step}: {what} completed after {n - 1} failed attempts");

                // The call's one hasher call comes before it changes anything, so no attempt can fail later.
                Assert.True(calls <= 1, $"step {step}: {what} made {calls} hasher calls");
                break;
            }
        }

        // The script really did make the hasher throw, on reads and writes alike.
        Assert.True(failures >= Steps / 2, $"only {failures} attempts threw");
    }
}
