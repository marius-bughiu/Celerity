using System.Numerics;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

public class HammingIndexTests
{
    // ---- construction ----

    [Theory]
    [InlineData(-1)]
    [InlineData(HammingIndex<int>.MaxSupportedDistance + 1)]
    [InlineData(int.MinValue)]
    public void Constructor_ShouldThrow_WhenMaxDistanceIsOutOfRange(int maxDistance)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new HammingIndex<int>(maxDistance));
        Assert.Equal("maxDistance", ex.ParamName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData((1 << 27) + 1)]
    [InlineData(int.MaxValue)]
    public void Constructor_ShouldThrow_WhenCapacityIsOutOfRange(int capacity)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new HammingIndex<int>(3, capacity));
        Assert.Equal("capacity", ex.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(HammingIndex<int>.MaxSupportedDistance)]
    public void Constructor_ShouldStartEmpty_AtEverySupportedDistance(int maxDistance)
    {
        var index = new HammingIndex<int>(maxDistance);

        Assert.Equal(maxDistance, index.MaxDistance);
        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.False(index.ContainsWithin(0, maxDistance));
        Assert.False(index.TryFindNearest(0, out _));
    }

    [Fact]
    public void Constructor_ShouldAcceptAnExplicitCapacity()
    {
        var index = new HammingIndex<int>(3, 1000);
        for (int i = 0; i < 1000; i++)
            index.Add((ulong)i * 0x9E3779B97F4A7C15UL, i);

        Assert.Equal(1000, index.Count);
        Assert.Equal(1, index.CountWithin(0x9E3779B97F4A7C15UL, 0));
    }

    // ---- the pigeonhole guarantee at every distance ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(HammingIndex<int>.MaxSupportedDistance)]
    public void CountWithin_ShouldFindAFingerprint_AtEveryDistanceUpToTheLimit(int maxDistance)
    {
        var rand = new Random(maxDistance + 1);
        for (int trial = 0; trial < 200; trial++)
        {
            ulong stored = NextUInt64(rand);
            var index = new HammingIndex<string>(maxDistance);
            index.Add(stored, "x");

            // Flip exactly d distinct bits, spread anywhere — including all of them inside one block.
            int d = rand.Next(maxDistance + 1);
            ulong query = stored ^ RandomMask(rand, d);

            for (int asked = 0; asked <= maxDistance; asked++)
                Assert.Equal(asked >= d ? 1 : 0, index.CountWithin(query, asked));
        }
    }

    [Fact]
    public void CountWithin_ShouldFindAMatch_WhenEveryDifferingBitLiesInOneBlock()
    {
        // MaxDistance 3 cuts 16-bit blocks; three flips inside block 2 leave blocks 0, 1 and 3 equal.
        var index = new HammingIndex<int>(3);
        const ulong Stored = 0x0123_4567_89AB_CDEFUL;
        index.Add(Stored, 1);

        ulong query = Stored ^ (0b111UL << 33);
        Assert.Equal(1, index.CountWithin(query, 3));
        Assert.Equal(0, index.CountWithin(query, 2));
    }

    [Fact]
    public void CountWithin_ShouldNotFindAFingerprint_JustBeyondTheDistance()
    {
        var index = new HammingIndex<int>(3);
        index.Add(0, 1);

        // Four differing bits, one per block: no block agrees, and the distance is over the limit anyway.
        ulong query = 1UL | (1UL << 16) | (1UL << 32) | (1UL << 48);
        Assert.Equal(0, index.CountWithin(query, 3));
        Assert.False(index.ContainsWithin(query, 3));
    }

    [Fact]
    public void Queries_ShouldReportAMatchOnce_WhenItAgreesOnSeveralBlocks()
    {
        // One differing bit in block 3 of four: blocks 0, 1 and 2 all agree, but the match is reported once.
        var index = new HammingIndex<int>(3);
        index.Add(0xFFFF_0000_FFFF_0000UL, 7);
        ulong query = 0xFFFF_0000_FFFF_0000UL ^ (1UL << 60);

        Assert.Equal(1, index.CountWithin(query, 1));
        var match = Assert.Single(index.GetWithin(query, 3));
        Assert.Equal(1, match.Distance);
        Assert.Equal(7, match.Value);
        Assert.Equal(0xFFFF_0000_FFFF_0000UL, match.Fingerprint);
    }

    [Fact]
    public void MaxDistanceZero_ShouldBehaveAsAnExactMultimap()
    {
        var index = new HammingIndex<string>(0);
        index.Add(ulong.MaxValue, "a");
        index.Add(ulong.MaxValue, "b");
        index.Add(0, "c");

        Assert.Equal(2, index.CountWithin(ulong.MaxValue, 0));
        Assert.Equal(1, index.CountWithin(0, 0));
        Assert.Equal(0, index.CountWithin(ulong.MaxValue - 1, 0));
        Assert.Equal(new[] { "a", "b" }, index.GetWithin(ulong.MaxValue, 0).Select(m => m.Value).Order());
    }

    // ---- distance validation ----

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void EveryQuery_ShouldThrow_WhenTheDistanceIsOutOfRange(int maxDistance)
    {
        var index = new HammingIndex<int>(3);
        index.Add(5, 5);

        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(() => index.ContainsWithin(5, maxDistance)).ParamName);
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(() => index.CountWithin(5, maxDistance)).ParamName);
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(() => index.GetWithin(5, maxDistance)).ParamName);
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(
            () => index.CopyWithin(5, maxDistance, new HammingMatch<int>[4])).ParamName);
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(
            () => index.TryFindNearest(5, maxDistance, out _)).ParamName);
    }

    // ---- CopyWithin / GetWithin ----

    [Fact]
    public void CopyWithin_ShouldValidateItsDestination()
    {
        var index = new HammingIndex<int>(3);
        index.Add(1, 1);

        Assert.Throws<ArgumentNullException>(() => index.CopyWithin(1, 1, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.CopyWithin(1, 1, new HammingMatch<int>[2], -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.CopyWithin(1, 1, new HammingMatch<int>[2], 3));
    }

    [Fact]
    public void CopyWithin_ShouldWriteNothing_WhenTheDestinationIsFullOrEmpty()
    {
        var index = new HammingIndex<int>(3);
        index.Add(1, 1);

        Assert.Equal(0, index.CopyWithin(1, 0, Array.Empty<HammingMatch<int>>()));
        var buffer = new HammingMatch<int>[2];
        Assert.Equal(0, index.CopyWithin(1, 0, buffer, 2));
    }

    [Fact]
    public void CopyWithin_ShouldWriteAtTheIndex_AndTruncateWhenTheBufferFills()
    {
        var index = new HammingIndex<int>(2);
        for (int i = 0; i < 5; i++)
            index.Add(1UL << i, i);

        // Every stored fingerprint is one bit from 0.
        var buffer = new HammingMatch<int>[4];
        Assert.Equal(3, index.CopyWithin(0, 1, buffer, 1));
        Assert.Equal(default, buffer[0].Fingerprint);
        Assert.All(buffer.Skip(1), m => Assert.Equal(1, m.Distance));
        Assert.Equal(3, buffer.Skip(1).Select(m => m.Value).Distinct().Count());

        var exact = new HammingMatch<int>[5];
        Assert.Equal(5, index.CopyWithin(0, 1, exact));
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, exact.Select(m => m.Value).Order());
        Assert.All(exact, m => Assert.Equal(1UL << m.Value, m.Fingerprint));
    }

    [Fact]
    public void GetWithin_ShouldReturnTheSharedEmptyArray_WhenNothingMatches()
    {
        var index = new HammingIndex<int>(3);
        index.Add(0, 0);

        Assert.Same(Array.Empty<HammingMatch<int>>(), index.GetWithin(ulong.MaxValue, 3));
    }

    // ---- TryFindNearest ----

    [Fact]
    public void TryFindNearest_ShouldReturnTheNearestMatch()
    {
        var index = new HammingIndex<string>(4);
        index.Add(0b1111, "four");
        index.Add(0b0011, "two");
        index.Add(0b0111, "three");

        Assert.True(index.TryFindNearest(0, out var nearest));
        Assert.Equal("two", nearest.Value);
        Assert.Equal(2, nearest.Distance);
        Assert.Equal(0b0011UL, nearest.Fingerprint);

        Assert.True(index.TryFindNearest(0, 3, out nearest));
        Assert.Equal("two", nearest.Value);
        Assert.False(index.TryFindNearest(0, 1, out nearest));
        Assert.Null(nearest.Value);
        Assert.Equal(0, nearest.Distance);
    }

    [Fact]
    public void TryFindNearest_ShouldStopAtAnExactMatch()
    {
        var index = new HammingIndex<int>(3);
        index.Add(0b1, 1);
        index.Add(0b0, 0);
        index.Add(0b11, 2);

        Assert.True(index.TryFindNearest(0, out var nearest));
        Assert.Equal(0, nearest.Distance);
        Assert.Equal(0, nearest.Value);

        // The answer is the same whether or not the search stops, so time it instead. The first entry of the first
        // bucket is an exact match; a search that went on would scan every one of the copies.
        var copies = CopiesOfOneFingerprint();
        AssertEveryCallStopsEarly(() => copies.TryFindNearest(ManyCopiesFingerprint, out _));
    }

    // ---- ContainsWithin ----

    [Fact]
    public void ContainsWithin_ShouldStopAtTheFirstMatch()
    {
        var index = new HammingIndex<int>(3);
        for (int i = 0; i < 10; i++)
            index.Add(0, i);

        Assert.True(index.ContainsWithin(1, 1));
        Assert.False(index.ContainsWithin(1, 0));

        // As above: every copy is one bit from the query, so a search that did not stop at the first would scan
        // the copies in full on every call.
        var copies = CopiesOfOneFingerprint();
        AssertEveryCallStopsEarly(() => copies.ContainsWithin(ManyCopiesFingerprint ^ 1, 1));
    }

    private const ulong ManyCopiesFingerprint = 0x0123_4567_89AB_CDEFUL;

    // 200,000 copies of one fingerprint, so its bucket in every block holds all of them.
    private static HammingIndex<int> CopiesOfOneFingerprint()
    {
        const int Copies = 200_000;
        var index = new HammingIndex<int>(3, Copies);
        for (int i = 0; i < Copies; i++)
            index.Add(ManyCopiesFingerprint, i);
        return index;
    }

    // A search that stops at its first match makes at most k + 1 lookups and checks one entry, so 20,000 of them
    // finish in milliseconds. One that went on would check every copy in each bucket the query selects: on an
    // Apple M4 that took 1 to 1.4 ms a call in a Release build and about 4 ms in Debug, so the same calls would
    // need 20 seconds or more. The bound sits far from both, and the loop gives up at it rather than running the
    // slow case to the end.
    private static void AssertEveryCallStopsEarly(Func<bool> search)
    {
        const int Calls = 20_000;
        var bound = TimeSpan.FromSeconds(2);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int calls = 0;
        while (calls < Calls && timer.Elapsed < bound)
        {
            Assert.True(search());
            calls++;
        }

        Assert.True(calls == Calls, $"{calls:N0} of {Calls:N0} calls finished in {timer.Elapsed}");
    }

    // ---- Add / Remove ----

    [Fact]
    public void Add_ShouldKeepDuplicates_AsSeparateEntries()
    {
        var index = new HammingIndex<string>(3);
        index.Add(42, "a");
        index.Add(42, "a");
        index.Add(42, "b");

        Assert.Equal(3, index.Count);
        Assert.Equal(3, index.CountWithin(42, 0));
    }

    [Fact]
    public void Remove_ShouldReturnFalse_WhenNoEntryMatchesBoth()
    {
        var index = new HammingIndex<string>(3);
        index.Add(42, "a");

        Assert.False(index.Remove(43, "a"));
        Assert.False(index.Remove(42, "b"));
        Assert.False(index.Remove(42, null!));
        Assert.Equal(1, index.Count);
    }

    [Fact]
    public void Remove_ShouldRemoveOneDuplicateAtATime()
    {
        var index = new HammingIndex<string>(3);
        index.Add(42, "a");
        index.Add(42, "a");

        Assert.True(index.Remove(42, "a"));
        Assert.Equal(1, index.CountWithin(42, 0));
        Assert.True(index.Remove(42, "a"));
        Assert.Equal(0, index.CountWithin(42, 0));
        Assert.False(index.Remove(42, "a"));
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void Remove_ShouldMatchNullValues()
    {
        var index = new HammingIndex<string?>(1);
        index.Add(7, null);
        index.Add(7, "x");

        Assert.True(index.Remove(7, null));
        var left = Assert.Single(index.GetWithin(7, 0));
        Assert.Equal("x", left.Value);
    }

    [Fact]
    public void Remove_ShouldKeepTheOtherEntriesFindable_WhenItMovesTheLastEntry()
    {
        var index = new HammingIndex<int>(3);
        for (int i = 0; i < 6; i++)
            index.Add((ulong)i << 20, i);

        // Removing 1 moves 5, the entry in the last position, into its place.
        Assert.True(index.Remove(1UL << 20, 1));
        for (int i = 0; i < 6; i++)
            Assert.Equal(i == 1 ? 0 : 1, index.CountWithin((ulong)i << 20, 0));
        Assert.Equal(new[] { 0, 5, 2, 3, 4 }, index.Select(e => e.Value));

        // 5, the most recently added, is no longer last: removing it moves 4, which is.
        Assert.True(index.Remove(5UL << 20, 5));
        Assert.Equal(4, index.Count);
        Assert.Equal(new[] { 0, 4, 2, 3 }, index.Select(e => e.Value));
        for (int i = 0; i < 6; i++)
            Assert.Equal(i is 1 or 5 ? 0 : 1, index.CountWithin((ulong)i << 20, 0));
    }

    [Fact]
    public void Remove_ShouldSearchTheSmallestOfTheFingerprintsBuckets()
    {
        // MaxDistance 1 cuts two 32-bit blocks. Two values that compare equal are stored under one fingerprint, so
        // both of its buckets hold the pair, and Remove takes the first of them in the bucket it searches. The
        // buckets list the pair in opposite orders: a fingerprint sharing one block was added first and then
        // removed, which moved the second copy into its place at the front of that block's bucket. Two more
        // fingerprints sharing that block make its bucket the larger. So the copy removed shows which bucket was
        // searched; each block takes the shared role once, so neither "always the first block" nor "always the
        // last" passes either.
        const ulong Fingerprint = 0x0000_ABCD_0000_1234UL;
        foreach (int shared in new[] { 0, 1 })
        {
            // Agrees with Fingerprint on block `shared` only.
            ulong Sharing(int i) => shared == 1
                ? (Fingerprint & 0xFFFF_FFFF_0000_0000UL) | (uint)(0x9000 + i)
                : ((ulong)(uint)(0x9000 + i) << 32) | (Fingerprint & 0xFFFF_FFFFUL);

            var index = new HammingIndex<Twin>(1);
            var first = new Twin();
            var second = new Twin();
            index.Add(Sharing(0), new Twin());
            index.Add(Fingerprint, first);
            index.Add(Fingerprint, second);
            Assert.True(index.Remove(Sharing(0), new Twin()));
            index.Add(Sharing(1), new Twin());
            index.Add(Sharing(2), new Twin());

            List<Twin>[] buckets = Buckets(index, Fingerprint);
            Assert.Equal(4, buckets[shared].Count);
            Assert.Equal(2, buckets[1 - shared].Count);
            Assert.Same(second, buckets[shared][0]);
            Assert.Same(first, buckets[1 - shared][0]);

            Assert.True(index.Remove(Fingerprint, new Twin()));
            Assert.Same(second, Assert.Single(index, e => e.Key == Fingerprint).Value);
        }
    }

    // Values that all compare equal, so Remove cannot tell them apart, while a test can, by reference.
    private sealed class Twin : IEquatable<Twin>
    {
        public bool Equals(Twin? other) => other is not null;

        public override bool Equals(object? obj) => obj is Twin;

        public override int GetHashCode() => 0;
    }

    // The values in fingerprint's bucket of each block, in bucket order.
    private static List<TValue>[] Buckets<TValue>(HammingIndex<TValue> index, ulong fingerprint)
    {
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var tables = (Array)typeof(HammingIndex<TValue>).GetField("_tables", Flags)!.GetValue(index)!;
        var values = (TValue[])typeof(HammingIndex<TValue>).GetField("_values", Flags)!.GetValue(index)!;
        var buckets = new List<TValue>[tables.Length];
        for (int j = 0; j < tables.Length; j++)
        {
            object table = tables.GetValue(j)!;
            object?[] args = { fingerprint, 0, 0 };
            Assert.True((bool)table.GetType().GetMethod("TryGetBucket", Flags)!.Invoke(table, args)!);
            var slots = (int[])table.GetType().GetProperty("CellSlots", Flags)!.GetValue(table)!;
            buckets[j] = slots.Skip((int)args[1]!).Take((int)args[2]!).Select(slot => values[slot]).ToList();
        }

        return buckets;
    }

    [Fact]
    public void Index_ShouldStayExact_AcrossGrowthAndChurnOnClusteredFingerprints()
    {
        // Fingerprints that vary in only 12 bits make large shared buckets and constant block collisions, so
        // buckets relocate, empty and lose their keys, and the arenas compact, all under churn.
        var rand = new Random(7);
        foreach (int maxDistance in new[] { 0, 1, 3, 6 })
        {
            var index = new HammingIndex<int>(maxDistance);
            var model = new List<(ulong Fingerprint, int Value)>();
            const ulong Base = 0xA5A5_5A5A_F0F0_0F0FUL;
            int next = 0;
            for (int op = 0; op < 4000; op++)
            {
                ulong fingerprint = Base ^ ((ulong)rand.Next(1 << 12) * 0x0010_0401_0040_1001UL);
                int roll = rand.Next(10);
                if (roll < 6 || model.Count == 0)
                {
                    int value = rand.Next(4) == 0 && model.Count > 0 ? model[rand.Next(model.Count)].Value : next++;
                    index.Add(fingerprint, value);
                    model.Add((fingerprint, value));
                }
                else if (roll < 9)
                {
                    var victim = model[rand.Next(model.Count)];
                    Assert.True(index.Remove(victim.Fingerprint, victim.Value));
                    model.Remove(victim);
                }
                else
                {
                    Assert.Equal(model.Contains((fingerprint, -1)), index.Remove(fingerprint, -1));
                }

                if (op % 50 == 0)
                    AssertMatchesModel(index, model, rand, maxDistance);
            }

            AssertMatchesModel(index, model, rand, maxDistance);
            index.Clear();
            model.Clear();
            AssertMatchesModel(index, model, rand, maxDistance);
        }
    }

    [Fact]
    public void AddAndRemove_ShouldStayLinear_WhenEveryEntrySharesItsBlocks()
    {
        // 100,000 copies of one fingerprint put every entry in the same bucket of every block. The first layout
        // probed past every earlier copy on each Add — about 2 * 10^10 probes for this build — so the time bound
        // is a regression check, set far above what the bucketed layout takes. A removal searches the smallest of
        // the fingerprint's buckets, which here holds every copy, so only a few are removed. In the skewed half
        // below that bucket holds at most two entries; Remove_ShouldSearchTheSmallestOfTheFingerprintsBuckets
        // checks that it is the one searched.
        const int Copies = 100_000;
        var index = new HammingIndex<int>(3);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < Copies; i++)
            index.Add(0xDEAD_BEEF_0000_0000UL, i);

        Assert.Equal(Copies, index.CountWithin(0xDEAD_BEEF_0000_0000UL, 0));
        Assert.Equal(Copies, index.CountWithin(0xDEAD_BEEF_0000_0001UL, 1));
        Assert.Equal(0, index.CountWithin(0xDEAD_BEEF_0000_0001UL, 0));

        for (int i = 0; i < 100; i++)
            Assert.True(index.Remove(0xDEAD_BEEF_0000_0000UL, Copies - 1 - i));
        Assert.Equal(Copies - 100, index.Count);

        // Skewed fingerprints: blocks 1 and 3 of the four are constant, so two buckets hold everything and block
        // 2 takes only two values; each fingerprint is distinct, and its block-0 bucket holds at most two.
        var skewed = new HammingIndex<int>(3);
        for (int i = 0; i < Copies; i++)
            skewed.Add(0xABCD_0000_0000_0000UL | Skewed(i), i);
        for (int i = 0; i < Copies; i += 2)
            Assert.True(skewed.Remove(0xABCD_0000_0000_0000UL | Skewed(i), i));
        timer.Stop();

        Assert.Equal(Copies / 2, skewed.Count);
        Assert.Equal(Enumerable.Range(0, Copies / 2).Select(i => 2 * i + 1), skewed.Select(e => e.Value).Order());
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), $"took {timer.Elapsed}");

        static ulong Skewed(int i) => ((uint)i & 0xFFFFUL) | (((ulong)(uint)i >> 16) << 32);
    }

    [Fact]
    public void Remove_ShouldReleaseBucketCapacity_SoChurnCannotPinTheArena()
    {
        // Grow each of 1,024 fingerprints to 2,048 copies, then remove all but one. The count never exceeds
        // 3,071, but buckets that kept their peak capacity pinned 2,097,152 arena cells, since compaction keeps
        // each bucket's capacity. Buckets now give capacity back as they empty, so the arena stays near the peak.
        const int Keys = 1024;
        const int Copies = 2048;
        var index = new HammingIndex<int>(0);
        int peak = 0;
        for (int key = 0; key < Keys; key++)
        {
            for (int c = 0; c < Copies; c++)
                index.Add((ulong)key, c);
            peak = Math.Max(peak, index.Count);

            // Copy 1 first, then 2047 down to 2. Each removal moves the bucket's last copy into the gap, so the
            // next copy to go is always second in the bucket and is found at once. Removing in ascending order
            // searched deep into the bucket each time instead, about 10^9 comparisons in all.
            Assert.True(index.Remove((ulong)key, 1));
            for (int c = Copies - 1; c >= 2; c--)
                Assert.True(index.Remove((ulong)key, c));
        }

        Assert.Equal(Keys, index.Count);
        Assert.Equal(Keys + Copies - 1, peak);
        Assert.True(ArenaCells(index) <= 16 * peak, $"{ArenaCells(index)} arena cells for a peak of {peak} entries");
        for (int key = 0; key < Keys; key++)
            Assert.Equal(0, Assert.Single(index.GetWithin((ulong)key, 0)).Value);
    }

    [Fact]
    public void Remove_ShouldReleaseEmptiedBuckets_SoASlidingWindowCannotGrowTheArena()
    {
        // A dedup window: keep the newest 1,000 fingerprints, evicting the oldest as each new one arrives. With
        // 16-bit blocks almost every eviction empties the evicted fingerprint's buckets, and unless their room goes
        // back to the arena, 100,000 steps grow it with the operations rather than with the 1,000 live entries.
        const int Window = 1000;
        const int Steps = 100_000;
        var rand = new Random(1);
        var index = new HammingIndex<int>(3, Window);
        var window = new Queue<(ulong Fingerprint, int Value)>();
        for (int i = 0; i < Window + Steps; i++)
        {
            if (window.Count == Window)
            {
                var (fingerprint, value) = window.Dequeue();
                Assert.True(index.Remove(fingerprint, value));
            }

            ulong added = NextUInt64(rand);
            index.Add(added, i);
            window.Enqueue((added, i));
        }

        Assert.Equal(Window, index.Count);
        Assert.True(ArenaCells(index) <= 16 * Window, $"{ArenaCells(index)} arena cells for {Window} live entries");
    }

    private static int ArenaCells<TValue>(HammingIndex<TValue> index)
    {
        var tables = (Array)typeof(HammingIndex<TValue>)
            .GetField("_tables", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(index)!;
        object table = tables.GetValue(0)!;
        var cells = (ulong[])table.GetType()
            .GetField("_cellFingerprints", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(table)!;
        return cells.Length;
    }

    // ---- Clear ----

    [Fact]
    public void Clear_ShouldEmptyTheIndex_AndLeaveItUsable()
    {
        var index = new HammingIndex<string>(3);
        for (int i = 0; i < 20; i++)
            index.Add((ulong)i, i.ToString());

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.False(index.ContainsWithin(3, 3));
        index.Add(3, "again");
        Assert.Equal("again", Assert.Single(index.GetWithin(3, 0)).Value);
    }

    // ---- HammingMatch ----

    [Fact]
    public void HammingMatch_ShouldExposeItsFields()
    {
        var match = new HammingMatch<string>(0xFFUL, 8, "v");

        Assert.Equal(0xFFUL, match.Fingerprint);
        Assert.Equal(8, match.Distance);
        Assert.Equal("v", match.Value);
    }

    internal static void AssertMatchesModel(HammingIndex<int> index, List<(ulong Fingerprint, int Value)> model, Random rand, int maxDistance)
    {
        Assert.Equal(model.Count, index.Count);
        Assert.Equal(
            model.OrderBy(e => e.Fingerprint).ThenBy(e => e.Value),
            index.Select(e => (e.Key, e.Value)).OrderBy(e => e.Key).ThenBy(e => e.Value));

        for (int q = 0; q < 8; q++)
        {
            ulong query = model.Count > 0 && rand.Next(2) == 0
                ? model[rand.Next(model.Count)].Fingerprint ^ RandomMask(rand, rand.Next(maxDistance + 2))
                : NextUInt64(rand);
            int d = rand.Next(maxDistance + 1);

            var expected = model
                .Select(e => (e.Fingerprint, e.Value, Distance: BitOperations.PopCount(e.Fingerprint ^ query)))
                .Where(e => e.Distance <= d)
                .OrderBy(e => e.Fingerprint).ThenBy(e => e.Value)
                .ToList();

            Assert.Equal(expected.Count, index.CountWithin(query, d));
            Assert.Equal(expected.Count > 0, index.ContainsWithin(query, d));
            Assert.Equal(
                expected,
                index.GetWithin(query, d).Select(m => (m.Fingerprint, m.Value, m.Distance)).OrderBy(e => e.Fingerprint).ThenBy(e => e.Value));

            Assert.Equal(expected.Count > 0, index.TryFindNearest(query, d, out var nearest));
            if (expected.Count > 0)
            {
                Assert.Equal(expected.Min(e => e.Distance), nearest.Distance);
                Assert.Contains((nearest.Fingerprint, nearest.Value, nearest.Distance), expected);
            }
        }
    }

    internal static ulong RandomMask(Random rand, int bits)
    {
        ulong mask = 0;
        while (BitOperations.PopCount(mask) < bits)
            mask |= 1UL << rand.Next(64);
        return mask;
    }

    internal static ulong NextUInt64(Random rand) => (ulong)rand.NextInt64() ^ ((ulong)rand.Next(2) << 63);
}
