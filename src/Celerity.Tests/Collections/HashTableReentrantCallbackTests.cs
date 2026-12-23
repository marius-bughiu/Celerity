using System.Buffers;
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
/// A lookup must now answer from the table as it was when it hashed the key, and a mutation must throw and leave only
/// what the callback did. The tables that rent their arrays throw from a lookup too, since the old arrays may belong to
/// someone else by then. Every table starts with 131,072 slots and holds keys that all hash to the last of them, so a
/// slot kept from before a trim is a long way outside the table.
/// </para>
/// </summary>
public class HashTableReentrantCallbackTests
{
    private const int LargeCapacity = 90_000;

    // Runs an action once, during the Nth Equals or hash after it is armed.
    private static class Callback
    {
        [ThreadStatic]
        private static int s_equalsLeft;

        [ThreadStatic]
        private static int s_hashesLeft;

        [ThreadStatic]
        private static Action? s_action;

        public static void OnEquals(int n, Action action) => (s_equalsLeft, s_hashesLeft, s_action) = (n, 0, action);

        public static void OnHash(int n, Action action) => (s_equalsLeft, s_hashesLeft, s_action) = (0, n, action);

        // Returns whether the action ran.
        public static bool Disarm()
        {
            bool ran = s_action is null;
            (s_equalsLeft, s_hashesLeft, s_action) = (0, 0, null);
            return ran;
        }

        public static void Equals() => Tick(ref s_equalsLeft);

        public static void Hash() => Tick(ref s_hashesLeft);

        private static void Tick(ref int left)
        {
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

        public override int GetHashCode() => id;
    }

    // Equals also runs on this one to test a slot, or the key itself, for default.
    public readonly struct StructKey(int id) : IKey<StructKey>
    {
        public int Id => id;

        public static StructKey Create(int id) => new(id);

        public bool Equals(StructKey other)
        {
            Callback.Equals();
            return other.Id == Id;
        }

        public override bool Equals(object? obj) => obj is StructKey other && Equals(other);

        public override int GetHashCode() => id;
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

        public static Table<TKey> Of(
            IDictionary<TKey, int> d,
            Func<TKey, int, bool> tryAdd,
            Action trim,
            Action<int> ensure,
            Action? dispose = null) => new()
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
            };

