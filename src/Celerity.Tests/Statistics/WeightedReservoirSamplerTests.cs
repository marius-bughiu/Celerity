using System.Collections;
using System.Numerics;
using Celerity.Primitives;
using Celerity.Statistics;

namespace Celerity.Tests.Statistics;

/// <summary>
/// Behavioural tests for <see cref="WeightedReservoirSampler{T, TRng}"/>: the fill phase, the
/// A-ExpJ jump phase, the weighted distribution the type exists to provide (checked against exact
/// successive-sampling probabilities), the merge, zero weights, and the degenerate end of the jump
/// arithmetic that a real generator will not reach on its own.
/// </summary>
public class WeightedReservoirSamplerTests
{
    /// <summary>
    /// A generator that cycles a fixed script of 64-bit words, to pin the jump and the keys at the
    /// extremes of the draw grid.
    /// </summary>
    private struct ScriptedRandom : IRandomSource
    {
        private readonly ulong[] _script;
        private int _position;

        public ScriptedRandom(ulong[] script)
        {
            _script = script;
            _position = 0;
        }

        public ulong NextUInt64()
        {
            ulong value = _script[_position % _script.Length];
            _position++;
            return value;
        }
    }

    [Fact]
    public void Constructor_ShouldStartEmpty()
    {
        var sampler = new WeightedReservoirSampler<int>(capacity: 4, seed: 1UL);

        Assert.Equal(4, sampler.Capacity);
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.TotalSeen);
        Assert.Equal(0d, sampler.TotalWeight);
        Assert.False(sampler.IsFull);
        Assert.True(sampler.Sample.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_ShouldThrow_WhenTheCapacityIsNotPositive(int capacity)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new WeightedReservoirSampler<int>(capacity, seed: 1UL));
        Assert.Equal("capacity", ex.ParamName);
    }

    [Fact]
    public void Add_ShouldRetainEveryPositiveWeightItem_UntilTheReservoirIsFull()
    {
        var sampler = new WeightedReservoirSampler<int>(capacity: 5, seed: 7UL);

        for (int i = 0; i < 5; i++)
        {
            Assert.True(sampler.Add(i, i + 1d));
        }

        Assert.True(sampler.IsFull);
        Assert.Equal([0, 1, 2, 3, 4], sampler.Sample.ToArray().OrderBy(x => x));
        Assert.Equal(15d, sampler.TotalWeight);
        Assert.Equal(5, sampler.TotalSeen);
    }

    [Fact]
    public void Add_ShouldKeepTheSampleSizeFixed_AndReportRetainedAndDiscardedItems()
    {
        var sampler = new WeightedReservoirSampler<int>(capacity: 10, seed: 3UL);
        int retained = 0;
        int discarded = 0;

        for (int i = 0; i < 10_000; i++)
        {
            int before = sampler.Sample.ToArray().Count(x => x == i);
            Assert.Equal(0, before);

            if (sampler.Add(i, 1d + (i % 7)))
            {
                retained++;
                Assert.Contains(i, sampler.Sample.ToArray());
            }
            else
            {
                discarded++;
                Assert.DoesNotContain(i, sampler.Sample.ToArray());
            }

            Assert.Equal(Math.Min(i + 1, 10), sampler.Count);
        }

        Assert.True(retained > 10, "Some items after the fill must have been retained.");
        Assert.True(discarded > 9_000, "Most items of a long stream must be discarded.");
        Assert.Equal(10, sampler.Sample.ToArray().Distinct().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Add_ShouldCountAZeroWeight_AndNeverRetainIt(bool negativeZero)
    {
        double zero = negativeZero ? -0d : 0d;
        var sampler = new WeightedReservoirSampler<int>(capacity: 3, seed: 5UL);

        Assert.False(sampler.Add(-1, zero));
        Assert.Equal(1, sampler.TotalSeen);
        Assert.Equal(0, sampler.Count);
        Assert.Equal(0d, sampler.TotalWeight);

        for (int i = 0; i < 1_000; i++)
        {
            sampler.Add(i, 1d);
            Assert.False(sampler.Add(-1, zero));
        }

        Assert.DoesNotContain(-1, sampler.Sample.ToArray());
        Assert.Equal(2_001, sampler.TotalSeen);
        Assert.Equal(1_000d, sampler.TotalWeight);
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(-double.Epsilon)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Add_ShouldThrow_AndLeaveTheSamplerUnchanged_WhenTheWeightIsInvalid(double weight)
    {
        var sampler = new WeightedReservoirSampler<int>(capacity: 2, seed: 5UL);
        sampler.Add(1, 1d);

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => sampler.Add(2, weight));

        Assert.Equal("weight", ex.ParamName);
        Assert.Equal(1, sampler.TotalSeen);
        Assert.Equal(1d, sampler.TotalWeight);
        Assert.Equal([1], sampler.Sample.ToArray());
    }

    [Fact]
    public void Add_ShouldAcceptTheExtremesOfTheDoubleRange()
    {
        var sampler = new WeightedReservoirSampler<int>(capacity: 4, seed: 11UL);
        double[] weights = [double.Epsilon, 1e-310, 1e-300, 1d, 1e300, double.MaxValue];

        for (int round = 0; round < 50; round++)
        {
            for (int i = 0; i < weights.Length; i++)
            {
                sampler.Add(i, weights[i]);
            }
        }

        Assert.Equal(4, sampler.Count);
        Assert.Equal(300, sampler.TotalSeen);
        Assert.Equal(double.PositiveInfinity, sampler.TotalWeight);

        // The copies of the two heaviest items outweigh the rest by hundreds of orders of magnitude.
        Assert.All(sampler.Sample.ToArray(), item => Assert.True(item >= 4));
    }

    [Fact]
    public void Add_ShouldMatchExactSuccessiveSamplingProbabilities()
    {
        // k = 3 of 8 items: three fill the reservoir and five go through the jump phase.
        double[] weights = [1d, 2d, 3d, 4d, 5d, 6d, 7d, 0.5d];
        double[] exact = ExactInclusionProbabilities(weights, k: 3);
        const int Trials = 40_000;
        var counts = new int[weights.Length];

        for (int t = 0; t < Trials; t++)
        {
            var sampler = new WeightedReservoirSampler<int>(3, (ulong)t * 0x9E3779B97F4A7C15UL);
            for (int i = 0; i < weights.Length; i++)
            {
                sampler.Add(i, weights[i]);
            }

            foreach (int item in sampler.Sample)
            {
                counts[item]++;
            }
        }

        AssertFrequenciesMatch(exact, counts, Trials);
    }

    [Fact]
    public void Add_ShouldPickInProportionToWeight_AtCapacityOne_OverALongStream()
    {
        // At k = 1 the retained item is the first successive draw: P(i) = w_i / W exactly. A stream
        // of 64 items spends almost all of its time in the jump phase.
        double[] weights = Enumerable.Range(0, 64).Select(i => 1d + (i % 9) * (i % 4)).ToArray();
        double total = weights.Sum();
        double[] exact = weights.Select(w => w / total).ToArray();
        const int Trials = 60_000;
        var counts = new int[weights.Length];
        var items = Enumerable.Range(0, weights.Length).ToArray();

        for (int t = 0; t < Trials; t++)
        {
            var sampler = new WeightedReservoirSampler<int, Xoshiro256StarStar>(1, new Xoshiro256StarStar((ulong)t + 1UL));
            sampler.Add(items, weights);
            counts[sampler[0]]++;
        }

        AssertFrequenciesMatch(exact, counts, Trials);
    }

    [Fact]
    public void Merge_ShouldMatchExactSuccessiveSamplingProbabilities_OverTheUnion()
    {
        double[] weights = [1d, 2d, 3d, 4d, 5d, 6d, 7d, 0.5d];
        double[] exact = ExactInclusionProbabilities(weights, k: 3);
        const int Trials = 40_000;
        var counts = new int[weights.Length];

        for (int t = 0; t < Trials; t++)
        {
            var left = new WeightedReservoirSampler<int>(3, (2UL * (ulong)t) + 1UL);
            var right = new WeightedReservoirSampler<int>(3, (2UL * (ulong)t) + 2UL);

            // An uneven split: one shard fills and jumps, the other never fills.
            for (int i = 0; i < weights.Length; i++)
            {
                (i is 2 or 5 ? right : left).Add(i, weights[i]);
            }

            left.Merge(right);
            foreach (int item in left.Sample)
            {
                counts[item]++;
            }
        }

        AssertFrequenciesMatch(exact, counts, Trials);
    }

    [Fact]
    public void Merge_ShouldKeepSamplingCorrectly_AfterTheMerge()
    {
        // A merged sampler goes on to take more of the stream; the redrawn jump must keep the
        // whole thing exact.
        double[] weights = [3d, 1d, 4d, 1d, 5d, 9d, 2d, 6d];
        double[] exact = ExactInclusionProbabilities(weights, k: 2);
        const int Trials = 40_000;
        var counts = new int[weights.Length];

        for (int t = 0; t < Trials; t++)
        {
            var left = new WeightedReservoirSampler<int>(2, (3UL * (ulong)t) + 1UL);
            var right = new WeightedReservoirSampler<int>(2, (3UL * (ulong)t) + 2UL);
            for (int i = 0; i < 3; i++)
            {
                left.Add(i, weights[i]);
            }

            for (int i = 3; i < 6; i++)
            {
                right.Add(i, weights[i]);
            }

            left.Merge(right);
            for (int i = 6; i < weights.Length; i++)
            {
                left.Add(i, weights[i]);
            }

            foreach (int item in left.Sample)
            {
                counts[item]++;
            }
        }

        AssertFrequenciesMatch(exact, counts, Trials);
    }

    [Fact]
    public void Merge_ShouldSumTheCounters_AndLeaveTheOtherSamplerUnchanged()
    {
        var left = new WeightedReservoirSampler<string>(4, 1UL);
        var right = new WeightedReservoirSampler<string>(4, 2UL);
        left.Add("a", 1d);
        left.Add("zero", 0d);
        right.Add("b", 2d);
        right.Add("c", 3d);

        left.Merge(right);

        Assert.Equal(["a", "b", "c"], left.Sample.ToArray().Order());
        Assert.Equal(4, left.TotalSeen);
        Assert.Equal(6d, left.TotalWeight);
        Assert.False(left.IsFull);
        Assert.Equal(["b", "c"], right.Sample.ToArray().Order());
        Assert.Equal(2, right.TotalSeen);
    }

    [Fact]
    public void Merge_ShouldTakeTheOtherSamplersItems_WhenThisOneIsEmpty_AndBeANoOpWhenTheOtherIsEmpty()
    {
        var empty = new WeightedReservoirSampler<int>(3, 1UL);
        var full = new WeightedReservoirSampler<int>(3, 2UL);
        for (int i = 0; i < 100; i++)
        {
            full.Add(i, 1d + i);
        }

        int[] before = full.Sample.ToArray();
        full.Merge(new WeightedReservoirSampler<int>(3, 3UL));
        Assert.Equal(before, full.Sample.ToArray());
        Assert.Equal(100, full.TotalSeen);

        empty.Merge(full);
        Assert.Equal(before.Order(), empty.Sample.ToArray().Order());
        Assert.True(empty.IsFull);
        Assert.Equal(100, empty.TotalSeen);
    }

    [Fact]
    public void Merge_ShouldThrow_ForNull_ForItself_AndForADifferentCapacity()
    {
        var sampler = new WeightedReservoirSampler<int>(3, 1UL);
        sampler.Add(1, 1d);

        Assert.Equal("other", Assert.Throws<ArgumentNullException>(() => sampler.Merge(null!)).ParamName);
        Assert.Equal("other", Assert.Throws<ArgumentException>(() => sampler.Merge(sampler)).ParamName);
        Assert.Equal(
            "other",
            Assert.Throws<ArgumentException>(() => sampler.Merge(new WeightedReservoirSampler<int>(4, 2UL))).ParamName);
        Assert.Equal(1, sampler.TotalSeen);
    }

    [Fact]
    public void Add_ShouldProduceTheSameSample_ForTheSameSeedAndStream()
    {
        var first = new WeightedReservoirSampler<int>(8, 99UL);
        var second = new WeightedReservoirSampler<int>(8, 99UL);

        for (int i = 0; i < 5_000; i++)
        {
            first.Add(i, (i % 13) + 0.25d);
            second.Add(i, (i % 13) + 0.25d);
        }

        Assert.Equal(first.Sample.ToArray(), second.Sample.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(100)]
    public void Add_ShouldKeepTheDrawOrder_ThatSeededSamplesDependOn(int capacity)
    {
        // A-ExpJ written out on a second generator with the same seed: one key per item while the reservoir
        // fills, then the jump; key, then jump, for each item that enters. Any other order is just as random
        // but gives every existing seed a different sample.
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var sampler = new WeightedReservoirSampler<int>(capacity, seed);
            var rng = new Pcg32(seed);

            double NextUnitInterval() => ((rng.NextUInt64() >> 12) + 0.5d) / (1UL << 52);

            var retained = new PriorityQueue<int, double>();
            double threshold = 0d; // the largest retained key, which leaves the queue first
            double remaining = 0d;

            for (int i = 0; i < 5_000; i++)
            {
                double weight = (i % 13) + 0.25d;
                bool enters = i < capacity || (remaining -= weight) <= 0d;
                Assert.Equal(enters, sampler.Add(i, weight));
                if (!enters)
                {
                    continue;
                }

                if (i < capacity)
                {
                    double key = -Math.Log(NextUnitInterval()) / weight;
                    retained.Enqueue(i, -key);
                }
                else
                {
                    double below = 1d - Math.Exp(-weight * threshold);
                    double key = -Math.Log(1d - (below * NextUnitInterval())) / weight;
                    retained.DequeueEnqueue(i, -key);
                }

                if (i >= capacity - 1)
                {
                    retained.TryPeek(out _, out double largest);
                    threshold = -largest;
                    remaining = -Math.Log(NextUnitInterval()) / threshold;
                }
            }

            Assert.Equal(
                retained.UnorderedItems.Select(entry => entry.Element).Order(),
                sampler.Sample.ToArray().Order());
        }
    }

    [Fact]
    public void AddSpan_ShouldMatchPerItemAdds_ForTheSameSeed()
    {
        var items = Enumerable.Range(0, 3_000).ToArray();
        var weights = items.Select(i => i % 5 == 0 ? 0d : (i % 11) + 0.5d).ToArray();
        var perItem = new WeightedReservoirSampler<int>(16, 4UL);
        var batched = new WeightedReservoirSampler<int>(16, 4UL);

        for (int i = 0; i < items.Length; i++)
        {
            perItem.Add(items[i], weights[i]);
        }

        // Three batches: one inside the fill phase, one across its end, one wholly past it.
        batched.Add(items.AsSpan(0, 10), weights.AsSpan(0, 10));
        batched.Add(items.AsSpan(10, 30), weights.AsSpan(10, 30));
        batched.Add(items.AsSpan(40), weights.AsSpan(40));

        Assert.Equal(perItem.Sample.ToArray(), batched.Sample.ToArray());
        Assert.Equal(perItem.TotalSeen, batched.TotalSeen);
        Assert.Equal(perItem.TotalWeight, batched.TotalWeight);
    }

    [Fact]
    public void AddSpan_ShouldThrow_WhenTheLengthsDiffer()
    {
        var sampler = new WeightedReservoirSampler<int>(2, 1UL);

        var ex = Assert.Throws<ArgumentException>(() => sampler.Add([1, 2], [1d]));

        Assert.Equal("weights", ex.ParamName);
        Assert.Equal(0, sampler.TotalSeen);
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AddSpan_ShouldThrow_BeforeOfferingAnything_WhenAnyWeightIsInvalid(double bad)
    {
        var sampler = new WeightedReservoirSampler<int>(2, 1UL);

        var ex = Assert.Throws<ArgumentException>(() => sampler.Add([1, 2, 3], [1d, 2d, bad]));

        Assert.Equal("weights", ex.ParamName);
        Assert.Equal(0, sampler.TotalSeen);
        Assert.Equal(0, sampler.Count);
    }

    [Fact]
    public void AddSpan_ShouldBeANoOp_ForEmptySpans()
    {
        var sampler = new WeightedReservoirSampler<int>(2, 1UL);
        sampler.Add(1, 1d);
        IEnumerator<int> enumerator = sampler.GetEnumerator();

        sampler.Add(ReadOnlySpan<int>.Empty, ReadOnlySpan<double>.Empty);

        Assert.Equal(1, sampler.TotalSeen);
        Assert.True(enumerator.MoveNext());
    }

    [Fact]
    public void Add_ShouldNeverRetainAZeroWeight_InThePerItemMode()
    {
        // Word 0 is the smallest draw (2^-53) and gives a double.Epsilon-weight item a key near
        // 748, outside the range a jump is drawn in, so the countdown is NaN: every later item is
        // judged by a key of its own. A zero weight must still be turned away before it draws one.
        var rng = new ScriptedRandom([0UL, ulong.MaxValue]);
        var sampler = new WeightedReservoirSampler<int, ScriptedRandom>(1, rng);
        sampler.Add(1, double.Epsilon);

        sampler.Add([2, 3], [0d, 0d]);
        Assert.False(sampler.Add(4, 0d));
        Assert.Equal([1], sampler.Sample.ToArray());

        // Item 6 draws word MaxValue (1 − 2^-53): a key near 708, which beats 748.
        sampler.Add([5, 6], [0d, double.Epsilon]);
        Assert.Equal([6], sampler.Sample.ToArray());
        Assert.Equal(6, sampler.TotalSeen);
    }

    [Fact]
    public void Add_ShouldJudgeEachItemByItsOwnKey_WhenTheThresholdIsOutsideTheJumpRange()
    {
        var winning = new WeightedReservoirSampler<int, ScriptedRandom>(1, new ScriptedRandom([0UL, ulong.MaxValue]));
        winning.Add(1, double.Epsilon);
        Assert.True(winning.Add(2, double.Epsilon));
        Assert.Equal([2], winning.Sample.ToArray());

        // Every draw is word 0, so every key ties the threshold, and a tie does not displace it.
        var tied = new WeightedReservoirSampler<int, ScriptedRandom>(1, new ScriptedRandom([0UL]));
        tied.Add(1, double.Epsilon);
        Assert.False(tied.Add(2, double.Epsilon));
        tied.Add([3, 4], [double.Epsilon, double.Epsilon]);
        Assert.Equal([1], tied.Sample.ToArray());
    }

    [Fact]
    public void Add_ShouldReturnToJumps_WhenAReplacementBringsTheThresholdBackIntoRange()
    {
        // A 1e-300 weight puts the threshold key near +690, outside the jump range. A weight-1
        // item then wins on its own key (near 0), and from there the countdown resumes: a long
        // stream of weight-1 items must keep replacing at the rate a capacity-1 sample implies.
        var sampler = new WeightedReservoirSampler<int>(1, 21UL);
        sampler.Add(-1, 1e-300);

        int replacements = 0;
        for (int i = 0; i < 100_000; i++)
        {
            if (sampler.Add(i, 1d))
            {
                replacements++;
            }
        }

        // At capacity 1 the i-th weight-1 item replaces with probability about 1 / i, so the
        // expected count is about ln(100,000) + 0.58 ≈ 12.1.
        Assert.InRange(replacements, 3, 30);
        Assert.NotEqual(-1, sampler[0]);
    }

    [Theory]
    [InlineData(1e-318)]
    [InlineData(1e-305)]
    [InlineData(1e300)]
    [InlineData(2.5e307)]
    public void Add_ShouldDependOnlyOnTheWeightRatios_AtEveryScale(double scale)
    {
        // The same ratios as the exact-probability test, scaled to the subnormal range, to either
        // side of the jump range, and to just under double.MaxValue. Before the per-item mode, the
        // top scale overflowed the jump to +∞ and closed the reservoir after the fill.
        double[] ratios = [1d, 2d, 3d, 4d, 5d, 6d, 7d, 0.5d];
        double[] exact = ExactInclusionProbabilities(ratios, k: 3);
        double[] weights = ratios.Select(r => r * scale).ToArray();
        int[] items = Enumerable.Range(0, ratios.Length).ToArray();
        const int Trials = 40_000;
        var counts = new int[ratios.Length];

        for (int t = 0; t < Trials; t++)
        {
            var sampler = new WeightedReservoirSampler<int>(3, ((ulong)t * 0x9E3779B97F4A7C15UL) + 7UL);
            if (t % 2 == 0)
            {
                sampler.Add(items, weights);
            }
            else
            {
                for (int i = 0; i < items.Length; i++)
                {
                    sampler.Add(items[i], weights[i]);
                }
            }

            foreach (int item in sampler.Sample)
            {
                counts[item]++;
            }
        }

        AssertFrequenciesMatch(exact, counts, Trials);
    }

    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(1d)]
    [InlineData(double.MaxValue)]
    public void Add_ShouldBeUniform_ForEqualWeights_AtEitherEndOfTheDoubleRange(double weight)
    {
        const int Items = 8;
        const int Trials = 40_000;
        var counts = new int[Items];

        for (int t = 0; t < Trials; t++)
        {
            var sampler = new WeightedReservoirSampler<int>(1, (ulong)t + 1UL);
            for (int i = 0; i < Items; i++)
            {
                sampler.Add(i, weight);
            }

            counts[sampler[0]]++;
        }

        AssertFrequenciesMatch(Enumerable.Repeat(1d / Items, Items).ToArray(), counts, Trials);
    }

    [Fact]
    public void Merge_Add_AndAddSpan_ShouldThrowOverflow_AndChangeNothing_WhenTotalSeenWouldPassLongMaxValue()
    {
        // TotalSeen doubles on every round trip of a merge, so 2^63 is reachable without a long
        // stream. Sum the powers 2^0 … 2^62 into one sampler to land exactly on long.MaxValue.
        var full = new WeightedReservoirSampler<int>(2, 1UL);
        var power = new WeightedReservoirSampler<int>(2, 2UL);
        var scratch = new WeightedReservoirSampler<int>(2, 3UL);
        power.Add(7, 1d);

        for (int k = 0; k < 63; k++)
        {
            full.Merge(power);
            if (k < 62)
            {
                scratch.Clear();
                scratch.Merge(power);
                power.Merge(scratch);
            }
        }

        Assert.Equal(long.MaxValue, full.TotalSeen);
        int[] before = full.Sample.ToArray();
        Assert.Contains(7, before);

        Assert.Throws<OverflowException>(() => full.Add(9, 1d));
        Assert.Throws<OverflowException>(() => full.Add(9, 0d));
        Assert.Throws<OverflowException>(() => full.Add([9], [1d]));
        Assert.Throws<OverflowException>(() => full.Merge(power));

        Assert.Equal(long.MaxValue, full.TotalSeen);
        Assert.Equal(before, full.Sample.ToArray());
    }

    [Fact]
    public void AddSpan_ShouldSnapshotWeights_ThatAliasTheSamplersOwnStorage()
    {
        // For T = double the retained sample can be passed back as the weights. A replacement made
        // while consuming them would rewrite a weight after validation: here, the -1 item could
        // be read back as a weight of -1, slipping past the check and leaving TotalWeight at 2.
        for (ulong seed = 1; seed <= 64; seed++)
        {
            var sampler = new WeightedReservoirSampler<double>(2, seed);
            sampler.Add(1d, 1d);
            sampler.Add(1d, 1d);

            sampler.Add([-1d, -2d], sampler.Sample);

            Assert.Equal(4d, sampler.TotalWeight);
            Assert.Equal(4, sampler.TotalSeen);
        }
    }

    [Fact]
    public void AddSpan_ShouldSnapshotItems_ThatAliasTheSamplersOwnStorage()
    {
        for (ulong seed = 1; seed <= 64; seed++)
        {
            var sampler = new WeightedReservoirSampler<int>(4, seed);
            sampler.Add([10, 20, 30, 40], [1d, 1d, 1d, 1d]);
            int[] before = sampler.Sample.ToArray();

            // Offering the sample to itself must offer the four values it held at the call, each
            // exactly once, whatever the replacements do to the storage meanwhile.
            sampler.Add(sampler.Sample, [5d, 5d, 5d, 5d]);

            Assert.Equal(8, sampler.TotalSeen);
            Assert.All(sampler.Sample.ToArray(), item => Assert.Contains(item, before));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Add_ShouldNotStoreAnUnbeatableKey_WhenTheCountdownIsRunDownToASubnormal(bool batched)
    {
        // Replays the sampler's own arithmetic to run the countdown down to double.Epsilon: each
        // weight is the largest double below what remains, so what remains shrinks by a factor of
        // about 2^53 per item without ever reaching zero. The item that finally completes the
        // jump has a probability mass below the threshold near 5e-324. Forming that mass times a
        // draw directly rounded to zero and stored a key of −∞, which no later item could beat.
        ulong[] script = Enumerable.Range(1, 997).Select(i => (ulong)i * 0x9E3779B97F4A7C15UL).ToArray();
        var sampler = new WeightedReservoirSampler<int, ScriptedRandom>(1, new ScriptedRandom(script));

        static double Unit(ulong word) => ((word >> 12) + 0.5d) * (1.0d / (1UL << 52));
        double key = Math.Log(-Math.Log(Unit(script[0])) / 1d);
        double remaining = -Math.Log(Unit(script[1])) * Math.Exp(-key);

        Assert.True(sampler.Add(-1, 1d));

        var chain = new List<double>();
        while (remaining > double.Epsilon)
        {
            double weight = Math.BitDecrement(remaining);
            chain.Add(weight);
            remaining -= weight;
        }

        Assert.Equal(double.Epsilon, remaining);
        if (batched)
        {
            sampler.Add(Enumerable.Repeat(-2, chain.Count).ToArray(), chain.ToArray());
            sampler.Add([-3], [double.Epsilon]);
        }
        else
        {
            foreach (double weight in chain)
            {
                Assert.False(sampler.Add(-2, weight));
            }

            Assert.True(sampler.Add(-3, double.Epsilon));
        }

        Assert.Equal([-3], sampler.Sample.ToArray());

        // A finite key is soon beaten by ordinary items; a key of −∞ never would be.
        for (int i = 0; i < 10_000 && sampler[0] == -3; i++)
        {
            sampler.Add(i, 1d);
        }

        Assert.NotEqual(-3, sampler[0]);
    }

    // Ordinary weights that a full sampler mostly jumps over, with a few that outweigh them all and some
    // zeros. If tinyFirst, the first 60 are so small that every item draws a key of its own, so the
    // stream takes the sampler through both of its modes, but no jump is drawn when the sampler fills.
    private static double[] MixedWeights(bool tinyFirst)
    {
        var rand = new Random(11);
        return Enumerable.Range(0, 240)
            .Select(i => i % 13 == 5 ? 0d
                : tinyFirst && i < 60 ? 1e-305 * (1d + rand.NextDouble())
                : i % 40 == 0 ? 200d
                : 0.5d + rand.NextDouble())
            .ToArray();
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(5, false, false)]
    [InlineData(5, false, true)]
    [InlineData(5, true, false)]
    [InlineData(5, true, true)]
    public void Add_ShouldLeaveNoTrace_WhenTheRandomSourceThrows(int capacity, bool asSpan, bool tinyFirst)
    {
        // A healthy run: what each offer returned, the weight total after it, and where the
        // generator stood before it.
        double[] weights = MixedWeights(tinyFirst);
        int[] items = Enumerable.Range(0, weights.Length).ToArray();
        var healthy = new FlakyRandom.State(seed: 5);
        var expected = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(healthy));
        var starts = new (Pcg32 Generator, int Draws)[items.Length];
        var retained = new bool[items.Length];
        var totals = new double[items.Length + 1];
        foreach (int item in items)
        {
            starts[item] = healthy.Position;
            retained[item] = expected.Add(item, weights[item]);
            totals[item + 1] = expected.TotalWeight;
        }

        // Then fail each of its draws in turn. Offering the item again from the same point in the
        // generator must give the healthy run, which it cannot if the throw left anything behind.
        for (int failAt = 0; failAt < healthy.Draws; failAt++)
        {
            int failing = Array.FindLastIndex(starts, start => start.Draws <= failAt);

            // The failing call starts at the first item, one item early, or at the very item it fails on.
            foreach (int first in new[] { 0, Math.Max(0, failing - 1), failing })
            {
                var state = new FlakyRandom.State(seed: 5) { FailAt = failAt };
                var sampler = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));

                void Offer(int from, int to, bool asSpan)
                {
                    if (asSpan)
                    {
                        sampler.Add(items.AsSpan(from, to - from), weights.AsSpan(from, to - from));
                        return;
                    }

                    for (int item = from; item < to; item++)
                    {
                        Assert.Equal(retained[item], sampler.Add(item, weights[item]));
                    }
                }

                Offer(0, first, asSpan: false);
                int[] before = sampler.Sample.ToArray();
                using IEnumerator<int> live = sampler.GetEnumerator();
                Assert.Throws<FlakyRandom.NoEntropyException>(() => Offer(first, items.Length, asSpan));

                // The items before the one it threw on have been offered. Without any, nothing has changed.
                Assert.Equal(failing, sampler.TotalSeen);
                Assert.Equal(totals[failing], sampler.TotalWeight);
                if (first < failing)
                {
                    Assert.Throws<InvalidOperationException>(() => live.MoveNext());
                }
                else
                {
                    Assert.Equal(before, sampler.Sample.ToArray());
                    Assert.Equal(before.Length > 0, live.MoveNext());
                }

                state.Position = starts[failing];
                Offer(failing, items.Length, asSpan);

                Assert.Equal(items.Length, sampler.TotalSeen);
                Assert.Equal(expected.TotalWeight, sampler.TotalWeight);
                Assert.Equal(expected.Sample.ToArray(), sampler.Sample.ToArray());
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public void Add_ShouldGoOnAsIfTheItemHadNotBeenOffered_WhenTheRandomSourceThrows(int capacity, bool tinyFirst)
    {
        double[] weights = MixedWeights(tinyFirst);
        int[] items = Enumerable.Range(0, weights.Length).ToArray();
        var healthy = new FlakyRandom.State(seed: 5);
        new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(healthy)).Add(items, weights);

        for (int failAt = 0; failAt < healthy.Draws; failAt++)
        {
            var state = new FlakyRandom.State(seed: 5) { FailAt = failAt };
            var sampler = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));
            var twin = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(new FlakyRandom.State(seed: 5)));

            foreach (int item in items)
            {
                (Pcg32 Generator, int Draws) start = state.Position;
                bool retained;
                try
                {
                    retained = sampler.Add(item, weights[item]);
                }
                catch (FlakyRandom.NoEntropyException)
                {
                    // The twin never sees this item, and its generator has not moved.
                    state.Position = start;
                    continue;
                }

                Assert.Equal(twin.Add(item, weights[item]), retained);
            }

            Assert.Equal(items.Length - 1, sampler.TotalSeen);
            Assert.Equal(twin.TotalWeight, sampler.TotalWeight);
            Assert.Equal(twin.Sample.ToArray(), sampler.Sample.ToArray());
        }
    }

    [Fact]
    public void AddSpan_ShouldInvalidateEnumerators_WhenEveryItemIsPassedOver()
    {
        var sampler = new WeightedReservoirSampler<int>(2, seed: 3);
        sampler.Add([1, 2], [1d, 1d]);
        using IEnumerator<int> live = sampler.GetEnumerator();
        Assert.True(live.MoveNext());

        sampler.Add([3, 4, 5], [1e-9, 1e-9, 1e-9]);

        Assert.Equal([1, 2], sampler.Sample.ToArray().Order());
        Assert.Equal(5, sampler.TotalSeen);
        Assert.Throws<InvalidOperationException>(() => live.MoveNext());
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 2, 1)]
    [InlineData(4, 0, 1)]
    [InlineData(0, 4, 1)]
    [InlineData(9, 9, 1)]
    public void Merge_ShouldDrawOnce_IfTheTwoSamplesFillTheReservoir(int offered, int offeredToOther, int draws)
    {
        // Any other number would give the samples after a seeded merge different items.
        var state = new FlakyRandom.State(seed: 1);
        var sampler = new WeightedReservoirSampler<int, FlakyRandom>(4, new FlakyRandom(state));
        var other = new WeightedReservoirSampler<int, FlakyRandom>(4, new FlakyRandom(new FlakyRandom.State(seed: 2)));
        for (int i = 0; i < offered; i++)
        {
            sampler.Add(i, 1d);
        }

        for (int i = 0; i < offeredToOther; i++)
        {
            other.Add(100 + i, 1d);
        }

        int before = state.Draws;
        sampler.Merge(other);
        Assert.Equal(draws, state.Draws - before);
    }

    [Theory]
    [InlineData(1e-305)]
    [InlineData(1e300)]
    public void Merge_ShouldLeaveThePerItemModeOn_WhenTheThresholdIsOutsideTheJumpRange(double weight)
    {
        var state = new FlakyRandom.State(seed: 1);
        var sampler = new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(state));
        var other = new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(new FlakyRandom.State(seed: 2)));
        sampler.Add([1, 2], [weight, weight]);
        other.Add([3, 4], [weight, weight]);
        sampler.Merge(other);

        // Every item then draws a key of its own, and none a jump.
        int before = state.Draws;
        for (int i = 0; i < 50; i++)
        {
            sampler.Add(i, weight);
        }

        Assert.Equal(50, state.Draws - before);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    public void Merge_ShouldLeaveTheSamplerUnchanged_WhenTheRandomSourceThrows(int offered)
    {
        // Four places: two items on each side fill them exactly, nine overfill them.
        (WeightedReservoirSampler<int, FlakyRandom> Sampler, FlakyRandom.State State) Shard(ulong seed)
        {
            var state = new FlakyRandom.State(seed);
            var sampler = new WeightedReservoirSampler<int, FlakyRandom>(4, new FlakyRandom(state));
            for (int i = 0; i < offered; i++)
            {
                sampler.Add(((int)seed * 100) + i, 1d + i);
            }

            return (sampler, state);
        }

        var other = Shard(seed: 2).Sampler;
        var expected = Shard(seed: 1).Sampler;
        expected.Merge(other);

        var (merged, state) = Shard(seed: 1);
        int[] before = merged.Sample.ToArray();
        using IEnumerator<int> live = merged.GetEnumerator();
        state.FailAt = state.Draws;
        Assert.Throws<FlakyRandom.NoEntropyException>(() => merged.Merge(other));

        Assert.Equal(before, merged.Sample.ToArray());
        Assert.Equal(offered, merged.TotalSeen);
        Assert.True(live.MoveNext());

        // The draw that failed did not move the generator, so a retry gives the healthy merge, and
        // the two go on alike.
        merged.Merge(other);
        for (int i = 0; i < 200; i++)
        {
            Assert.Equal(expected.Add(i, 1d), merged.Add(i, 1d));
        }

        Assert.Equal(expected.Sample.ToArray(), merged.Sample.ToArray());
        Assert.Equal(expected.TotalWeight, merged.TotalWeight);
        Assert.Equal(expected.TotalSeen, merged.TotalSeen);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Add_ShouldThrow_WhenTheRandomSourceChangesTheSampler(bool clear, bool tinyFirst)
    {
        double[] weights = MixedWeights(tinyFirst);
        int[] items = Enumerable.Range(0, weights.Length).ToArray();
        var healthy = new FlakyRandom.State(seed: 5);
        new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(healthy)).Add(items, weights);

        for (int draw = 0; draw < healthy.Draws; draw++)
        {
            var state = new FlakyRandom.State(seed: 5);
            var sampler = new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(state));
            long seen = 0;
            double total = 0d;
            int count = 0;
            state.OnDraw = () =>
            {
                if (state.Draws == draw)
                {
                    state.OnDraw = null;
                    if (clear)
                    {
                        sampler.Clear();
                    }
                    else
                    {
                        // Counted without a draw. One that needs a draw is refused, see the next test.
                        sampler.Add(-1, 0d);
                    }

                    (seen, total, count) = (sampler.TotalSeen, sampler.TotalWeight, sampler.Count);
                }
            };

            Assert.Throws<InvalidOperationException>(() => sampler.Add(items, weights));

            // What the random source did stands, nothing else happened, and sampling goes on.
            Assert.Equal(seen, sampler.TotalSeen);
            Assert.Equal(total, sampler.TotalWeight);
            Assert.Equal(count, sampler.Count);
            Assert.Contains(true, items.Select(item => sampler.Add(item, 1d)).Skip(2));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Add_AndMerge_ShouldRefuseItems_ThatTheRandomSourceOffersDuringADraw(int capacity)
    {
        // The source offers items during every draw. Taking them would need another draw, and so on without end.
        double[] weights = MixedWeights(tinyFirst: true);
        int[] items = Enumerable.Range(0, weights.Length).ToArray();
        var other = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(new FlakyRandom.State(seed: 2)));
        other.Add(items, weights);

        var expected = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(new FlakyRandom.State(seed: 5)));
        expected.Add(items, weights);
        expected.Merge(other);

        var state = new FlakyRandom.State(seed: 5);
        var sampler = new WeightedReservoirSampler<int, FlakyRandom>(capacity, new FlakyRandom(state));
        int depth = 0;
        state.OnDraw = () =>
        {
            Assert.Equal(0, depth++);
            Assert.Throws<InvalidOperationException>(() => sampler.Add(-1, double.MaxValue));
            Assert.Throws<InvalidOperationException>(() => sampler.Merge(other));
            depth--;
        };

        // The source handles the exceptions and carries on, so what it tried leaves no trace.
        sampler.Add(items, weights);
        sampler.Merge(other);
        Assert.Equal(expected.TotalSeen, sampler.TotalSeen);
        Assert.Equal(expected.TotalWeight, sampler.TotalWeight);
        Assert.Equal(expected.Sample.ToArray(), sampler.Sample.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_ShouldThrow_WhenTheRandomSourceChangesEitherSampler(bool changeOther)
    {
        var state = new FlakyRandom.State(seed: 1);
        var sampler = new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(state));
        var other = new WeightedReservoirSampler<int, FlakyRandom>(2, new FlakyRandom(new FlakyRandom.State(seed: 2)));
        sampler.Add([1, 2, 3], [1d, 1d, 1d]);
        other.Add([4, 5, 6], [1d, 1d, 1d]);

        state.OnDraw = () =>
        {
            state.OnDraw = null;
            (changeOther ? other : sampler).Clear();
        };

        Assert.Throws<InvalidOperationException>(() => sampler.Merge(other));
        Assert.Equal(changeOther ? 3 : 0, sampler.TotalSeen);
        Assert.Equal(changeOther ? 0 : 3, other.TotalSeen);
    }

    [Fact]
    public void Indexer_ShouldReturnTheRetainedItems()
    {
        var sampler = new WeightedReservoirSampler<string>(3, 1UL);
        sampler.Add("x", 1d);
        sampler.Add("y", 2d);

        Assert.Equal(sampler.Sample.ToArray(), new[] { sampler[0], sampler[1] });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(int.MinValue)]
    public void Indexer_ShouldThrow_WhenTheIndexIsOutsideTheRetainedSample(int index)
    {
        var sampler = new WeightedReservoirSampler<int>(3, 1UL);
        sampler.Add(1, 1d);
        sampler.Add(2, 1d);

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => sampler[index]);
        Assert.Equal("index", ex.ParamName);
    }

    [Fact]
    public void Clear_ShouldDiscardTheSample_TheStreamPosition_AndTheWeightTotal()
    {
        var sampler = new WeightedReservoirSampler<string>(2, 1UL);
        for (int i = 0; i < 50; i++)
        {
            sampler.Add(i.ToString(), 1d);
        }

        sampler.Clear();

        Assert.Equal(0, sampler.Count);
        Assert.Equal(0, sampler.TotalSeen);
        Assert.Equal(0d, sampler.TotalWeight);
        Assert.False(sampler.IsFull);

        sampler.Add("again", 1d);
        sampler.Add("and again", 1d);
        Assert.Equal(["again", "and again"], sampler.Sample.ToArray().Order());
    }

    [Fact]
    public void GetEnumerator_ShouldYieldExactlyTheRetainedItems()
    {
        var sampler = new WeightedReservoirSampler<int>(4, 2UL);
        for (int i = 0; i < 100; i++)
        {
            sampler.Add(i, 1d);
        }

        var walked = new List<int>();
        foreach (int item in sampler)
        {
            walked.Add(item);
        }

        Assert.Equal(sampler.Sample.ToArray(), walked);

        var nonGeneric = new List<object?>();
        IEnumerator legacy = ((IEnumerable)sampler).GetEnumerator();
        while (legacy.MoveNext())
        {
            nonGeneric.Add(legacy.Current);
        }

        Assert.Equal(walked.Cast<object?>(), nonGeneric);
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenModifiedMidWalk_ByAnAddThatDiscards_AMerge_OrAClear()
    {
        var sampler = new WeightedReservoirSampler<int>(2, 3UL);
        sampler.Add(1, 1d);
        sampler.Add(2, 1d);

        IEnumerator<int> discarded = sampler.GetEnumerator();
        Assert.True(discarded.MoveNext());
        Assert.False(sampler.Add(3, 0d));
        Assert.Throws<InvalidOperationException>(() => discarded.MoveNext());

        IEnumerator<int> merged = sampler.GetEnumerator();
        sampler.Merge(new WeightedReservoirSampler<int>(2, 4UL));
        Assert.Throws<InvalidOperationException>(() => merged.MoveNext());

        IEnumerator<int> batched = sampler.GetEnumerator();
        sampler.Add([9], [1d]);
        Assert.Throws<InvalidOperationException>(() => batched.MoveNext());

        IEnumerator<int> cleared = sampler.GetEnumerator();
        sampler.Clear();
        Assert.Throws<InvalidOperationException>(() => cleared.MoveNext());
    }

    [Fact]
    public void GetEnumerator_ShouldThrow_WhenModifiedAfterTheWalkHasFinished()
    {
        var sampler = new WeightedReservoirSampler<int>(2, 3UL);
        sampler.Add(1, 1d);

        IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());

        sampler.Add(2, 1d);
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldExposeTheCurrentItem_AndDefaultOutsideTheWalk()
    {
        var sampler = new WeightedReservoirSampler<string>(1, 3UL);
        sampler.Add("only", 1d);

        using IEnumerator<string> enumerator = sampler.GetEnumerator();
        Assert.Null(enumerator.Current);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("only", enumerator.Current);
        Assert.Equal("only", ((IEnumerator)enumerator).Current);
        Assert.False(enumerator.MoveNext());
        Assert.Null(enumerator.Current);
    }

    [Fact]
    public void Enumerator_Reset_ShouldRestartTheWalk_AndThrowOnceTheSamplerWasModified()
    {
        var sampler = new WeightedReservoirSampler<int>(2, 3UL);
        sampler.Add(1, 1d);
        sampler.Add(2, 1d);

        IEnumerator<int> enumerator = sampler.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.True(enumerator.MoveNext());
        enumerator.Reset();
        Assert.Equal(0, enumerator.Current);
        Assert.True(enumerator.MoveNext());

        sampler.Add(3, 1d);
        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    /// <summary>
    /// The exact probability that each item is among the first <paramref name="k"/> successive
    /// weighted draws without replacement: a DP over subsets, where the probability of having
    /// drawn exactly the set <c>S</c> (in any order) sums, over its last member <c>i</c>, the
    /// probability of <c>S \ {i}</c> times <c>w_i / (W − w(S \ {i}))</c>.
    /// </summary>
    internal static double[] ExactInclusionProbabilities(double[] weights, int k)
    {
        int n = weights.Length;
        double total = weights.Sum();
        var drawn = new double[1 << n];
        drawn[0] = 1d;

        for (int set = 1; set < (1 << n); set++)
        {
            if (BitOperations.PopCount((uint)set) > k)
            {
                continue;
            }

            for (int i = 0; i < n; i++)
            {
                if ((set & (1 << i)) == 0)
                {
                    continue;
                }

                int before = set & ~(1 << i);
                double taken = 0d;
                for (int j = 0; j < n; j++)
                {
                    if ((before & (1 << j)) != 0)
                    {
                        taken += weights[j];
                    }
                }

                drawn[set] += drawn[before] * weights[i] / (total - taken);
            }
        }

        var inclusion = new double[n];
        for (int set = 0; set < (1 << n); set++)
        {
            if (BitOperations.PopCount((uint)set) != k)
            {
                continue;
            }

            for (int i = 0; i < n; i++)
            {
                if ((set & (1 << i)) != 0)
                {
                    inclusion[i] += drawn[set];
                }
            }
        }

        return inclusion;
    }

    /// <summary>
    /// Asserts every observed frequency is within five standard errors of its exact probability.
    /// The seeds are fixed, so this is deterministic; five sigma keeps it far from a false alarm
    /// while still catching a bias of a percent or two.
    /// </summary>
    internal static void AssertFrequenciesMatch(double[] exact, int[] counts, int trials)
    {
        for (int i = 0; i < exact.Length; i++)
        {
            double p = exact[i];
            double observed = (double)counts[i] / trials;
            double standardError = Math.Sqrt(p * (1d - p) / trials);
            Assert.True(
                Math.Abs(observed - p) <= 5d * standardError,
                $"Item {i}: observed {observed:F5}, exact {p:F5}, standard error {standardError:F5}.");
        }
    }
}
