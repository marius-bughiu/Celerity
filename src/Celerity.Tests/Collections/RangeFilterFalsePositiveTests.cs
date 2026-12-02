using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Statistical tests that the realized false-positive rate of <see cref="RangeFilter"/> stays within its bound
/// of <c>ℓ · ε / L</c> for a range of <c>ℓ</c> values — on uniformly placed queries, on the correlated queries
/// that start right after a stored key, and on single keys — and that its size matches the
/// <c>log2(L / ε) + 4</c> bits a key it is sold on. The inputs are seeded, so the measured rates are stable.
/// </summary>
public class RangeFilterFalsePositiveTests
{
    private const int KeyCount = 20_000;

    private static ulong[] RandomKeys(int count, int seed)
    {
        var rand = new Random(seed);
        var keys = new ulong[count];
        for (int i = 0; i < count; i++)
            keys[i] = (ulong)rand.NextInt64() << 1 ^ (ulong)rand.Next(2);

        return keys;
    }

    private static bool Oracle(ulong[] sorted, ulong low, ulong high)
    {
        int index = Array.BinarySearch(sorted, low);
        if (index < 0)
            index = ~index;

        return index < sorted.Length && sorted[index] <= high;
    }

    [Theory]
    [InlineData(64L, 0.05)]
    [InlineData(1024L, 0.02)]
    [InlineData(1L, 0.01)]
    public void UniformQueriesOfFullLength_ShouldStayWithinTheRate(long rangeLength, double rate)
    {
        ulong[] keys = RandomKeys(KeyCount, 1);
        ulong[] sorted = keys.Order().ToArray();
        // A fixed seed: the SplitMix-expanded coefficients the reproducible path uses, whose rate the bound
        // describes as a heuristic. The other tests use the default, uniformly drawn coefficients it is proven for.
        var filter = new RangeFilter(keys, rangeLength, rate, seed: 7);
        Assert.False(filter.IsExact);

        var rand = new Random(2);
        int empty = 0, falsePositives = 0;
        for (int i = 0; i < 200_000; i++)
        {
            ulong low = (ulong)rand.NextInt64() << 1;
            ulong high = low + (ulong)(rangeLength - 1);
            if (high < low || Oracle(sorted, low, high))
                continue;

            empty++;
            if (filter.MayContainRange(low, high))
                falsePositives++;
        }

        double measured = falsePositives / (double)empty;
        Assert.True(measured <= rate * 1.2, $"measured {measured:F5} against a bound of {rate}");
    }

    [Fact]
    public void CorrelatedQueries_StartingRightAfterAKey_ShouldStayWithinTheRate()
    {
        const long rangeLength = 64;
        const double rate = 0.05;
        ulong[] keys = RandomKeys(KeyCount, 3);
        ulong[] sorted = keys.Order().ToArray();
        var filter = new RangeFilter(keys, rangeLength, rate);

        // Each range starts one past a key: the same block as the key, the shape a prefix filter cannot
        // separate from the key itself. Repeat at every length up to L so the sample is large.
        int empty = 0, falsePositives = 0;
        foreach (ulong key in sorted)
        {
            for (ulong length = 1; length <= rangeLength; length += 7)
            {
                ulong low = key + 1, high = key + length;
                if (high < low || Oracle(sorted, low, high))
                    continue;

                empty++;
                if (filter.MayContainRange(low, high))
                    falsePositives++;
            }
        }

        // The mean length probed is ~32, so the expected rate is about half the bound at L.
        double measured = falsePositives / (double)empty;
        Assert.True(measured <= rate * 0.75, $"measured {measured:F5} against a mean-length bound of ~{rate / 2}");
    }

    [Fact]
    public void PointQueries_ShouldStayWithinTheRateDividedByTheLength()
    {
        const long rangeLength = 16;
        const double rate = 0.2;
        ulong[] keys = RandomKeys(KeyCount, 4);
        ulong[] sorted = keys.Order().ToArray();
        var filter = new RangeFilter(keys, rangeLength, rate);

        var rand = new Random(5);
        int empty = 0, falsePositives = 0;
        for (int i = 0; i < 400_000; i++)
        {
            ulong key = (ulong)rand.NextInt64() << 1;
            if (Oracle(sorted, key, key))
                continue;

            empty++;
            if (filter.MayContain(key))
                falsePositives++;
        }

        double measured = falsePositives / (double)empty;
        Assert.True(measured <= rate / rangeLength * 1.25, $"measured {measured:F5} against a bound of {rate / rangeLength}");
    }

    [Fact]
    public void Size_ShouldBeAboutLog2OfLengthOverRatePlusFourBits_AndBeatASortedArrayByTheIssueMargin()
    {
        // #682's kill criterion: at L = 64 and ε = 1% on random 64-bit keys, at least 2.5x smaller than the
        // 64 bits a key of a sorted ulong[].
        ulong[] keys = RandomKeys(200_000, 6);
        var filter = new RangeFilter(keys, 64, 0.01);

        double expected = Math.Log2(64 / 0.01) + 4;
        Assert.InRange(filter.BitsPerKey, expected - 2, expected + 1.5);
        Assert.True(64 / filter.BitsPerKey >= 2.5, $"{filter.BitsPerKey:F2} bits a key");

        // The exact alternative, an Elias–Fano encoding of the keys themselves, is far larger on keys this sparse.
        var exact = new EliasFanoSequence(keys.Order().Select(k => (long)(k >> 1)).ToArray());
        Assert.True(exact.MemoryUsageInBytes > 2 * filter.MemoryUsageInBytes);
    }
}
