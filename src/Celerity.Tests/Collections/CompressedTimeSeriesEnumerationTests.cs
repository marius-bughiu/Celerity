using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Enumeration coverage for <see cref="CompressedTimeSeries"/>: the full struct enumerator, the
/// <see cref="CompressedTimeSeries.GetRange"/> view (bounds inclusive, empty and inverted ranges, ranges that
/// start on a block boundary or among equal timestamps that straddle one), <c>Reset</c>, the boxed
/// <see cref="IEnumerable{T}"/> and <see cref="IEnumerable"/> paths, and the fail-fast version guard.
/// </summary>
public class CompressedTimeSeriesEnumerationTests
{
    private static CompressedTimeSeries Build(int pointsPerBlock, params long[] timestamps)
    {
        var series = new CompressedTimeSeries(pointsPerBlock);
        for (int i = 0; i < timestamps.Length; i++)
            series.Append(timestamps[i], i);
        return series;
    }

    private static List<TimeSeriesPoint> Collect(CompressedTimeSeries.RangeEnumerable range)
    {
        var points = new List<TimeSeriesPoint>();
        foreach (TimeSeriesPoint point in range)
            points.Add(point);
        return points;
    }

    [Fact]
    public void EmptySeries_ShouldYieldNothing_FromEveryPath()
    {
        var series = new CompressedTimeSeries();

        CompressedTimeSeries.Enumerator e = series.GetEnumerator();
        Assert.False(e.MoveNext());
        Assert.Equal(default, e.Current);
        Assert.Empty(Collect(series.GetRange(long.MinValue, long.MaxValue)));
        Assert.Empty(((IEnumerable<TimeSeriesPoint>)series).ToList());
    }

    [Fact]
    public void Enumerator_ShouldStayFalse_AfterTheEnd()
    {
        CompressedTimeSeries series = Build(2, 1, 2, 3);
        CompressedTimeSeries.Enumerator e = series.GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.True(e.MoveNext());
        Assert.True(e.MoveNext());
        Assert.Equal(3, e.Current.Timestamp);
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
        Assert.Equal(default, e.Current);
        e.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(512)]
    public void GetRange_ShouldMatchAFilteredScan_ForEveryBoundPair(int pointsPerBlock)
    {
        // Repeats, including a run of equal timestamps that crosses block boundaries at every block size tried.
        long[] timestamps = [10, 10, 20, 30, 30, 30, 30, 30, 40, 55, 60, 60, 70, 80, 80, 95];
        CompressedTimeSeries series = Build(pointsPerBlock, timestamps);

        long[] bounds = [long.MinValue, 9, 10, 11, 20, 29, 30, 31, 55, 60, 79, 80, 95, 96, long.MaxValue];
        foreach (long from in bounds)
        {
            foreach (long to in bounds)
            {
                int[] expected = Enumerable.Range(0, timestamps.Length)
                    .Where(i => timestamps[i] >= from && timestamps[i] <= to)
                    .ToArray();

                List<TimeSeriesPoint> actual = Collect(series.GetRange(from, to));
                Assert.Equal(expected.Select(i => timestamps[i]), actual.Select(p => p.Timestamp));
                Assert.Equal(expected.Select(i => (double)i), actual.Select(p => p.Value));
            }
        }
    }

    [Fact]
    public void GetRange_ShouldYieldNothing_WhenTheBoundsAreInverted()
    {
        CompressedTimeSeries series = Build(2, 1, 2, 3, 4);
        Assert.Empty(Collect(series.GetRange(3, 2)));
        Assert.Empty(Collect(series.GetRange(long.MaxValue, long.MinValue)));
    }

    [Fact]
    public void GetRange_ShouldSearchWhenEnumerationStarts_SoItSeesLaterAppends()
    {
        var series = new CompressedTimeSeries(2);
        CompressedTimeSeries.RangeEnumerable lastPoints = series.GetRange(100, long.MaxValue);
        Assert.Empty(Collect(lastPoints));

        for (int i = 0; i < 20; i++)
            series.Append(i * 10, i);

        Assert.Equal(new long[] { 100, 110, 120, 130, 140, 150, 160, 170, 180, 190 }, Collect(lastPoints).Select(p => p.Timestamp));
    }

    [Fact]
    public void Reset_ShouldReplayTheSameRange()
    {
        CompressedTimeSeries series = Build(2, 1, 2, 3, 4, 5, 6, 7);
        CompressedTimeSeries.Enumerator e = series.GetRange(3, 6).GetEnumerator();
        var first = new List<long>();
        while (e.MoveNext())
            first.Add(e.Current.Timestamp);

        e.Reset();
        var second = new List<long>();
        while (e.MoveNext())
            second.Add(e.Current.Timestamp);

        Assert.Equal(new long[] { 3, 4, 5, 6 }, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void BoxedPaths_ShouldAgreeWithTheStructEnumerator()
    {
        CompressedTimeSeries series = Build(3, 5, 6, 8, 11, 15);
        long[] expected = [5, 6, 8, 11, 15];

        Assert.Equal(expected, ((IEnumerable<TimeSeriesPoint>)series).Select(p => p.Timestamp));

        var boxed = new List<long>();
        IEnumerator nonGeneric = ((IEnumerable)series).GetEnumerator();
        while (nonGeneric.MoveNext())
            boxed.Add(((TimeSeriesPoint)nonGeneric.Current).Timestamp);
        Assert.Equal(expected, boxed);

        IEnumerable<TimeSeriesPoint> range = series.GetRange(6, 11);
        Assert.Equal(new long[] { 6, 8, 11 }, range.Select(p => p.Timestamp));

        var boxedRange = new List<long>();
        IEnumerator rangeEnumerator = ((IEnumerable)series.GetRange(6, 11)).GetEnumerator();
        while (rangeEnumerator.MoveNext())
            boxedRange.Add(((TimeSeriesPoint)rangeEnumerator.Current).Timestamp);
        Assert.Equal(new long[] { 6, 8, 11 }, boxedRange);
    }

    [Fact]
    public void Append_ShouldInvalidateLiveEnumerators()
    {
        CompressedTimeSeries series = Build(4, 1, 2, 3);
        CompressedTimeSeries.Enumerator e = series.GetEnumerator();
        Assert.True(e.MoveNext());

        series.Append(4, 4);

        Assert.Throws<InvalidOperationException>(() => e.MoveNext());
        Assert.Throws<InvalidOperationException>(() => e.Reset());
    }

    [Fact]
    public void Clear_ShouldInvalidateLiveEnumerators_OnlyWhenItRemovesPoints()
    {
        var series = new CompressedTimeSeries();
        CompressedTimeSeries.Enumerator overEmpty = series.GetEnumerator();
        series.Clear();
        Assert.False(overEmpty.MoveNext()); // a no-op clear leaves it valid

        series.Append(1, 1);
        CompressedTimeSeries.Enumerator overOne = series.GetEnumerator();
        series.Clear();
        Assert.Throws<InvalidOperationException>(() => overOne.MoveNext());
    }

    [Fact]
    public void TrimExcess_ShouldNotInvalidateLiveEnumerators()
    {
        CompressedTimeSeries series = Build(2, 1, 2, 3, 4, 5);
        CompressedTimeSeries.Enumerator e = series.GetEnumerator();
        Assert.True(e.MoveNext());

        series.TrimExcess();

        var rest = new List<long>();
        while (e.MoveNext())
            rest.Add(e.Current.Timestamp);
        Assert.Equal(new long[] { 2, 3, 4, 5 }, rest);
    }
}
