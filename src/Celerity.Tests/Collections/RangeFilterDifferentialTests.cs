using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="RangeFilter"/> against the exact answer it
/// approximates: a lower-bound search of the sorted, distinct keys. A filter may say <c>true</c> where the
/// oracle says <c>false</c> (a false positive) but never the reverse, and an exact-mode filter must agree with
/// the oracle on every query of any length.
/// </summary>
/// <remarks>
/// CsCheck generates the input's axes — key count, how widely the keys spread, where they start (including
/// next to <see cref="ulong.MaxValue"/>, so ranges and blocks reach the top of the key space), the block length
/// <c>L</c>, the false-positive rate and the seed — so a disagreement shrinks to a minimal input with the seed
/// printed. Rates up to 0.99 with few keys keep the reduced universe only a little wider than one block, which
/// is where a mapped key and a query run most often wrap past its end. The probes concentrate where an
/// off-by-one would show: each key's neighbours, ranges that start right after a key (the correlated shape),
/// ranges that straddle a block boundary, and ranges at the ends of the key space.
/// </remarks>
public class RangeFilterDifferentialTests
{
    private static readonly Gen<(int Count, int SpreadLog, ulong Origin, int RangeLog, double Rate, ulong Seed)> GenFilters =
        Gen.Select(Gen.Int[0, 200], Gen.Int[0, 64], Gen.ULong, Gen.Int[0, 12], Gen.Double[0.001, 0.99], Gen.ULong);

    [Fact]
    public void EveryQuery_ShouldNeverMissAKey_AndExactModeShouldMatchTheOracle()
    {
        GenFilters.Sample(spec =>
        {
            ulong[] keys = BuildKeys(spec.Count, spec.SpreadLog, spec.Origin, spec.Seed);
            long rangeLength = 1L << spec.RangeLog;
            var filter = new RangeFilter(keys, rangeLength, spec.Rate, spec.Seed);
            ulong[] sorted = keys.Distinct().Order().ToArray();

            Assert.Equal(sorted.Length, filter.Count);
            foreach (var (low, high) in Probes(sorted, rangeLength, spec.Seed))
                AssertAgrees(filter, sorted, low, high);
        }, iter: 400);
    }

    [Theory]
    [InlineData(5_000, 64, 64L, 0.01, 1UL)]
    [InlineData(5_000, 40, 1024L, 0.05, 2UL)]
    [InlineData(2_000, 64, 1L, 0.5, 3UL)]
    [InlineData(3_000, 20, 64L, 0.01, 4UL)]
    public void LargeFilters_ShouldNeverMissAKey(int count, int spreadLog, long rangeLength, double rate, ulong seed)
    {
        ulong[] keys = BuildKeys(count, spreadLog, seed * 0x1234_5678_9ABC_DEF1, seed);
        var filter = new RangeFilter(keys, rangeLength, rate, seed);
        ulong[] sorted = keys.Distinct().Order().ToArray();

        foreach (var (low, high) in Probes(sorted, rangeLength, seed))
            AssertAgrees(filter, sorted, low, high);
    }

    private static void AssertAgrees(RangeFilter filter, ulong[] sorted, ulong low, ulong high)
    {
        bool expected = Oracle(sorted, low, high);
        bool actual = filter.MayContainRange(low, high);
        if (expected)
            Assert.True(actual, $"false negative for [{low}, {high}]");
        else if (filter.IsExact || sorted.Length == 0 || high < sorted[0] || low > sorted[^1])
            Assert.False(actual, $"false positive for [{low}, {high}] on a query that must be exact");

        if (low == high)
            Assert.Equal(actual, filter.MayContain(low));
    }

    private static bool Oracle(ulong[] sorted, ulong low, ulong high)
    {
        int index = Array.BinarySearch(sorted, low);
        if (index < 0)
            index = ~index;

        return index < sorted.Length && sorted[index] <= high;
    }

    private static IEnumerable<(ulong Low, ulong High)> Probes(ulong[] sorted, long rangeLength, ulong seed)
    {
        ulong length = (ulong)rangeLength;
        var rand = new Random(unchecked((int)seed ^ (int)(seed >> 32)));

        yield return (0, ulong.MaxValue);
        yield return (0, 0);
        yield return (ulong.MaxValue, ulong.MaxValue);
        yield return (ulong.MaxValue - length + 1, ulong.MaxValue);
        yield return (0, length - 1);

        foreach (ulong key in sorted)
        {
            yield return (key, key);
            if (key > 0)
                yield return (key - 1, key - 1);
            if (key < ulong.MaxValue)
            {
                yield return (key + 1, key + 1);

                // The correlated shape: a range that starts right after a key.
                yield return (key + 1, SaturatingAdd(key, length));
            }

            // A full-length range ending on the key, and one that holds it somewhere in the middle.
            yield return (SaturatingSubtract(key, length - 1), key);
            ulong before = (ulong)rand.NextInt64(0, rangeLength);
            yield return (SaturatingSubtract(key, before), SaturatingAdd(key, length - 1 - before));

            // Ranges straddling the boundary of the key's block, at every split of the length across it.
            ulong blockEnd = SaturatingAdd(key - (key % length), length - 1);
            yield return (SaturatingSubtract(blockEnd, before), SaturatingAdd(blockEnd, length - 1 - before));

            // A range just over the tuned length, which a hashed filter answers conservatively.
            yield return (key, SaturatingAdd(key, length));
        }

        ulong top = sorted.Length == 0 ? ulong.MaxValue : sorted[^1];
        ulong bottom = sorted.Length == 0 ? 0 : sorted[0];
        for (int i = 0; i < 64; i++)
        {
            ulong start = bottom + (ulong)(rand.NextDouble() * (top - bottom));
            ulong span = (ulong)rand.NextInt64(0, rangeLength);
            yield return (start, SaturatingAdd(start, span));
        }
    }

    // Keys spread over [origin, origin + 2^spreadLog), wrapping past ulong.MaxValue to the bottom of the key
    // space when the origin is near the top. A tenth of them repeat an earlier key.
    private static ulong[] BuildKeys(int count, int spreadLog, ulong origin, ulong seed)
    {
        var rand = new Random(unchecked((int)seed));
        var keys = new ulong[count];
        ulong mask = spreadLog == 64 ? ulong.MaxValue : (1UL << spreadLog) - 1;
        for (int i = 0; i < count; i++)
        {
            keys[i] = i > 0 && rand.Next(10) == 0
                ? keys[rand.Next(i)]
                : unchecked(origin + ((((ulong)rand.NextInt64() << 1) ^ (ulong)rand.Next(2)) & mask));
        }

        return keys;
    }

    private static ulong SaturatingAdd(ulong value, ulong delta) =>
        value > ulong.MaxValue - delta ? ulong.MaxValue : value + delta;

    private static ulong SaturatingSubtract(ulong value, ulong delta) =>
        value < delta ? 0 : value - delta;
}
