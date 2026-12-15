using System.Collections;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that throws partway through a mutation must leave an open-addressed table consistent (#718).
///
/// <para>
/// Two paths used to corrupt the table. The backward-shift <c>Remove</c> of ten linear-probing types
/// decremented <c>Count</c> and then re-hashed each entry of the cluster while shifting it into the gap, so
/// a throw midway left a duplicated entry, the removed key still enumerated, and <c>Count</c> drifting below
/// the number of entries. <see cref="SwissDictionary{TKey, TValue, THasher}"/> and
/// <see cref="SwissSet{T, THasher}"/> installed their resized (empty) arrays before re-hashing the old
/// entries into them, so a throw lost every entry not yet copied.
/// </para>
///
/// <para>
/// A pure hasher can never throw on a key it has already hashed, so this needs a stateful hasher. The one
/// below throws on its n-th call after being armed. Each trial removes (or adds) one key with n = 1, 2, 3, …
/// until the call completes, and after every attempt it checks the table against a model: a failed call must
/// leave the table exactly as it was, and a completed one must apply exactly its own change. The hash maps
/// keys in runs of six to the same value, so clusters are long, they wrap around the end of the table,
/// and the shift has entries both to move and to skip.
/// </para>
/// </summary>
public class OpenAddressingThrowingHasherTests
{
    private const int KeyCount = 120;

    private sealed class ArmedHasherException : Exception
    {
        public ArmedHasherException() : base("Armed hasher.") { }
    }

    // xUnit runs one class's tests one at a time, but other classes run in parallel on other threads, and
    // only this class uses these hashers; [ThreadStatic] keeps the countdown private to the running test.
    private static class Countdown
    {
        [ThreadStatic]
        private static int s_remaining;

        public static void Arm(int calls) => s_remaining = calls;

        public static void Disarm() => s_remaining = 0;

        public static void Tick()
        {
            if (s_remaining > 0 && --s_remaining == 0)
                throw new ArmedHasherException();
        }
    }

    // Keys 6m … 6m + 5 share every hash bit, so each run of six collides in any table size; the
    // multiplicative spread scatters the runs across the table, including its last slots.
    private static int Spread(long key) => (int)((uint)(key / 6) * 2654435761u);

    private struct CountdownIntHasher : IHashProvider<int>
    {
        public int Hash(int key)
        {
            Countdown.Tick();
            return Spread(key);
        }
    }

    private struct CountdownLongHasher : IHashProvider<long>
    {
        public int Hash(long key)
        {
            Countdown.Tick();
            return Spread(key);
        }
    }

    // One mutation the driver can attempt, and how it changes the model when it completes.
    // Act runs with the hasher armed and reads only the model, never the table, so every hasher call it
    // makes belongs to the operation under test.
    private sealed record Op(Action<int, Dictionary<int, string>> Act, Action<Dictionary<int, string>, int> Apply);

    // A uniform view of one collection: its contents as (key, canonical value) pairs, a reachability lookup
    // by key, and the ops the driver runs. A set's value is empty, a multiset's is the multiplicity, and a
    // multimap's is its value list in order.
    private sealed class Probe
    {
        public required Func<int> Count { get; init; }
        public required Func<IEnumerable<(int Key, string Value)>> Contents { get; init; }
        public required Func<int, string?> Lookup { get; init; }
        public required IEnumerable Enumerable { get; init; }
        public required Op Add { get; init; }
        public required IReadOnlyList<Op> Removals { get; init; }
    }

    private static string DictValue(int key) => (key * 10 + 1).ToString();

    private static Op SingleRemoval(Func<int, bool> remove) =>
        new((key, _) => Assert.True(remove(key)), (model, key) => model.Remove(key));

    private static Probe ForDictionary<TDict>(
        TDict dict,
        Action<TDict, int, int> add,
        Func<TDict, int, bool> remove,
        Func<TDict, int, (bool Found, int Value)> lookup)
        where TDict : IEnumerable<KeyValuePair<int, int>>, IReadOnlyCollection<KeyValuePair<int, int>>
        => new()
        {
            Count = () => dict.Count,
            Contents = () => dict.Select(kv => (kv.Key, kv.Value.ToString())),
            Lookup = key => lookup(dict, key) is (true, int value) ? value.ToString() : null,
            Enumerable = dict,
            Add = new Op((key, _) => add(dict, key, key * 10 + 1), (model, key) => model.Add(key, DictValue(key))),
            Removals = [SingleRemoval(key => remove(dict, key))],
        };

    private static Probe ForSet<TSet>(TSet set)
        where TSet : ISet<int>
        => new()
        {
            Count = () => ((ICollection<int>)set).Count,
            Contents = () => set.Select(item => (item, "")),
            Lookup = key => set.Contains(key) ? "" : null,
            Enumerable = set,
            Add = new Op((key, _) => Assert.True(set.Add(key)), (model, key) => model.Add(key, "")),
            Removals = [SingleRemoval(key => set.Remove(key))],
        };

    private static Probe ForLongDictionary(LongDictionary<int, CountdownLongHasher> dict) => new()
    {
        Count = () => dict.Count,
        Contents = () => dict.Select(kv => ((int)kv.Key, kv.Value.ToString())),
        Lookup = key => dict.TryGetValue(key, out int value) ? value.ToString() : null,
        Enumerable = dict,
        Add = new Op((key, _) => dict.Add(key, key * 10 + 1), (model, key) => model.Add(key, DictValue(key))),
        Removals = [SingleRemoval(key => dict.Remove(key))],
    };

    private static Probe ForLongSet(LongSet<CountdownLongHasher> set) => new()
    {
        Count = () => set.Count,
        Contents = () => set.Select(item => ((int)item, "")),
        Lookup = key => set.Contains(key) ? "" : null,
        Enumerable = set,
        Add = new Op((key, _) => set.Add(key), (model, key) => model.Add(key, "")),
        Removals = [SingleRemoval(key => set.Remove(key))],
    };

    private static Probe ForMultiSet(CelerityMultiSet<int, CountdownIntHasher> set)
    {
        static void Decrement(Dictionary<int, string> model, int key)
        {
            int count = int.Parse(model[key]) - 1;
            if (count == 0)
                model.Remove(key);
            else
                model[key] = count.ToString();
        }

        return new()
        {
            Count = () => set.Count,
            Contents = () => set.Select(kv => (kv.Key, kv.Value.ToString())),
            Lookup = key => set.GetCount(key) is int count and > 0 ? count.ToString() : null,
            Enumerable = set,
            // Multiplicity 1, 2 or 3, so Remove exercises both the decrement and the slot removal.
            Add = new Op((key, _) => set.Add(key, key % 3 + 1), (model, key) => model.Add(key, (key % 3 + 1).ToString())),
            Removals =
            [
                new Op((key, _) => Assert.True(set.Remove(key)), Decrement),
                new Op((key, _) => Assert.True(set.RemoveAll(key)), (model, key) => model.Remove(key)),
                new Op((key, _) => Assert.NotEqual(0, set.SetCount(key, 0)), (model, key) => model.Remove(key)),
            ],
        };
    }

    private static Probe ForMultiMap(CelerityMultiMap<int, int, CountdownIntHasher> map)
    {
        static List<int> ValuesOf(int key) => Enumerable.Range(0, key % 3 + 1).Select(i => key * 10 + i).ToList();

        static string Join(IEnumerable<int> values) => string.Join(",", values);

        return new()
        {
            Count = () => map.Count,
            Contents = () => map.Select(group => (group.Key, Join(group))),
            Lookup = key => map.TryGetValues(key, out var values) ? Join(values) : null,
            Enumerable = map,
            Add = new Op((key, _) => map.AddRange(key, ValuesOf(key)), (model, key) => model.Add(key, Join(ValuesOf(key)))),
            Removals =
            [
                // Removes the key's last value, so a one-value group exercises the slot removal.
                new Op(
                    (key, model) => Assert.True(map.Remove(key, int.Parse(model[key].Split(',')[^1]))),
                    (model, key) =>
                    {
                        var values = model[key].Split(',');
                        if (values.Length == 1)
                            model.Remove(key);
                        else
                            model[key] = string.Join(",", values[..^1]);
                    }),
                new Op((key, _) => Assert.True(map.RemoveAll(key)), (model, key) => model.Remove(key)),
            ],
        };
    }

    public static TheoryData<string> Collections =>
    [
        "CelerityDictionary", "PooledCelerityDictionary", "IntDictionary", "LongDictionary",
        "CeleritySet", "PooledCeleritySet", "IntSet", "LongSet",
        "CelerityMultiSet", "CelerityMultiMap", "SwissDictionary", "SwissSet",
    ];

    // Small initial capacities, so the adds go through several resizes.
    private static (Probe Probe, IDisposable? Owner) Create(string name) => name switch
    {
        "CelerityDictionary" => (ForDictionary(new CelerityDictionary<int, int, CountdownIntHasher>(4),
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary" => Owned(new PooledCelerityDictionary<int, int, CountdownIntHasher>(4), d =>
            ForDictionary(d, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "IntDictionary" => (ForDictionary(new IntDictionary<int, CountdownIntHasher>(4),
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "LongDictionary" => (ForLongDictionary(new LongDictionary<int, CountdownLongHasher>(4)), null),
        "CeleritySet" => (ForSet(new CeleritySet<int, CountdownIntHasher>(4)), null),
        "PooledCeleritySet" => Owned(new PooledCeleritySet<int, CountdownIntHasher>(4), s => ForSet(s)),
        "IntSet" => (ForSet(new IntSet<CountdownIntHasher>(4)), null),
        "LongSet" => (ForLongSet(new LongSet<CountdownLongHasher>(4)), null),
        "CelerityMultiSet" => (ForMultiSet(new CelerityMultiSet<int, CountdownIntHasher>(4)), null),
        "CelerityMultiMap" => (ForMultiMap(new CelerityMultiMap<int, int, CountdownIntHasher>(4)), null),
        "SwissDictionary" => (ForDictionary(new SwissDictionary<int, int, CountdownIntHasher>(4),
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "SwissSet" => (ForSet(new SwissSet<int, CountdownIntHasher>(4)), null),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static (Probe, IDisposable?) Owned<T>(T owner, Func<T, Probe> probe) where T : IDisposable
        => (probe(owner), owner);

    private static List<int> Shuffle(List<int> list, Random random)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    // Checks the table against the model: the same entries exactly once each (no duplicate, nothing lost),
    // the same Count, and every key reachable by a lookup. Runs with the hasher disarmed.
    private static void AssertMatches(Probe probe, Dictionary<int, string> model, IEnumerable<int> absent, string context)
    {
        int count = probe.Count();
        Assert.True(model.Count == count, $"{context}: Count {count}, expected {model.Count}");

        var contents = probe.Contents().OrderBy(e => e.Key).ToList();
        var expected = model.Select(kv => (kv.Key, kv.Value)).OrderBy(e => e.Key).ToList();
        Assert.True(expected.SequenceEqual(contents),
            $"{context}: enumerated [{string.Join(" ", contents)}], expected [{string.Join(" ", expected)}]");

        foreach (var (key, value) in model)
        {
            string? found = probe.Lookup(key);
            Assert.True(found == value, $"{context}: lookup of {key} gave {found ?? "absent"}, expected {value}");
        }

        foreach (int key in absent)
            Assert.True(probe.Lookup(key) is null, $"{context}: {key} should be absent");
    }

    // Attempts op on key with the hasher armed to throw on its 1st, 2nd, 3rd, … call, until one attempt
    // completes. Returns how many attempts threw after the first hasher call, which hashes the key itself;
    // those throws land inside a shift or a resize.
    private static int AttemptUntilComplete(Probe probe, Dictionary<int, string> model, Op op, int key, List<int> absent, string what, bool expectInvalidation)
    {
        for (int n = 1; ; n++)
        {
            IEnumerator? live = null;
            if (probe.Count() > 0)
            {
                live = probe.Enumerable.GetEnumerator();
                Assert.True(live.MoveNext());
            }

            Countdown.Arm(n);
            bool threw = false;
            try
            {
                op.Act(key, model);
            }
            catch (ArmedHasherException)
            {
                threw = true;
            }
            finally
            {
                Countdown.Disarm();
            }

            try
            {
                if (threw)
                {
                    AssertMatches(probe, model, absent, $"{what}({key}) threw on hasher call {n}");

                    // The first call is the lookup of the key itself and writes nothing. Any later call is made
                    // while the table is being changed, so a live enumerator must have been invalidated.
                    if (expectInvalidation && n >= 2 && live is not null)
                        Assert.Throws<InvalidOperationException>(() => live.MoveNext());
                    continue;
                }
            }
            finally
            {
                (live as IDisposable)?.Dispose();
            }

            op.Apply(model, key);
            AssertMatches(probe, model, absent, $"{what}({key}) completed after {n - 1} failed attempts");
            return Math.Max(0, n - 2);
        }
    }

    [Theory]
    [MemberData(nameof(Collections))]
    public void ThrowingHasher_LeavesTheTableConsistent_ThroughAddsAndRemovals(string name)
    {
        var (probe, owner) = Create(name);
        using var _ = owner;
        var random = new Random(20261215);
        var keys = Shuffle(Enumerable.Range(1, 2 * KeyCount).ToList(), random).Take(KeyCount).ToList();
        var model = new Dictionary<int, string>();
        var absent = new List<int> { 1001, 1002, 1003 };

        // Adds: a throw anywhere, including inside a resize, must leave the table unchanged.
        int deepAddFailures = 0;
        foreach (int key in keys)
            deepAddFailures += AttemptUntilComplete(probe, model, probe.Add, key, absent, "Add", expectInvalidation: false);

        // Removals in a fresh order: each key is taken out by one of the type's removal calls, repeating a
        // multiset decrement or a multimap value removal until the key is gone.
        int deepRemoveFailures = 0;
        foreach (int key in Shuffle(keys.ToList(), random))
        {
            while (model.ContainsKey(key))
            {
                Op op = probe.Removals[random.Next(probe.Removals.Count)];
                deepRemoveFailures += AttemptUntilComplete(probe, model, op, key, absent, "Remove", expectInvalidation: true);
            }
            absent.Add(key);
        }

        Assert.Equal(0, probe.Count());
        Assert.Empty(probe.Contents());

        // The hasher really did throw inside the resizes and the shifts, not only on each key's own lookup.
        Assert.True(deepAddFailures >= KeyCount, $"only {deepAddFailures} add attempts threw inside a resize");
        // Swiss tables remove by tombstone and never re-hash on Remove; the other ten shift.
        if (!name.StartsWith("Swiss", StringComparison.Ordinal))
            Assert.True(deepRemoveFailures >= KeyCount / 2, $"only {deepRemoveFailures} removal attempts threw inside a shift");
    }
}
