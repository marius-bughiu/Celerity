using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// CompressedTimeSeries vs the List<TimeSeriesPoint> a caller would otherwise append samples to. The BCL has no
// compressed numeric sequence, so the honest baseline is that list — sixteen bytes a point — marked Baseline in
// every category and named List_* so the dashboard classifies it as the reference arm.
//
// The type is sold on footprint, and a timing benchmark cannot show that: [MemoryDiagnoser] reports bytes
// allocated during the run, not bytes the finished structure retains. The retained comparison is pinned by
// MemoryUsageInBytes and carried in the docs. Append, Enumerate and Range measure the price of the compression;
// RangeScan measures whether the block index pays for itself against a scan that ignores the order, which is
// #686's criterion:
//
//   Append    — building the series one sample at a time from empty, against List.Add (neither pre-sized,
//               since a live feed does not know its length).
//   Enumerate — one sequential pass summing the values; the list walk against the bit-level decoder.
//   Range     — sixteen queries, each for a window holding 1% of the points. The list arm is what a careful
//               caller writes: a binary search on the timestamps, then a walk to the end of the window. The
//               series binary-searches its block index and decodes from the block before the window, so it
//               decodes up to PointsPerBlock points before the window, plus the one after it that ends the scan.
//   RangeScan — the same kind of sixteen queries against the baseline #686's criterion names: a full scan of the
//               list with the window as a filter, which is what a caller writes who does not exploit the order.
//               The series arm is the Range arm's, on a card of its own so each card keeps one reference series.
//
// Each Range or RangeScan invocation takes the next sixteen windows of a pool of 512 drawn at setup. A window
// decodes from the start of its block, and a block decodes the same way whichever window reaches it, so at
// 100,000 points one pass through the pool decodes every block about six times: the branch predictor sees the
// whole series' decode, as Enumerate does, rather than the roughly 20,000 points one replayed set of sixteen
// decodes. That replay let it learn the series' data-driven decode branches and made the series about a fifth
// faster; the list arms' branches predict well either way. At 1,024 points every window decodes from one of
// the series' two blocks, so the decode repeats whatever the windows.
//
// The data is a per-second gauge with millisecond timestamps: an interval of 1,000 ms with a few milliseconds
// of jitter on one sample in ten, and a value that random-walks in steps of 0.1 and holds still about half the
// time — the shape of a CPU or queue-depth metric.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class CompressedTimeSeriesBenchmark
{
    private const int RangeQueries = 16;

    // Window starts the Range and RangeScan invocations rotate through, RangeQueries at a time.
    private const int RangePoolSize = 512;

    private TimeSeriesPoint[] samples = null!;
    private List<TimeSeriesPoint> list = null!;
    private CompressedTimeSeries series = null!;
    private long[] rangePool = null!;
    private int rangeCursor;
    private long rangeWidth;

    // Named ItemCount so the gh-pages dashboard's benchmark-name parser picks up the parameter the same way it
    // does for every other collection.
    [Params(1024, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);
        samples = new TimeSeriesPoint[ItemCount];
        long timestamp = 1_700_000_000_000;
        double value = 50.0;
        for (int i = 0; i < samples.Length; i++)
        {
            timestamp += 1_000 + (rand.Next(10) == 0 ? rand.Next(-5, 6) : 0);
            if (rand.Next(2) == 0)
                value = Math.Round(Math.Clamp(value + (rand.Next(2) == 0 ? 0.1 : -0.1), 0, 100), 1);
            samples[i] = new TimeSeriesPoint(timestamp, value);
        }

        list = new List<TimeSeriesPoint>(samples);
        series = new CompressedTimeSeries();
        foreach (TimeSeriesPoint sample in samples)
            series.Append(sample.Timestamp, sample.Value);

        // Each window spans 1% of the series' duration, at a random position.
        long first = samples[0].Timestamp;
        long span = samples[^1].Timestamp - first;
        rangeWidth = Math.Max(1, span / 100);
        rangePool = new long[RangePoolSize];
        for (int i = 0; i < RangePoolSize; i++)
            rangePool[i] = first + rand.NextInt64(0, span - rangeWidth + 1);
    }

    // The next RangeQueries window starts of the pool, wrapping at its end. All four Range and RangeScan arms draw
    // from the same pool, so the list and the series answer the same windows.
    private ReadOnlySpan<long> NextRangeStarts()
    {
        int start = rangeCursor;
        rangeCursor = (start + RangeQueries) & (RangePoolSize - 1);
        return rangePool.AsSpan(start, RangeQueries);
    }

    // ---- Append: one sample at a time, from empty ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Append")]
    public int List_Append()
    {
        var target = new List<TimeSeriesPoint>();
        foreach (TimeSeriesPoint sample in samples)
            target.Add(sample);
        return target.Count;
    }

    [Benchmark]
    [BenchmarkCategory("Append")]
    public int CompressedTimeSeries_Append()
    {
        var target = new CompressedTimeSeries();
        foreach (TimeSeriesPoint sample in samples)
            target.Append(sample.Timestamp, sample.Value);
        return target.Count;
    }

    // ---- Enumerate: one sequential pass over every point ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Enumerate")]
    public double List_Enumerate()
    {
        double sum = 0;
        foreach (TimeSeriesPoint point in list)
            sum += point.Value;
        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("Enumerate")]
    public double CompressedTimeSeries_Enumerate()
    {
        double sum = 0;
        foreach (TimeSeriesPoint point in series)
            sum += point.Value;
        return sum;
    }

    // ---- Range: the points inside a window holding 1% of the series ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Range")]
    public double List_Range()
    {
        ReadOnlySpan<TimeSeriesPoint> span = CollectionsMarshal.AsSpan(list);
        double sum = 0;
        foreach (long from in NextRangeStarts())
        {
            long to = from + rangeWidth;

            int lo = 0;
            int hi = span.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (span[mid].Timestamp < from)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            for (int i = lo; i < span.Length && span[i].Timestamp <= to; i++)
                sum += span[i].Value;
        }

        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("Range")]
    public double CompressedTimeSeries_Range()
    {
        double sum = 0;
        foreach (long from in NextRangeStarts())
        {
            foreach (TimeSeriesPoint point in series.GetRange(from, from + rangeWidth))
                sum += point.Value;
        }

        return sum;
    }

    // ---- RangeScan: the same windows, against a full scan of the list with a filter ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("RangeScan")]
    public double List_RangeScan()
    {
        ReadOnlySpan<TimeSeriesPoint> span = CollectionsMarshal.AsSpan(list);
        double sum = 0;
        foreach (long from in NextRangeStarts())
        {
            long to = from + rangeWidth;
            foreach (TimeSeriesPoint point in span)
            {
                if (point.Timestamp >= from && point.Timestamp <= to)
                    sum += point.Value;
            }
        }

        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("RangeScan")]
    public double CompressedTimeSeries_RangeScan()
    {
        double sum = 0;
        foreach (long from in NextRangeStarts())
        {
            foreach (TimeSeriesPoint point in series.GetRange(from, from + rangeWidth))
                sum += point.Value;
        }

        return sum;
    }
}
