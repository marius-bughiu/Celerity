using System.Runtime.InteropServices;
using Celerity.Primitives;
using Celerity.Statistics;

namespace Celerity.Tests.Statistics;

/// <summary>
/// Behavioural tests for <see cref="DynamicWeightedSampler"/>: the distribution it draws from before and after
/// updates, the slice boundaries <see cref="DynamicWeightedSampler.Select(double)"/> reports, the zero-weight
/// guarantee, the no-drift guarantee after many updates, the overflow rollback, and the all-zero state.
/// </summary>
public class DynamicWeightedSamplerTests
{
    /// <summary>A generator that cycles a fixed script of 64-bit words.</summary>
    private struct ScriptedRandom : IRandomSource
    {
        private readonly ulong[] _script;
        private int _position;

        public ScriptedRandom(params ulong[] script)
        {
            _script = script;
            _position = 0;
        }

        public int Calls => _position;

        public ulong NextUInt64()
        {
            ulong value = _script[_position % _script.Length];
            _position++;
            return value;
        }
    }

    [Fact]
    public void Constructor_FromWeights_ShouldExposeCountTotalAndEveryWeight()
    {
        var sampler = new DynamicWeightedSampler([1d, 0d, 2.5d, 3d, 0.5d]);

        Assert.Equal(5, sampler.Count);
        Assert.Equal(7d, sampler.TotalWeight);
        Assert.Equal([1d, 0d, 2.5d, 3d, 0.5d], Enumerable.Range(0, 5).Select(i => sampler[i]));
    }

    [Fact]
    public void Constructor_FromCount_ShouldStartWithEveryWeightZero()
    {
        var sampler = new DynamicWeightedSampler(6);

        Assert.Equal(6, sampler.Count);
        Assert.Equal(0d, sampler.TotalWeight);
        for (int i = 0; i < sampler.Count; i++)
        {
            Assert.Equal(0d, sampler[i]);
        }
    }

    [Fact]
    public void Indexer_ShouldStoreNegativeZeroAsPositiveZero()
    {
        var fromSpan = new DynamicWeightedSampler([-0d, 1d]);
        Assert.True(double.IsPositive(fromSpan[0]));

        var assigned = new DynamicWeightedSampler([1d, 1d]);
        assigned[0] = -0d;
        Assert.True(double.IsPositive(assigned[0]));
        Assert.Equal(1d, assigned.TotalWeight);
    }