        public static Table<TKey> Of(
            ISet<TKey> s, Action trim, Action<int> ensure, Action? dispose = null) => new()
            {
                TryAdd = (key, _) => s.Add(key),
                Remove = s.Remove,
                Contains = s.Contains,
                Keys = () => s,
                Count = () => s.Count,
                Clear = s.Clear,
                TrimExcess = trim,
                EnsureCapacity = ensure,
                Dispose = dispose,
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

    // Applies the change, and returns the ids the table should hold after it.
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

    public static TheoryData<string, Change> TablesAndChanges()
    {
        var data = new TheoryData<string, Change>();
        foreach (string kind in s_kinds)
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
        Assert.Equal(ids, table.Keys().Select(idOf).Order());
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

        return calls;
    }

    [Theory]
    [MemberData(nameof(TablesAndChanges))]
    public void Mutation_WhoseKeyChangesTheTableInEquals_ThrowsAndKeepsOnlyThatChange(string kind, Change change)
    {
        for (int n = 1; n <= EqualsToFindKey3<ClassKey>(kind); n++)
            MutationThrows<ClassKey>(kind, change, n);

        // The first is on the key itself, before the table is read, so a change made there is harmless.
        for (int n = 2; n <= EqualsToFindKey3<StructKey>(kind); n++)
            MutationThrows<StructKey>(kind, change, n);
    }

    // How many times looking key 3 up calls Equals: once per key, and for a struct key also to tell whether it is default
    // and, in the tables that keep no hash or tag per slot, whether each slot is vacant.
    private static int EqualsToFindKey3<TKey>(string kind) where TKey : IKey<TKey>
    {
        if (!typeof(TKey).IsValueType)
            return 3;

        return kind.StartsWith("HashCaching") || kind.StartsWith("Swiss") ? 4 : 7;
    }

    private static void MutationThrows<TKey>(string kind, Change change, int nthEquals) where TKey : IKey<TKey>
    {
        foreach ((string name, Action<Table<TKey>> run) in Mutations(Create<TKey, LastSlotHasher<TKey>>(kind), TKey.Create))
        {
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
    public void Lookup_WhoseKeyChangesTheTableInEquals_AnswersFromTheTableItStartedWith(string kind, Change change)
    {
        LookupAnswers<ClassKey>(kind, change, EqualsToFindKey3<ClassKey>(kind));
        LookupAnswers<StructKey>(kind, change, EqualsToFindKey3<StructKey>(kind));
    }

    private static void LookupAnswers<TKey>(string kind, Change change, int nthEquals) where TKey : IKey<TKey>
    {
        // Runs in the Equals that finds key 3, which is the last one of the lookup.
        bool keepsValues = change is Change.Trim or Change.Grow or Change.Add;
        List<Func<Table<TKey>, int?>> lookups = [t => t.Contains(TKey.Create(3)) ? 3 : null];
        if (Create<TKey, LastSlotHasher<TKey>>(kind) is { TryGet: not null })
        {
            lookups.Add(t => t.TryGet!(TKey.Create(3)));
            lookups.Add(t => t.Get!(TKey.Create(3)));
        }

        foreach (Func<Table<TKey>, int?> lookup in lookups)
        {
            // Clearing the table, or removing key 1, writes to the arrays the lookup is using. What it answers then is
            // not specified, only that it reads nothing outside them.
            if (!keepsValues && lookup != lookups[0])
                continue;

            Table<TKey> table = CreateFilled<TKey, LastSlotHasher<TKey>>(kind, TKey.Create);
            int[] expected = [];
            Callback.OnEquals(nthEquals, () => expected = Apply(table, change, TKey.Create));

            int? found = null;
            Exception? thrown = Record.Exception(() => found = lookup(table));

            Assert.True(Callback.Disarm());
            if (table.IsPooled)
            {
                Assert.IsType<InvalidOperationException>(thrown);
            }
            else
            {
                Assert.Null(thrown);
                if (keepsValues)
                    Assert.Equal(3, found);
            }

            AssertHolds(table, expected, TKey.Create, key => key.Id);
        }
    }

    [Theory]
    [MemberData(nameof(TablesAndChanges))]
    public void AnyCall_WhoseHasherChangesTheTable_SeesTheChange(string kind, Change change)
    {
        // The key is hashed before anything is read, so the call simply runs on the changed table.
        AnyCallSeesTheChange<ClassKey, LastSlotHasher<ClassKey>>(kind, change, ClassKey.Create, key => key.Id);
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
        AnyCallSeesTheChange(() =>
        {
            var t = new IntDictionary<int, LastSlotIntHasher>(LargeCapacity);
            return Table<int>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
        }, change, id => id, key => key);
        AnyCallSeesTheChange(() =>
        {
            var t = new LongDictionary<int, LastSlotIntHasher>(LargeCapacity);
            return Table<long>.Of(t, t.TryAdd, t.TrimExcess, n => t.EnsureCapacity(n));
        }, change, id => id, key => (int)key);
        AnyCallSeesTheChange(() =>
        {
            var t = new IntSet<LastSlotIntHasher>(LargeCapacity);
            return Table<int>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
        }, change, id => id, key => key);
        AnyCallSeesTheChange(() =>
        {
            var t = new LongSet<LastSlotIntHasher>(LargeCapacity);
            return Table<long>.Of(t, t.TrimExcess, n => t.EnsureCapacity(n));
        }, change, id => id, key => (int)key);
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
            AssertHolds(table, expected.Where(id => id != removed).Order().ToArray(), key, idOf);
        }

        Check(t => Assert.Equal(!cleared, t.Contains(key(3))));
        Check(t => Assert.False(t.Contains(key(50))));
        Check(t => Assert.True(t.TryAdd(key(50), 50)), added: 50);
        Check(t => Assert.Equal(!cleared, t.Remove(key(3))), removed: 3);
        if (shape.TryGet is not null)
            Check(t => Assert.Equal(cleared ? null : 3, t.TryGet!(key(3))));
        if (shape.Set is not null)
            Check(t => t.Set!(key(50), 50), added: 50);
        if (shape.Get is not null && !cleared)
            Check(t => Assert.Equal(3, t.Get!(key(3))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultiMapRemove_WhoseValueChangesTheMapInEquals_Throws(bool lastValue)
    {
        var map = new CelerityMultiMap<int, ClassKey, LastSlotIntHasher>(LargeCapacity);
        map.Add(1, new ClassKey(10));
        map.Add(2, new ClassKey(20));
        if (!lastValue)
            map.Add(2, new ClassKey(21));
        int values = map.ValueCount;
        Callback.OnEquals(1, map.TrimExcess);

        Assert.Throws<InvalidOperationException>(() => map.Remove(2, new ClassKey(20)));

        Assert.True(Callback.Disarm());
        Assert.Equal(2, map.Count);
        Assert.Equal(values, map.ValueCount);
        Assert.True(map.Contains(1, new ClassKey(10)));
        Assert.True(map.Remove(2, new ClassKey(20)));
        Assert.Equal(!lastValue, map.ContainsKey(2));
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
        void Check<TKey>(Action<int, Action> arm, int n, Type expected) where TKey : IKey<TKey>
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
                arm(n, table.Dispose!);
                Exception? thrown = Record.Exception(() => call(table));
                Assert.True(Callback.Disarm());
                Assert.IsType(expected, thrown);
                Assert.Throws<ObjectDisposedException>(() => table.Contains(TKey.Create(1)));
            }
        }

        // Before the table is read there is nothing left to look in; after that, what was read is no longer the table's.
        Check<ClassKey>(Callback.OnHash, 1, typeof(ObjectDisposedException));
        Check<StructKey>(Callback.OnEquals, 1, typeof(ObjectDisposedException));
        Check<ClassKey>(Callback.OnEquals, 1, typeof(InvalidOperationException));
        Check<StructKey>(Callback.OnEquals, 2, typeof(InvalidOperationException));
        Check<StructKey>(Callback.OnEquals, 3, typeof(InvalidOperationException));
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
            Assert.Throws<InvalidOperationException>(() => dictionary.ContainsValue(new ClassKey(wanted)));
            Assert.True(Callback.Disarm());
        }

        Assert.True(dictionary.ContainsValue(new ClassKey(3)));
        Assert.False(dictionary.ContainsValue(new ClassKey(50)));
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
}
