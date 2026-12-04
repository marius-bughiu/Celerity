using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="CompressedTimeSeries"/> against the
/// <c>List&lt;(long, double)&gt;</c> it compresses: a full enumeration replays the list bit for bit, a range
/// query equals a filtered scan, and the first/last accessors read the list's ends. CsCheck generates the
/// series' axes — length, block size, interval, timestamp jitter, how often a timestamp repeats, and the value
/// shape — so a disagreement shrinks to a minimal series with the seed printed.
/// </summary>
public class CompressedTimeSeriesDifferentialTests
{
    // ValueShape: 0 constant-ish (a value that rarely changes), 1 a random walk rounded to two decimals, 2 raw
    // random bits (NaNs and infinities included), 3 a mixture of all three. JitterLog spans regular intervals
    // (0) through jitter wide enough to reach the 32- and 64-bit delta-of-delta buckets, and Origin moves the
    // series around the long range, its negative half included.
    private static readonly Gen<(int Length, int PointsPerBlock, int IntervalLog, int JitterLog, int RepeatPercent, int ValueShape, long Origin, uint Seed)> GenSeries =
        Gen.Select(Gen.Int[0, 1_200], Gen.Int[1, 70], Gen.Int[0, 40], Gen.Int[0, 50], Gen.Int[0, 100])
            .Select(Gen.Int[0, 3], Gen.Long[long.MinValue / 2, long.MaxValue / 2], Gen.UInt,
                (a, shape, origin, seed) => (a.Item1, a.Item2, a.Item3, a.Item4, a.Item5, shape, origin, seed));

    [Fact]
    public void EveryQuery_ShouldMatchTheListOracle()
    {
        GenSeries.Sample(spec =>
        {
            List<(long Timestamp, double Value)> points = BuildPoints(spec);
            var series = new CompressedTimeSeries(spec.PointsPerBlock);
            foreach ((long timestamp, double value) in points)
                series.Append(timestamp, value);

            Assert.Equal(points.Count, series.Count);
            AssertSame(points, series.ToList());

            Assert.Equal(points.Count > 0, series.TryGetFirst(out TimeSeriesPoint first));
            Assert.Equal(points.Count > 0, series.TryGetLast(out TimeSeriesPoint last));
            if (points.Count > 0)
            {
                AssertSame([points[0]], [first]);
                AssertSame([points[^1]], [last]);
            }

            var rand = new Random(unchecked((int)spec.Seed) ^ 0x5bd1e995);
            for (int q = 0; q < 25; q++)
            {
                (long from, long to) = PickRange(points, rand);
                List<(long, double)> expected = points.Where(p => p.Timestamp >= from && p.Timestamp <= to).ToList();
                AssertSame(expected, series.GetRange(from, to).ToList());
            }
        }, iter: 300);
    }

    [Fact]
    public void ClearAndRefill_ShouldMatchAFreshSeries()
    {
        GenSeries.Sample(spec =>
        {
            List<(long Timestamp, double Value)> points = BuildPoints(spec);
            var series = new CompressedTimeSeries(spec.PointsPerBlock);
            foreach ((long timestamp, double value) in points)
                series.Append(timestamp, value);

            series.Clear();
            if (spec.Seed % 2 == 0)
                series.TrimExcess();

            List<(long Timestamp, double Value)> refill = points.Skip(points.Count / 3).ToList();
            foreach ((long timestamp, double value) in refill)
                series.Append(timestamp, value);

            AssertSame(refill, series.ToList());
        }, iter: 100);
    }

    private static (long From, long To) PickRange(List<(long Timestamp, double Value)> points, Random rand)
    {
        if (points.Count == 0)
            return (rand.NextInt64(), rand.NextInt64());

        // Bounds drawn from the stored timestamps and their neighbours, where an off-by-one in the block
        // search or the inclusive bounds shows, plus the occasional extreme.
        long Pick()
        {
            long t = points[rand.Next(points.Count)].Timestamp;
            return rand.Next(6) switch
            {
                0 => long.MinValue,
                1 => long.MaxValue,
                2 => t == long.MinValue ? t : t - 1,
                3 => t == long.MaxValue ? t : t + 1,
                _ => t,
            };
        }

        long a = Pick();
        long b = Pick();
        return rand.Next(8) == 0 ? (Math.Max(a, b), Math.Min(a, b)) : (Math.Min(a, b), Math.Max(a, b));
    }

    private static List<(long Timestamp, double Value)> BuildPoints(
        (int Length, int PointsPerBlock, int IntervalLog, int JitterLog, int RepeatPercent, int ValueShape, long Origin, uint Seed) spec)
    {
        var rand = new Random(unchecked((int)spec.Seed));
        var points = new List<(long, double)>(spec.Length);
        long interval = 1L << spec.IntervalLog;
        long jitter = spec.JitterLog == 0 ? 0 : 1L << (spec.JitterLog - 1);
        long timestamp = spec.Origin;
        double walk = Math.Round(rand.NextDouble() * 100, 2);

        for (int i = 0; i < spec.Length; i++)
        {
            if (i > 0 && rand.Next(100) >= spec.RepeatPercent)
            {
                long step = interval + (jitter == 0 ? 0 : rand.NextInt64(-jitter, jitter + 1));
                if (step < 0)
                    step = 0;
                timestamp = timestamp > long.MaxValue - step ? long.MaxValue : timestamp + step; // step >= 0, so no overflow
            }

            int shape = spec.ValueShape == 3 ? rand.Next(3) : spec.ValueShape;
            double value = shape switch
            {
                0 => rand.Next(20) == 0 ? (walk = Math.Round(walk + 1, 2)) : walk,
                1 => walk = Math.Round(walk + rand.NextDouble() - 0.5, 2),
                _ => BitConverter.Int64BitsToDouble(rand.NextInt64(long.MinValue, long.MaxValue)),
            };

            points.Add((timestamp, value));
        }

        return points;
    }

    private static void AssertSame(IReadOnlyList<(long Timestamp, double Value)> expected, IReadOnlyList<TimeSeriesPoint> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Timestamp, actual[i].Timestamp);
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i].Value), BitConverter.DoubleToInt64Bits(actual[i].Value));
        }
    }
}
