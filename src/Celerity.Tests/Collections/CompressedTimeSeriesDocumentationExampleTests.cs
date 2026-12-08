using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Runs the <see cref="CompressedTimeSeries"/> usage example published in <c>docs/api/collections.md</c> and
/// asserts what its comments claim: the five-minute range returns 300 samples, the last point is read without
/// decoding, and an hour of a tenths gauge lands an order of magnitude below the sixteen bytes a point a list
/// would spend.
/// </summary>
public class CompressedTimeSeriesDocumentationExampleTests
{
    [Fact]
    public void UsageExample_ShouldBehaveAsThePublishedCommentsClaim()
    {
        // ---- the published example, with ReadCpuPercent replaced by a seeded tenths random walk ----------
        var rand = new Random(7);
        double percent = 35.0;
        double ReadCpuPercent()
        {
            if (rand.Next(2) == 0)
                percent = Math.Round(Math.Clamp(percent + (rand.Next(2) == 0 ? 0.1 : -0.1), 0, 100), 1);
            return percent;
        }

        long start = 1_767_225_600_000;
        var expected = new List<double>();

        var cpu = new CompressedTimeSeries();
        for (int i = 0; i < 3_600; i++)
        {
            double sample = ReadCpuPercent();
            expected.Add(sample);
            cpu.Append(start + i * 1_000L, sample);
        }

        cpu.TrimExcess();

        double sum = 0;
        int samples = 0;
        foreach ((long timestamp, double value) in cpu.GetRange(start + 3_300_000, long.MaxValue))
        {
            Assert.Equal(start + (3_300 + samples) * 1_000L, timestamp);
            Assert.Equal(expected[3_300 + samples], value);
            sum += value;
            samples++;
        }

        Assert.True(cpu.TryGetLast(out TimeSeriesPoint latest));

        // ---- what the comments claim ---------------------------------------------------------------------
        Assert.Equal(3_600, cpu.Count);
        Assert.Equal(300, samples);
        Assert.Equal(expected.Skip(3_300).Sum(), sum, 9);
        Assert.Equal(start + 3_599_000, latest.Timestamp);
        Assert.Equal(expected[^1], latest.Value);
        Assert.True(cpu.MemoryUsageInBytes * 10 < cpu.Count * 16L, $"{cpu.MemoryUsageInBytes} bytes");
        Assert.InRange(cpu.BitsPerPoint, 1, 12);
    }
}
