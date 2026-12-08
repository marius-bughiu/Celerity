using Celerity.Statistics;

namespace Celerity.Tests.Statistics;

/// <summary>
/// The argument contracts of the <c>Celerity.Statistics</c> surface, gathered in one place:
/// what each entry point rejects, and — as importantly — what it deliberately accepts rather
/// than rejecting (zero, negatives, an empty span, a mismatched bin budget).
/// </summary>
public class StatisticsArgumentValidationTests
{
    [Theory]
    [InlineData(0d)]
    [InlineData(-0.01d)]
    [InlineData(1d)]
    [InlineData(1.5d)]
    [InlineData(double.NaN)]
    [InlineData(9e-7d)]
    public void DDSketchConstructor_ShouldThrow_WhenTheRelativeAccuracyIsOutOfRange(double accuracy)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DDSketch(accuracy));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(DDSketch.MaxBinBudget + 1)]
    public void DDSketchConstructor_ShouldThrow_WhenTheBinBudgetIsOutOfRange(int maxBins)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DDSketch(0.01d, maxBins));
    }

    [Fact]
    public void DDSketchConstructor_ShouldAcceptTheExtremesOfBothRanges()
    {
        var finest = new DDSketch(DDSketch.MinRelativeAccuracy, 1);
        Assert.Equal(DDSketch.MinRelativeAccuracy, finest.RelativeAccuracy);

        var widest = new DDSketch(0.999d, DDSketch.MaxBinBudget);
        Assert.Equal(DDSketch.MaxBinBudget, widest.MaxBins);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void DDSketchAdd_ShouldThrow_WhenTheValueIsNotFinite(double value)
    {
        var sketch = new DDSketch();

        Assert.Throws<ArgumentOutOfRangeException>(() => sketch.Add(value));
        Assert.Throws<ArgumentOutOfRangeException>(() => sketch.Add(new[] { 1d, value }));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public void DDSketchAdd_ShouldThrow_WhenTheMultiplicityIsNotPositive(long count)
    {
        var sketch = new DDSketch();

        Assert.Throws<ArgumentOutOfRangeException>(() => sketch.Add(1d, count));
    }

    [Theory]
    [InlineData(-0.0001d)]
    [InlineData(1.0001d)]
    [InlineData(double.NaN)]
    public void DDSketchGetQuantile_ShouldThrow_WhenTheQuantileIsOutOfRange(double quantile)
    {
        var sketch = new DDSketch();
        sketch.Add(1d);

        Assert.Throws<ArgumentOutOfRangeException>(() => sketch.GetQuantile(quantile));
    }

    [Fact]
    public void DDSketchGetQuantiles_ShouldThrow_WhenTheDestinationIsTooShort()
    {
        var sketch = new DDSketch();
        sketch.Add(1d);

        double[] quantiles = [0.5d, 0.9d];
        double[] destination = new double[1];

        Assert.Throws<ArgumentException>(() => sketch.GetQuantiles(quantiles, destination));
    }

    [Fact]
    public void DDSketchMerge_ShouldThrow_WhenTheOtherSketchIsNull()
    {
        var sketch = new DDSketch();

        Assert.Throws<ArgumentNullException>(() => sketch.Merge(null!));
    }

    [Fact]
    public void DDSketchMerge_ShouldThrow_WhenTheAccuracyDiffers()
    {
        var sketch = new DDSketch(0.01d);
        var other = new DDSketch(0.02d);
        other.Add(1d);

        Assert.Throws<ArgumentException>(() => sketch.Merge(other));
    }

    [Fact]
    public void DDSketchAdd_ShouldAcceptZeroAndNegatives_RatherThanRejectingThem()
    {
        var sketch = new DDSketch();

        sketch.Add(0d);
        sketch.Add(-1d);
        sketch.Add(-0d);

        Assert.Equal(3, sketch.Count);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RunningStatisticsAdd_ShouldThrow_WhenTheValueIsNotFinite(double value)
    {
        var stats = new RunningStatistics();

        Assert.Throws<ArgumentOutOfRangeException>(() => stats.Add(value));
        Assert.Equal(0, stats.Count);
    }

    [Fact]
    public void RunningStatisticsConstructor_ShouldThrow_WhenTheSpanHoldsANonFiniteValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new RunningStatistics([1d, double.NaN]));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RunningCovarianceAdd_ShouldThrow_WhenEitherCoordinateIsNotFinite(double value)
    {
        var fit = new RunningCovariance();

        Assert.Equal("x", Assert.Throws<ArgumentOutOfRangeException>(() => fit.Add(value, 1d)).ParamName);
        Assert.Equal("y", Assert.Throws<ArgumentOutOfRangeException>(() => fit.Add(1d, value)).ParamName);
        Assert.Equal(0, fit.Count);
    }

    [Fact]
    public void RunningCovarianceConstructor_ShouldThrow_WhenTheSpansAreInvalid()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new RunningCovariance([1d, double.NaN], [1d, 2d]));
        Assert.Throws<ArgumentException>(
            () => new RunningCovariance([1d, 2d], [1d]));
    }

    [Fact]
    public void EmptySpans_ShouldBeANoOpEverywhere()
    {
        var sketch = new DDSketch();
        sketch.Add(ReadOnlySpan<double>.Empty);
        Assert.Equal(0, sketch.Count);

        sketch.GetQuantiles(ReadOnlySpan<double>.Empty, Span<double>.Empty);

        var stats = new RunningStatistics(ReadOnlySpan<double>.Empty);
        Assert.Equal(0, stats.Count);

        var fit = new RunningCovariance(ReadOnlySpan<double>.Empty, ReadOnlySpan<double>.Empty);
        Assert.Equal(0, fit.Count);

        var sampler = new ReservoirSampler<int>(capacity: 4, seed: 1UL);
        sampler.Add(ReadOnlySpan<int>.Empty);
        Assert.Equal(0, sampler.TotalSeen);

        var weighted = new WeightedReservoirSampler<int>(capacity: 4, seed: 1UL);
        weighted.Add(ReadOnlySpan<int>.Empty, ReadOnlySpan<double>.Empty);
        Assert.Equal(0, weighted.TotalSeen);

        var rolling = new RollingQuantile<int>(windowSize: 4, quantile: 0.5d);
        rolling.Add(ReadOnlySpan<int>.Empty);
        Assert.Equal(0, rolling.Count);

        var kll = new KllSketch<int>();
        kll.Add(ReadOnlySpan<int>.Empty);
        Assert.Equal(0, kll.Count);
        kll.GetQuantiles(ReadOnlySpan<double>.Empty, Span<int>.Empty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void RollingQuantileConstructor_ShouldThrow_WhenTheWindowIsNotPositive(int windowSize)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new RollingQuantile<int>(windowSize, 0.5d));
        Assert.Equal("windowSize", ex.ParamName);
    }

    [Theory]
    [InlineData(-0.01d)]
    [InlineData(1.01d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RollingQuantileConstructor_ShouldThrow_WhenTheQuantileIsOutsideTheUnitInterval(double quantile)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new RollingQuantile<int>(8, quantile));
        Assert.Equal("quantile", ex.ParamName);
    }

    [Fact]
    public void RollingQuantileConstructor_ShouldAcceptBothEndsOfTheUnitInterval_AndAWindowOfOne()
    {
        Assert.Equal(0d, new RollingQuantile<int>(1, 0d).Quantile);
        Assert.Equal(1d, new RollingQuantile<int>(1, 1d).Quantile);
    }

    [Fact]
    public void AliasTableConstructor_ShouldThrow_WhenThereAreNoWeights()
    {
        var ex = Assert.Throws<ArgumentException>(() => new AliasTable(ReadOnlySpan<double>.Empty));
        Assert.Equal("weights", ex.ParamName);
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(-double.Epsilon)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AliasTableConstructor_ShouldThrow_WhenAWeightIsNegativeOrNotFinite(double weight)
    {
        var ex = Assert.Throws<ArgumentException>(() => new AliasTable([1d, weight, 2d]));
        Assert.Equal("weights", ex.ParamName);
    }

    [Fact]
    public void AliasTableConstructor_ShouldThrow_WhenEveryWeightIsZero()
    {
        var ex = Assert.Throws<ArgumentException>(() => new AliasTable([0d, -0d, 0d]));
        Assert.Equal("weights", ex.ParamName);
    }

    [Fact]
    public void AliasTableConstructor_ShouldAcceptZeroWeights_NegativeZero_AndTheLargestFiniteWeight()
    {
        Assert.Equal(3, new AliasTable([0d, -0d, double.MaxValue]).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(DynamicWeightedSampler.MaxCount + 1)]
    [InlineData(int.MaxValue)]
    public void DynamicWeightedSamplerConstructor_ShouldThrow_WhenTheCountIsOutOfRange(int count)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new DynamicWeightedSampler(count));
        Assert.Equal("count", ex.ParamName);
    }

    [Fact]
    public void DynamicWeightedSamplerConstructor_ShouldThrow_WhenThereAreNoWeights()
    {
        var ex = Assert.Throws<ArgumentException>(() => new DynamicWeightedSampler(ReadOnlySpan<double>.Empty));
        Assert.Equal("weights", ex.ParamName);
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(-double.Epsilon)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void DynamicWeightedSampler_ShouldThrow_WhenAWeightIsNegativeOrNotFinite(double weight)
    {
        var ex = Assert.Throws<ArgumentException>(() => new DynamicWeightedSampler([1d, weight, 2d]));
        Assert.Equal("weights", ex.ParamName);

        var sampler = new DynamicWeightedSampler([1d, 2d]);
        var setEx = Assert.Throws<ArgumentException>(() => sampler[0] = weight);
        Assert.Equal("value", setEx.ParamName);
        Assert.Equal(1d, sampler[0]);
        Assert.Equal(3d, sampler.TotalWeight);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(int.MinValue)]
    public void DynamicWeightedSamplerIndexer_ShouldThrow_WhenTheIndexIsOutOfRange(int index)
    {
        var sampler = new DynamicWeightedSampler([1d, 2d, 3d]);
        Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => sampler[index]).ParamName);
        Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => sampler[index] = 1d).ParamName);
    }

    [Fact]
    public void DynamicWeightedSamplerConstructor_ShouldAcceptAllZeroWeights_AndACountOfOne()
    {
        Assert.Equal(0d, new DynamicWeightedSampler([0d, -0d, 0d]).TotalWeight);
        Assert.Equal(1, new DynamicWeightedSampler(1).Count);
    }

    [Theory]
    [InlineData(KllSketch<int>.MinK - 1)]
    [InlineData(KllSketch<int>.MaxK + 1)]
    [InlineData(0)]
    [InlineData(int.MinValue)]
    public void KllSketchConstructor_ShouldThrow_WhenKIsOutOfRange(int k)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new KllSketch<int>(k));
        Assert.Equal("k", ex.ParamName);

        ex = Assert.Throws<ArgumentOutOfRangeException>(() => new KllSketch<int>(k, seed: 1UL));
        Assert.Equal("k", ex.ParamName);
    }

    [Fact]
    public void KllSketchConstructor_ShouldAcceptBothEndsOfTheKRange()
    {
        Assert.Equal(KllSketch<int>.MinK, new KllSketch<int>(KllSketch<int>.MinK).K);
        Assert.Equal(KllSketch<int>.MaxK, new KllSketch<int>(KllSketch<int>.MaxK, seed: 0UL).K);
        Assert.Equal(KllSketch<int>.DefaultK, new KllSketch<int>().K);
    }

    [Theory]
    [InlineData(-0.01d)]
    [InlineData(1.01d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void KllSketchGetQuantile_ShouldThrow_WhenTheQuantileIsOutsideTheUnitInterval(double quantile)
    {
        var sketch = new KllSketch<int>();
        sketch.Add(1);

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => sketch.GetQuantile(quantile));
        Assert.Equal("quantile", ex.ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => sketch.GetQuantiles(new[] { 0.5d, quantile }, new int[2]));
    }

    [Fact]
    public void KllSketch_ShouldRejectNullValues_AndANullMergeSource()
    {
        var sketch = new KllSketch<string>();

        Assert.Equal("value", Assert.Throws<ArgumentNullException>(() => sketch.Add((string)null!)).ParamName);
        Assert.Equal("value", Assert.Throws<ArgumentNullException>(() => sketch.GetRank(null!)).ParamName);
        Assert.Equal("other", Assert.Throws<ArgumentNullException>(() => sketch.Merge(null!)).ParamName);

        // The span form has added the values before the null when it throws.
        Assert.Throws<ArgumentNullException>(() => sketch.Add(new[] { "a", null!, "c" }));
        Assert.Equal(1, sketch.Count);
    }

    [Fact]
    public void KllSketchGetQuantiles_ShouldThrow_WhenTheDestinationIsShortOrOverlaps()
    {
        var sketch = new KllSketch<double>();
        sketch.Add(new[] { 1d, 2d, 3d });

        Assert.Equal(
            "destination",
            Assert.Throws<ArgumentException>(() => sketch.GetQuantiles(new[] { 0.1d, 0.5d }, new double[1])).ParamName);

        double[] shared = { 0.5d, 1d, 0d, 0d };
        Assert.Equal(
            "destination",
            Assert.Throws<ArgumentException>(() => sketch.GetQuantiles(shared.AsSpan(0, 2), shared.AsSpan(1, 2))).ParamName);

        // Disjoint slices of one array are fine.
        sketch.GetQuantiles(shared.AsSpan(0, 2), shared.AsSpan(2, 2));
        Assert.Equal(new[] { 0.5d, 1d, 2d, 3d }, shared);
    }
}
