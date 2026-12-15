using System.Collections;
using System.Reflection;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// <c>TrimExcess</c> and <c>EnsureCapacity</c> on <see cref="SwissDictionary{TKey, TValue, THasher}"/> and
/// <see cref="SwissSet{T, THasher}"/> must count the room that tombstones take.
///
/// <para>
/// A Swiss table removes an entry by leaving a tombstone when the entry's group has no empty slot, and each
/// tombstone uses up one unit of the growth budget until a rebuild drops it. <c>TrimExcess</c> used to rebuild
/// only when the table changed size, so at an unchanged size it kept every tombstone, although its docs say it
/// drops them. <c>EnsureCapacity</c> compared the request with the threshold alone, so it promised room that
/// tombstones had already taken, and an Add then rebuilt the table well before the promised count.
/// </para>
///
/// <para>
/// The hasher returns the key itself, so a key starts its probe in group <c>key &gt;&gt; 7</c>, masked to the
/// table. Every test builds the same layout in a 64-slot table, whose threshold is 48 at the default load factor.
/// Keys 1 … 46 all start in group 0 and fill groups 0 and 1 and most of group 2. Removing keys 1 … 20 from the
/// two full groups leaves 26 entries, 20 tombstones and a growth budget of 2. New keys, from 384 up, start in
/// the empty group 3, so each lands in an empty slot and uses up budget. A rebuild hashes every entry again, so
/// the hasher's call count shows whether one ran. Each test runs with and without the out-of-band default
/// key, which holds no slot.
/// </para>
/// </summary>
public class SwissTombstoneCapacityTests
{
    private const int Slots = 64;
    private const int Threshold = 48;
    private const int Live = 26;
    private const int Tombstones = 20;
    private const int Budget = Threshold - Live - Tombstones;
    private const int FirstNewKey = 3 << 7;

    private static int s_hashCalls;

    private struct CountingIdentityHasher : IHashProvider<int>
    {
        public int Hash(int key)
        {
            s_hashCalls++;
            return key;
        }
    }

    // One Swiss table behind a common surface, a model of what it should hold, and the private fields the
    // tests read to check the layout.
    private sealed class Table
    {
        private readonly object _instance;
        private readonly HashSet<int> _model = [];
        private int _nextNewKey = FirstNewKey;

        public Table(object instance) => _instance = instance;

        public required Func<int, bool> TryAdd { get; init; }
        public required Func<int, bool> Remove { get; init; }
        public required Func<int, bool> Holds { get; init; }
        public required Func<int> Count { get; init; }
        public required Func<int, int> EnsureCapacity { get; init; }
        public required Action TrimExcess { get; init; }
        public required Action<int> TrimExcessTo { get; init; }
        public required Func<IEnumerable<int>> Keys { get; init; }
        public required IEnumerable Enumerable { get; init; }

        public void Add(int key)
        {
            Assert.True(TryAdd(key));
            _model.Add(key);
        }

        public void Take(int key)
        {
            Assert.True(Remove(key));
            _model.Remove(key);
        }

        // Adds new keys until Count reaches count, and returns how many hasher calls that took: one a key, and
        // one an entry for each rebuild.
        public int AddUntil(int count)
        {
            s_hashCalls = 0;
            while (Count() < count)
                Add(_nextNewKey++);
            return s_hashCalls;
        }

        private object Field(string name, BindingFlags flags) =>
            _instance.GetType().GetField(name, BindingFlags.NonPublic | flags)!.GetValue(flags == BindingFlags.Static ? null : _instance)!;

        public int SlotCount => (int)Field("_capacity", BindingFlags.Instance);

        public int GrowthLeft => (int)Field("_growthLeft", BindingFlags.Instance);

        public int TombstoneCount
        {
            get
            {
                sbyte deleted = (sbyte)Field("Deleted", BindingFlags.Static);
                return ((sbyte[])Field("_controls", BindingFlags.Instance)).Count(tag => tag == deleted);
            }
        }

        // The table holds exactly the model's keys, each found by a lookup and enumerated once.
        public void AssertHoldsTheModel()
        {
            Assert.Equal(_model.Count, Count());
            Assert.Equal(_model.Order(), Keys().Order());
            Assert.All(_model, key => Assert.True(Holds(key), $"{key} is not found"));
        }
    }

    public static TheoryData<string, bool> Tables => new()
    {
        { "SwissDictionary", false }, { "SwissDictionary", true },
        { "SwissSet", false }, { "SwissSet", true },
    };

    private static int ValueOf(int key) => key * 10 + 1;

