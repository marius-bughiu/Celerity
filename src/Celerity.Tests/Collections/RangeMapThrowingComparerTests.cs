using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A key comparer or value comparer that throws part-way through <see cref="RangeMap{TKey, TValue, TComparer}.Set"/>
/// or <see cref="RangeMap{TKey, TValue, TComparer}.Remove"/> must not touch keys outside the requested range
/// (#730).
///
/// <para>
/// Both writes are several tree operations, and they used to remove a range lying outside the request (a left
/// neighbour about to merge, or the part of a straddler left of <c>start</c>) before an operation that could
/// still throw. <see cref="AssertEveryThrowIsContained"/> counts the comparer calls an operation makes and then
/// replays it once per call, throwing at that call. After each throw the map must be in canonical form, every key
/// outside the range must keep its value, every key inside must keep its value or be unmapped, a throwing value
/// comparer must change nothing, and an enumerator must notice any change. The map must then go on working.
/// </para>
/// <para>
/// The other tests pin the outcome of the writes the fix reordered: which value a merge keeps, which bounds a write
/// may touch, and the removals that shrink a deep tree.
/// </para>
/// </summary>
public class RangeMapThrowingComparerTests
{
    private sealed class TrapException : Exception
    {
    }

    // Counts calls and throws on exactly the armed one.
    private sealed class Trap
    {
        public int Calls;
        public int ThrowAt = -1;

        public void Hit()
        {
            Calls++;
            if (Calls == ThrowAt)
                throw new TrapException();
        }

        public void Arm(int at)
        {
            Calls = 0;
            ThrowAt = at;
        }

        public void Disarm() => ThrowAt = -1;
    }

    private readonly struct TrapComparer : IComparer<int>
    {
        private readonly Trap _trap;

        public TrapComparer(Trap trap) => _trap = trap;

        public int Compare(int x, int y)
        {
            _trap.Hit();
            return x.CompareTo(y);
        }
    }

    private sealed class TrapValueComparer : IEqualityComparer<string>
    {
        private readonly Trap _trap;

        public TrapValueComparer(Trap trap) => _trap = trap;

        public bool Equals(string? x, string? y)
        {
            _trap.Hit();
            return string.Equals(x, y, StringComparison.Ordinal);
        }

        public int GetHashCode(string obj) => obj.GetHashCode(StringComparison.Ordinal);
    }

