using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A key whose <c>Equals</c> or <c>GetHashCode</c> changes the hash table that called it.
///
/// <para>
/// The open-addressed tables index their arrays without bounds checks, with a slot found by comparing keys. They used to
/// read the arrays again after that, so an <c>Equals</c> that trimmed the table left the slot far past the end of the new
/// ones: a lookup returned whatever memory was there, and a write or a removal corrupted the heap.
/// </para>
///
/// <para>
/// The call must now throw, lookup or mutation, and leave only what the callback did. Most tables here start with 131,072
/// slots and hold keys that all hash to the last of them, so a slot kept from before a trim is a long way outside.
/// </para>
///
/// <para>
/// The linked and small types stayed inside their arrays, but such a change led to a search that never ended, a negative
/// <c>Count</c>, a key stored twice or an <see cref="IndexOutOfRangeException"/>.
/// </para>
/// </summary>
public class HashTableReentrantCallbackTests
{
    private const int LargeCapacity = 90_000;

    // Runs an action once, during the Nth Equals or hash after it is armed.
    internal static class Callback
    {
        // No test here comes near this many calls after arming an action. An operation that does would never end.
        private const int CallLimit = 100_000;

        [ThreadStatic]
        private static int s_calls;

        [ThreadStatic]
        private static int s_equalsLeft;

        [ThreadStatic]
        private static int s_hashesLeft;

        [ThreadStatic]
        private static Action? s_action;

        // How many keys have been hashed.
        [ThreadStatic]
        public static int Hashes;

        public static void OnEquals(int n, Action action) => Arm(n, 0, action);

        public static void OnHash(int n, Action action) => Arm(0, n, action);

        // Returns whether the action ran.
        public static bool Disarm()
        {
            bool ran = s_action is null;
            Arm(0, 0, null);
            return ran;
        }

        private static void Arm(int equals, int hashes, Action? action) =>
            (s_equalsLeft, s_hashesLeft, s_action, s_calls) = (equals, hashes, action, 0);

        public static void Equals() => Tick(ref s_equalsLeft);

        public static void Hash()
        {
            Hashes++;
            Tick(ref s_hashesLeft);
        }

        private static void Tick(ref int left)
        {
            if (++s_calls > CallLimit)
                throw new TimeoutException("The call does not end.");

            if (left > 0 && --left == 0)
            {
                Action action = s_action!;
                s_action = null;
                action();
            }
        }
    }

    public interface IKey<TSelf> : IEquatable<TSelf>
    {
        int Id { get; }

        static abstract TSelf Create(int id);
    }

    public sealed class ClassKey(int id) : IKey<ClassKey>
    {
        public int Id => id;

        public static ClassKey Create(int id) => new(id);

        public bool Equals(ClassKey? other)
        {
            Callback.Equals();
            return other is not null && other.Id == Id;
        }

        public override bool Equals(object? obj) => Equals(obj as ClassKey);

        public override int GetHashCode() => id % 47;
    }

    // Equals also runs on this one to test a slot, or the key itself, for default.
    public readonly struct StructKey(int id) : IKey<StructKey>
    {
        // What Equals answers for two ids, if not whether they are equal.
        [ThreadStatic]
        public static Func<int, int, bool>? Answer;

        public int Id => id;

        public static StructKey Create(int id) => new(id);

        public bool Equals(StructKey other)
        {
            Callback.Equals();
            return Answer is null ? other.Id == Id : Answer(Id, other.Id);
        }

        public override bool Equals(object? obj) => obj is StructKey other && Equals(other);

        public override int GetHashCode() => id % 47;
    }

    // Equals fails on a default one of these. The tables that tell vacant slots by their key cannot hold it, since they call
    // Equals on those.
    public readonly struct NoDefaultKey(string text) : IKey<NoDefaultKey>
    {
        private readonly string _text = text;

        public int Id => int.Parse(_text);

        public static NoDefaultKey Create(int id) => new(id.ToString());

        public bool Equals(NoDefaultKey other)
        {
            Callback.Equals();
            return _text.Equals(other._text);
        }

        public override bool Equals(object? obj) => obj is NoDefaultKey other && Equals(other);

        public override int GetHashCode() => Id;
    }

    // Its own GetHashCode counts as a hash too. A HashSet calls that.
    public sealed class SelfHashingKey(int id) : IKey<SelfHashingKey>
    {
        public int Id => id;

        public static SelfHashingKey Create(int id) => new(id);

        public bool Equals(SelfHashingKey? other) => other is not null && other.Id == Id;

        public override bool Equals(object? obj) => Equals(obj as SelfHashingKey);

        public override int GetHashCode()
        {
            Callback.Hash();
            return id;
        }
    }

    // Every key goes to the last slot, or the last group, of a table of any size.
    private struct LastSlotHasher<T> : IHashProvider<T> where T : IKey<T>
    {
        public int Hash(T key)
        {
            Callback.Hash();
            return -1;
        }
    }

    // As above, but the keys from 100 up, which the callbacks add, go to the first slot.
    private struct LastSlotIntHasher : IHashProvider<int>, IHashProvider<long>
    {
        public int Hash(int key)
        {
            Callback.Hash();
            return key >= 100 ? 0 : -1;
        }

        public int Hash(long key) => Hash((int)key);
    }

    // Key 1 goes to the last slot, key 2 to the one before it, and so on, so a trim or a growth moves every key. In a
    // Swiss table, the first sixteen all go to the last group.
    private struct FromLastSlotHasher<T> : IHashProvider<T> where T : IKey<T>
    {
        public int Hash(T key)
        {
            Callback.Hash();
            return -key.Id;
        }
    }

    private struct FromLastSlotIntHasher : IHashProvider<int>, IHashProvider<long>
    {
        public int Hash(int key)
        {
            Callback.Hash();
            return -key;
        }

        public int Hash(long key) => Hash((int)key);
    }

    // One table of any kind. A set stores a key's id as its value, and a multi-type one value or occurrence per id.
    private sealed class Table<TKey> where TKey : notnull
    {
        public required Func<TKey, int, bool> TryAdd { get; init; }

        public Action<TKey, int>? Set { get; init; }

        public required Func<TKey, bool> Remove { get; init; }

        public required Func<TKey, bool> Contains { get; init; }

        public Func<TKey, int>? Get { get; init; }

        public Func<TKey, int?>? TryGet { get; init; }

        public required Func<IEnumerable<TKey>> Keys { get; init; }

        public required Func<int> Count { get; init; }

        public required Action Clear { get; init; }

        public required Action TrimExcess { get; init; }

        public required Action<int> EnsureCapacity { get; init; }

        public Action? Dispose { get; init; }

        public bool IsPooled => Dispose is not null;

        // Mutating calls that only this type has.
        public (string Name, Action<TKey> Run)[] MoreMutations { get; init; } = [];

        // The linked types' calls that only change the order of the keys.
        public (string Name, Action<TKey> Run)[] Moves { get; init; } = [];

        public bool KeepsOrder => Moves.Length > 0;

        public ISet<TKey>? AsSet { get; init; }

        public static Table<TKey> Of(
            IDictionary<TKey, int> d,
            Func<TKey, int, bool> tryAdd,
            Action trim,
            Action<int> ensure,
            Action? dispose = null,
            (string Name, Action<TKey> Run)[]? moves = null) => new()
            {
                TryAdd = tryAdd,
                Set = (key, value) => d[key] = value,
                Remove = d.Remove,
                Contains = d.ContainsKey,
                Get = key => d[key],
                TryGet = key => d.TryGetValue(key, out int value) ? value : null,
                Keys = () => d.Keys,
                Count = () => d.Count,
                Clear = d.Clear,
                TrimExcess = trim,
                EnsureCapacity = ensure,
                Dispose = dispose,
                Moves = moves ?? [],
            };

        public static Table<TKey> Of(
            ISet<TKey> s,
            Action trim,
            Action<int> ensure,
            Action? dispose = null,
            (string Name, Action<TKey> Run)[]? moves = null) => new()
            {
                AsSet = s,
                TryAdd = (key, _) => s.Add(key),
                Remove = s.Remove,
                Contains = s.Contains,
                Keys = () => s,
                Count = () => s.Count,
                Clear = s.Clear,
                TrimExcess = trim,
                EnsureCapacity = ensure,
                Dispose = dispose,
                Moves = moves ?? [],
            };
    }

    private static readonly string[] s_kinds =
    [
        nameof(CelerityDictionary<int, int, LastSlotIntHasher>), nameof(CeleritySet<int, LastSlotIntHasher>),
        nameof(PooledCelerityDictionary<int, int, LastSlotIntHasher>), nameof(PooledCeleritySet<int, LastSlotIntHasher>),
        nameof(HashCachingDictionary<int, int, LastSlotIntHasher>), nameof(HashCachingSet<int, LastSlotIntHasher>),
        nameof(RobinHoodDictionary<int, int, LastSlotIntHasher>), nameof(RobinHoodSet<int, LastSlotIntHasher>),
        nameof(SwissDictionary<int, int, LastSlotIntHasher>), nameof(SwissSet<int, LastSlotIntHasher>),
        nameof(CelerityMultiMap<int, int, LastSlotIntHasher>), nameof(CelerityMultiSet<int, LastSlotIntHasher>),
        nameof(LinkedDictionary<int, int, LastSlotIntHasher>), nameof(LinkedSet<int, LastSlotIntHasher>),
        nameof(SmallDictionary<int, int>), nameof(SmallSet<int>),
    ];

