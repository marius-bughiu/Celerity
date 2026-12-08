using System.Buffers.Binary;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

public class InvertibleBloomFilterTests
{
    private static InvertibleBloomFilter Filled(IEnumerable<ulong> keys, int cellCount = 200, ulong seed = InvertibleBloomFilter.DefaultSeed)
        => new(keys, cellCount, InvertibleBloomFilter.DefaultHashCount, seed);

    private static IEnumerable<ulong> Range(ulong start, int count)
    {
        for (int i = 0; i < count; i++)
            yield return start + (ulong)i;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Constructor_RejectsAnOutOfRangeHashCount(int hashCount)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new InvertibleBloomFilter(100, hashCount));
        Assert.Equal("hashCount", ex.ParamName);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(3, 4)]
    [InlineData(-5, 4)]
    [InlineData(InvertibleBloomFilter.MaxCellCount + 1, 4)]
    public void Constructor_RejectsAnOutOfRangeCellCount(int cellCount, int hashCount)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new InvertibleBloomFilter(cellCount, hashCount));
        Assert.Equal("cellCount", ex.ParamName);
    }

    [Fact]
    public void MaxCellCount_IsAMultipleOfEverySupportedHashCount()
    {
        for (int k = InvertibleBloomFilter.MinHashCount; k <= InvertibleBloomFilter.MaxHashCount; k++)
            Assert.Equal(0, InvertibleBloomFilter.MaxCellCount % k);

        // ...so its serialized form still fits an int-indexed buffer.
        Assert.True(InvertibleBloomFilter.HeaderSize
            + (long)InvertibleBloomFilter.SerializedCellSize * InvertibleBloomFilter.MaxCellCount < int.MaxValue);
    }

    [Theory]
    [InlineData(3, 3, 3)]
    [InlineData(10, 3, 12)]
    [InlineData(10, 4, 12)]
    [InlineData(12, 4, 12)]
    [InlineData(11, 5, 15)]
    public void Constructor_RoundsTheCellCountUpToAMultipleOfTheHashCount(int requested, int hashCount, int expected)
    {
        var filter = new InvertibleBloomFilter(requested, hashCount);
        Assert.Equal(expected, filter.CellCount);
        Assert.Equal(hashCount, filter.HashCount);
    }

    [Fact]
    public void Constructor_ExposesItsShape()
    {
        var filter = new InvertibleBloomFilter(40, 4, 0xABCDUL);
        Assert.Equal(40, filter.CellCount);
        Assert.Equal(4, filter.HashCount);
        Assert.Equal(0xABCDUL, filter.Seed);
        Assert.Equal(InvertibleBloomFilter.HeaderSize + 40 * InvertibleBloomFilter.SerializedCellSize, filter.SerializedSize);
    }

    [Fact]
    public void Constructor_DefaultsTheHashCountAndSeed()
    {
        var filter = new InvertibleBloomFilter(100);
        Assert.Equal(InvertibleBloomFilter.DefaultHashCount, filter.HashCount);
        Assert.Equal(InvertibleBloomFilter.DefaultSeed, filter.Seed);
    }

    [Fact]
    public void SourceConstructor_ChecksForNullBeforeTheShape()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => new InvertibleBloomFilter(null!, -1, 99));
        Assert.Equal("keys", ex.ParamName);
    }

    [Fact]
    public void SourceConstructor_AddsEveryKey()
    {
        var filter = new InvertibleBloomFilter(new ulong[] { 5, 6, 7 }, 60, 3, 42);
        Assert.Equal(3, filter.HashCount);
        Assert.Equal(42UL, filter.Seed);

        var only = new List<ulong>();
        var none = new List<ulong>();
        Assert.True(filter.TryDecode(only, none));
        Assert.Equal(new ulong[] { 5, 6, 7 }, only.Order());
        Assert.Empty(none);
    }

    [Fact]
    public void NewFilter_IsEmptyAndDecodesToNothing()
    {
        var filter = new InvertibleBloomFilter(64);
        Assert.True(filter.IsEmpty);

        var a = new List<ulong>();
        var b = new List<ulong>();
        Assert.True(filter.TryDecode(a, b));
        Assert.Empty(a);
        Assert.Empty(b);
    }

    [Fact]
    public void Add_MakesTheFilterNonEmpty_AndRemoveUndoesIt()
    {
        var filter = new InvertibleBloomFilter(64);
        filter.Add(123);
        Assert.False(filter.IsEmpty);
        filter.Remove(123);
        Assert.True(filter.IsEmpty);
    }

    [Fact]
    public void Remove_OfAKeyNeverAdded_DecodesAsANegativeKey()
    {
        var filter = new InvertibleBloomFilter(64);
        filter.Add(1);
        filter.Remove(2);

        var plus = new List<ulong>();
        var minus = new List<ulong>();
        Assert.True(filter.TryDecode(plus, minus));
        Assert.Equal(new ulong[] { 1 }, plus);
        Assert.Equal(new ulong[] { 2 }, minus);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    [InlineData(InvertibleBloomFilter.DefaultSeed)]
    public void EdgeKeys_AreOrdinaryKeys(ulong key)
    {
        // Zero is the XOR identity and the default seed cancels the routing input to zero; neither is
        // special-cased, and both must decode like any other key.
        var filter = new InvertibleBloomFilter(64);
        filter.Add(key);
        Assert.False(filter.IsEmpty);

        var plus = new List<ulong>();
        Assert.True(filter.TryDecode(plus, new List<ulong>()));
        Assert.Equal(new[] { key }, plus);
    }

    [Fact]
    public void Subtract_OfTheSameSet_LeavesAnEmptyFilter()
    {
        var a = Filled(Range(1_000, 5_000));
        var b = Filled(Range(1_000, 5_000).Reverse());
        a.Subtract(b);
        Assert.True(a.IsEmpty);
    }

    [Fact]
    public void Subtract_ThenTryDecode_ListsTheSymmetricDifference()
    {
        // Two 10,000-key sets that differ by 40 keys on each side, in a table sized for 80.
        var aKeys = Range(0, 10_000).Concat(Range(1_000_000, 40)).ToArray();
        var bKeys = Range(40, 9_960).Concat(Range(2_000_000, 40)).ToArray();
        int cells = InvertibleBloomFilter.RecommendedCellCount(120);
        var a = Filled(aKeys, cells);
        var b = Filled(bKeys, cells);

        a.Subtract(b);
        var onlyA = new List<ulong>();
        var onlyB = new List<ulong>();
        Assert.True(a.TryDecode(onlyA, onlyB));

        Assert.Equal(aKeys.Except(bKeys).Order(), onlyA.Order());
        Assert.Equal(bKeys.Except(aKeys).Order(), onlyB.Order());
    }

    [Fact]
    public void Subtract_LeavesTheOtherFilterUnchanged()
    {
        var a = Filled(Range(0, 10));
        var b = Filled(Range(5, 10));
        byte[] before = b.ToArray();
        a.Subtract(b);
        Assert.Equal(before, b.ToArray());
    }

    [Fact]
    public void Subtract_OfItself_EmptiesTheFilter()
    {
        var a = Filled(Range(0, 100));
        a.Subtract(a);
        Assert.True(a.IsEmpty);
    }

    [Fact]
    public void Subtract_RejectsNull()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => new InvertibleBloomFilter(12).Subtract(null!));
        Assert.Equal("other", ex.ParamName);
    }

    [Theory]
    [InlineData(24, 4, 1UL)]   // cell count differs
    [InlineData(12, 3, 1UL)]   // hash count differs (same cell count)
    [InlineData(12, 4, 2UL)]   // seed differs
    public void Subtract_RejectsAnIncompatibleFilter(int cellCount, int hashCount, ulong seed)
    {
        var filter = new InvertibleBloomFilter(12, 4, 1);
        var other = new InvertibleBloomFilter(cellCount, hashCount, seed);
        var ex = Assert.Throws<ArgumentException>(() => filter.Subtract(other));
        Assert.Equal("other", ex.ParamName);
    }

    [Fact]
    public void TryDecode_RejectsNullCollections()
    {
        var filter = new InvertibleBloomFilter(12);
        Assert.Equal("onlyInThis", Assert.Throws<ArgumentNullException>(() => filter.TryDecode(null!, new List<ulong>())).ParamName);
        Assert.Equal("onlyInOther", Assert.Throws<ArgumentNullException>(() => filter.TryDecode(new List<ulong>(), null!)).ParamName);
    }

    [Fact]
    public void TryDecode_AcceptsOneCollectionForBothSides()
    {
        var filter = new InvertibleBloomFilter(64);
        filter.Add(1);
        filter.Remove(2);

        var both = new HashSet<ulong>();
        Assert.True(filter.TryDecode(both, both));
        Assert.Equal(new HashSet<ulong> { 1, 2 }, both);
    }

    [Fact]
    public void TryDecode_LeavesTheFilterUnchanged_SoItCanDecodeAgain()
    {
        var filter = Filled(Range(0, 50), 200);
        byte[] before = filter.ToArray();

        var first = new List<ulong>();
        Assert.True(filter.TryDecode(first, new List<ulong>()));
        Assert.Equal(before, filter.ToArray());

        var second = new List<ulong>();
        Assert.True(filter.TryDecode(second, new List<ulong>()));
        Assert.Equal(first.Order(), second.Order());
    }

    [Fact]
    public void TryDecode_OfAnOverfullTable_ReturnsFalse_AndLeavesTheCollectionsAlone()
    {
        // 400 keys in 40 cells: far past the peeling threshold, so decoding stalls.
        var filter = Filled(Range(0, 400), 40);
        var plus = new List<ulong> { 99 };
        var minus = new List<ulong> { 98 };

        Assert.False(filter.TryDecode(plus, minus));
        Assert.Equal(new ulong[] { 99 }, plus);
        Assert.Equal(new ulong[] { 98 }, minus);
    }

    [Fact]
    public void TryDecode_FailsWhenAKeyWasAddedTwice()
    {
        // The filter models a set; a doubled key leaves cells with a count of 2 and a cancelled key sum.
        var filter = new InvertibleBloomFilter(64);
        filter.Add(7);
        filter.Add(7);
        Assert.False(filter.IsEmpty);
        AssertDecodeFailsCleanly(filter);
    }

    [Fact]
    public void Subtract_LeavesOnlyTheNetCount_SoADuplicateCanDecodeAsOneSided()
    {
        // Documented, not detected: the filter keeps net counts, so a key added twice on one side and
        // once on the other nets to +1, which no check sum can tell from a key only that side holds,
        // and is reported as held only by the first side.
        var a = new InvertibleBloomFilter(64);
        a.Add(7);
        a.Add(7);
        a.Add(8);
        var b = new InvertibleBloomFilter(64);
        b.Add(7);
        a.Subtract(b);

        var onlyA = new List<ulong>();
        var onlyB = new List<ulong>();
        Assert.True(a.TryDecode(onlyA, onlyB));
        Assert.Equal(new ulong[] { 7, 8 }, onlyA.Order());
        Assert.Empty(onlyB);
    }

    // Decodes with sentinels in both outputs and asserts the decode failed and left them alone.
    private static void AssertDecodeFailsCleanly(InvertibleBloomFilter filter)
    {
        var onlyInThis = new List<ulong> { 99 };
        var onlyInOther = new List<ulong> { 98 };
        Assert.False(filter.TryDecode(onlyInThis, onlyInOther));
        Assert.Equal(new ulong[] { 99 }, onlyInThis);
        Assert.Equal(new ulong[] { 98 }, onlyInOther);
    }

    [Fact]
    public void ADuplicateKey_CannotHideAKeyTheOtherSideHolds()
    {
        // A doubled key adds +2 to its cells' counts. With four cells and four hashes every key shares every
        // cell, so key 5 added twice and key 9 removed leave each cell with a count of +1 and a key sum of 9.
        // An XOR check sum (the first cut of this type) kept only each key's parity, so those cells read exactly
        // like key 9 alone: decoding succeeded, listed 9 on the wrong side and lost 5. Weighted by count, the
        // check sum is 2·c(5) − c(9), not c(9), so no cell is pure and decoding fails instead.
        var filter = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        filter.Add(5);
        filter.Add(5);
        filter.Remove(9);

        Assert.False(filter.IsEmpty);
        AssertDecodeFailsCleanly(filter);
    }

    [Fact]
    public void RemovingAKeyThisSideDoesNotHold_FailsTheDecode_WhenTheOtherSideHoldsIt()
    {
        // A key removed from a side that does not hold it nets -1 there, and -2 after Subtract if the other side
        // holds it. With every key in every cell, the cells hold a count of -1 and a key sum of 9, and their check
        // sum is c(9) − 2·c(5), not the −c(9) of key 9 alone. An XOR check sum read them as key 9 alone, so
        // decoding listed 9 on the other side although only this side holds it, and lost 5. Removing a key this
        // side never added and removing one a second time are the same mistake.
        var neverAdded = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        neverAdded.Remove(5);
        neverAdded.Add(9);
        var removedTwice = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        removedTwice.Add(5);
        removedTwice.Remove(5);
        removedTwice.Remove(5);
        removedTwice.Add(9);

        foreach (var mine in new[] { neverAdded, removedTwice })
        {
            var theirs = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
            theirs.Add(5);
            mine.Subtract(theirs);

            Assert.False(mine.IsEmpty);
            AssertDecodeFailsCleanly(mine);
        }
    }

    [Fact]
    public void KeysLeftAtPlusAndMinusTwo_DoNotCancelIntoAnEmptyFilter()
    {
        // Colliding keys doubled on opposite sides: the cells' counts and key sums cancel, but the check sums are
        // 2·c(5) − 2·c(9), not zero, so IsEmpty does not report sets that differ as equal. Under an XOR check
        // sum both cases read as empty.
        var a = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        a.Add(5);
        a.Add(5);
        var b = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        b.Add(9);
        b.Add(9);
        a.Subtract(b);
        Assert.False(a.IsEmpty);
        AssertDecodeFailsCleanly(a);

        // Each side removing a key only the other side holds leaves 5 at -2 and 9 at +2 the same way.
        var c = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        c.Add(9);
        c.Remove(5);
        var d = new InvertibleBloomFilter(cellCount: 4, hashCount: 4);
        d.Add(5);
        d.Remove(9);
        c.Subtract(d);
        Assert.False(c.IsEmpty);
        AssertDecodeFailsCleanly(c);
    }

    [Fact]
    public void TryDecode_OfAWholeSet_ListsEveryKey()
    {
        // Without a Subtract the filter decodes its own content, if the table is large enough.
        var keys = Range(10, 300).ToArray();
        var filter = Filled(keys, InvertibleBloomFilter.RecommendedCellCount(keys.Length));
        var listed = new List<ulong>();
        Assert.True(filter.TryDecode(listed, new List<ulong>()));
        Assert.Equal(keys, listed.Order());
    }

    [Fact]
    public void Clear_EmptiesTheFilter_AndKeepsItsShape()
    {
        var filter = new InvertibleBloomFilter(Range(0, 30), 33, 3, 9);
        filter.Clear();
        Assert.True(filter.IsEmpty);
        Assert.Equal(33, filter.CellCount);
        Assert.Equal(3, filter.HashCount);
        Assert.Equal(9UL, filter.Seed);

        filter.Add(5);
        var plus = new List<ulong>();
        Assert.True(filter.TryDecode(plus, new List<ulong>()));
        Assert.Equal(new ulong[] { 5 }, plus);
    }

    [Theory]
    [InlineData(3, 0, 64)]
    [InlineData(3, 100, 314)]
    [InlineData(4, 0, 32)]
    [InlineData(4, 1, 34)]
    [InlineData(4, 100, 182)]
    [InlineData(5, 100, 202)]
    public void RecommendedCellCount_FollowsTheDocumentedRule(int hashCount, int difference, int expected)
        => Assert.Equal(expected, InvertibleBloomFilter.RecommendedCellCount(difference, hashCount));

    [Fact]
    public void RecommendedCellCount_DefaultsToTheDefaultHashCount()
        => Assert.Equal(InvertibleBloomFilter.RecommendedCellCount(100, InvertibleBloomFilter.DefaultHashCount),
            InvertibleBloomFilter.RecommendedCellCount(100));

    [Fact]
    public void RecommendedCellCount_RejectsANegativeDifference()
        => Assert.Equal("expectedDifference",
            Assert.Throws<ArgumentOutOfRangeException>(() => InvertibleBloomFilter.RecommendedCellCount(-1)).ParamName);

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    public void RecommendedCellCount_RejectsAnOutOfRangeHashCount(int hashCount)
        => Assert.Equal("hashCount",
            Assert.Throws<ArgumentOutOfRangeException>(() => InvertibleBloomFilter.RecommendedCellCount(10, hashCount)).ParamName);

    [Fact]
    public void RecommendedCellCount_RejectsADifferenceThatNeedsTooManyCells()
    {
        Assert.Equal("expectedDifference",
            Assert.Throws<ArgumentOutOfRangeException>(() => InvertibleBloomFilter.RecommendedCellCount(int.MaxValue)).ParamName);

        // The largest difference the rule admits still yields a constructible cell count.
        int largest = (int)Math.Floor((InvertibleBloomFilter.MaxCellCount - 32) / 1.5);
        int cells = InvertibleBloomFilter.RecommendedCellCount(largest);
        Assert.InRange(cells, 1, InvertibleBloomFilter.MaxCellCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => InvertibleBloomFilter.RecommendedCellCount(largest + 1));
    }

    [Fact]
    public void Counts_WrapOnOverflow_WithoutBreakingSubtraction()
    {
        // A count is exact modulo 2^32, so a cell pushed past int.MaxValue still subtracts back to ±1.
        // Reach the wrap cheaply by reading a filter whose cells already hold int.MaxValue.
        var filter = new InvertibleBloomFilter(3, 3);
        byte[] bytes = filter.ToArray();
        for (int i = 0; i < 3; i++)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(InvertibleBloomFilter.HeaderSize + i * InvertibleBloomFilter.SerializedCellSize), int.MaxValue);
        var saturated = InvertibleBloomFilter.ReadFrom(bytes);
        saturated.Add(77);   // every cell wraps to int.MinValue

        var baseline = InvertibleBloomFilter.ReadFrom(bytes);
        saturated.Subtract(baseline);

        var plus = new List<ulong>();
        Assert.True(saturated.TryDecode(plus, new List<ulong>()));
        Assert.Equal(new ulong[] { 77 }, plus);
    }
}