    private readonly struct IgnoreCaseComparer : IComparer<string>
    {
        public int Compare(string? x, string? y) => string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct Op(bool IsSet, int Start, int End, string? Value);

    private sealed class Harness
    {
        public readonly Trap Keys = new();
        public readonly Trap Values = new();
        public RangeMap<int, string, TrapComparer> Map = null!;

        public void Build(IEnumerable<Op> ops)
        {
            Keys.Disarm();
            Values.Disarm();
            Map = new RangeMap<int, string, TrapComparer>(new TrapComparer(Keys), new TrapValueComparer(Values));
            foreach (Op op in ops)
                Apply(op);
        }

        public void Apply(Op op)
        {
            if (op.IsSet)
                Map.Set(op.Start, op.End, op.Value);
            else
                Map.Remove(op.Start, op.End);
        }
    }

    [Fact]
    public void Set_IssueRepro_KeepsTheLeftNeighbourOutsideTheRange()
    {
        // {[0,10)=A, [20,30)=B}; Set(10, 20, A) used to lose [0,10) when the comparer threw on its 8th call.
        var build = new[] { new Op(true, 0, 10, "A"), new Op(true, 20, 30, "B") };
        AssertEveryThrowIsContained(build, new Op(true, 10, 20, "A"), domain: 40);
    }

    [Fact]
    public void Remove_IssueRepro_KeepsTheStraddlerOutsideTheRange()
    {
        // {[0,10)=A}; Remove(2, 4) used to lose [0,2) when the comparer threw on its 7th call.
        var build = new[] { new Op(true, 0, 10, "A") };
        AssertEveryThrowIsContained(build, new Op(false, 2, 4, null), domain: 20);
    }

    [Fact]
    public void Set_ThatMergesBothNeighbours_IsUndoneWhenTheRemovalThrows()
    {
        // {[0,5)=A, [5,8)=B, [8,12)=A}: assigning A to [5,8) merges all three, which is the one edit that has
        // to remove a range outside the request.
        var build = new[] { new Op(true, 0, 5, "A"), new Op(true, 5, 8, "B"), new Op(true, 8, 12, "A") };
        AssertEveryThrowIsContained(build, new Op(true, 5, 8, "A"), domain: 16);

        // Over straddlers too, with an interior range in between.
        build = new[]
        {
            new Op(true, 0, 5, "A"), new Op(true, 5, 7, "B"), new Op(true, 7, 9, "C"), new Op(true, 9, 14, "A"),
        };
        AssertEveryThrowIsContained(build, new Op(true, 3, 11, "A"), domain: 16);
    }

    [Fact]
    public void MergingBothNeighbours_InATwoLevelTree_EveryThrowIsContained()
    {
        // 33 alternating ranges make a two-level tree. Removing the middle range leaves its leaf at the minimum, so
        // removing the merged neighbour borrows from the other leaf before it reaches the key, unless the neighbour
        // is the root's own key.
        var build = new List<Op>();
        for (int i = 0; i < 33; i++)
            build.Add(new Op(true, i * 2, (i * 2) + 2, (i & 1) == 0 ? "A" : "B"));

        for (int i = 1; i < 32; i++)
            AssertEveryThrowIsContained(build, new Op(true, i * 2, (i * 2) + 2, (i & 1) == 0 ? "B" : "A"), domain: 66);
    }

    [Fact]
    public void RandomWrites_EveryThrowIsContained()
    {
        var random = new Random(20261220);
        string[] values = { "a", "b", "c" };
        const int Domain = 40;

        for (int trial = 0; trial < 500; trial++)
        {
            var build = new List<Op>();
            int steps = random.Next(14);
            for (int i = 0; i < steps; i++)
                build.Add(RandomOp(random, values, Domain));

            AssertEveryThrowIsContained(build, RandomOp(random, values, Domain), Domain);
        }
    }

    [Theory]
    [InlineData(32)]
    [InlineData(700)]
    public void FillingTheGapsBetweenEqualRanges_MergesDownToOne(int ranges)
    {
        // Every fill merges both neighbours and has nothing to clear, so the two-pass removal alone shrinks the tree,
        // through each level it has to lose.
        var map = new RangeMap<int, string>();
        for (int i = 0; i < ranges; i++)
            map.Set(i * 4, (i * 4) + 2, "a");

        var random = new Random(730);
        int left = ranges;
        foreach (int i in Enumerable.Range(0, ranges - 1).OrderBy(_ => random.Next()))
        {
            map.Set((i * 4) + 2, (i * 4) + 4, "a");
            Assert.Equal(--left, map.Count);
        }

        Assert.Equal(new Interval<int, string>(0, ((ranges - 1) * 4) + 2, "a"), Assert.Single(map));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FillingTheGapsInOrder_MergesDownToOne(bool lastFirst)
    {
        // In order, the merges drain one leaf after another, so the removal has to top up inner nodes on its way down as
        // well as the leaves. The shuffled fill above spreads them too thinly to depend on it.
        const int Ranges = 700;
        var map = new RangeMap<int, string>();
        for (int i = 0; i < Ranges; i++)
            map.Set(i * 4, (i * 4) + 2, "a");

        for (int i = 0; i < Ranges - 1; i++)
        {
            int gap = lastFirst ? Ranges - 2 - i : i;
            map.Set((gap * 4) + 2, (gap * 4) + 4, "a");
        }

        Assert.Equal(new Interval<int, string>(0, ((Ranges - 1) * 4) + 2, "a"), Assert.Single(map));
    }

    [Fact]
    public void MergingAwayTheRootsOnlyKey_DropsALevel()
    {
        // With 32 ranges the root holds range 16 alone, over leaves of 16 and 15. Removing range 0 leaves both leaves at
        // the minimum, so merging range 16 away joins them and empties the root in the final removal, not on the way down.
        var map = new RangeMap<int, string>();
        for (int i = 0; i < 32; i++)
            map.Set(i * 4, (i * 4) + 2, "a");

        map.Remove(0, 2);
        map.Set((16 * 4) + 2, 17 * 4, "a");
        for (int i = 1; i < 31; i++)
        {
            if (i != 16)
                map.Set((i * 4) + 2, (i * 4) + 4, "a");
        }

        Assert.Equal(new Interval<int, string>(4, (31 * 4) + 2, "a"), Assert.Single(map));
    }

    [Fact]
    public void Set_LeavesTheBoundsOfATouchingRangeAlone()
    {
        // "M" and "T" order equal to the stored "m" and "t". Neither neighbour overlaps the write or merges with it, so
        // neither may change, down to the key instance it holds.
        var map = new RangeMap<string, int, IgnoreCaseComparer>();
        map.Set("a", "m", 1);
        map.Set("t", "z", 2);
        map.Set("M", "T", 3);

        Assert.Equal(
            new[] { new Interval<string, int>("a", "m", 1), new("M", "T", 3), new("t", "z", 2) }, map.ToArray());
    }

    [Fact]
    public void Remove_LeavesTheBoundsOfATouchingRangeAlone()
    {
        var map = new RangeMap<string, int, IgnoreCaseComparer>();
        map.Set("a", "f", 1);
        map.Set("m", "z", 2);
        map.Remove("A", "M");

        Assert.Equal(new Interval<string, int>("m", "z", 2), Assert.Single(map));
    }

    [Fact]
    public void Set_ThatMergesOneNeighbour_StoresTheNewValue()
    {
        // The documented rule: a merged range carries the value most recently stored in it.
        var map = new RangeMap<int, string>(StringComparer.OrdinalIgnoreCase);
        map.Set(10, 20, "a");
        map.Set(5, 10, "A");
        Assert.Equal(new Interval<int, string>(5, 20, "A"), Assert.Single(map));

        map.Set(20, 25, "a");
        Assert.Equal(new Interval<int, string>(5, 25, "a"), Assert.Single(map));
    }

    [Fact]
    public void MergingBothNeighbours_InADeepTree_MatchesADenseModel()
    {
        // Thousands of A/B-alternating ranges, thinned so the tree is three levels deep and full of minimal
        // nodes, then many assignments that merge a range with both of its neighbours. Each such merge removes
        // a key in two passes; this drives the second pass through every kind of rebalance, including the root
        // losing a level.
        var random = new Random(730);
        for (int round = 0; round < 6; round++)
        {
            int ranges = round switch { 0 => 3, 1 => 33, 2 => 70, _ => 3000 + (round * 500) };
            int domain = ranges * 2;
            var map = new RangeMap<int, string>();
            var model = new string?[domain];
            for (int i = 0; i < ranges; i++)
                SetBoth(map, model, i * 2, (i * 2) + 2, (i & 1) == 0 ? "a" : "b");

            for (int i = 0; i < ranges / 3; i++)
            {
                int at = random.Next(ranges) * 2;
                RemoveBoth(map, model, at, at + 2);
            }

            for (int i = 0; i < ranges * 2; i++)
            {
                // Pick a stored range and give it its left neighbour's value; when the right neighbour carries
                // that value too, all three merge.
                int key = random.Next(domain);
                if (!map.TryGetRange(key, out Interval<int, string> hit)
                    || !map.TryGetRange(hit.Start - 1, out Interval<int, string> leftRange))
                {
                    continue;
                }

                SetBoth(map, model, hit.Start, hit.End, leftRange.Value!);
                if (i % 97 == 0)
                    AssertMatches(map, model);
            }

            AssertMatches(map, model);
        }
    }

    private static void SetBoth(RangeMap<int, string> map, string?[] model, int start, int end, string value)
    {
        map.Set(start, end, value);
        for (int k = start; k < end; k++)
            model[k] = value;
    }

    private static void RemoveBoth(RangeMap<int, string> map, string?[] model, int start, int end)
    {
        map.Remove(start, end);
        for (int k = start; k < end; k++)
            model[k] = null;
    }

    private static void AssertMatches(RangeMap<int, string> map, string?[] model)
    {
        for (int k = 0; k < model.Length; k++)
        {
            Assert.Equal(model[k] is not null, map.TryGetValue(k, out string? value));
            Assert.Equal(model[k], value);
        }

        AssertCanonical(map.ToList(), map.Count);
    }

    private static Op RandomOp(Random random, string[] values, int domain)
    {
        int a = random.Next(domain + 1);
        int b = random.Next(domain + 1);
        int start = Math.Min(a, b);
        int end = Math.Max(a, b);
        return random.Next(3) == 0
            ? new Op(false, start, end, null)
            : new Op(true, start, end, values[random.Next(values.Length)]);
    }

    private static void AssertEveryThrowIsContained(IReadOnlyList<Op> build, Op op, int domain)
    {
        var harness = new Harness();

        // A clean run, to learn the outcome and how many calls each comparer gets.
        harness.Build(build);
        string?[] before = Dense(harness.Map, domain);
        harness.Keys.Arm(-1);
        harness.Values.Arm(-1);
        harness.Apply(op);
        int keyCalls = harness.Keys.Calls;
        int valueCalls = harness.Values.Calls;
        string?[] after = Dense(harness.Map, domain);

        for (int at = 1; at <= keyCalls; at++)
            RunWithThrow(harness, build, op, domain, before, after, harness.Keys, at, valueThrow: false);

        for (int at = 1; at <= valueCalls; at++)
            RunWithThrow(harness, build, op, domain, before, after, harness.Values, at, valueThrow: true);
    }

    private static void RunWithThrow(
        Harness harness, IReadOnlyList<Op> build, Op op, int domain, string?[] before, string?[] after, Trap trap,
        int at, bool valueThrow)
    {
        harness.Build(build);
        List<Interval<int, string>> rangesBefore = harness.Map.ToList();
        RangeMap<int, string, TrapComparer>.Enumerator enumerator = harness.Map.GetEnumerator();

        // A finished overlap walk no longer reads the tree, so only the map's own version can stop it.
        RangeMap<int, string, TrapComparer>.OverlapEnumerator finished =
            harness.Map.EnumerateOverlapping(0, domain).GetEnumerator();
        while (finished.MoveNext())
        {
        }

        trap.Arm(at);
        bool threw = false;
        try
        {
            harness.Apply(op);
        }
        catch (TrapException)
        {
            threw = true;
        }

        trap.Disarm();
        Assert.True(threw, $"call {at} of {(valueThrow ? "the value comparer" : "the key comparer")} did not throw");

        List<Interval<int, string>> rangesNow = harness.Map.ToList();
        AssertCanonical(rangesNow, harness.Map.Count);

        string?[] now = Dense(harness.Map, domain);
        for (int k = 0; k < domain; k++)
        {
            if (valueThrow || k < op.Start || k >= op.End)
                Assert.Equal(before[k], now[k]);
            else
                Assert.True(now[k] is null || now[k] == before[k], $"key {k} took a value the write never finished");
        }

        if (valueThrow)
            Assert.Equal(rangesBefore, rangesNow);

        if (!rangesBefore.SequenceEqual(rangesNow))
        {
            Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
            Assert.Throws<InvalidOperationException>(() => finished.MoveNext());
        }

        // The map still works: the same write now completes as it would have.
        harness.Apply(op);
        if (!rangesBefore.SequenceEqual(harness.Map))
            Assert.Throws<InvalidOperationException>(() => finished.MoveNext());

        Assert.Equal(after, Dense(harness.Map, domain));
        AssertCanonical(harness.Map.ToList(), harness.Map.Count);
    }

    private static string?[] Dense<TComparer>(RangeMap<int, string, TComparer> map, int domain)
        where TComparer : struct, IComparer<int>
    {
        var dense = new string?[domain];
        foreach (Interval<int, string> range in map)
        {
            for (int k = range.Start; k < range.End; k++)
                dense[k] = range.Value;
        }

        return dense;
    }

    // Sorted, disjoint, non-empty ranges, with no two adjacent ones carrying the same value, and a Count that
    // agrees with the enumeration.
    private static void AssertCanonical(List<Interval<int, string>> ranges, int count)
    {
        Assert.Equal(ranges.Count, count);
        for (int i = 0; i < ranges.Count; i++)
        {
            Assert.True(ranges[i].Start < ranges[i].End);
            if (i == 0)
                continue;

            Assert.True(ranges[i - 1].End <= ranges[i].Start);
            if (ranges[i - 1].End == ranges[i].Start)
                Assert.NotEqual(ranges[i - 1].Value, ranges[i].Value);
        }
    }
}