    private static Table<TKey> Create<TKey, THasher>(string kind)
        where TKey : notnull
        where THasher : struct, IHashProvider<TKey>
    {
        switch (kind)
        {
            case nameof(CelerityDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new CelerityDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(CeleritySet<int, LastSlotIntHasher>):
                {
                    var t = new CeleritySet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(PooledCelerityDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new PooledCelerityDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n), t.Dispose);
                }
            case nameof(PooledCeleritySet<int, LastSlotIntHasher>):
                {
                    var t = new PooledCeleritySet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n), t.Dispose);
                }
            case nameof(HashCachingDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new HashCachingDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(HashCachingSet<int, LastSlotIntHasher>):
                {
                    var t = new HashCachingSet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(RobinHoodDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new RobinHoodDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(RobinHoodSet<int, LastSlotIntHasher>):
                {
                    var t = new RobinHoodSet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(SwissDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new SwissDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(SwissSet<int, LastSlotIntHasher>):
                {
                    var t = new SwissSet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(CelerityMultiMap<int, int, LastSlotIntHasher>):
                {
                    var t = new CelerityMultiMap<TKey, int, THasher>(LargeCapacity);
                    return new Table<TKey>
                    {
                        TryAdd = (key, value) => { t.Add(key, value); return true; },
                        Remove = t.RemoveAll,
                        Contains = t.ContainsKey,
                        Get = key => t[key].Single(),
                        TryGet = key => t.TryGetValues(key, out var values) ? values.Single() : null,
                        Keys = () => t.Keys,
                        Count = () => t.Count,
                        Clear = t.Clear,
                        TrimExcess = t.TrimExcess,
                        EnsureCapacity = n => t.EnsureCapacity(n),
                        MoreMutations = [("Remove(key, value)", key => t.Remove(key, 3)), ("AddRange", key => t.AddRange(key, [3]))],
                    };
                }
            case nameof(LinkedDictionary<int, int, LastSlotIntHasher>):
                {
                    var t = new LinkedDictionary<TKey, int, THasher>(LargeCapacity);
                    return Table<TKey>.Of(
                        t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n),
                        moves: [("MoveToEnd", key => t.MoveToEnd(key)), ("MoveToFront", key => t.MoveToFront(key))]);
                }
            case nameof(LinkedSet<int, LastSlotIntHasher>):
                {
                    var t = new LinkedSet<TKey, THasher>(LargeCapacity);
                    return Table<TKey>.Of(
                        t, t.TrimExcess, n => t.EnsureCapacity(n),
                        moves: [("MoveToEnd", key => t.MoveToEnd(key)), ("MoveToFront", key => t.MoveToFront(key))]);
                }
            case nameof(SmallDictionary<int, int>):
                {
                    var t = new SmallDictionary<TKey, int>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            case nameof(SmallSet<int>):
                {
                    var t = new SmallSet<TKey>(LargeCapacity);
                    return Table<TKey>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
                }
            default:
                {
                    var t = new CelerityMultiSet<TKey, THasher>(LargeCapacity);
                    return new Table<TKey>
                    {
                        TryAdd = (key, value) => { t.Add(key, value); return true; },
                        Set = (key, value) => t.SetCount(key, value),
                        Remove = t.RemoveAll,
                        Contains = t.Contains,
                        Get = t.GetCount,
                        TryGet = key => t.GetCount(key) is > 0 and int n ? n : null,
                        Keys = () => t.Elements,
                        Count = () => t.Count,
                        Clear = t.Clear,
                        TrimExcess = t.TrimExcess,
                        EnsureCapacity = n => t.EnsureCapacity(n),
                        MoreMutations = [("Remove", key => t.Remove(key)), ("SetCount(0)", key => t.SetCount(key, 0))],
                    };
                }
        }
    }

    public enum Change
    {
        Trim,
        Grow,
        Clear,
        Add,
        RemoveOther,
    }

    public static TheoryData<string> Tables() => new(s_kinds);

    // The small types compare the key with every other one instead of hashing it. That ends in any case, so with class keys
    // they look for a change only once it has. With struct keys they do so after each comparison.
    private static readonly string[] s_hashingKinds = [.. s_kinds.Where(kind => !kind.StartsWith("Small"))];

    public static TheoryData<string> HashingTables() => new(s_hashingKinds);

    // The hash-caching and linked tables keep the hashes, so they never hash a stored key again.
    private static readonly string[] s_rehashingKinds =
        [.. s_hashingKinds.Where(kind => !kind.StartsWith("HashCaching") && !kind.StartsWith("Linked"))];

    public static TheoryData<string> RehashingTables() => new(s_rehashingKinds);

    private static readonly string[] s_sets = [.. s_kinds.Where(kind => kind.EndsWith("Set") && !kind.Contains("Multi"))];

    // Applies the change, and returns the ids the table should hold after it, in the order they were added.
    private static int[] Apply<TKey>(Table<TKey> table, Change change, Func<int, TKey> key) where TKey : notnull
    {
        switch (change)
        {
            case Change.Trim: table.TrimExcess(); return [1, 2, 3];
            case Change.Grow: table.EnsureCapacity(2 * LargeCapacity); return [1, 2, 3];
            case Change.Clear: table.Clear(); return [];
            case Change.Add: table.TryAdd(key(100), 100); return [1, 2, 3, 100];
            default: table.Remove(key(1)); return [2, 3];
        }
    }

    public static TheoryData<string, Change> TablesAndChanges() => WithChanges(s_kinds);

    public static TheoryData<string, Change> HashingTablesAndChanges() => WithChanges(s_hashingKinds);

    public static TheoryData<string, Change> RehashingTablesAndChanges() => WithChanges(s_rehashingKinds);

    public static TheoryData<string, Change> SetsAndChanges() => WithChanges(s_sets);

    private static TheoryData<string, Change> WithChanges(string[] kinds)
    {
        var data = new TheoryData<string, Change>();
        foreach (string kind in kinds)
        {
            foreach (Change change in Enum.GetValues<Change>())
                data.Add(kind, change);
        }

        return data;
    }

    private static Table<TKey> CreateFilled<TKey, THasher>(string kind, Func<int, TKey> key)
        where TKey : notnull
        where THasher : struct, IHashProvider<TKey>
    {
        Table<TKey> table = Create<TKey, THasher>(kind);
        for (int id = 1; id <= 3; id++)
            table.TryAdd(key(id), id);
        return table;
    }

    private static void AssertHolds<TKey>(Table<TKey> table, int[] ids, Func<int, TKey> key, Func<TKey, int> idOf)
        where TKey : notnull
    {
        Assert.Equal(ids.Length, table.Count());
        IEnumerable<int> held = table.Keys().Select(idOf);
        Assert.Equal(table.KeepsOrder ? ids : ids.Order(), table.KeepsOrder ? held : held.Order());
        foreach (int id in ids)
        {
            Assert.True(table.Contains(key(id)));
            if (table.TryGet is not null)
                Assert.Equal(id, table.TryGet(key(id)));
        }

        Assert.False(table.Contains(key(60)));

        // The table still works: it takes new entries past its next growth, and gives them all up again.
        for (int id = 200; id < 240; id++)
            Assert.True(table.TryAdd(key(id), id));
        table.TrimExcess();
        foreach (int id in ids.Concat(Enumerable.Range(200, 40)))
            Assert.True(table.Remove(key(id)));
        Assert.Equal(0, table.Count());
        Assert.Empty(table.Keys());
    }

    private static List<(string Name, Action<Table<TKey>> Run)> Mutations<TKey>(Table<TKey> shape, Func<int, TKey> key)
        where TKey : notnull
    {
        List<(string, Action<Table<TKey>>)> calls =
        [
            ("add an absent key", t => t.TryAdd(key(50), 50)),
            ("add a present key", t => t.TryAdd(key(3), 3)),
            ("remove", t => t.Remove(key(3))),
            ("remove an absent key", t => t.Remove(key(50))),
        ];
        if (shape.Set is not null)
        {
            calls.Add(("set an absent key", t => t.Set!(key(50), 50)));
            calls.Add(("set a present key", t => t.Set!(key(3), 30)));
        }

        for (int i = 0; i < shape.MoreMutations.Length; i++)
        {
            int index = i;
            calls.Add((shape.MoreMutations[i].Name, t => t.MoreMutations[index].Run(key(3))));
        }

        for (int i = 0; i < shape.Moves.Length; i++)
        {
            int index = i;
            calls.Add((shape.Moves[i].Name, t => t.Moves[index].Run(key(3))));
            calls.Add(($"{shape.Moves[i].Name} an absent key", t => t.Moves[index].Run(key(50))));
        }

        return calls;
    }

    // A call that never ended would block the whole test run, so it gets another thread. The call limit cannot stop one
    // that calls no key's code.
    internal static Task EndsAsync(Action test) => Task.Run(test).WaitAsync(TimeSpan.FromMinutes(1));

    [Theory]
    [MemberData(nameof(TablesAndChanges))]
    public Task Mutation_WhoseKeyChangesTheTableInEquals_ThrowsAndKeepsOnlyThatChange(string kind, Change change) =>
        EndsAsync(() =>
        {
            for (int n = EqualsToFind<ClassKey>(kind).First; n <= EqualsToFind<ClassKey>(kind).Absent; n++)
                MutationThrows<ClassKey>(kind, change, n);
            for (int n = EqualsToFind<StructKey>(kind).First; n <= EqualsToFind<StructKey>(kind).Absent; n++)
                MutationThrows<StructKey>(kind, change, n);
            for (int n = EqualsToFind<NoDefaultKey>(kind).First; n <= EqualsToFind<NoDefaultKey>(kind).Absent; n++)
            {
                if (!AsksVacantSlots(kind))
                    MutationThrows<NoDefaultKey>(kind, change, n);
            }
        });

    // The calls of Equals that look a key up: the first at which a change matters, and how many it takes to find key 3, and
    // to find that a key is absent.
    private static (int First, int Key3, int Absent) EqualsToFind<TKey>(string kind) where TKey : IKey<TKey>
    {
        // One per key, in the order they were added.
        if (kind.StartsWith("Small"))
            return (1, 3, 3);

        // The first asks whether a struct key is the default one, before the table is read, so a change made there is
        // harmless.
        int first = typeof(TKey).IsValueType ? 2 : 1;

        // One per key, the last one added first.
        if (kind.StartsWith("Linked"))
            return (first, first, first + 2);

        // A struct key may also be asked whether each slot is vacant.
        return first == 1 || !AsksVacantSlots(kind) ? (first, first + 2, first + 2) : (2, 7, 8);
    }

    // Whether the table calls the Equals of a struct key to see that a slot is vacant. The others keep a hash or a tag per
    // slot, or have no vacant ones where they search.
    private static bool AsksVacantSlots(string kind) =>
        !(kind.StartsWith("HashCaching") || kind.StartsWith("Swiss") || kind.StartsWith("Linked") || kind.StartsWith("Small"));

    private static void MutationThrows<TKey>(string kind, Change change, int nthEquals) where TKey : IKey<TKey>
    {
        foreach ((string name, Action<Table<TKey>> run) in Mutations(Create<TKey, LastSlotHasher<TKey>>(kind), TKey.Create))
        {
            // Only a search for an absent key goes on after key 3.
            if (nthEquals > EqualsToFind<TKey>(kind).Key3 && !name.Contains("absent"))
                continue;

            Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
            int[] expected = [];
            Callback.OnEquals(nthEquals, () => expected = Apply(table, change, TKey.Create));

            Exception? thrown = Record.Exception(() => run(table));

            Assert.True(Callback.Disarm(), name);
            Assert.True(thrown is InvalidOperationException, $"{name}: {thrown}");
            AssertHolds(table, expected, TKey.Create, key => key.Id);
        }
    }

    [Theory]
    [MemberData(nameof(TablesAndChanges))]
    public Task Lookup_WhoseKeyChangesTheTableInEquals_ThrowsAndKeepsOnlyThatChange(string kind, Change change) =>
        EndsAsync(() =>
        {
            for (int n = EqualsToFind<ClassKey>(kind).First; n <= EqualsToFind<ClassKey>(kind).Absent; n++)
                LookupThrows<ClassKey>(kind, change, n);
            for (int n = EqualsToFind<StructKey>(kind).First; n <= EqualsToFind<StructKey>(kind).Absent; n++)
                LookupThrows<StructKey>(kind, change, n);
            for (int n = EqualsToFind<NoDefaultKey>(kind).First; n <= EqualsToFind<NoDefaultKey>(kind).Absent; n++)
            {
                if (!AsksVacantSlots(kind))
                    LookupThrows<NoDefaultKey>(kind, change, n);
            }
        });

    private static void LookupThrows<TKey>(string kind, Change change, int nthEquals) where TKey : IKey<TKey>
    {
        List<Action<Table<TKey>>> lookups = [t => t.Contains(TKey.Create(50))];
        if (nthEquals <= EqualsToFind<TKey>(kind).Key3)
        {
            lookups.Add(t => t.Contains(TKey.Create(3)));
            if (Create<TKey, LastSlotHasher<TKey>>(kind) is { TryGet: not null })
            {
                lookups.Add(t => t.TryGet!(TKey.Create(3)));
                lookups.Add(t => t.Get!(TKey.Create(3)));
            }
        }

        foreach (Action<Table<TKey>> lookup in lookups)
        {
            Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
            int[] expected = [];
            Callback.OnEquals(nthEquals, () => expected = Apply(table, change, TKey.Create));

            Assert.Throws<InvalidOperationException>(() => lookup(table));

            Assert.True(Callback.Disarm());
            AssertHolds(table, expected, TKey.Create, key => key.Id);
        }
    }

    [Theory]
    [MemberData(nameof(SetsAndChanges))]
    public void SetOperation_WhoseElementChangesTheSetInEquals_ThrowsAndKeepsOnlyThatChange(string kind, Change change)
    {
        SetOperationThrows<ClassKey>(kind, change, (_, n, action) => Callback.OnEquals(n, action));
        SetOperationThrows<StructKey>(kind, change, (_, n, action) => Callback.OnEquals(n, action));
    }

    [Theory]
    [MemberData(nameof(SetsAndChanges))]
    public void SetOperation_WhoseElementChangesTheSetInGetHashCode_ThrowsAndKeepsOnlyThatChange(string kind, Change change)
    {
        // The others are hashed first, for their HashSet.
        SetOperationThrows<SelfHashingKey>(kind, change, (others, n, action) => Callback.OnHash(others.Count() + n, action));
    }

    // Arms the action for the nth element of the set that is looked up among the others.
    private static void SetOperationThrows<TKey>(string kind, Change change, Action<IEnumerable<TKey>, int, Action> arm)
        where TKey : IKey<TKey>
    {
        foreach ((string name, IEnumerable<TKey> others, Action<ISet<TKey>, IEnumerable<TKey>> run) in ComparingSetOperations<TKey>())
        {
            for (int n = 1; n <= 3; n++)
            {
                Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
                int[] expected = [];
                arm(others, n, () => expected = Apply(table, change, TKey.Create));

                Exception? thrown = Record.Exception(() => run(table.AsSet!, others));

                // Where key 3 is not the last element of the table, it can end the operation before the last lookup.
                if (!Callback.Disarm())
                {
                    Assert.True(n > 1, name);
                    Assert.Null(thrown);
                    break;
                }

                Assert.True(thrown is InvalidOperationException, $"{name}, lookup {n}: {thrown}");
                AssertHolds(table, expected, TKey.Create, key => key.Id);
            }
        }
    }

    // Operations on a set of 1, 2 and 3 that look its elements up in a HashSet of the others. That compares keys with the
    // same hash code: a key with itself, and 3 with 50.
    private static IEnumerable<(string Name, IEnumerable<TKey> Others, Action<ISet<TKey>, IEnumerable<TKey>> Run)>
        ComparingSetOperations<TKey>() where TKey : IKey<TKey>
    {
        foreach (int[] others in (int[][])[[1, 2, 3], [1, 2, 50], [1, 2, 3, 4], [1, 2, 4, 50]])
        {
            IEnumerable<TKey> keys = others.Select(TKey.Create);
            string name = $"of {string.Join(", ", others)}";
            yield return ($"IntersectWith {name}", keys, (set, other) => set.IntersectWith(other));
            yield return ($"IsSubsetOf {name}", keys, (set, other) => set.IsSubsetOf(other));

            // These two compare the counts first.
            if (others.Length == 3)
                yield return ($"SetEquals {name}", keys, (set, other) => set.SetEquals(other));
            else
                yield return ($"IsProperSubsetOf {name}", keys, (set, other) => set.IsProperSubsetOf(other));
        }
    }

    [Theory]
    [MemberData(nameof(RehashingTablesAndChanges))]
    public void ResizeOrRemoval_WhoseHasherChangesTheTable_Throws(string kind, Change change) =>
        MovingEntriesThrows(kind, () => Create<int, LastSlotIntHasher>(kind), change, id => id, key => key);

    [Theory]
    [InlineData(Change.Trim)]
    [InlineData(Change.Grow)]
    [InlineData(Change.Clear)]
    [InlineData(Change.Add)]
    [InlineData(Change.RemoveOther)]
    public void ResizeOrRemoval_WhoseHasherChangesAnIntOrLongTable_Throws(Change change)
    {
        MovingEntriesThrows("IntDictionary", CreateIntDictionary<LastSlotIntHasher>, change, id => id, key => key);
        MovingEntriesThrows("LongDictionary", CreateLongDictionary<LastSlotIntHasher>, change, id => id, key => (int)key);
        MovingEntriesThrows("IntSet", CreateIntSet<LastSlotIntHasher>, change, id => id, key => key);
        MovingEntriesThrows("LongSet", CreateLongSet<LastSlotIntHasher>, change, id => id, key => (int)key);
    }

    private static void MovingEntriesThrows<TKey>(
        string kind, Func<Table<TKey>> create, Change change, Func<int, TKey> key, Func<TKey, int> idOf)
        where TKey : notnull
    {
        void Check(int n, Action<Table<TKey>> call, bool isResize)
        {
            Table<TKey> table = create();
            for (int id = 1; id <= 3; id++)
                table.TryAdd(key(id), id);
            int[] expected = [];
            Callback.OnHash(n, () => expected = Apply(table, change, key));

            Assert.Throws<InvalidOperationException>(() => call(table));

            Assert.True(Callback.Disarm());
            // A Swiss table is rebuilt in place, and put back as it was.
            AssertHolds(table, isResize && kind.StartsWith("Swiss") ? [1, 2, 3] : expected, key, idOf);
        }

        // A Swiss table's hasher sees the new table, partly filled. There, trimming a table that is being trimmed, growing
        // one that is being grown and removing a key not moved yet change nothing, so there is nothing to throw for.
        bool isSwiss = kind.StartsWith("Swiss");
        for (int n = 1; n <= 3; n++)
        {
            if (!isSwiss || change is not (Change.Grow or Change.RemoveOther))
                Check(n, t => t.EnsureCapacity(4 * LargeCapacity), isResize: true);
            if (!isSwiss || change is not (Change.Trim or Change.RemoveOther))
                Check(n, t => t.TrimExcess(), isResize: true);
        }

        // Removing key 1 hashes it, and then keys 2 and 3 to move them. Swiss and RobinHood tables do not hash them.
        if (!isSwiss && !kind.StartsWith("RobinHood"))
        {
            Check(2, t => t.Remove(key(1)), isResize: false);
            Check(3, t => t.Remove(key(1)), isResize: false);
        }
    }

    [Theory]
    [MemberData(nameof(RehashingTables))]
    public Task Trim_WhoseHasherFillsTheTable_DoesNotSearchForAVacantSlotForever(string kind) =>
        EndsAsync(() => TrimAndGrowWhileTheHasherChangesTheTable(kind));

    private static void TrimAndGrowWhileTheHasherChangesTheTable(string kind)
    {
        // The trimmed table has too few slots for what the hasher adds to the old one.
        Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        Callback.OnHash(1, () =>
        {
            for (int id = 300; id < 400; id++)
                table.TryAdd(id, id);
        });
        Assert.Throws<InvalidOperationException>(table.TrimExcess);
        Assert.True(Callback.Disarm());

        // And here the hasher shrinks the table that is being filled.
        table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        for (int id = 4; id <= 40; id++)
            table.TryAdd(id, id);
        Callback.OnHash(1, () =>
        {
            table.Clear();
            table.TrimExcess();
        });
        Assert.Throws<InvalidOperationException>(() => table.EnsureCapacity(4 * LargeCapacity));
        Assert.True(Callback.Disarm());
    }

    [Theory]
    [InlineData(nameof(RobinHoodDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(RobinHoodSet<int, LastSlotIntHasher>))]
    public void RobinHood_CallsNoEqualsOnceItHasFoundWhereToAddOrRemove(string kind)
    {
        // An Equals called then could change the table, or throw, unnoticed.
        foreach (Action<Table<StructKey>> call in (Action<Table<StructKey>>[])
            [t => Assert.True(t.TryAdd(new StructKey(50), 50)), t => Assert.True(t.Remove(new StructKey(1)))])
        {
            Table<StructKey> table = CreateFilled<StructKey, LastSlotHasher<StructKey>>(kind, StructKey.Create);
            int calls = 0;
            void Count()
            {
                calls++;
                Callback.OnEquals(1, Count);
            }

            Callback.OnEquals(1, Count);
            call(table);
            Callback.Disarm();
            // Adding: the key itself, then a slot test for each of four slots and a compare with three keys. Removing: the
            // key itself, then one slot test and one compare.
            Assert.Equal(table.Count() == 4 ? 8 : 3, calls);
        }
    }

    [Fact]
    public void SpanLookup_WhoseHasherChangesTheTable_SeesTheChange()
    {
        foreach (bool grow in (bool[])[false, true])
        {
            var dictionary = new CelerityDictionary<string, int, SpreadSpanHasher>(64);
            var set = new CeleritySet<string, SpreadSpanHasher>(64);
            for (int id = 1; id <= 9; id++)
            {
                dictionary.Add(id.ToString(), id);
                set.Add(id.ToString());
            }

            Callback.OnHash(1, () => dictionary.TrimExcess(grow ? 1000 : 9));
            Assert.True(dictionary.TryGetValue("7".AsSpan(), out int value));
            Assert.Equal(7, value);
            Assert.True(Callback.Disarm());

            Callback.OnHash(1, () => set.TrimExcess(grow ? 1000 : 9));
            Assert.True(set.Contains("7".AsSpan()));
            Assert.True(Callback.Disarm());
        }
    }

    private struct SpreadSpanHasher : ISpanHashProvider, IHashProvider<string>
    {
        public int Hash(string key) => Hash(key.AsSpan());

        public int Hash(ReadOnlySpan<char> key)
        {
            Callback.Hash();
            return int.Parse(key) * 37;
        }
    }

    [Theory]
    [MemberData(nameof(HashingTables))]
    public void AnyCall_StopsAtTheFirstKeyThatChangedTheTable(string kind)
    {
        // An Equals that removed the key it was called on and added another ahead of the search, every time, would
        // otherwise keep the search going forever.
        StopsAtTheFirst<ClassKey>(kind, 1);
        StopsAtTheFirst<StructKey>(kind, EqualsToFind<StructKey>(kind).Absent == 8 ? 3 : 2);
    }

    private static void StopsAtTheFirst<TKey>(string kind, int firstCompare) where TKey : IKey<TKey>
    {
        List<Action<Table<TKey>>> calls =
            [.. Mutations(Create<TKey, LastSlotHasher<TKey>>(kind), TKey.Create).Select(call => call.Run)];
        calls.Add(t => t.Contains(TKey.Create(3)));
        foreach (Action<Table<TKey>> call in calls)
        {
            Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
            Callback.OnEquals(firstCompare, () =>
            {
                table.EnsureCapacity(2 * LargeCapacity);
                Callback.OnEquals(1, () => throw new TimeoutException("Still comparing keys."));
            });
            Assert.Throws<InvalidOperationException>(() => call(table));
            Assert.False(Callback.Disarm());
            AssertHolds(table, [1, 2, 3], TKey.Create, key => key.Id);
        }
    }

    [Theory]
    [MemberData(nameof(HashingTablesAndChanges))]
    public void AnyCall_WhoseHasherChangesTheTable_SeesTheChange(string kind, Change change)
    {
        // The key is hashed before anything is read, so the call simply runs on the changed table.
        // With the second hasher, a slot found in the arrays from before the change would be the wrong one.
        AnyCallSeesTheChange<ClassKey, LastSlotHasher<ClassKey>>(kind, change, ClassKey.Create, key => key.Id);
        AnyCallSeesTheChange<ClassKey, FromLastSlotHasher<ClassKey>>(kind, change, ClassKey.Create, key => key.Id);
        AnyCallSeesTheChange<int, LastSlotIntHasher>(kind, change, id => id, key => key);
    }

    [Theory]
    [InlineData(Change.Trim)]
    [InlineData(Change.Grow)]
    [InlineData(Change.Clear)]
    [InlineData(Change.Add)]
    [InlineData(Change.RemoveOther)]
    public void AnyCall_WhoseHasherChangesAnIntOrLongTable_SeesTheChange(Change change)
    {
        AnyCallToAnIntOrLongTableSeesTheChange<LastSlotIntHasher>(change);
        AnyCallToAnIntOrLongTableSeesTheChange<FromLastSlotIntHasher>(change);
    }

    private static void AnyCallToAnIntOrLongTableSeesTheChange<THasher>(Change change)
        where THasher : struct, IHashProvider<int>, IHashProvider<long>
    {
        AnyCallSeesTheChange(CreateIntDictionary<THasher>, change, id => id, key => key);
        AnyCallSeesTheChange(CreateLongDictionary<THasher>, change, id => id, key => (int)key);
        AnyCallSeesTheChange(CreateIntSet<THasher>, change, id => id, key => key);
        AnyCallSeesTheChange(CreateLongSet<THasher>, change, id => id, key => (int)key);
    }

    private static Table<int> CreateIntDictionary<THasher>() where THasher : struct, IHashProvider<int>
    {
        var t = new IntDictionary<int, THasher>(LargeCapacity);
        return Table<int>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
    }

    private static Table<long> CreateLongDictionary<THasher>() where THasher : struct, IHashProvider<long>
    {
        var t = new LongDictionary<int, THasher>(LargeCapacity);
        return Table<long>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
    }

    private static Table<int> CreateIntSet<THasher>() where THasher : struct, IHashProvider<int>
    {
        var t = new IntSet<THasher>(LargeCapacity);
        return Table<int>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
    }

    private static Table<long> CreateLongSet<THasher>() where THasher : struct, IHashProvider<long>
    {
        var t = new LongSet<THasher>(LargeCapacity);
        return Table<long>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
    }

    private static void AnyCallSeesTheChange<TKey, THasher>(
        string kind, Change change, Func<int, TKey> key, Func<TKey, int> idOf)
        where TKey : notnull
        where THasher : struct, IHashProvider<TKey> =>
        AnyCallSeesTheChange(() => Create<TKey, THasher>(kind), change, key, idOf);

    private static void AnyCallSeesTheChange<TKey>(
        Func<Table<TKey>> create, Change change, Func<int, TKey> key, Func<TKey, int> idOf)
        where TKey : notnull
    {
        Table<TKey> shape = create();
        bool cleared = change == Change.Clear;

        // Runs a call whose hasher makes the change, and checks what is left. "added" is what the call itself adds.
        void Check(Action<Table<TKey>> call, int? added = null, int? removed = null)
        {
            Table<TKey> table = create();
            for (int id = 1; id <= 3; id++)
                table.TryAdd(key(id), id);
            int[] expected = [];
            Callback.OnHash(1, () => expected = Apply(table, change, key));

            call(table);

            Assert.True(Callback.Disarm());
            if (added is int a)
                expected = [.. expected, a];
            AssertHolds(table, expected.Where(id => id != removed).ToArray(), key, idOf);
        }

        Check(t => Assert.Equal(!cleared, t.Contains(key(3))));
        Check(t => Assert.False(t.Contains(key(50))));
        Check(t => Assert.True(t.TryAdd(key(50), 50)), added: 50);
        Check(t => Assert.Equal(!cleared, t.Remove(key(3))), removed: 3);
        Check(
            t =>
            {
                t.TryAdd(key(3), 3);
                Assert.True(t.Remove(key(3)));
            },
            removed: 3);
        if (shape.TryGet is not null)
            Check(t => Assert.Equal(cleared ? null : 3, t.TryGet!(key(3))));
        if (shape.Set is not null)
        {
            Check(t => t.Set!(key(50), 50), added: 50);
            Check(
                t =>
                {
                    t.Set!(key(3), 30);
                    Assert.Equal(30, t.TryGet!(key(3)));
                    t.Set!(key(3), 3); // The value it should end with.
                },
                added: cleared ? 3 : null);
        }

        if (shape.Get is not null && !cleared)
            Check(t => Assert.Equal(3, t.Get!(key(3))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultiMapRemove_WhoseValueChangesTheMapInEquals_Throws(bool lastValue)
    {
        foreach (int key in (int[])[0, 2])
            MultiMapRemoveThrows(key, lastValue);
    }

    private static void MultiMapRemoveThrows(int key, bool lastValue)
    {
        var map = new CelerityMultiMap<int, ClassKey, LastSlotIntHasher>(LargeCapacity);
        map.Add(1, new ClassKey(10));
        map.Add(key, new ClassKey(20));
        if (!lastValue)
            map.Add(key, new ClassKey(21));
        int values = map.ValueCount;
        Callback.OnEquals(1, map.TrimExcess);

        Assert.Throws<InvalidOperationException>(() => map.Remove(key, new ClassKey(20)));

        Assert.True(Callback.Disarm());
        Assert.Equal(2, map.Count);
        Assert.Equal(values, map.ValueCount);
        Assert.True(map.Contains(1, new ClassKey(10)));
        Assert.True(map.Remove(key, new ClassKey(20)));
        Assert.Equal(!lastValue, map.ContainsKey(key));

        // Emptying the group the value was in is a change like any other.
        map.Add(key, new ClassKey(30));
        Callback.OnEquals(1, () => map.RemoveAll(key));
        Assert.Throws<InvalidOperationException>(() => map.Remove(key, new ClassKey(30)));
        Assert.True(Callback.Disarm());
        Assert.Equal(1, map.Count);
        Assert.Equal(1, map.ValueCount);
        Assert.False(map.Remove(key, new ClassKey(30)));
        map.Add(key, new ClassKey(30));
        Assert.False(map.Remove(key, new ClassKey(31)));
    }

    private static readonly string[] s_pooledKinds =
    [
        nameof(PooledCelerityDictionary<int, int, LastSlotIntHasher>), nameof(PooledCeleritySet<int, LastSlotIntHasher>),
    ];

    public static TheoryData<string> PooledTables() => new(s_pooledKinds);

    [Theory]
    [MemberData(nameof(PooledTables))]
    public void PooledTable_DisposedByItsOwnCallback_Throws(string kind)
    {
        void Check<TKey>(Action<int, Action> arm, int n, Type expected, Func<int, int, bool>? answer = null)
            where TKey : IKey<TKey>
        {
            List<Action<Table<TKey>>> calls =
                [.. Mutations(Create<TKey, LastSlotHasher<TKey>>(kind), TKey.Create).Select(call => call.Run)];
            calls.Add(t => t.Contains(TKey.Create(3)));
            if (Create<TKey, LastSlotHasher<TKey>>(kind).Get is not null)
            {
                calls.Add(t => t.Get!(TKey.Create(3)));
                calls.Add(t => t.TryGet!(TKey.Create(3)));
            }

            foreach (Action<Table<TKey>> call in calls)
            {
                Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
                int hashes = 0;
                arm(n, () =>
                {
                    table.Dispose!();
                    hashes = Callback.Hashes;
                    StructKey.Answer = answer;
                });
                Exception? thrown = Record.Exception(() => call(table));
                StructKey.Answer = null;
                Assert.True(Callback.Disarm());
                Assert.IsType(expected, thrown);
                Assert.Equal(hashes, Callback.Hashes); // The hasher is not asked for a table that is gone.
                Assert.Throws<ObjectDisposedException>(() => table.Contains(TKey.Create(1)));
            }
        }

        // The first Equals of a struct key asks whether it is the default one, which is kept outside the arrays.
        foreach (bool present in (bool[])[false, true])
        {
            foreach (Action<Table<StructKey>> call in (Action<Table<StructKey>>[])
                [t => t.TryAdd(default, 1), t => t.Remove(default), t => t.Contains(default), t => t.Set?.Invoke(default, 1), t => t.TryGet?.Invoke(default), t => t.Get?.Invoke(default)])
            {
                Table<StructKey> table = CreateFilled<StructKey, LastSlotHasher<StructKey>>(kind, StructKey.Create);
                if (present)
                    table.TryAdd(default, 7);
                Callback.OnEquals(1, table.Dispose!);
                Exception? thrown = Record.Exception(() => call(table));
                if (Callback.Disarm()) // A set has no Set or Get to call.
                    Assert.IsType<ObjectDisposedException>(thrown);
            }
        }

        // Before the table is read there is nothing left to look in; after that, what was read is no longer the table's.
        Check<ClassKey>(Callback.OnHash, 1, typeof(ObjectDisposedException));
        Check<StructKey>(Callback.OnEquals, 1, typeof(ObjectDisposedException));
        Check<ClassKey>(Callback.OnEquals, 1, typeof(InvalidOperationException));
        Check<StructKey>(Callback.OnEquals, 2, typeof(InvalidOperationException));
        Check<StructKey>(Callback.OnEquals, 3, typeof(InvalidOperationException));

        // A disposed table has one vacant slot left. A struct key's Equals, which otherwise tells whether a slot is
        // vacant, must have no say in that, as it may have lost what it needs. First the default key equals every key
        // but itself, so that the slot seems to hold the key; then nothing equals anything, so that a search would
        // never end.
        foreach (Func<int, int, bool> answer in (Func<int, int, bool>[])[(a, b) => a == 0 && b != 0, (_, _) => false])
        {
            Check<StructKey>(Callback.OnHash, 1, typeof(ObjectDisposedException), answer);
            Check<StructKey>(Callback.OnEquals, 1, typeof(ObjectDisposedException), answer);
        }
    }

    private struct GuidHasher : IHashProvider<Guid>
    {
        public int Hash(Guid key)
        {
            Callback.Hash();
            return -1;
        }
    }

    [Theory]
    [MemberData(nameof(PooledTables))]
    public void PooledTable_DisposedByItsHasher_HasASlotLeftToEndTheSearchAt(string kind)
    {
        // For numbers and Guids, only the slot tells a search that it has ended. In an empty array it would read what
        // lies behind that.
        Check<int, LastSlotIntHasher>(id => id);
        Check<Guid, GuidHasher>(id => new Guid(id, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        void Check<TKey, THasher>(Func<int, TKey> key)
            where TKey : notnull
            where THasher : struct, IHashProvider<TKey>
        {
            Table<TKey> disposed = CreateFilled<TKey, THasher>(kind, key);
            disposed.Dispose!();
            object target = disposed.Dispose.Target!;
            FieldInfo slots = target.GetType().GetField(
                target is PooledCeleritySet<TKey, THasher> ? "_slots" : "_keys", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.Equal(default, Assert.Single((TKey[])slots.GetValue(target)!));

            foreach (Action<Table<TKey>> call in (Action<Table<TKey>>[])
                [t => t.Contains(key(3)), t => t.TryAdd(key(50), 50), t => t.Remove(key(3)), t => t.Set?.Invoke(key(3), 30)])
            {
                Table<TKey> table = CreateFilled<TKey, THasher>(kind, key);
                Callback.OnHash(1, table.Dispose!);
                Exception? thrown = Record.Exception(() => call(table));
                if (Callback.Disarm()) // A set has no Set to call.
                    Assert.IsType<ObjectDisposedException>(thrown);
            }
        }
    }

    [Theory]
    [MemberData(nameof(PooledTables))]
    public void PooledTable_WhoseHasherBreaksOffAResize_ReturnsTheNewArrays(string kind)
    {
        // The pool hands out the array that this thread returned last, unless a garbage collection has just emptied it.
        // That can happen a few times running, but arrays that are never returned do not come back in any attempt.
        bool returned = false;
        for (int attempt = 0; attempt < 20 && !returned; attempt++)
        {
            Table<ClassKey> table = CreateFilled<ClassKey, LastSlotHasher<ClassKey>>(kind, ClassKey.Create);
            ClassKey[] keys = RentAndReturn<ClassKey>();
            int[] values = RentAndReturn<int>();
            Callback.OnHash(2, () => table.TryAdd(new ClassKey(100), 100));

            Assert.Throws<InvalidOperationException>(() => table.EnsureCapacity(2 * LargeCapacity));

            Assert.True(Callback.Disarm());
            returned = keys == RentAndReturn<ClassKey>() && values == RentAndReturn<int>();
            table.Dispose!();
        }

        Assert.True(returned);

        static T[] RentAndReturn<T>()
        {
            T[] array = ArrayPool<T>.Shared.Rent(262_144);
            ArrayPool<T>.Shared.Return(array);
            return array;
        }
    }

    [Theory]
    [MemberData(nameof(PooledTables))]
    public void PooledTable_ChangedByItsHasherWhileEntriesMove_ThrowsAndKeepsOnlyThatChange(string kind)
    {
        // Removing key 1 hashes keys 2 and 3 to move them, and the search for the end of the run then tests a vacant slot.
        // A resize hashes each key.
        void Check<TKey>(Action<int, Action> arm, int n, Action<Table<TKey>> call) where TKey : IKey<TKey>
        {
            Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
            arm(n, () => table.EnsureCapacity(2 * LargeCapacity));
            Assert.Throws<InvalidOperationException>(() => call(table));
            Assert.True(Callback.Disarm());
            AssertHolds(table, [1, 2, 3], TKey.Create, key => key.Id);
        }

        for (int n = 2; n <= 3; n++)
        {
            Check<ClassKey>(Callback.OnHash, n, t => t.Remove(ClassKey.Create(1)));
            Check<StructKey>(Callback.OnHash, n, t => t.Remove(StructKey.Create(1)));
        }

        // Is the key default; is slot 1 vacant; is it key 1; are slots 2, 3 and 4 vacant.
        Check<StructKey>(Callback.OnEquals, 6, t => t.Remove(StructKey.Create(1)));

        for (int n = 1; n <= 3; n++)
        {
            Check<ClassKey>(Callback.OnHash, n, t => t.TrimExcess());
            Check<ClassKey>(Callback.OnHash, n, t => t.EnsureCapacity(4 * LargeCapacity));
        }
    }

    [Fact]
    public void PooledDictionary_ResizedByAValueInContainsValue_Throws()
    {
        using var dictionary = new PooledCelerityDictionary<int, ClassKey, LastSlotIntHasher>(LargeCapacity);
        for (int id = 1; id <= 3; id++)
            dictionary.Add(id, new ClassKey(id));

        foreach (int wanted in (int[])[1, 50])
        {
            Callback.OnEquals(1, () =>
            {
                dictionary.TrimExcess();
                dictionary.EnsureCapacity(LargeCapacity);
            });
            var ex = Assert.Throws<InvalidOperationException>(() => dictionary.ContainsValue(new ClassKey(wanted)));
            Assert.Contains("value", ex.Message);
            Assert.True(Callback.Disarm());
        }

        Assert.True(dictionary.ContainsValue(new ClassKey(3)));
        Assert.False(dictionary.ContainsValue(new ClassKey(50)));
    }

    [Fact]
    public Task LinkedDictionary_ChangedByAValueInContainsValue_Throws() =>
        EndsAsync(() =>
        {
            // The search follows the links between the entries. Clearing the dictionary makes them all lead to the first
            // entry, so the search never came to an end.
            foreach (Change change in Enum.GetValues<Change>())
            {
                for (int n = 1; n <= 3; n++)
                {
                    foreach (int wanted in (int[])[n, 50])
                    {
                        var dictionary = new LinkedDictionary<int, ClassKey, LastSlotIntHasher>(LargeCapacity);
                        ValueThrows(
                            dictionary, dictionary.TrimExcess, dictionary.EnsureCapacity, change, n,
                            () => dictionary.ContainsValue(new ClassKey(wanted)));
                    }
                }
            }
        });

    [Theory]
    [InlineData(Change.Trim)]
    [InlineData(Change.Grow)]
    [InlineData(Change.Clear)]
    [InlineData(Change.Add)]
    [InlineData(Change.RemoveOther)]
    public void LinkedOrSmallDictionary_ChangedByTheValueOfAPairBeingRemoved_Throws(Change change)
    {
        // The pair was compared with the value the key had before the change, and the key then removed with any value.
        foreach (int wanted in (int[])[3, 50])
        {
            KeyValuePair<int, ClassKey?> pair = new(3, new ClassKey(wanted));
            var linked = new LinkedDictionary<int, ClassKey, LastSlotIntHasher>(LargeCapacity);
            ValueThrows(linked, linked.TrimExcess, linked.EnsureCapacity, change, 1, () => RemovePair(linked, pair));
            var small = new SmallDictionary<int, ClassKey>(LargeCapacity);
            ValueThrows(small, small.TrimExcess, small.EnsureCapacity, change, 1, () => RemovePair(small, pair));
        }
    }

    private static bool RemovePair<TKey, TValue>(IDictionary<TKey, TValue> dictionary, KeyValuePair<TKey, TValue> pair) =>
        dictionary.Remove(pair);

    private static void ValueThrows(
        IDictionary<int, ClassKey?> dictionary, Action trimExcess, Func<int, int> ensureCapacity, Change change, int nthEquals,
        Func<bool> call)
    {
        var table = new Table<int>
        {
            TryAdd = (key, value) => { dictionary.Add(key, new ClassKey(value)); return true; },
            Remove = dictionary.Remove,
            Contains = dictionary.ContainsKey,
            TryGet = key => dictionary.TryGetValue(key, out ClassKey? value) ? value!.Id : null,
            Keys = () => dictionary.Keys,
            Count = () => dictionary.Count,
            Clear = dictionary.Clear,
            TrimExcess = trimExcess,
            EnsureCapacity = capacity => ensureCapacity(capacity),
        };
        for (int id = 1; id <= 3; id++)
            table.TryAdd(id, id);
        int[] expected = [];
        Callback.OnEquals(nthEquals, () => expected = Apply(table, change, id => id));

        Assert.Throws<InvalidOperationException>(() => call());

        Assert.True(Callback.Disarm());
        AssertHolds(table, expected, id => id, key => key);
    }

    [Fact]
    public void LinkedOrSmallDictionary_RemovingAPair_DoesNotRemoveAValueThatReplacedIt()
    {
        // They used to search for the key twice, once to compare the value and once to remove the key. A callback of the
        // second search that replaced the value lost the new one.
        foreach (Func<IDictionary<ClassKey, int>> create in (Func<IDictionary<ClassKey, int>>[])
            [() => new LinkedDictionary<ClassKey, int, LastSlotHasher<ClassKey>>(), () => new SmallDictionary<ClassKey, int>()])
        {
            foreach (Action<int, Action> on in (Action<int, Action>[])[Callback.OnHash, Callback.OnEquals])
            {
                for (int n = 1; n <= 8; n++)
                {
                    IDictionary<ClassKey, int> dictionary = create();
                    for (int id = 1; id <= 3; id++)
                        dictionary.Add(new ClassKey(id), id);
                    on(n, () => dictionary[new ClassKey(3)] = 4);

                    bool removed = RemovePair(dictionary, new(new ClassKey(3), 3));

                    bool replaced = Callback.Disarm();
                    Assert.Equal(!replaced, removed);
                    Assert.Equal(replaced ? [1, 2, 4] : [1, 2], dictionary.Values);
                }
            }
        }
    }

    [Fact]
    public void LinkedDictionary_WhoseValueMovesEntriesInContainsValue_Throws()
    {
        // From the second compare on, the entry being compared moves in front of the one compared before it, so that one
        // is always next.
        var dictionary = new LinkedDictionary<int, ClassKey, LastSlotIntHasher>();
        for (int id = 1; id <= 3; id++)
            dictionary.Add(id, new ClassKey(id));
        int compares = 1;
        void MoveToFront()
        {
            if (++compares > 1000)
                throw new TimeoutException("Still comparing values.");
            dictionary.MoveToFront(compares % 2 == 0 ? 2 : 1);
            Callback.OnEquals(1, MoveToFront);
        }

        Callback.OnEquals(2, MoveToFront);
        Assert.Throws<InvalidOperationException>(() => dictionary.ContainsValue(new ClassKey(50)));
        Callback.Disarm();
        Assert.Equal([2, 1, 3], dictionary.Keys);
    }

    [Theory]
    [InlineData(nameof(LinkedDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(LinkedSet<int, LastSlotIntHasher>))]
    public void LinkedTable_TakesAMoveAsAChange(string kind)
    {
        List<Action<Table<ClassKey>>> calls =
            [.. Mutations(Create<ClassKey, LastSlotHasher<ClassKey>>(kind), ClassKey.Create).Select(call => call.Run)];
        calls.Add(t => t.Contains(new ClassKey(3)));
        foreach (Action<Table<ClassKey>> call in calls)
        {
            foreach (int move in (int[])[0, 1])
            {
                Table<ClassKey> table = CreateFilled<ClassKey, LastSlotHasher<ClassKey>>(kind, ClassKey.Create);
                Callback.OnEquals(1, () => table.Moves[move].Run(new ClassKey(2)));

                Assert.Throws<InvalidOperationException>(() => call(table));

                Assert.True(Callback.Disarm());
                AssertHolds(table, move == 0 ? [1, 3, 2] : [2, 1, 3], ClassKey.Create, key => key.Id);
            }
        }
    }

    [Fact]
    public void PooledSet_ResizedByItsHasherDuringAResize_DoesNotReturnAnArrayTwice()
    {
        // An array in the pool twice is rented twice, and its two owners overwrite each other.
        var set = new PooledCeleritySet<ClassKey, LastSlotHasher<ClassKey>>(LargeCapacity);
        for (int id = 1; id <= 3; id++)
            set.Add(new ClassKey(id));
        Callback.OnHash(1, set.TrimExcess);
        Assert.Throws<InvalidOperationException>(() => set.EnsureCapacity(2 * LargeCapacity));
        Assert.True(Callback.Disarm());

        var rented = new List<ClassKey?[]>();
        for (int i = 0; i < 64; i++)
            rented.Add(ArrayPool<ClassKey?>.Shared.Rent(131_072));
        Assert.Equal(rented.Count, rented.Distinct().Count());
        foreach (ClassKey?[] array in rented)
            ArrayPool<ClassKey?>.Shared.Return(array);
        set.Dispose();
    }

    // Rents buffers of the size a table has just returned, and fills them with someone else's entries.
    private static void FillReturned<T>(T foreign)
    {
        T[][] rented = [.. Enumerable.Range(0, 8).Select(_ => ArrayPool<T>.Shared.Rent(131_072))];
        foreach (T[] array in rented)
        {
            Array.Fill(array, foreign);
            ArrayPool<T>.Shared.Return(array);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public void PooledTables_NeverSearchABufferThatHasANewOwner(int id)
    {
        // The new owner leaves no vacant slot, so a search that went on would never end.
        var dictionary = new PooledCelerityDictionary<ClassKey, int, LastSlotHasher<ClassKey>>(LargeCapacity);
        var set = new PooledCeleritySet<ClassKey, LastSlotHasher<ClassKey>>(LargeCapacity);
        for (int i = 2; i <= 3; i++)
        {
            dictionary.Add(new ClassKey(i), i);
            set.Add(new ClassKey(i));
        }

        void Check(Action trim, Action call)
        {
            Callback.OnEquals(1, () =>
            {
                trim();
                FillReturned(new ClassKey(-999));
            });
            Assert.Throws<InvalidOperationException>(call);
            Assert.True(Callback.Disarm());
        }

        void Grow()
        {
            dictionary.EnsureCapacity(LargeCapacity);
            set.EnsureCapacity(LargeCapacity);
        }

        Check(dictionary.TrimExcess, () => dictionary.ContainsKey(new ClassKey(id)));
        Grow();
        Check(dictionary.TrimExcess, () => dictionary.TryAdd(new ClassKey(id), id));
        Check(set.TrimExcess, () => set.Contains(new ClassKey(id)));
        Grow();
        Check(set.TrimExcess, () => set.TryAdd(new ClassKey(id)));
        dictionary.Dispose();
        set.Dispose();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void EnumeratingAndResizing_CallNoEquals(string kind)
    {
        // One that did could change the table, or return its arrays to the pool, with nothing left to notice it.
        Table<StructKey> table = CreateFilled<StructKey, LastSlotHasher<StructKey>>(kind, StructKey.Create);
        Callback.OnEquals(1, () => throw new InvalidOperationException("Equals was called."));

        int[] ids = [.. table.Keys().Select(key => key.Id)];
        table.EnsureCapacity(2 * LargeCapacity);
        table.TrimExcess();

        Assert.False(Callback.Disarm());
        Assert.Equal([1, 2, 3], ids.Order());
        AssertHolds(table, [1, 2, 3], StructKey.Create, key => key.Id);
    }

    [Fact]
    public void ContainsValue_CallsNoEqualsOfAKey()
    {
        var plain = new CelerityDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var pooled = new PooledCelerityDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var hashCaching = new HashCachingDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var robinHood = new RobinHoodDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var swiss = new SwissDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var linked = new LinkedDictionary<StructKey, int, LastSlotHasher<StructKey>>();
        var small = new SmallDictionary<StructKey, int>();
        Check(plain, plain.ContainsValue);
        Check(pooled, pooled.ContainsValue);
        Check(hashCaching, hashCaching.ContainsValue);
        Check(robinHood, robinHood.ContainsValue);
        Check(swiss, swiss.ContainsValue);
        Check(linked, linked.ContainsValue);
        Check(small, small.ContainsValue);
        pooled.Dispose();

        static void Check(IDictionary<StructKey, int> dictionary, Func<int, bool> containsValue)
        {
            for (int id = 1; id <= 3; id++)
                dictionary.Add(new StructKey(id), id);
            Callback.OnEquals(1, () => throw new InvalidOperationException("Equals was called."));

            Assert.True(containsValue(3));
            Assert.False(containsValue(50));

            Assert.False(Callback.Disarm());
        }
    }

    [Theory]
    [InlineData(nameof(CelerityDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(CeleritySet<int, LastSlotIntHasher>))]
    [InlineData(nameof(CelerityMultiMap<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(CelerityMultiSet<int, LastSlotIntHasher>))]
    public void Removal_WhoseKeyChangesTheTableOnTheVacantSlotAfterTheLastEntry_Throws(string kind)
    {
        // Finding key 1: is it default, is its slot vacant, is it key 1. Closing the gap: are the next three slots vacant.
        foreach (Change change in Enum.GetValues<Change>())
        {
            Table<StructKey> table = CreateFilled<StructKey, LastSlotHasher<StructKey>>(kind, StructKey.Create);
            int[] expected = [];
            Callback.OnEquals(6, () => expected = Apply(table, change, StructKey.Create));

            Assert.Throws<InvalidOperationException>(() => table.Remove(new StructKey(1)));

            Assert.True(Callback.Disarm());
            if (change != Change.RemoveOther) // Which removes key 1 itself.
                AssertHolds(table, expected, StructKey.Create, key => key.Id);
        }
    }

    [Theory]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>), false)]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>), true)]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>), false)]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>), true)]
    public void SwissResize_WhoseHasherChangesTheDefaultKey_PutsItBack(string kind, bool present)
    {
        Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        if (present)
            table.TryAdd(0, 7);
        Callback.OnHash(2, () =>
        {
            Assert.Equal(present, table.Remove(0));
            table.TryAdd(0, 8);
            if (present)
                table.Remove(0);
        });

        Assert.Throws<InvalidOperationException>(table.TrimExcess);

        Assert.True(Callback.Disarm());
        Assert.Equal(present, table.Contains(0));
        Assert.Equal(present ? 4 : 3, table.Count());
        if (table.TryGet is not null)
            Assert.Equal(present ? 7 : null, table.TryGet(0));
        Assert.Equal(present, table.Remove(0));
        AssertHolds(table, [1, 2, 3], id => id, key => key);
    }

    [Theory]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>), false)]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>), true)]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>), false)]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>), true)]
    public void SwissResize_ThatIsPutBack_LetsNoEnumeratorCrossIt(string kind, bool hasherAdds)
    {
        Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        IEnumerator<int> before = table.Keys().GetEnumerator();
        Assert.True(before.MoveNext());
        List<int> seen = [before.Current];
        IEnumerator<int>? during = null;
        Callback.OnHash(2, () =>
        {
            // The new table holds only one key yet. An enumerator over all three must not go on in it.
            Assert.Throws<InvalidOperationException>(() => before.MoveNext());
            if (hasherAdds)
                table.TryAdd(100, 100);
            during = table.Keys().GetEnumerator();
            Assert.True(during.MoveNext());
            if (!hasherAdds)
                throw new InvalidOperationException("The hasher fails.");
        });

        Assert.Throws<InvalidOperationException>(table.TrimExcess);

        Assert.True(Callback.Disarm());
        Assert.Throws<InvalidOperationException>(() => during!.MoveNext());
        while (before.MoveNext())
            seen.Add(before.Current);
        Assert.Equal([1, 2, 3], seen.Order());
        AssertHolds(table, [1, 2, 3], id => id, key => key);
    }

    [Theory]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>))]
    public void SwissResize_EndsEnumeratorsFromBeforeItAndThoseItsHasherMade(string kind)
    {
        foreach (bool trim in (bool[])[true, false])
        {
            Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
            IEnumerator<int> before = table.Keys().GetEnumerator();
            IEnumerator<int>? during = null;
            Callback.OnHash(2, () => during = table.Keys().GetEnumerator());

            if (trim)
                table.TrimExcess();
            else
                table.EnsureCapacity(2 * LargeCapacity);

            Assert.True(Callback.Disarm());
            Assert.Throws<InvalidOperationException>(() => before.MoveNext());
            Assert.Throws<InvalidOperationException>(() => during!.MoveNext());
            AssertHolds(table, [1, 2, 3], id => id, key => key);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void MultiSet_TakesANewCountForAPresentElementAsAChange(int element)
    {
        var set = new CelerityMultiSet<int, LastSlotIntHasher>(LargeCapacity);
        for (int id = 0; id <= 3; id++)
            set.Add(id, id + 1);
        CelerityMultiSet<int, LastSlotIntHasher>.Enumerator before = set.GetEnumerator();
        // Element 2 has been moved by then, so its new count would be lost, though not from TotalCount.
        Callback.OnHash(2, () => set.SetCount(element, 20));

        Assert.Throws<InvalidOperationException>(set.TrimExcess);

        Assert.True(Callback.Disarm());
        Assert.Throws<InvalidOperationException>(() => before.MoveNext());
        Assert.Equal(20, set.GetCount(element));
        Assert.Equal(set.TotalCount, set.Sum(entry => entry.Value));
    }

    // The Swiss tables count their versions in a field of its own. A change that raised only the version itself would
    // leave the next one without an effect, unless that is a resize, which takes two versions. So each kind of change is
    // followed here, at least once, by one that takes a single version.
    [Theory]
    [MemberData(nameof(Tables))]
    public void EveryChange_EndsTheEnumeratorsMadeSinceTheChangeBeforeIt(string kind)
    {
        Table<int> table = Create<int, LastSlotIntHasher>(kind);
        (string Name, Action Run)[] changes =
        [
            ("add a key", () => table.TryAdd(1, 1)),
            ("add the default key", () => table.TryAdd(0, 1)),
            ("remove a key", () => table.Remove(1)),
            ("remove the default key", () => table.Remove(0)),
            ("set the default key", () => (table.Set ?? ((key, value) => table.TryAdd(key, value)))(0, 1)),
            ("add a key before the trim", () => table.TryAdd(3, 3)),
            ("trim", table.TrimExcess),
            ("add a key after the trim", () => table.TryAdd(4, 4)),
            ("grow", () => table.EnsureCapacity(1000)),
            .. OnlyThisType(0),
            .. OnlyThisType(5),
            ("clear", table.Clear),
            ("add a key after all others", () => table.TryAdd(2, 2)),
        ];

        IEnumerable<(string, Action)> OnlyThisType(int key) => table.MoreMutations.SelectMany(more => ((string, Action)[])
        [
            ($"add {key} before {more.Name}", () => table.TryAdd(key, 3)),
            ($"{more.Name} of {key}", () => more.Run(key)),
        ]);

        foreach ((string name, Action run) in changes)
        {
            IEnumerator<int> enumerator = table.Keys().GetEnumerator();
            run();
            Assert.True(Record.Exception(() => enumerator.MoveNext()) is InvalidOperationException, $"{kind}: {name}");
        }

        Assert.Equal([2], table.Keys());
    }

    [Theory]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>))]
    public void SwissResize_TriedAgain_RevivesNoEnumeratorOfTheFirstTry(string kind)
    {
        Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        List<IEnumerator<int>> firstTry = [];
        Callback.OnHash(2, () =>
        {
            for (int id = 100; id < 104; id++)
            {
                firstTry.Add(table.Keys().GetEnumerator());
                table.TryAdd(id, id);
            }
        });
        Assert.Throws<InvalidOperationException>(table.TrimExcess);

        Callback.OnHash(2, () =>
        {
            for (int id = 100; id < 104; id++)
            {
                Assert.All(firstTry, enumerator => Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext()));
                table.TryAdd(id, id);
            }
        });
        Assert.Throws<InvalidOperationException>(table.TrimExcess);

        Assert.True(Callback.Disarm());
        for (int id = 4; id < 10; id++)
        {
            Assert.All(firstTry, enumerator => Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext()));
            table.TryAdd(id, id);
        }
    }

    [Theory]
    [InlineData(nameof(SwissDictionary<int, int, LastSlotIntHasher>))]
    [InlineData(nameof(SwissSet<int, LastSlotIntHasher>))]
    public void SwissResize_InsideOthers_LetsNoEnumeratorCrossAnyOfThem(string kind)
    {
        const int Depth = 6;
        Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
        for (int id = 4; id <= Depth + 1; id++)
            table.TryAdd(id, id);

        // Each table holds one key less than the one around it when its hasher starts the next resize.
        List<IEnumerator<int>> outside = [table.Keys().GetEnumerator()];
        int resizes = 0;
        void ResizeAgain()
        {
            Assert.All(outside, enumerator => Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext()));
            if (++resizes == Depth)
                return;

            outside.Add(table.Keys().GetEnumerator());
            Callback.OnHash(Depth + 1 - resizes, ResizeAgain);
            table.EnsureCapacity(100 << resizes);
        }

        Callback.OnHash(Depth + 1, ResizeAgain);
        Assert.Throws<InvalidOperationException>(table.TrimExcess);

        Assert.True(Callback.Disarm());
        Assert.Equal(Depth, resizes);
        Assert.All(outside.Skip(1), enumerator => Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext()));
        List<int> seen = [];
        while (outside[0].MoveNext())
            seen.Add(outside[0].Current);
        Assert.Equal(Enumerable.Range(1, Depth + 1), seen.Order());
    }

    [Theory]
    [MemberData(nameof(RehashingTables))]
    public void GrowingAdd_LetsNoEnumeratorCrossIt(string kind)
    {
        foreach ((bool withSetter, bool hasherThrows) in ((bool, bool)[])[(false, false), (false, true), (true, false), (true, true)])
        {
            Table<int> table = CreateFilled<int, LastSlotIntHasher>(kind, id => id);
            Action<int, int>? add = withSetter ? table.Set : (id, value) => table.TryAdd(id, value);
            if (add is null)
                continue;

            table.TrimExcess();
            bool grew = false;
            for (int id = 4; !grew; id++)
            {
                IEnumerator<int> before = table.Keys().GetEnumerator();
                IEnumerator<int>? during = null;
                // The first hash is the new key's. If there is a second, the add moves entries to a larger table.
                Callback.OnHash(2, () =>
                {
                    during = table.Keys().GetEnumerator();
                    if (hasherThrows)
                        throw new InvalidOperationException("The hasher fails.");
                });
                Exception? thrown = Record.Exception(() => add(id, id));
                grew = Callback.Disarm();
                Assert.Equal(grew && hasherThrows, thrown is not null);
                if (!grew)
                    continue;

                if (!hasherThrows || kind.StartsWith("Swiss")) // The others fill the larger table out of sight.
                    Assert.Throws<InvalidOperationException>(() => during!.MoveNext());
                if (!hasherThrows)
                {
                    Assert.Throws<InvalidOperationException>(() => before.MoveNext());
                    continue;
                }

                List<int> seen = [];
                while (before.MoveNext())
                    seen.Add(before.Current);
                Assert.Equal(Enumerable.Range(1, id - 1), seen.Order());
            }
        }
    }

    [Fact]
    public void SwissResize_ThatIsPutBack_LeavesNoMoreRoomThanBefore()
    {
        // With the larger table's room, the small one could fill up, and a search for an absent key would never end.
        var dictionary = new SwissDictionary<int, int, LastSlotIntHasher> { [1] = 1 };
        var set = new SwissSet<int, LastSlotIntHasher> { 1 };
        Check(dictionary.EnsureCapacity, dictionary.Clear);
        Check(set.EnsureCapacity, set.Clear);

        static void Check(Func<int, int> ensureCapacity, Action clear)
        {
            int room = ensureCapacity(0);
            Callback.OnHash(1, () => throw new InvalidOperationException("The hasher fails."));

            Assert.Throws<InvalidOperationException>(() => ensureCapacity(1000));

            Assert.True(Callback.Disarm());
            Assert.Equal(room, ensureCapacity(0));
            clear();
            Assert.Equal(room, ensureCapacity(0));
        }
    }

    [Fact]
    public void PooledDictionary_DisposedByTheDefaultKeysValueInContainsValue_Throws()
    {
        var dictionary = new PooledCelerityDictionary<int, ClassKey, LastSlotIntHasher> { { 0, new ClassKey(1) }, { 5, new ClassKey(2) } };
        Assert.True(dictionary.ContainsValue(new ClassKey(1)));
        Callback.OnEquals(1, dictionary.Dispose);
        Assert.Throws<InvalidOperationException>(() => dictionary.ContainsValue(new ClassKey(2)));
        Assert.True(Callback.Disarm());
    }

    private readonly record struct Narrow3(byte A, byte B, byte C);

    private readonly record struct Narrow6(short A, short B, short C);

    private readonly record struct Wide3(int A, int B, int C);

    private readonly record struct Wide5(int A, int B, int C, int D, int E);

    private readonly record struct Wide7(int A, int B, int C, int D, int E, int F, int G);

    private readonly record struct Wide9(int A, int B, int C, int D, int E, int F, int G, int H, int I);

    // A slot is vacant when all its bits are zero, however wide the key and wherever its only set bit is.
    [Fact]
    public void KeysWithASingleSetBit_AreNeverTakenForVacantSlots()
    {
        Check<byte>(1);
        Check<ushort>(2);
        Check<Narrow3>(3);
        Check<int>(4);
        Check<Narrow6>(6);
        Check<long>(8);
        Check<Wide3>(12);
        Check<Guid>(16);
        Check<Wide5>(20);
        Check<(long, long, long)>(24);
        Check<Wide7>(28);
        Check<(Guid, Guid)>(32);
        Check<Wide9>(36);

        static void Check<TKey>(int size) where TKey : struct
        {
            Assert.Equal(size, Unsafe.SizeOf<TKey>());
            var keys = new TKey[8 * size];
            for (int bit = 0; bit < keys.Length; bit++)
                MemoryMarshal.AsBytes(keys.AsSpan(bit, 1))[bit / 8] = (byte)(1 << (bit % 8));

            foreach (string kind in s_kinds)
            {
                // From one slot, so that every rebuild moves keys, with a removal in between.
                Table<TKey> table = Create<TKey, DefaultHasher<TKey>>(kind);
                table.TrimExcess();
                for (int i = 0; i < keys.Length; i++)
                    Assert.True(table.TryAdd(keys[i], i + 1));
                table.EnsureCapacity(1000);
                table.TrimExcess();
                TKey[] found = [.. table.Keys()];
                Assert.True(
                    keys.ToHashSet().SetEquals(found) && found.Length == keys.Length,
                    $"{kind}: {found.Length} of {keys.Length}; missing {string.Join(", ", keys.Except(found).Take(3))}");
                for (int i = 0; i < keys.Length; i += 2)
                    Assert.True(table.Remove(keys[i]));
                Assert.Equal(keys.Length / 2, table.Count());
                Assert.All(keys.Where((_, i) => i % 2 == 1), key => Assert.True(table.Contains(key)));
            }
        }
    }
}