    [Fact]
    public void Indexer_Set_ShouldUpdateTheTotal_AndBeANoOpForTheSameValue()
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d]);

        sampler[1] = 10d;
        Assert.Equal(14d, sampler.TotalWeight);
        Assert.Equal(10d, sampler[1]);

        sampler[1] = 10d;
        Assert.Equal(14d, sampler.TotalWeight);

        sampler[0] = 0d;
        sampler[2] = 0d;
        Assert.Equal(10d, sampler.TotalWeight);
    }

    [Fact]
    public void Sample_ShouldAlwaysReturnTheOnlyOutcome()
    {
        var sampler = new DynamicWeightedSampler([0.25d]);
        var edges = new ScriptedRandom(0UL, ulong.MaxValue, 1UL << 63);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(0, sampler.Sample(ref edges));
        }
    }

    [Theory]
    [InlineData(new[] { 1d })]
    [InlineData(new[] { 1d, 1d })]
    [InlineData(new[] { 1d, 2d, 3d })]
    [InlineData(new[] { 0d, 5d, 0d, 0d, 1d })]
    [InlineData(new[] { 1e-300, 1d, 1e300 })]
    [InlineData(new[] { 3d, 0d, 0d, 0d, 0d, 0d, 0d, 0d, 0d, 7d })]
    public void Sample_ShouldMatchTheWeights_OverAnEvenlySpacedSweepOfGeneratorOutputs(double[] weights)
    {
        DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(new DynamicWeightedSampler(weights), weights);
    }

    [Fact]
    public void Sample_ShouldMatchTheWeights_AfterUpdates()
    {
        var sampler = new DynamicWeightedSampler(7);
        var weights = new double[7];
        var random = new Random(5);
        for (int step = 0; step < 200; step++)
        {
            int index = random.Next(7);
            weights[index] = random.Next(4) == 0 ? 0d : random.NextDouble() * 10d;
            sampler[index] = weights[index];
        }

        if (weights.All(w => w == 0d))
        {
            weights[3] = 1d;
            sampler[3] = 1d;
        }

        DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(sampler, weights);
    }

    [Fact]
    public void Sample_ShouldMatchTheWeights_OverAThousandOutcomes_ByChiSquare()
    {
        const int Outcomes = 1_000;
        const int Draws = 2_000_000;

        var random = new Random(17);
        var sampler = new DynamicWeightedSampler(Outcomes);
        var weights = new double[Outcomes];

        // Assign, then reassign every weight at least once, so the draws read a tree built by updates.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < Outcomes; i++)
            {
                weights[i] = random.NextDouble() * random.NextDouble() + 0.01d;
                sampler[i] = weights[i];
            }
        }

        double total = weights.Sum();
        var rng = new Pcg32(42UL);
        var counts = new long[Outcomes];
        for (int i = 0; i < Draws; i++)
        {
            counts[sampler.Sample(ref rng)]++;
        }

        double chiSquare = 0d;
        for (int i = 0; i < Outcomes; i++)
        {
            double expected = Draws * weights[i] / total;
            double delta = counts[i] - expected;
            chiSquare += delta * delta / expected;
        }

        // 999 degrees of freedom: mean 999 and standard deviation about 44.7. The seed is fixed, so the run
        // is deterministic.
        Assert.InRange(chiSquare, 0d, 999d + (6d * 44.7d));
    }

    [Fact]
    public void Sample_ShouldNeverReturnAZeroWeight_OrAPaddingLeaf()
    {
        // Five outcomes pad the tree to eight leaves; the zeros sit at both ends and in the middle.
        var sampler = new DynamicWeightedSampler([0d, 1d, 0d, 1e-300, 0d]);
        var edges = new ScriptedRandom(0UL, 1UL, ulong.MaxValue, ulong.MaxValue - 2047, 1UL << 63, (1UL << 63) - 1);
        for (int i = 0; i < 6; i++)
        {
            int drawn = sampler.Sample(ref edges);
            Assert.True(drawn is 1 or 3, $"drew {drawn}");
        }

        var rng = new Pcg32(9UL);
        for (int i = 0; i < 100_000; i++)
        {
            int drawn = sampler.Sample(ref rng);
            Assert.True(drawn is 1 or 3, $"drew {drawn}");
        }
    }

    [Fact]
    public void Descent_ShouldStayOffAZeroSubtree_WhenARoundingTieLeavesTheTargetAtANodesSum()
    {
        // The root sum 1.5 + 1.5 * 2^-52 ties and rounds up to 1.5 + 2^-51. Its largest target below that,
        // minus the left sum, ties back to exactly 1.5, the right subtree's whole sum, whose right child is
        // the padding leaf 3. (Found in review of #696.)
        var sampler = new DynamicWeightedSampler([3d / (1UL << 53), 0d, 1.5d]);

        Assert.Equal(2, sampler.Select(Math.BitDecrement(sampler.TotalWeight)));

        var top = new ScriptedRandom(ulong.MaxValue);
        Assert.Equal(2, sampler.Sample(ref top));

        var buffer = new int[2];
        sampler.Sample(ref top, buffer);
        Assert.Equal([2, 2], buffer);
    }

    [Fact]
    public void Sample_ShouldStayInsideTheTotal_WhenTheTotalIsTheSmallestNormalDouble()
    {
        // (1 - 2^-53) * 2^-1022 ties back up to 2^-1022, because the spacing below it is subnormal.
        // (Found in review of #696.)
        const double SmallestNormal = 2.2250738585072014e-308;
        var sampler = new DynamicWeightedSampler([SmallestNormal, 0d, 0d]);

        var top = new ScriptedRandom(ulong.MaxValue);
        Assert.Equal(0, sampler.Sample(ref top));

        var buffer = new int[3];
        sampler.Sample(ref top, buffer);
        Assert.Equal([0, 0, 0], buffer);

        DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(
            new DynamicWeightedSampler([SmallestNormal / 4d, SmallestNormal * 0.75d]), [1d, 3d]);
    }

    [Fact]
    public void Sample_ShouldStopDrawingAnOutcome_OnceItsWeightIsZero_AndResumeOnceItIsNot()
    {
        var sampler = new DynamicWeightedSampler([1d, 1d, 1d, 1d]);
        sampler[2] = 0d;

        var rng = new Pcg32(3UL);
        var seen = new bool[4];
        for (int i = 0; i < 10_000; i++)
        {
            seen[sampler.Sample(ref rng)] = true;
        }

        Assert.Equal([true, true, false, true], seen);

        sampler[0] = 0d;
        sampler[1] = 0d;
        sampler[3] = 0d;
        sampler[2] = 4d;
        for (int i = 0; i < 1_000; i++)
        {
            Assert.Equal(2, sampler.Sample(ref rng));
        }
    }

    [Fact]
    public void Sample_ShouldThrow_WhenEveryWeightIsZero_WithoutAdvancingTheGenerator()
    {
        var sampler = new DynamicWeightedSampler(3);
        var rng = new ScriptedRandom(0UL);

        Assert.Throws<InvalidOperationException>(() => sampler.Sample(ref rng));
        Assert.Equal(0, rng.Calls);

        var buffer = new int[2];
        Assert.Throws<InvalidOperationException>(() => sampler.Sample(ref rng, buffer));
        Assert.Equal(0, rng.Calls);

        // An empty destination draws nothing, so it is not an error even with nothing to draw.
        sampler.Sample(ref rng, Span<int>.Empty);
        Assert.Equal(0, rng.Calls);
    }

    [Fact]
    public void Select_ShouldReturnTheOutcomeWhoseSliceContainsThePosition()
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d]);

        Assert.Equal(0, sampler.Select(0d));
        Assert.Equal(0, sampler.Select(Math.BitDecrement(1d)));
        Assert.Equal(1, sampler.Select(1d));
        Assert.Equal(1, sampler.Select(Math.BitDecrement(3d)));
        Assert.Equal(2, sampler.Select(3d));
        Assert.Equal(2, sampler.Select(Math.BitDecrement(6d)));
    }

    [Fact]
    public void Select_SliceBoundaries_ShouldBeTheTreesRoundedPartialSums()
    {
        // 0.1 + 0.2 + 0.3 + 0.4 is just above 1 in exact arithmetic, so 1.0 lies in outcome 3's slice, but the
        // tree's left half sums to round(0.30000000000000004 + 0.7) = 1.0, and the slice ends there.
        var sampler = new DynamicWeightedSampler([0.1, 0.2, 0.3, 0.4, 0.5]);
        Assert.Equal(3, sampler.Select(Math.BitDecrement(1d)));
        Assert.Equal(4, sampler.Select(1d));

        // 1 + 2^-53 rounds to 1, so outcome 1 has no position: the left pair's sum ends where outcome 0's slice does.
        var narrow = new DynamicWeightedSampler([1d, Math.ScaleB(1d, -53), 1d]);
        Assert.Equal(1d, narrow[0] + narrow[1]);
        Assert.Equal(0, narrow.Select(Math.BitDecrement(1d)));
        Assert.Equal(2, narrow.Select(1d));
    }

    [Fact]
    public void Select_StratifiedPositions_ShouldReachTheTopOfASubnormalTotal()
    {
        // The documented stratified batch scales (j + u) / k by the total. With k = 32, a power of two, multiplying
        // j + u by total / k agrees exactly while total / k stays normal, but here total / 32 = 3.125 epsilon rounds
        // to 3 epsilon, and the last segment's positions fall short of the top outcome's slice, [96, 100) epsilon.
        var sampler = new DynamicWeightedSampler([96 * double.Epsilon, 4 * double.Epsilon]);
        double total = sampler.TotalWeight;
        Assert.Equal(100 * double.Epsilon, total);

        Assert.Equal(1, sampler.Select(total * (31d / 32)));   // 96.875 epsilon rounds to 97: the top slice
        Assert.Equal(0, sampler.Select(31d * (total / 32)));   // 31 times 3 epsilon is 93: still the first

        // While total / k is normal, the two forms give the same position bit for bit when k is a power of two.
        // (For other k, such as 3 or 10, each form rounds a different quotient, and they differ by an ulp or two.)
        var random = new Random(7);
        const double Normal = 1234.5678;
        for (int i = 0; i < 1_000; i++)
        {
            double offset = random.Next(32) + random.NextDouble();
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(offset * (Normal / 32)),
                BitConverter.DoubleToInt64Bits(Normal * (offset / 32)));
        }
    }

    [Fact]
    public void Select_ShouldSkipZeroWeights()
    {
        var sampler = new DynamicWeightedSampler([0d, 1d, 0d, 0d, 2d, 0d]);

        Assert.Equal(1, sampler.Select(0d));
        Assert.Equal(1, sampler.Select(0.5d));
        Assert.Equal(4, sampler.Select(1d));
        Assert.Equal(4, sampler.Select(Math.BitDecrement(3d)));
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(-double.Epsilon)]
    [InlineData(6d)]
    [InlineData(7d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Select_ShouldThrow_WhenThePositionIsOutsideTheTotal(double position)
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d]);
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => sampler.Select(position));
        Assert.Equal("position", ex.ParamName);
    }

    [Fact]
    public void Select_ShouldThrowForEveryPosition_WhenEveryWeightIsZero()
    {
        var sampler = new DynamicWeightedSampler(2);
        Assert.Throws<ArgumentOutOfRangeException>(() => sampler.Select(0d));
    }

    [Fact]
    public void TotalWeight_ShouldNotDrift_AfterManyUpdates()
    {
        const int Outcomes = 1_000;
        var random = new Random(11);
        var sampler = new DynamicWeightedSampler(Outcomes);
        var weights = new double[Outcomes];
        for (int step = 0; step < 200_000; step++)
        {
            int index = random.Next(Outcomes);

            // Magnitudes spread over twelve orders, the shape that makes a delta-maintained total drift.
            double w = random.Next(8) == 0 ? 0d : random.NextDouble() * Math.Pow(10d, random.Next(-6, 6));
            weights[index] = w;
            sampler[index] = w;
        }

        // A sampler built from the final weights in one pass is the drift-free reference: the updated one
        // must agree with it bit for bit, in its total and in every slice boundary.
        var rebuilt = new DynamicWeightedSampler(weights);
        Assert.Equal(rebuilt.TotalWeight, sampler.TotalWeight);
        for (int k = 0; k < 10_000; k++)
        {
            double position = rebuilt.TotalWeight * k / 10_000d;
            Assert.Equal(rebuilt.Select(position), sampler.Select(position));
            Assert.NotEqual(0d, weights[sampler.Select(position)]);
        }
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenTheWeightsSumPastTheLargestDouble()
    {
        var ex = Assert.Throws<ArgumentException>(() => new DynamicWeightedSampler([double.MaxValue, double.MaxValue]));
        Assert.Equal("weights", ex.ParamName);
    }

    [Fact]
    public void Indexer_Set_ShouldRollBack_WhenTheTotalWouldOverflow()
    {
        var sampler = new DynamicWeightedSampler([double.MaxValue, 0d, 1d]);
        double total = sampler.TotalWeight;

        var ex = Assert.Throws<ArgumentException>(() => sampler[1] = double.MaxValue);
        Assert.Equal("value", ex.ParamName);

        Assert.Equal(0d, sampler[1]);
        Assert.Equal(total, sampler.TotalWeight);
        Assert.Equal(0, sampler.Select(0d));
        Assert.Equal(1d, sampler[2]);
    }

    [Fact]
    public void Constructor_ShouldAcceptTheLargestFiniteWeight_AndSubnormalWeights()
    {
        DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(
            new DynamicWeightedSampler([double.MaxValue / 4d, double.MaxValue / 2d]),
            [1d, 2d]);
        DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(
            new DynamicWeightedSampler([double.Epsilon, double.Epsilon * 3d]),
            [1d, 3d]);
    }

    [Fact]
    public void SampleSpan_ShouldFollowTheWeights_WhenTheTotalIsSubnormal()
    {
        // Folding the 2^-53 unit into a subnormal total underflows to zero and pins every draw to outcome 0.
        var sampler = new DynamicWeightedSampler([double.Epsilon, double.Epsilon * 3d]);
        var rng = new Pcg32(4UL);
        var draws = new int[4_000];
        sampler.Sample(ref rng, draws);

        int ones = draws.Count(d => d == 1);
        Assert.InRange(ones, 2_800, 3_200);
    }

    [Fact]
    public void Constructor_ShouldNotRetainTheWeightSpan()
    {
        var weights = new[] { 1d, 3d };
        var sampler = new DynamicWeightedSampler(weights);
        weights[0] = 1000d;

        Assert.Equal(1d, sampler[0]);
        Assert.Equal(4d, sampler.TotalWeight);
    }

    [Fact]
    public void Clear_ShouldZeroEveryWeight_AndKeepTheCount()
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d]);
        sampler.Clear();

        Assert.Equal(3, sampler.Count);
        Assert.Equal(0d, sampler.TotalWeight);
        Assert.Equal(0d, sampler[1]);
        var rng = new Pcg32(1UL);
        Assert.Throws<InvalidOperationException>(() => sampler.Sample(ref rng));

        sampler[2] = 5d;
        Assert.Equal(5d, sampler.TotalWeight);
        Assert.Equal(2, sampler.Sample(ref rng));
    }

    [Fact]
    public void Sample_ShouldBeReproducible_ForTheSameSeed()
    {
        var sampler = new DynamicWeightedSampler([5d, 1d, 3d, 0d, 2d]);
        var a = new Pcg32(123UL);
        var b = new Pcg32(123UL);
        for (int i = 0; i < 1_000; i++)
        {
            Assert.Equal(sampler.Sample(ref a), sampler.Sample(ref b));
        }
    }

    [Fact]
    public void SampleSpan_ShouldMatchRepeatedSingleDraws_AndConsumeOneValuePerElement()
    {
        var sampler = new DynamicWeightedSampler([5d, 1d, 3d, 0d, 2d]);
        var single = new ScriptedRandom(0UL, 5UL << 60, 9UL << 60, ulong.MaxValue, 3UL << 61);
        var bulk = new ScriptedRandom(0UL, 5UL << 60, 9UL << 60, ulong.MaxValue, 3UL << 61);

        var expected = new int[13];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = sampler.Sample(ref single);
        }

        var actual = new int[13];
        sampler.Sample(ref bulk, actual);

        Assert.Equal(expected, actual);
        Assert.Equal(13, bulk.Calls);
    }

    [Fact]
    public void Sample_ShouldBeSafeFromConcurrentReaders_EachWithItsOwnGenerator()
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d, 4d, 0d, 6d]);
        var expected = new int[4][];
        for (int t = 0; t < 4; t++)
        {
            var rng = new WyRand((ulong)t);
            expected[t] = new int[10_000];
            sampler.Sample(ref rng, expected[t]);
        }

        var actual = new int[4][];
        Parallel.For(0, 4, t =>
        {
            var rng = new WyRand((ulong)t);
            actual[t] = new int[10_000];
            for (int i = 0; i < actual[t].Length; i++)
            {
                actual[t][i] = sampler.Sample(ref rng);
            }
        });

        for (int t = 0; t < 4; t++)
        {
            Assert.Equal(expected[t], actual[t]);
        }
    }

    [Fact]
    public void MaxCount_ShouldBeTheLargestPowerOfTwoWhoseTreeFitsAnArray()
    {
        Assert.Equal(1 << 29, DynamicWeightedSampler.MaxCount);
        Assert.True(2L * DynamicWeightedSampler.MaxCount <= Array.MaxLength);
        Assert.True(4L * DynamicWeightedSampler.MaxCount > (long)Array.MaxLength);
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenTheSpanIsLongerThanMaxCount()
    {
        // The span is never read past its length check, so it can claim more elements than the one it covers.
        double one = 1d;
        var ex = Assert.Throws<ArgumentException>(() =>
            new DynamicWeightedSampler(MemoryMarshal.CreateReadOnlySpan(ref one, DynamicWeightedSampler.MaxCount + 1)));
        Assert.Equal("weights", ex.ParamName);
    }
}