    private static Table Create(string name, bool defaultKey, int capacity = Slots)
    {
        Table table;
        if (name == "SwissSet")
        {
            var set = new SwissSet<int, CountingIdentityHasher>(capacity);
            table = new Table(set)
            {
                TryAdd = set.TryAdd,
                Remove = set.Remove,
                Holds = set.Contains,
                Count = () => set.Count,
                EnsureCapacity = set.EnsureCapacity,
                TrimExcess = set.TrimExcess,
                TrimExcessTo = set.TrimExcess,
                Keys = () => set,
                Enumerable = set,
            };
        }
        else
        {
            var dict = new SwissDictionary<int, int, CountingIdentityHasher>(capacity);
            table = new Table(dict)
            {
                TryAdd = key => dict.TryAdd(key, ValueOf(key)),
                Remove = dict.Remove,
                Holds = key => dict.TryGetValue(key, out int value) && value == ValueOf(key),
                Count = () => dict.Count,
                EnsureCapacity = dict.EnsureCapacity,
                TrimExcess = dict.TrimExcess,
                TrimExcessTo = dict.TrimExcess,
                Keys = () => dict.Select(entry => entry.Key),
                Enumerable = dict,
            };
        }

        if (defaultKey)
            table.Add(0);
        return table;
    }

    // The layout described above: 26 entries and 20 tombstones in 64 slots, with 2 units of budget left.
    private static Table Tombstoned(string name, bool defaultKey)
    {
        Table table = Create(name, defaultKey);
        for (int key = 1; key <= Live + Tombstones; key++)
            table.Add(key);
        for (int key = 1; key <= Tombstones; key++)
            table.Take(key);

        Assert.Equal(Slots, table.SlotCount);
        Assert.Equal(Tombstones, table.TombstoneCount);
        Assert.Equal(Budget, table.GrowthLeft);
        table.AssertHoldsTheModel();
        return table;
    }

