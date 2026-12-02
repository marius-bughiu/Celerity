using System.Runtime.InteropServices;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Construction, validation, properties and the edge cases of <see cref="RangeFilter"/>: the empty filter,
/// the exact mode, the conservative answer for ranges longer than the tuned length, the clipping to the
/// smallest and largest key, and keys at both ends of the 64-bit space.
/// </summary>
public class RangeFilterTests
{
    // Keys far enough apart that no filter built here with a modest L / ε can fall into the exact mode.
    private static readonly ulong[] SparseKeys = [3, 1UL << 40, 1UL << 50, (1UL << 62) + 17, ulong.MaxValue - 5];

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(RangeFilter.MaxRangeLengthLimit + 1)]
    public void Constructor_ShouldRejectAnOutOfRangeLength(long maxRangeLength)
    {
        Assert.Throws<ArgumentOutOfRangeException>("maxRangeLength", () => new RangeFilter(SparseKeys, maxRangeLength, 0.01));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    [InlineData(-0.5)]
    [InlineData(1.5)]
    [InlineData(double.NaN)]
    public void Constructor_ShouldRejectARateOutsideTheOpenUnitInterval(double rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>("falsePositiveRate", () => new RangeFilter(SparseKeys, 64, rate));
    }

    [Fact]
    public void Constructor_ShouldRejectAReducedUniverseBeyondTheLimit()
    {
        // 5 keys * 2^60 / 0.5 = 10 * 2^60 > 2^62.
        Assert.Throws<ArgumentOutOfRangeException>("falsePositiveRate", () => new RangeFilter(SparseKeys, 1L << 60, 0.5));
    }

    [Fact]
    public void Constructor_ShouldAcceptAReducedUniverseExactlyAtTheLimit()
    {
        // One key with L = 2^61 and ε = 0.5 asks for a reduced universe of exactly 2^62.
        var filter = new RangeFilter([42UL], 1L << 61, 0.5);

        Assert.True(filter.MayContain(42));
        Assert.Equal(1L << 61, filter.MaxRangeLength);
    }

    [Fact]
    public void Constructor_ShouldAcceptTheLargestLengthWhenThereAreNoKeys()
    {
        var filter = new RangeFilter([], RangeFilter.MaxRangeLengthLimit, 0.5);

        Assert.Equal(RangeFilter.MaxRangeLengthLimit, filter.MaxRangeLength);
        Assert.False(filter.MayContainRange(0, ulong.MaxValue));
    }

    [Fact]
    public void EmptyFilter_ShouldAnswerFalseEverywhere()
    {
        var filter = new RangeFilter([], 64, 0.01);

        Assert.Equal(0, filter.Count);
        Assert.True(filter.IsExact);
        Assert.Equal(0d, filter.FalsePositiveRate);
        Assert.Equal(0L, filter.MemoryUsageInBytes);
        Assert.Equal(0d, filter.BitsPerKey);
        Assert.False(filter.MayContain(0));
        Assert.False(filter.MayContainRange(0, ulong.MaxValue));
    }

    [Fact]
    public void InvertedRange_ShouldThrow()
    {
        var filter = new RangeFilter(SparseKeys, 64, 0.01);

        Assert.Throws<ArgumentException>("low", () => filter.MayContainRange(10, 9));
    }

    [Fact]
    public void InvertedRange_ShouldThrowOnAnEmptyFilterToo()
    {
        var filter = new RangeFilter([], 64, 0.01);

        Assert.Throws<ArgumentException>("low", () => filter.MayContainRange(1, 0));
    }

    [Fact]
    public void Count_ShouldCountDistinctKeys()
    {
        var filter = new RangeFilter([7, 7, 1UL << 50, 7, 1UL << 50], 64, 0.01);

        Assert.Equal(2, filter.Count);
    }

    [Fact]
    public void HashedMode_ShouldReportItsParameters()
    {
        var filter = new RangeFilter(SparseKeys, 64, 0.01);

        Assert.False(filter.IsExact);
        Assert.Equal(5, filter.Count);
        Assert.Equal(64L, filter.MaxRangeLength);
        Assert.Equal(0.01, filter.FalsePositiveRate);
        Assert.True(filter.MemoryUsageInBytes > 0);
        Assert.Equal(filter.MemoryUsageInBytes * 8d / 5, filter.BitsPerKey);
    }

    [Fact]
    public void HashedMode_ShouldFindEveryKeyAndEveryRangeHoldingOne()
    {
        var filter = new RangeFilter(SparseKeys, 64, 0.01);

        foreach (ulong key in SparseKeys)
        {
            Assert.True(filter.MayContain(key));
            Assert.True(filter.MayContainRange(key, key + Math.Min(63, ulong.MaxValue - key)));
            Assert.True(filter.MayContainRange(key - Math.Min(63, key), key));
        }
    }

    [Fact]
    public void RangesOutsideTheKeys_ShouldBeFalseInEveryMode()
    {
        var filter = new RangeFilter([1000, 1UL << 60], 64, 0.01);

        Assert.False(filter.IsExact);
        Assert.False(filter.MayContainRange(0, 999));
        Assert.False(filter.MayContain(0));
        Assert.False(filter.MayContainRange((1UL << 60) + 1, ulong.MaxValue));
    }

    [Fact]
    public void HashedMode_ShouldAnswerALongRangeConservatively()
    {
        var filter = new RangeFilter([1000, 1UL << 60], 64, 0.01);

        // Clipped to [1000, 2^60], 1001..1064 has 64 values — answered by lookup — but 1001..1065 has 65,
        // more than one block can hold, and the hashed mode says true without a lookup.
        Assert.True(filter.MayContainRange(1001, 1065));
        Assert.True(filter.MayContainRange(0, ulong.MaxValue));
    }

    [Fact]
    public void ExactMode_ShouldAnswerEveryRangeExactly()
    {
        // 1,000 keys 100 apart span 99,900 values; the reduced universe 1,000 * 64 / 0.01 = 6.4 million is
        // wider, so the filter stores the keys themselves.
        ulong[] keys = Enumerable.Range(0, 1000).Select(i => 5_000UL + (ulong)i * 100).ToArray();
        var filter = new RangeFilter(keys, 64, 0.01);

        Assert.True(filter.IsExact);
        Assert.Equal(0d, filter.FalsePositiveRate);
        for (ulong value = 4_900; value < 105_100; value++)
            Assert.Equal(value >= 5_000 && value <= 104_900 && value % 100 == 0, filter.MayContain(value));

        // Ranges of any length, including far longer than L.
        Assert.False(filter.MayContainRange(5_001, 5_099));
        Assert.True(filter.MayContainRange(5_001, 5_100));
        Assert.True(filter.MayContainRange(0, ulong.MaxValue));
        Assert.False(filter.MayContainRange(104_901, ulong.MaxValue));
    }

    [Fact]
    public void SingleKey_ShouldBeExact()
    {
        var filter = new RangeFilter([ulong.MaxValue], 64, 0.01);

        Assert.True(filter.IsExact);
        Assert.True(filter.MayContain(ulong.MaxValue));
        Assert.False(filter.MayContain(ulong.MaxValue - 1));
        Assert.True(filter.MayContainRange(0, ulong.MaxValue));
    }

    [Fact]
    public void KeysAtBothEndsOfTheKeySpace_ShouldBeFound()
    {
        var filter = new RangeFilter([0, ulong.MaxValue], 1, 0.5);

        Assert.False(filter.IsExact);
        Assert.True(filter.MayContain(0));
        Assert.True(filter.MayContain(ulong.MaxValue));
    }

    [Fact]
    public void TinyReducedUniverse_ShouldWrapQueryRunsWithoutMissingAKey()
    {
        // Two keys and ε = 0.99 make the reduced universe ⌈2 * 64 / 0.99⌉ = 130 values, barely two blocks wide,
        // so most query runs wrap past its end — both when a stored value sits at or after the run's start and
        // when only the front of the universe can hold the match. Sweep every alignment across many blocks.
        ulong[] keys = [5_000, 1UL << 62];
        var filter = new RangeFilter(keys, 64, 0.99, seed: 17);
        Assert.False(filter.IsExact);

        int positives = 0, total = 0;
        for (ulong block = 70; block < 2_000; block++)
        {
            for (ulong offset = 0; offset < 64; offset += 3)
            {
                ulong low = (block * 64) + offset;
                bool expected = low <= 5_000 && 5_000 <= low + 63;
                bool actual = filter.MayContainRange(low, low + 63);
                Assert.True(actual || !expected, $"false negative for [{low}, {low + 63}]");
                positives += actual ? 1 : 0;
                total++;
            }
        }

        // Two keys in a universe of 130 make a range of 64 values a false positive most of the time, but not
        // always: the sweep saw both answers.
        Assert.InRange(positives, 1, total - 1);
    }

    [Fact]
    public void DefaultCoefficients_ShouldBeFreshlyDrawnForEveryFilter()
    {
        // Without a seed the coefficients come from RandomNumberGenerator, so two filters over the same keys
        // place their false positives differently, while neither ever misses a key.
        ulong[] keys = Enumerable.Range(0, 2000).Select(i => (ulong)i * 0x9E37_79B9_7F4A_7C15).ToArray();
        var a = new RangeFilter(keys, 16, 0.2);
        var b = new RangeFilter(keys, 16, 0.2);

        int differences = 0;
        for (ulong probe = 0; probe < 20_000; probe++)
        {
            ulong low = probe * 0x0123_4567_89AB_CDEF;
            if (a.MayContainRange(low, low + 15) != b.MayContainRange(low, low + 15))
                differences++;
        }

        Assert.True(differences > 0);
        Assert.All(keys, key => Assert.True(a.MayContain(key) && b.MayContain(key)));
    }

    [Fact]
    public void SameSeed_ShouldBuildTheSameFilter_AndADifferentSeedADifferentOne()
    {
        ulong[] keys = Enumerable.Range(0, 2000).Select(i => (ulong)i * 0x9E37_79B9_7F4A_7C15).ToArray();
        var a = new RangeFilter(keys, 16, 0.2, seed: 12345);
        var b = new RangeFilter(keys, 16, 0.2, seed: 12345);
        var c = new RangeFilter(keys, 16, 0.2, seed: 54321);

        int differences = 0;
        for (ulong probe = 0; probe < 20_000; probe++)
        {
            ulong low = probe * 0x0123_4567_89AB_CDEF;
            Assert.Equal(a.MayContainRange(low, low + 15), b.MayContainRange(low, low + 15));
            if (a.MayContainRange(low, low + 15) != c.MayContainRange(low, low + 15))
                differences++;
        }

        // A false positive comes from the seeded block hash, so a different seed moves them.
        Assert.True(differences > 0);
    }

    [Fact]
    public void ListInput_ShouldBuildThroughCollectionsMarshal()
    {
        var list = new List<ulong> { 1UL << 33, 1UL << 45, 9 };
        var filter = new RangeFilter(CollectionsMarshal.AsSpan(list), 128, 0.01);

        Assert.Equal(3, filter.Count);
        Assert.True(filter.MayContain(9));
    }

    [Fact]
    public void DocumentationExample_ShouldRun()
    {
        ulong[] segmentKeys = [10, 500, 1_030, 90_000, 1UL << 40];
        var filter = new RangeFilter(segmentKeys, maxRangeLength: 64, falsePositiveRate: 0.01);

        Assert.True(filter.MayContainRange(1_000, 1_063));
        Assert.False(filter.MayContainRange(0, 9));
    }
}