/// <summary>
/// The exactness oracle shared by the behavioural and the property tests. It drives a sampler with an evenly
/// spaced sweep of generator outputs, so each outcome's observed frequency is its exact probability up to the
/// sweep's spacing, with no sampling noise to budget for.
/// </summary>
internal static class DynamicWeightedSamplerOracle
{
    private const int SweepBits = 20;

    /// <summary>A generator that walks <c>2^SweepBits</c> evenly spaced points of the 64-bit range.</summary>
    private struct GridRandom : IRandomSource
    {
        private ulong _k;

        public ulong NextUInt64() => _k++ << (64 - SweepBits);
    }

    /// <summary>
    /// Asserts that <paramref name="sampler"/> draws in proportion to <paramref name="weights"/> (which may be
    /// a scaled copy of its own weights) and never draws a zero weight.
    /// </summary>
    public static void AssertSweepMatchesWeights(DynamicWeightedSampler sampler, double[] weights)
    {
        Assert.Equal(weights.Length, sampler.Count);

        const int Points = 1 << SweepBits;
        var rng = new GridRandom();
        var counts = new long[weights.Length];
        for (int i = 0; i < Points; i++)
        {
            counts[sampler.Sample(ref rng)]++;
        }

        double max = weights.Max();
        double total = weights.Sum(w => w / max);

        // Each outcome's slice of [0, 1) has two ends, each off by at most one sweep point, and the tree's own
        // rounding is far below that spacing.
        double tolerance = (2d / Points) + 1e-9d;
        for (int i = 0; i < weights.Length; i++)
        {
            double expected = weights[i] / max / total;
            double observed = (double)counts[i] / Points;
            Assert.InRange(observed, expected - tolerance, expected + tolerance);
            if (weights[i] == 0d)
                Assert.Equal(0L, counts[i]);
        }
    }
}