    private static IEnumerator StartEnumerating(Table table)
    {
        IEnumerator live = table.Enumerable.GetEnumerator();
        Assert.True(live.MoveNext());
        return live;
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void TrimExcess_AtAnUnchangedSize_DropsTheTombstones(string name, bool defaultKey)
    {
        Table table = Tombstoned(name, defaultKey);
        IEnumerator live = StartEnumerating(table);

        table.TrimExcess();

        // 64 slots is still the smallest table that holds 26 entries, so the size stays. The rebuild moved the
        // entries, so the enumerator is invalidated.
        Assert.Equal(Slots, table.SlotCount);
        Assert.Equal(0, table.TombstoneCount);
        Assert.Throws<InvalidOperationException>(() => live.MoveNext());
        table.AssertHoldsTheModel();

        // The whole threshold is room again, and Adds fill it without another rebuild.
        Assert.Equal(Threshold, table.EnsureCapacity(0));
        int adds = Threshold - table.Count();
        Assert.Equal(adds, table.AddUntil(Threshold));
        table.AssertHoldsTheModel();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void TrimExcess_ToACapacityTheSameSizeHolds_DropsTheTombstones(string name, bool defaultKey)
    {
        Table table = Tombstoned(name, defaultKey);

        table.TrimExcessTo(40);

        Assert.Equal(Slots, table.SlotCount);
        Assert.Equal(0, table.TombstoneCount);
        int adds = 40 - table.Count();
        Assert.Equal(adds, table.AddUntil(40));
        table.AssertHoldsTheModel();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void EnsureCapacity_MakesTheRoomAskedFor_WhenTombstonesHaveTakenIt(string name, bool defaultKey)
    {
        Table table = Tombstoned(name, defaultKey);

        // Only 28 entries fit before an Add has to rebuild. Once EnsureCapacity(40) has returned, Adds up to
        // 40 entries must not rebuild, so the room has to be made now.
        Assert.True(table.EnsureCapacity(40) >= 40);
        int adds = 40 - table.Count();
        Assert.Equal(adds, table.AddUntil(40));

        // Dropping the tombstones made the room, so the table kept its size: 64 slots hold 48 without them.
        Assert.Equal(Slots, table.SlotCount);
        Assert.Equal(0, table.TombstoneCount);
        table.AssertHoldsTheModel();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void EnsureCapacity_ReportsTheRoomTheTombstonesLeave(string name, bool defaultKey)
    {
        Table table = Tombstoned(name, defaultKey);
        const int Room = Live + Budget;
        IEnumerator live = StartEnumerating(table);

        // A request within the room rebuilds nothing, so the tombstones and the enumerator survive, and the
        // answer is the room itself, not the threshold.
        s_hashCalls = 0;
        Assert.Equal(Room, table.EnsureCapacity(0));
        Assert.Equal(Room, table.EnsureCapacity(Room));
        Assert.Equal(0, s_hashCalls);
        Assert.Equal(Tombstones, table.TombstoneCount);
        Assert.True(live.MoveNext());

        // That room is there: Adds reach it without a rebuild.
        int adds = Room - table.Count();
        Assert.Equal(adds, table.AddUntil(Room));
        Assert.Equal(Tombstones, table.TombstoneCount);

        // One entry more is not, so asking for it rehashes the table at the same size, which moves the entries
        // and so invalidates an enumerator.
        live = StartEnumerating(table);
        Assert.Equal(Threshold, table.EnsureCapacity(Room + 1));
        Assert.Equal(Slots, table.SlotCount);
        Assert.Equal(0, table.TombstoneCount);
        Assert.Throws<InvalidOperationException>(() => live.MoveNext());
        table.AssertHoldsTheModel();
    }

    // Removals from a group that still has an empty slot leave no tombstone. With no tombstones and no change
    // of size, neither call has anything to do, so neither rebuilds or invalidates an enumerator.
    [Theory]
    [MemberData(nameof(Tables))]
    public void TrimExcess_And_EnsureCapacity_WithoutTombstones_LeaveATableOfTheRightSizeAlone(string name, bool defaultKey)
    {
        Table table = Create(name, defaultKey);
        for (int key = 1; key <= 30; key++)
            table.Add(key);
        for (int key = 17; key <= 20; key++)
            table.Take(key);
        Assert.Equal(0, table.TombstoneCount);
        Assert.Equal(Threshold - Live, table.GrowthLeft);
        IEnumerator live = StartEnumerating(table);

        s_hashCalls = 0;
        table.TrimExcess();
        table.TrimExcessTo(40);
        Assert.Equal(Threshold, table.EnsureCapacity(40));

        Assert.Equal(0, s_hashCalls);
        Assert.Equal(Slots, table.SlotCount);
        Assert.True(live.MoveNext());
        table.AssertHoldsTheModel();
    }

    // Both promises over many random layouts: once EnsureCapacity(n) returns, Adds up to n entries never
    // rebuild, and TrimExcess leaves no tombstone. Each layout fills a table to between half its threshold and
    // the threshold itself, so nothing rebuilds yet, removes a random share of the keys, then adds a few more.
    // Three keys in four are below 128 and so all start in group 0, which fills and spills into the groups after
    // it, and removals from full groups leave tombstones; the rest spread over the whole table. Tables start at
    // 32 slots, because a 16-slot table rebuilds before its one group fills and so never holds a tombstone.
    // The new keys the checked Adds use may land in an empty slot or reuse a tombstone.
    [Theory]
    [MemberData(nameof(Tables))]
    public void RandomLayouts_KeepBothPromises(string name, bool defaultKey)
    {
        const int Trials = 300;
        var random = new Random(20261215);
        int tombstoned = 0;
        for (int trial = 0; trial < Trials; trial++)
        {
            Table table = Create(name, defaultKey, capacity: 32 << random.Next(3));
            int threshold = (int)(table.SlotCount * 0.75f);
            var keys = new List<int>();

            void AddRandomKey()
            {
                int key = random.Next(4) > 0 ? random.Next(1, 1 << 7) : random.Next(1 << 24, 1 << 25);
                if (!keys.Contains(key))
                {
                    table.Add(key);
                    keys.Add(key);
                }
            }

            for (int fill = random.Next(threshold / 2, threshold + 1); keys.Count < fill;)
                AddRandomKey();
            for (int removals = random.Next(keys.Count + 1); removals > 0; removals--)
            {
                int at = random.Next(keys.Count);
                table.Take(keys[at]);
                keys[at] = keys[^1];
                keys.RemoveAt(keys.Count - 1);
            }
            for (int adds = random.Next(8); adds > 0; adds--)
                AddRandomKey();

            if (table.TombstoneCount > 0)
                tombstoned++;

            int request = table.Count() + random.Next(64);
            Assert.True(table.EnsureCapacity(request) >= request);
            int added = request - table.Count();
            Assert.Equal(added, table.AddUntil(request));
            table.AssertHoldsTheModel();

            table.TrimExcess();
            Assert.Equal(0, table.TombstoneCount);
            Assert.Equal((int)(table.SlotCount * 0.75f), table.EnsureCapacity(0));
            table.AssertHoldsTheModel();
        }

        // Most layouts really did hold tombstones when EnsureCapacity ran.
        Assert.True(tombstoned >= Trials / 2, $"only {tombstoned} of {Trials} layouts held tombstones");
    }
}
