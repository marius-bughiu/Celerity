using System.Collections;
using System.Numerics;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher, or a key's <c>Equals</c>, that throws partway through a mutation must leave an open-addressed table
/// consistent (#718).
///
/// <para>
/// Three paths used to break the table. The backward-shift <c>Remove</c> of ten linear-probing types
/// decremented <c>Count</c> and then re-hashed each entry of the cluster while shifting it into the gap, so
/// a throw midway left a duplicated entry, the removed key still enumerated, and <c>Count</c> drifting below
/// the number of entries. <see cref="SwissDictionary{TKey, TValue, THasher}"/> and
/// <see cref="SwissSet{T, THasher}"/> installed their resized (empty) arrays before re-hashing the old
/// entries into them, and never put the old ones back, so a throw lost every entry not yet copied. And an add
/// that grew the table published the resized arrays and then probed them again for the new key's slot,
/// hashing the key or comparing it with the entries there, before it bumped the version. A throw there kept
/// the contents, but every entry had moved under the live enumerators, which went on walking the new arrays:
/// they yielded one key twice, skipped another, and never threw.
/// </para>
///
/// <para>
/// A pure hasher can never throw on a key it has already hashed, so this needs a stateful hasher. The one
/// below throws on its n-th call after being armed. Each trial removes (or adds) one key with n = 1, 2, 3, …
/// until the call completes, and after every attempt it checks the table against a model. A failed call must
/// leave the contents, <c>Count</c> and the multiplicity or value total as they were. A failed removal may
/// leave an entry in another slot, and each live enumerator must then either throw, or go on to yield exactly
/// the model. A failed add must leave the table exactly as it was: the same threshold, and every live
/// enumerator going on to yield exactly the model. A completed call must apply exactly its own change and
/// invalidate every live enumerator. The hash maps keys in runs of six to the same value, so clusters are
/// long and the shift has entries both to move and to skip. A second test builds a cluster that wraps past
/// the end of the table, and throws inside the shift that crosses it. A third makes a Swiss rebuild fail from
/// each of its callers, and also checks the threshold and a live enumerator. The last two make adds fail with
/// keys whose <c>Equals</c> counts down instead, a class and four structs, and with a
/// <see cref="StringInternTable{THasher}"/>. Dictionaries whose indexer grows the table in code of its own also
/// add through the indexer.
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

    // StringInternTable's keys are the decimal strings of the model's keys.
    private struct CountdownStringHasher : IHashProvider<string>, ISpanHashProvider
    {
        public int Hash(string key) => Hash(key.AsSpan());

        public int Hash(ReadOnlySpan<char> key)
        {
            Countdown.Tick();
            return Spread(int.Parse(key));
        }
    }

    // A key whose Equals counts down in place of the hasher. As a reference type, its vacant-slot test is a null
    // check, so every Equals call is a probe comparing two keys.
    private sealed class CountdownKey(int value) : IEquatable<CountdownKey>
    {
        public int Value { get; } = value;

        public bool Equals(CountdownKey? other)
        {
            Countdown.Tick();
            return other is not null && Value == other.Value;
        }

        public override bool Equals(object? obj) => Equals(obj as CountdownKey);

        public override int GetHashCode() => Value;
    }

    private struct CountdownKeyHasher : IHashProvider<CountdownKey>
    {
        public int Hash(CountdownKey key) => Spread(key.Value);
    }

    // The same key as a struct, as wide as TBits. A table tests a value-type slot for vacancy by asking Equals
    // whether it holds default, so the countdown also throws wherever a table looks for an empty slot that way,
    // as a growing add once did in the grown table.
    private readonly struct CountdownStructKey<TBits>(TBits bits) : IEquatable<CountdownStructKey<TBits>>
        where TBits : struct, IBinaryInteger<TBits>
    {
        public TBits Bits { get; } = bits;

        public int Value => int.CreateTruncating(Bits);

        public bool Equals(CountdownStructKey<TBits> other)
        {
            Countdown.Tick();
            return Bits == other.Bits;
        }

        public override bool Equals(object? obj) => obj is CountdownStructKey<TBits> other && Equals(other);

        public override int GetHashCode() => Value;
    }

    private struct CountdownStructKeyHasher<TBits> : IHashProvider<CountdownStructKey<TBits>>
        where TBits : struct, IBinaryInteger<TBits>
    {
        public int Hash(CountdownStructKey<TBits> key) => Spread(key.Value);
    }

    // A sixteen-byte key whose first eight bytes are always zero. The sixteen-byte CountdownStructKey holds small
    // values, which on a little-endian machine leave its last eight bytes zero instead, so a vacancy test that
    // read only half of a slot would take an occupied slot for an empty one with one key or the other.
    private readonly struct CountdownLeadingZeroKey(int value) : IEquatable<CountdownLeadingZeroKey>
    {
        private readonly long _zero = 0;
        private readonly long _value = value;

        public int Value => (int)_value;

        public bool Equals(CountdownLeadingZeroKey other)
        {
            Countdown.Tick();
            return _zero == other._zero && _value == other._value;
        }

        public override bool Equals(object? obj) => obj is CountdownLeadingZeroKey other && Equals(other);

        public override int GetHashCode() => Value;
    }

    private struct CountdownLeadingZeroKeyHasher : IHashProvider<CountdownLeadingZeroKey>
    {
        public int Hash(CountdownLeadingZeroKey key) => Spread(key.Value);
    }

    private static int Same(int key) => key;

    private static CountdownKey ToCountdownKey(int key) => new(key);

    private static int ValueOf(CountdownKey key) => key.Value;

    // One mutation the driver can attempt, and how it changes the model when it completes.
    // Act runs with the hasher armed and reads only the model, never the table, so every hasher call it
    // makes belongs to the operation under test.
    private sealed record Op(Action<int, Dictionary<int, string>> Act, Action<Dictionary<int, string>, int> Apply);

    // A uniform view of one collection: its contents as (key, canonical value) pairs, a reachability lookup
    // by key, and the ops the driver runs. A set's value is empty, a multiset's is the multiplicity, and a
    // multimap's is its value list in order. Entry maps one item a non-generic enumerator yields to its pair.
    private sealed class Probe
    {
        public required Func<int> Count { get; init; }
        public required Func<IEnumerable<(int Key, string Value)>> Contents { get; init; }
        public required Func<object?, (int Key, string Value)> Entry { get; init; }
        public required Func<int, string?> Lookup { get; init; }
        public required IEnumerable Enumerable { get; init; }
        public required Op Add { get; init; }
        public required IReadOnlyList<Op> Removals { get; init; }

        // A multiset's TotalCount or a multimap's ValueCount, and what each model value adds to it; null for
        // the other types.
        public Func<long>? Total { get; init; }
        public Func<string, long>? Weight { get; init; }

        // What EnsureCapacity(0) reports: the entries the table holds before it next rebuilds, which a failed
        // add must leave as it was. That call never rebuilds the table or bumps its version, so live enumerators
        // survive it. Null for a table without the method.
        public int? ReportedCapacity() =>
            Enumerable.GetType().GetMethod("EnsureCapacity", [typeof(int)]) is { } ensure
                ? (int)ensure.Invoke(Enumerable, [0])!
                : null;
    }

    private static string DictValue(int key) => (key * 10 + 1).ToString();

    private static Op SingleRemoval(Func<int, bool> remove) =>
        new((key, _) => Assert.True(remove(key)), (model, key) => model.Remove(key));

    // The table's keys are toKey of the model's keys, and keyOf maps them back.
    private static Probe ForDictionary<TKey, TDict>(
        TDict dict,
        Func<int, TKey> toKey,
        Func<TKey, int> keyOf,
        Action<TDict, TKey, int> add,
        Func<TDict, TKey, bool> remove,
        Func<TDict, TKey, (bool Found, int Value)> lookup)
        where TDict : IEnumerable<KeyValuePair<TKey, int>>, IReadOnlyCollection<KeyValuePair<TKey, int>>
        => new()
        {
            Count = () => dict.Count,
            Contents = () => dict.Select(kv => (keyOf(kv.Key), kv.Value.ToString())),
            Entry = item =>
            {
                var (key, value) = (KeyValuePair<TKey, int>)item!;
                return (keyOf(key), value.ToString());
            },
            Lookup = key => lookup(dict, toKey(key)) is (true, int value) ? value.ToString() : null,
            Enumerable = dict,
            Add = new Op((key, _) => add(dict, toKey(key), key * 10 + 1), (model, key) => model.Add(key, DictValue(key))),
            Removals = [SingleRemoval(key => remove(dict, toKey(key)))],
        };

    private static Probe ForSet<TKey, TSet>(TSet set, Func<int, TKey> toKey, Func<TKey, int> keyOf)
        where TSet : ISet<TKey>
        => new()
        {
            Count = () => ((ICollection<TKey>)set).Count,
            Contents = () => set.Select(item => (keyOf(item), "")),
            Entry = item => (keyOf((TKey)item!), ""),
            Lookup = key => set.Contains(toKey(key)) ? "" : null,
            Enumerable = set,
            Add = new Op((key, _) => Assert.True(set.Add(toKey(key))), (model, key) => model.Add(key, "")),
            Removals = [SingleRemoval(key => set.Remove(toKey(key)))],
        };

    private static Probe ForMultiSet<TKey, THasher>(CelerityMultiSet<TKey, THasher> set, Func<int, TKey> toKey, Func<TKey, int> keyOf)
        where THasher : struct, IHashProvider<TKey>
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
            Contents = () => set.Select(kv => (keyOf(kv.Key), kv.Value.ToString())),
            Entry = item =>
            {
                var (key, count) = (KeyValuePair<TKey, int>)item!;
                return (keyOf(key), count.ToString());
            },
            Lookup = key => set.GetCount(toKey(key)) is int count and > 0 ? count.ToString() : null,
            Total = () => set.TotalCount,
            Weight = value => long.Parse(value),
            Enumerable = set,
            // Multiplicity 1, 2 or 3, so Remove exercises both the decrement and the slot removal.
            Add = new Op((key, _) => set.Add(toKey(key), key % 3 + 1), (model, key) => model.Add(key, (key % 3 + 1).ToString())),
            Removals =
            [
                new Op((key, _) => Assert.True(set.Remove(toKey(key))), Decrement),
                new Op((key, _) => Assert.True(set.RemoveAll(toKey(key))), (model, key) => model.Remove(key)),
                new Op((key, _) => Assert.NotEqual(0, set.SetCount(toKey(key), 0)), (model, key) => model.Remove(key)),
            ],
        };
    }

    private static Probe ForMultiMap<TKey, THasher>(CelerityMultiMap<TKey, int, THasher> map, Func<int, TKey> toKey, Func<TKey, int> keyOf)
        where THasher : struct, IHashProvider<TKey>
    {
        static List<int> ValuesOf(int key) => Enumerable.Range(0, key % 3 + 1).Select(i => key * 10 + i).ToList();

        static string Join(IEnumerable<int> values) => string.Join(",", values);

        return new()
        {
            Count = () => map.Count,
            Contents = () => map.Select(group => (keyOf(group.Key), Join(group))),
            Entry = item =>
            {
                var group = (IGrouping<TKey, int>)item!;
                return (keyOf(group.Key), Join(group));
            },
            Lookup = key => map.TryGetValues(toKey(key), out var values) ? Join(values) : null,
            Total = () => map.ValueCount,
            Weight = value => value.Split(',').Length,
            Enumerable = map,
            Add = new Op((key, _) => map.AddRange(toKey(key), ValuesOf(key)), (model, key) => model.Add(key, Join(ValuesOf(key)))),
            Removals =
            [
                // Removes the key's last value, so a one-value group exercises the slot removal.
                new Op(
                    (key, model) => Assert.True(map.Remove(toKey(key), int.Parse(model[key].Split(',')[^1]))),
                    (model, key) =>
                    {
                        var values = model[key].Split(',');
                        if (values.Length == 1)
                            model.Remove(key);
                        else
                            model[key] = string.Join(",", values[..^1]);
                    }),
                new Op((key, _) => Assert.True(map.RemoveAll(toKey(key))), (model, key) => model.Remove(key)),
            ],
        };
    }

    // Even keys go through GetOrAdd(string), odd ones through GetOrAdd(ReadOnlySpan<char>), which allocates the
    // string itself; both grow the table the same way. The table has no removal.
    private static Probe ForInternTable(StringInternTable<CountdownStringHasher> table) => new()
    {
        Count = () => table.Count,
        Contents = () => table.Select(text => (int.Parse(text), "")),
        Entry = item => (int.Parse((string)item!), ""),
        Lookup = key => table.Contains(key.ToString()) ? "" : null,
        Enumerable = table,
        Add = new Op(
            (key, _) =>
            {
                string text = key.ToString();
                Assert.Equal(text, key % 2 == 0 ? table.GetOrAdd(text) : table.GetOrAdd(text.AsSpan()));
            },
            (model, key) => model.Add(key, "")),
        Removals = [],
    };

    // "X[]" is X adding through its indexer instead of Add, since each of these dictionaries grows the table there
    // in a copy of TryAdd's code. (SwissDictionary's indexer and TryAdd share one InsertAbsent.)
    public static TheoryData<string> Collections =>
    [
        "CelerityDictionary", "PooledCelerityDictionary", "IntDictionary", "LongDictionary",
        "CeleritySet", "PooledCeleritySet", "IntSet", "LongSet",
        "CelerityMultiSet", "CelerityMultiMap", "SwissDictionary", "SwissSet",
        "CelerityDictionary[]", "PooledCelerityDictionary[]", "IntDictionary[]", "LongDictionary[]",
    ];

    // The ten types whose Remove shifts the rest of the cluster back.
    public static TheoryData<string> ShiftingCollections =>
    [
        "CelerityDictionary", "PooledCelerityDictionary", "IntDictionary", "LongDictionary",
        "CeleritySet", "PooledCeleritySet", "IntSet", "LongSet",
        "CelerityMultiSet", "CelerityMultiMap",
    ];

    // The types that compare keys through their Equals; the int and long types compare them with ==. Each with
    // a class key, with struct keys of four, eight and sixteen bytes, and with a sixteen-byte key whose first
    // eight bytes are zero. "X[]" adds through the indexer, as above.
    public static TheoryData<string, string> ComparingCollections
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string name in (string[])["CelerityDictionary", "PooledCelerityDictionary", "CeleritySet", "PooledCeleritySet",
                "CelerityMultiSet", "CelerityMultiMap", "SwissDictionary", "SwissSet", "HashCachingDictionary", "HashCachingSet",
                "CelerityDictionary[]", "PooledCelerityDictionary[]", "HashCachingDictionary[]"])
            {
                foreach (string keyKind in (string[])["class", "4-byte struct", "8-byte struct", "16-byte struct", "16-byte struct, first 8 bytes zero"])
                    data.Add(name, keyKind);
            }
            return data;
        }
    }

    // Small initial capacities by default, so the adds go through several resizes.
    private static (Probe Probe, IDisposable? Owner) Create(string name, int capacity = 4) => name switch
    {
        "CelerityDictionary" => (ForDictionary(new CelerityDictionary<int, int, CountdownIntHasher>(capacity), Same, Same,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary" => Owned(new PooledCelerityDictionary<int, int, CountdownIntHasher>(capacity), d =>
            ForDictionary(d, Same, Same, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "IntDictionary" => (ForDictionary(new IntDictionary<int, CountdownIntHasher>(capacity), Same, Same,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "LongDictionary" => (ForDictionary(new LongDictionary<int, CountdownLongHasher>(capacity), k => (long)k, k => (int)k,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "CeleritySet" => (ForSet(new CeleritySet<int, CountdownIntHasher>(capacity), Same, Same), null),
        "PooledCeleritySet" => Owned(new PooledCeleritySet<int, CountdownIntHasher>(capacity), s => ForSet(s, Same, Same)),
        "IntSet" => (ForSet(new IntSet<CountdownIntHasher>(capacity), Same, Same), null),
        "LongSet" => (ForSet(new LongSet<CountdownLongHasher>(capacity), k => (long)k, k => (int)k), null),
        "CelerityMultiSet" => (ForMultiSet(new CelerityMultiSet<int, CountdownIntHasher>(capacity), Same, Same), null),
        "CelerityMultiMap" => (ForMultiMap(new CelerityMultiMap<int, int, CountdownIntHasher>(capacity), Same, Same), null),
        "SwissDictionary" or "SwissSet" => (CreateSwiss(name, capacity).Probe, null),
        "CelerityDictionary[]" => (ForDictionary(new CelerityDictionary<int, int, CountdownIntHasher>(capacity), Same, Same,
            (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary[]" => Owned(new PooledCelerityDictionary<int, int, CountdownIntHasher>(capacity), d =>
            ForDictionary(d, Same, Same, (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "IntDictionary[]" => (ForDictionary(new IntDictionary<int, CountdownIntHasher>(capacity), Same, Same,
            (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "LongDictionary[]" => (ForDictionary(new LongDictionary<int, CountdownLongHasher>(capacity), k => (long)k, k => (int)k,
            (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    // The comparing tables keyed by a countdown key, a class or a struct, hashed without a countdown.
    private static (Probe Probe, IDisposable? Owner) CreateWithCountdownKeys(string name, string keyKind) => keyKind switch
    {
        "class" => CreateComparing<CountdownKey, CountdownKeyHasher>(name, ToCountdownKey, ValueOf),
        "4-byte struct" => CreateWithStructKeys<int>(name),
        "8-byte struct" => CreateWithStructKeys<long>(name),
        "16-byte struct" => CreateWithStructKeys<Int128>(name),
        "16-byte struct, first 8 bytes zero" => CreateComparing<CountdownLeadingZeroKey, CountdownLeadingZeroKeyHasher>(
            name, key => new(key), key => key.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(keyKind), keyKind, null),
    };

    private static (Probe Probe, IDisposable? Owner) CreateWithStructKeys<TBits>(string name)
        where TBits : struct, IBinaryInteger<TBits> =>
        CreateComparing<CountdownStructKey<TBits>, CountdownStructKeyHasher<TBits>>(
            name, key => new(TBits.CreateTruncating(key)), key => key.Value);

    private static (Probe Probe, IDisposable? Owner) CreateComparing<TKey, THasher>(
        string name, Func<int, TKey> toKey, Func<TKey, int> keyOf, int capacity = 4)
        where THasher : struct, IHashProvider<TKey> => name switch
    {
        "CelerityDictionary" => (ForDictionary(new CelerityDictionary<TKey, int, THasher>(capacity), toKey, keyOf,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary" => Owned(new PooledCelerityDictionary<TKey, int, THasher>(capacity), d =>
            ForDictionary(d, toKey, keyOf, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "CeleritySet" => (ForSet(new CeleritySet<TKey, THasher>(capacity), toKey, keyOf), null),
        "PooledCeleritySet" => Owned(new PooledCeleritySet<TKey, THasher>(capacity), s => ForSet(s, toKey, keyOf)),
        "CelerityMultiSet" => (ForMultiSet(new CelerityMultiSet<TKey, THasher>(capacity), toKey, keyOf), null),
        "CelerityMultiMap" => (ForMultiMap(new CelerityMultiMap<TKey, int, THasher>(capacity), toKey, keyOf), null),
        "SwissDictionary" => (ForDictionary(new SwissDictionary<TKey, int, THasher>(capacity), toKey, keyOf,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "SwissSet" => (ForSet(new SwissSet<TKey, THasher>(capacity), toKey, keyOf), null),
        "HashCachingDictionary" => (ForDictionary(new HashCachingDictionary<TKey, int, THasher>(capacity), toKey, keyOf,
            (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "HashCachingSet" => (ForSet(new HashCachingSet<TKey, THasher>(capacity), toKey, keyOf), null),
        "CelerityDictionary[]" => (ForDictionary(new CelerityDictionary<TKey, int, THasher>(capacity), toKey, keyOf,
            (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        "PooledCelerityDictionary[]" => Owned(new PooledCelerityDictionary<TKey, int, THasher>(capacity), d =>
            ForDictionary(d, toKey, keyOf, (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v))),
        "HashCachingDictionary[]" => (ForDictionary(new HashCachingDictionary<TKey, int, THasher>(capacity), toKey, keyOf,
            (d, k, v) => d[k] = v, (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)), null),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    // A Swiss table's probe, with the calls that rebuild it outside Add. EnsureCapacity(0) never resizes; it
    // reports how many entries the table holds before it next rebuilds, which is the threshold here, since the
    // rebuild test below removes nothing and so leaves no tombstones.
    private static (Probe Probe, Func<int> Threshold, Action<int> EnsureCapacity, Action TrimExcess) CreateSwiss(string name, int capacity)
    {
        if (name == "SwissSet")
        {
            var set = new SwissSet<int, CountdownIntHasher>(capacity);
            return (ForSet(set, Same, Same), () => set.EnsureCapacity(0), c => set.EnsureCapacity(c), set.TrimExcess);
        }

        var dict = new SwissDictionary<int, int, CountdownIntHasher>(capacity);
        return (ForDictionary(dict, Same, Same, (d, k, v) => d.Add(k, v), (d, k) => d.Remove(k), (d, k) => (d.TryGetValue(k, out int v), v)),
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

    // A live enumerator the driver opened before an attempt, with the entries it had yielded by then.
    private sealed record Cursor(IEnumerator Live, List<(int Key, string Value)> Walked);

    // Opens two live enumerators, one standing on the first entry and one on the last. A table that moved its
    // entries under them without invalidating them makes at least one of the two yield an entry again or skip
    // one, since some entry then sits ahead of where it was.
    private static List<Cursor> OpenCursors(Probe probe)
    {
        var cursors = new List<Cursor>();
        int count = probe.Count();
        if (count == 0)
            return cursors;

        foreach (int steps in (int[])[1, count])
        {
            IEnumerator live = probe.Enumerable.GetEnumerator();
            var walked = new List<(int Key, string Value)>();
            for (int i = 0; i < steps; i++)
            {
                Assert.True(live.MoveNext());
                walked.Add(probe.Entry(live.Current));
            }
            cursors.Add(new Cursor(live, walked));
        }
        return cursors;
    }

    // What a failed call may do to a live enumerator: invalidate it, leave it valid, or either.
    private enum CursorRule { Either, Invalidated, Valid }

    // After a failed call a live enumerator must either have been invalidated, or go on to yield the rest of
    // the model, so that its whole walk is every entry exactly once, each with its value. The rule can demand
    // one of the two.
    private static void AssertCursorAfterFailure(Probe probe, Cursor cursor, Dictionary<int, string> model, string context, CursorRule rule)
    {
        try
        {
            while (cursor.Live.MoveNext())
                cursor.Walked.Add(probe.Entry(cursor.Live.Current));
        }
        catch (InvalidOperationException)
        {
            Assert.True(rule != CursorRule.Valid, $"{context}: a live enumerator was invalidated");
            return;
        }

        Assert.True(rule != CursorRule.Invalidated, $"{context}: a live enumerator was not invalidated");
        var walked = cursor.Walked.Order().ToList();
        var expected = model.Select(kv => (kv.Key, kv.Value)).Order().ToList();
        Assert.True(expected.SequenceEqual(walked),
            $"{context}: a live enumerator walked [{string.Join(" ", walked)}], expected [{string.Join(" ", expected)}]");
    }

    // Attempts op on key with the countdown armed to throw on its 1st, 2nd, 3rd, … call, until one attempt
    // completes. Returns how many attempts threw after the first call. With the counting hashers that call
    // hashes the key itself, so those throws land inside a shift or a resize.
    private static int AttemptUntilComplete(Probe probe, Dictionary<int, string> model, Op op, int key, List<int> absent, string what, bool isAdd)
    {
        for (int n = 1; ; n++)
        {
            List<Cursor> cursors = OpenCursors(probe);
            int? capacity = probe.ReportedCapacity();
            try
            {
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

                if (threw)
                {
                    string context = $"{what}({key}) threw on counted call {n}";
                    AssertMatches(probe, model, absent, context);

                    // An add writes nothing until its last call that can throw has returned, so a failed one must
                    // leave the table as it was, its live enumerators valid. A removal's first call is the lookup
                    // of the key itself and writes nothing; any later call is made while the table is being
                    // changed, so a removal that fails there must have invalidated the live enumerators.
                    CursorRule rule = isAdd ? CursorRule.Valid : n >= 2 ? CursorRule.Invalidated : CursorRule.Either;
                    if (isAdd)
                    {
                        int? after = probe.ReportedCapacity();
                        Assert.True(after == capacity, $"{context}: EnsureCapacity(0) gave {after}, before the add {capacity}");
                    }
                    foreach (Cursor cursor in cursors)
                        AssertCursorAfterFailure(probe, cursor, model, context, rule);
                    continue;
                }

                op.Apply(model, key);
                AssertMatches(probe, model, absent, $"{what}({key}) completed after {n - 1} failed attempts");
                foreach (Cursor cursor in cursors)
                    Assert.Throws<InvalidOperationException>(() => cursor.Live.MoveNext());
                return Math.Max(0, n - 2);
            }
            finally
            {
                foreach (Cursor cursor in cursors)
                    (cursor.Live as IDisposable)?.Dispose();
            }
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
            deepAddFailures += AttemptUntilComplete(probe, model, probe.Add, key, absent, "Add", isAdd: true);

        // Removals in a fresh order: each key is taken out by one of the type's removal calls, repeating a
        // multiset decrement or a multimap value removal until the key is gone.
        int deepRemoveFailures = 0;
        foreach (int key in Shuffle(keys.ToList(), random))
        {
            while (model.ContainsKey(key))
            {
                Op op = probe.Removals[random.Next(probe.Removals.Count)];
                deepRemoveFailures += AttemptUntilComplete(probe, model, op, key, absent, "Remove", isAdd: false);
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
            AttemptUntilComplete(probe, model, probe.Add, key, absent, "Add", isAdd: true);

        // The last removal op takes the whole key out in one call, so it is the call that shifts.
        int deep = AttemptUntilComplete(probe, model, probe.Removals[^1], wrapping[0], absent, "Remove", isAdd: false);
        absent.Add(wrapping[0]);
        Assert.True(deep >= 7, $"removing {wrapping[0]} threw inside the shift only {deep} times; crossing the end takes seven");

        foreach (int key in wrapping.Skip(1).Concat(atSlotZero))
        {
            AttemptUntilComplete(probe, model, probe.Removals[^1], key, absent, "Remove", isAdd: false);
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

    // A growing add with a key whose Equals throws. Every attempt counts down on Equals instead of on the
    // hasher, so it throws wherever the add compares the new key with one already in the table: while it
    // looks for the key, and, before this was fixed, when it probed the grown table again. Linear probing
    // compares with every entry on the probe path, the Swiss tables with every entry whose tag matches, and
    // the hash-caching ones with every entry whose cached hash matches. Run-mates share the whole hash, so
    // each table has keys to compare with whenever it grows. A struct key's Equals also runs wherever a linear
    // table tests a slot for vacancy by comparing it with default, which a growing add did in the grown table,
    // after publishing it, until that test read the slot's bits instead. The three struct widths take each of
    // the ways that test reads a slot, and the two sixteen-byte keys, one zero in its last eight bytes and the
    // other in its first, make it read the whole slot.
    [Theory]
    [MemberData(nameof(ComparingCollections))]
    public void ThrowingEquals_LeavesTheTableConsistent_ThroughAdds(string name, string keyKind)
    {
        var (probe, owner) = CreateWithCountdownKeys(name, keyKind);
        using var _ = owner;
        var random = new Random(20261215);
        var model = new Dictionary<int, string>();
        var absent = new List<int> { 1001, 1002, 1003 };

        int comparingFailures = 0;
        foreach (int key in Shuffle(Enumerable.Range(1, 2 * KeyCount).ToList(), random).Take(KeyCount))
            comparingFailures += AttemptUntilComplete(probe, model, probe.Add, key, absent, "Add", isAdd: true);

        Assert.Equal(KeyCount, probe.Count());
        // Equals did throw on probes that compared the key with more than one entry.
        Assert.True(comparingFailures >= KeyCount / 4, $"only {comparingFailures} add attempts threw after one comparison");
    }

    // StringInternTable grows the same way, and on main its growing add hashed the string again in the grown
    // table before it bumped the version.
    [Fact]
    public void ThrowingHasher_LeavesAStringInternTableConsistent_ThroughAdds()
    {
        var probe = ForInternTable(new StringInternTable<CountdownStringHasher>(capacity: 4));
        var random = new Random(20261215);
        var model = new Dictionary<int, string>();
        var absent = new List<int> { 1001, 1002, 1003 };

        int deepAddFailures = 0;
        foreach (int key in Shuffle(Enumerable.Range(1, 2 * KeyCount).ToList(), random).Take(KeyCount))
            deepAddFailures += AttemptUntilComplete(probe, model, probe.Add, key, absent, "GetOrAdd", isAdd: true);

        Assert.Equal(KeyCount, probe.Count());
        Assert.True(deepAddFailures >= KeyCount, $"only {deepAddFailures} add attempts threw inside a resize");
    }
}
