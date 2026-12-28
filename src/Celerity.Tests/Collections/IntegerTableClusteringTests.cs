using System.Reflection;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Regression tests for issue #773: with their built-in hasher, the integer tables put regular keys (sequential ids, ids
/// packed from two parts, multiples of a power of two) in runs as long as the table is full, so a miss, and for some
/// shapes every hit and insert, cost O(n).
/// </summary>
/// <remarks>
/// A linear probe reads no more slots than the longest run of occupied ones, plus the empty slot that ends it. So the
/// tests bound that run, which depends on the keys alone and not on timing.
/// </remarks>
public class IntegerTableClusteringTests
{
    private const int KeyCount = 20_000;

    // On the direct layout the shapes below gave runs of 625 to 20,000 slots.
    private const int LongestAllowedRun = 250;

    public static TheoryData<string> Shapes => new()
    {
        "sequential", "negative", "even", "multiples of 1024", "multiples of 65536", "10 << 20 | local", "100 << 15 | local",
        "1000 << 16 | local",
    };

    private static int[] Keys(string shape) => Enumerable.Range(1, KeyCount).Select(i => shape switch
    {
        "sequential" => i,
        "negative" => -i,
        "even" => 2 * i,
        "multiples of 1024" => i << 10,
        "multiples of 65536" => i << 16,
        "10 << 20 | local" => ((i % 10) << 20) | (i / 10 + 1),
        "100 << 15 | local" => ((i % 100) << 15) | (i / 100 + 1),
        "1000 << 16 | local" => ((i % 1000) << 16) | (i / 1000 + 1),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    }).ToArray();

    [Theory]
    [MemberData(nameof(Shapes))]
    public void IntDictionary_RegularKeys_LeaveNoLongRun(string shape)
    {
        int[] keys = Keys(shape);
        var map = new IntDictionary<int>();
        foreach (int key in keys)
            map.Add(key, ~key);

        Assert.InRange(LongestRun(map), 1, LongestAllowedRun);
        Assert.All(keys, key => Assert.Equal(~key, map[key]));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void IntSet_RegularKeys_LeaveNoLongRun(string shape)
    {
        int[] keys = Keys(shape);
        var set = new IntSet(keys);

        Assert.InRange(LongestRun(set), 1, LongestAllowedRun);
        Assert.All(keys, key => Assert.True(set.Contains(key)));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void LongDictionary_RegularKeys_LeaveNoLongRun(string shape)
    {
        int[] keys = Keys(shape);
        var map = new LongDictionary<int>();
        foreach (int key in keys)
            map.Add(key, ~key);

        Assert.InRange(LongestRun(map), 1, LongestAllowedRun);
        Assert.All(keys, key => Assert.Equal(~key, map[key]));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void LongSet_RegularKeys_LeaveNoLongRun(string shape)
    {
        int[] keys = Keys(shape);
        var set = new LongSet(keys.Select(key => (long)key));

        Assert.InRange(LongestRun(set), 1, LongestAllowedRun);
        Assert.All(keys, key => Assert.True(set.Contains(key)));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(40)]
    [InlineData(48)]
    public void LongTables_IdsPackedAboveTheLowHalf_LeaveNoLongRun(int shift)
    {
        long[] keys = Enumerable.Range(1, KeyCount).Select(i => ((long)(i % 100) << shift) | (uint)(i / 100 + 1)).ToArray();
        var map = new LongDictionary<int>(keys.Select(key => KeyValuePair.Create(key, 1)));
        var set = new LongSet(keys);

        Assert.InRange(LongestRun(map), 1, LongestAllowedRun);
        Assert.InRange(LongestRun(set), 1, LongestAllowedRun);
    }

    [Fact]
    public void RemovingHalfOfSequentialIds_KeepsTheRestAndNoLongRun()
    {
        var map = new IntDictionary<int>(Enumerable.Range(1, KeyCount).Select(i => KeyValuePair.Create(i, i)));
        var set = new LongSet(Enumerable.Range(1, KeyCount).Select(i => (long)i));
        for (int i = 1; i <= KeyCount; i += 2)
        {
            Assert.True(map.Remove(i));
            Assert.True(set.Remove(i));
        }

        for (int i = 1; i <= KeyCount; i++)
        {
            Assert.Equal(i % 2 == 0, map.ContainsKey(i));
            Assert.Equal(i % 2 == 0, set.Contains(i));
        }

        Assert.InRange(LongestRun(map), 1, LongestAllowedRun);
        Assert.InRange(LongestRun(set), 1, LongestAllowedRun);
    }

    // A slot taken from the top bits of the mixed hash passes every test above and fails this one: the source then hands
    // out its keys in the slot order of the target, which fills from the front. Any masked table crowds a little in such
    // a copy, so the bound is a share of the count: the longest run stays under a
    // tenth of it here, and with top bits it is all of it.
    [Fact]
    public void CopyingInEnumerationOrderIntoAGrowingTable_DoesNotFillItFrontToBack()
    {
        var random = new Random(773);
        var source = new IntSet();
        while (source.Count < 60_000)
            source.TryAdd(random.Next());

        var copy = new IntSet();
        double worst = 0;
        foreach (int key in source)
        {
            copy.Add(key);
            if (copy.Count % 4_000 == 0)
                worst = Math.Max(worst, (double)LongestRun(copy) / copy.Count);
        }

        Assert.True(copy.SetEquals(source));
        Assert.InRange(worst, 0, 0.25);
    }

    [Fact]
    public void ANamedHasher_IsMaskedAsItIs()
    {
        int[] ids = Enumerable.Range(1, 1_000).ToArray();
        var ints = new IntSet<Int32IdentityHasher>(ids);
        var longs = new LongSet<Int64IdentityHasher>(ids.Select(id => (long)id));

        // The identity hasher keeps sequential ids side by side, which the docs promise to callers who only look up
        // ids they stored.
        Assert.Equal(1_000, LongestRun(ints));
        Assert.Equal(1_000, LongestRun(longs));
    }

    [Fact]
    public void SmallestTables_StoreAndFindEveryKey()
    {
        // One slot of table is the edge of the slot computation: the mask is zero.
        for (int capacity = 0; capacity <= 4; capacity++)
        {
            var map = new IntDictionary<int>(capacity) { [1] = 10, [-1] = 20, [int.MinValue] = 30, [0] = 40 };
            var set = new LongSet(capacity) { 1, -1, long.MinValue, 0 };

            Assert.Equal([10, 20, 30, 40], [map[1], map[-1], map[int.MinValue], map[0]]);
            Assert.True(set.SetEquals([1, -1, long.MinValue, 0]));
            Assert.False(map.ContainsKey(2));
        }
    }

    // The longest circular run of occupied slots in a table's key array.
    private static int LongestRun(object table)
    {
        Array? slots = null;
        for (Type? type = table.GetType(); type is not null && slots is null; type = type.BaseType)
        {
            slots = (type.GetField("_keys", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? type.GetField("_slots", BindingFlags.Instance | BindingFlags.NonPublic))?.GetValue(table) as Array;
        }

        Assert.NotNull(slots);
        bool[] used = slots.Cast<object>().Select(slot => Convert.ToInt64(slot) != 0).ToArray();
        int longest = 0;
        int run = 0;
        for (int i = 0; i < 2 * used.Length; i++)
        {
            run = used[i % used.Length] ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return Math.Min(longest, used.Length);
    }
}
