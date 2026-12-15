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
/// entries into them, and never put the old ones back, so a throw lost every entry not yet copied.
/// </para>
///
/// <para>
/// A pure hasher can never throw on a key it has already hashed, so this needs a stateful hasher. The one
/// below throws on its n-th call after being armed. Each trial removes (or adds) one key with n = 1, 2, 3, …
/// until the call completes, and after every attempt it checks the table against a model. A failed call must
/// leave the contents, <c>Count</c> and the multiplicity or value total as they were, though an entry may now
/// sit in another slot. A completed call must apply exactly its own change. The hash maps keys in runs of six
/// to the same value, so clusters are long and the shift has entries both to move and to skip. A second test
/// builds a cluster that wraps past the end of the table, and throws inside the shift that crosses it. A third
/// makes a Swiss rebuild fail from each of its callers, and also checks the threshold and a live enumerator.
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
    // multiplicative spread scatters the runs across the table, including its last slots. Keys from
    // WrapBase up all hash to -1, which every one of these tables masks to its last slot.
    private const int WrapBase = 1 << 20;

    private static int Spread(long key) => key >= WrapBase ? -1 : (int)((uint)(key / 6) * 2654435761u);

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

        // A multiset's TotalCount or a multimap's ValueCount, and what each model value adds to it; null for
        // the other types.
        public Func<long>? Total { get; init; }
        public Func<string, long>? Weight { get; init; }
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
            Total = () => set.TotalCount,
            Weight = value => long.Parse(value),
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
            Total = () => map.ValueCount,
            Weight = value => value.Split(',').Length,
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

    // The ten types whose Remove shifts the rest of the cluster back.
    public static TheoryData<string> ShiftingCollections =>
    [
        "CelerityDictionary", "PooledCelerityDictionary", "IntDictionary", "LongDictionary",
        "CeleritySet", "PooledCeleritySet", "IntSet", "LongSet",
        "CelerityMultiSet", "CelerityMultiMap",
    ];

    // Small initial capacities by default, so the adds go through several resizes.
    private static (Probe Probe, IDisposable? Owner) Create(string name, int capacity = 4) => name switch
    {
        "CelerityDictionary" => (ForDictionary(new CelerityDictionary<int, int, CountdownIntHasher>(capacity),
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary" => Owned(new PooledCelerityDictionary<int, int, CountdownIntHasher>(capacity), d =>
            ForDictionary(d, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "IntDictionary" => (ForDictionary(new IntDictionary<int, CountdownIntHasher>(capacity),
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "LongDictionary" => (ForLongDictionary(new LongDictionary<int, CountdownLongHasher>(capacity)), null),
        "CeleritySet" => (ForSet(new CeleritySet<int, CountdownIntHasher>(capacity)), null),
        "PooledCeleritySet" => Owned(new PooledCeleritySet<int, CountdownIntHasher>(capacity), s => ForSet(s)),
        "IntSet" => (ForSet(new IntSet<CountdownIntHasher>(capacity)), null),
        "LongSet" => (ForLongSet(new LongSet<CountdownLongHasher>(capacity)), null),
        "CelerityMultiSet" => (ForMultiSet(new CelerityMultiSet<int, CountdownIntHasher>(capacity)), null),
        "CelerityMultiMap" => (ForMultiMap(new CelerityMultiMap<int, int, CountdownIntHasher>(capacity)), null),
        "SwissDictionary" or "SwissSet" => (CreateSwiss(name, capacity).Probe, null),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    // A Swiss table's probe, with the calls that rebuild it outside Add. EnsureCapacity(0) never resizes; it
    // only reports the threshold, the entry count at which the next Add grows the table.
    private static (Probe Probe, Func<int> Threshold, Action<int> EnsureCapacity, Action TrimExcess) CreateSwiss(string name, int capacity)
    {
        if (name == "SwissSet")
        {
            var set = new SwissSet<int, CountdownIntHasher>(capacity);
            return (ForSet(set), () => set.EnsureCapacity(0), c => set.EnsureCapacity(c), set.TrimExcess);
        }

        var dict = new SwissDictionary<int, int, CountdownIntHasher>(capacity);
        return (ForDictionary(dict, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)),
            () => dict.EnsureCapacity(0), c => dict.EnsureCapacity(c), dict.TrimExcess);
    }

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

        if (probe.Total is { } total)
        {
            long actualTotal = total();
            long expectedTotal = model.Values.Sum(probe.Weight!);
            Assert.True(actualTotal == expectedTotal, $"{context}: total {actualTotal}, expected {expectedTotal}");
        }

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

    // A shift that crosses the end of the table, for the ten types that shift. Keys 1 … 5 hash to 0 and take
    // slots 0 … 4. Six keys from WrapBase hash to the last slot, so the first takes it and the other five wrap
    // past keys 1 … 5 into slots 5 … 9. Removing the first key starts the shift on the last slot: it walks
    // across slot 0 and skips keys 1 … 5, each at its home, then moves the next key back over the end. The
    // countdown throws at each step: six times with the gap still on the last slot, and once more just after
    // that move. That failed attempt leaves the removed key at slot 5, so the attempt after it completes from
    // there. A shift that never crossed the end would throw fewer than seven times. The initial capacity is
    // large enough that no resize rebuilds this layout.
    [Theory]
    [MemberData(nameof(ShiftingCollections))]
    public void ThrowingHasher_LeavesTheTableConsistent_WhenTheShiftCrossesTheEnd(string name)
    {
        var (probe, owner) = Create(name, capacity: 64);
        using var _ = owner;
        var model = new Dictionary<int, string>();
        var absent = new List<int> { 1001, 1002, 1003 };
        int[] atSlotZero = [1, 2, 3, 4, 5];
        int[] wrapping = Enumerable.Range(WrapBase, 6).ToArray();

        foreach (int key in atSlotZero.Concat(wrapping))
            AttemptUntilComplete(probe, model, probe.Add, key, absent, "Add", expectInvalidation: false);

        // The last removal op takes the whole key out in one call, so it is the call that shifts.
        int deep = AttemptUntilComplete(probe, model, probe.Removals[^1], wrapping[0], absent, "Remove", expectInvalidation: true);
        absent.Add(wrapping[0]);
        Assert.True(deep >= 7, $"removing {wrapping[0]} threw inside the shift only {deep} times; crossing the end takes seven");

        foreach (int key in wrapping.Skip(1).Concat(atSlotZero))
        {
            AttemptUntilComplete(probe, model, probe.Removals[^1], key, absent, "Remove", expectInvalidation: true);
            absent.Add(key);
        }

        Assert.Equal(0, probe.Count());
        Assert.Empty(probe.Contents());
    }

    // A Swiss rebuild from each caller of Resize(int): an Add that has used up the growth budget, EnsureCapacity
    // growing the table, and TrimExcess shrinking it.
    public static TheoryData<string, string> SwissRebuilds => new()
    {
        { "SwissDictionary", "Add" }, { "SwissDictionary", "EnsureCapacity" }, { "SwissDictionary", "TrimExcess" },
        { "SwissSet", "Add" }, { "SwissSet", "EnsureCapacity" }, { "SwissSet", "TrimExcess" },
    };

    private static int KeyOf(object? item) => item is KeyValuePair<int, int> pair ? pair.Key : (int)item!;

    // A rebuild that fails must leave a Swiss table exactly as it was: besides the contents and Count, the
    // threshold, and a live enumerator, which must go on to yield every other entry once, because nothing it
    // walks has changed. A rebuild that completes must invalidate the enumerator and resize the table.
    [Theory]
    [MemberData(nameof(SwissRebuilds))]
    public void ThrowingHasher_LeavesASwissTableAsItWas_WhenARebuildFails(string name, string rebuild)
    {
        // TrimExcess starts from a table far larger than its entries need, so it has room to shrink.
        var (probe, threshold, ensureCapacity, trimExcess) = CreateSwiss(name, capacity: rebuild == "TrimExcess" ? 1000 : 100);
        var model = new Dictionary<int, string>();
        var absent = new List<int> { 1001, 1002, 1003 };

        // An Add must find the growth budget used up, so the table is filled to its threshold first.
        int fill = rebuild == "Add" ? threshold() : 60;
        for (int key = 1; key <= fill; key++)
        {
            probe.Add.Act(key, model);
            probe.Add.Apply(model, key);
        }

        int before = threshold();
        Action act = rebuild switch
        {
            "Add" => () => probe.Add.Act(fill + 1, model),
            "EnsureCapacity" => () => ensureCapacity(4 * before),
            _ => trimExcess,
        };

        for (int n = 1; ; n++)
        {
            IEnumerator live = probe.Enumerable.GetEnumerator();
            try
            {
                Assert.True(live.MoveNext());
                var walked = new List<int> { KeyOf(live.Current) };

                Countdown.Arm(n);
                bool threw = false;
                try
                {
                    act();
                }
                catch (ArmedHasherException)
                {
                    threw = true;
                }
                finally
                {
                    Countdown.Disarm();
                }

                if (threw)
                {
                    string context = $"{rebuild} threw on hasher call {n}";
                    AssertMatches(probe, model, absent, context);
                    Assert.True(threshold() == before, $"{context}: threshold {threshold()}, expected {before}");
                    while (live.MoveNext())
                        walked.Add(KeyOf(live.Current));
                    Assert.True(model.Keys.Order().SequenceEqual(walked.Order()),
                        $"{context}: the live enumerator walked [{string.Join(" ", walked.Order())}]");
                    continue;
                }

                if (rebuild == "Add")
                    probe.Add.Apply(model, fill + 1);
                AssertMatches(probe, model, absent, $"{rebuild} completed after {n - 1} failed attempts");
                Assert.Throws<InvalidOperationException>(() => live.MoveNext());
                if (rebuild == "TrimExcess")
                    Assert.True(threshold() < before, $"TrimExcess left the threshold at {threshold()}");
                else
                    Assert.True(threshold() > before, $"{rebuild} left the threshold at {threshold()}");

                // The rebuild re-hashes every entry, and every one of those calls threw once.
                Assert.True(n - 1 >= fill, $"only {n - 1} attempts threw; the rebuild re-hashes {fill} entries");
                return;
            }
            finally
            {
                (live as IDisposable)?.Dispose();
            }
        }
    }
}
