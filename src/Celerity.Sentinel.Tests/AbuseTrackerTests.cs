namespace Celerity.Sentinel.Tests;

public class AbuseTrackerTests
{
    [Fact]
    public void Observe_ReportsFirstSeenThenSeen()
    {
        var tracker = new StringAbuseTracker();

        ObservationResult first = tracker.Observe("1.2.3.4");
        Assert.True(first.IsFirstSeen);

        ObservationResult second = tracker.Observe("1.2.3.4");
        Assert.False(second.IsFirstSeen);
    }

    [Fact]
    public void Observe_EstimatedCount_NeverUnderestimates()
    {
        var tracker = new StringAbuseTracker();
        const int hits = 250;
        ObservationResult last = default;
        for (int i = 0; i < hits; i++)
            last = tracker.Observe("hot-key");

        Assert.True(last.EstimatedCount >= hits, $"estimate {last.EstimatedCount} < true {hits}");
        Assert.True(tracker.EstimateCount("hot-key") >= hits);
    }

    [Fact]
    public void TotalObservations_CountsEveryObserve()
    {
        var tracker = new StringAbuseTracker();
        for (int i = 0; i < 1000; i++)
            tracker.Observe($"k{i % 10}");

        Assert.Equal(1000, tracker.TotalObservations);
    }

    [Fact]
    public void HeavyHitter_SurvivesAFloodOfDistinctKeys()
    {
        // The categorical win: an attacker rotating through 100k unique keys would blow up a
        // Dictionary<string,int>, but the fixed-memory tracker still surfaces the real heavy hitter.
        var tracker = new StringAbuseTracker();

        const int flood = 100_000;
        const int heavyHits = 3_000;
        for (int i = 0; i < flood; i++)
        {
            tracker.Observe($"rotating-{i}");
            if (i % 33 == 0)
                tracker.Observe("attacker-token");
        }

        int extra = heavyHits - (flood / 33 + 1);
        for (int i = 0; i < extra; i++)
            tracker.Observe("attacker-token");

        AbuseReport<string> report = tracker.Snapshot(5);
        Assert.NotEmpty(report.Offenders);
        Assert.Equal("attacker-token", report.Offenders[0].Key);
        Assert.True(report.Offenders[0].EstimatedCount >= heavyHits,
            $"top offender estimate {report.Offenders[0].EstimatedCount} < {heavyHits}");
    }

    [Fact]
    public void EstimateDistinctKeys_IsApproximatelyCorrect()
    {
        var tracker = new StringAbuseTracker();
        const int distinct = 100_000;
        for (int i = 0; i < distinct; i++)
            tracker.Observe($"key-{i}");

        long estimate = tracker.EstimateDistinctKeys();
        double relativeError = Math.Abs(estimate - distinct) / (double)distinct;
        Assert.True(relativeError < 0.05, $"distinct estimate {estimate} vs {distinct} (error {relativeError:P1})");
    }

    [Fact]
    public void Snapshot_OffendersAreRankedDescending()
    {
        var tracker = new StringAbuseTracker();
        for (int i = 0; i < 500; i++) tracker.Observe("a");
        for (int i = 0; i < 300; i++) tracker.Observe("b");
        for (int i = 0; i < 100; i++) tracker.Observe("c");

        AbuseReport<string> report = tracker.Snapshot(3);
        Assert.Equal(new[] { "a", "b", "c" }, report.Offenders.Select(o => o.Key).ToArray());
        Assert.True(report.Offenders[0].EstimatedCount >= report.Offenders[1].EstimatedCount);
        Assert.True(report.Offenders[1].EstimatedCount >= report.Offenders[2].EstimatedCount);
    }

    [Fact]
    public void Merge_CombinesBothStreams()
    {
        var a = new StringAbuseTracker();
        var b = new StringAbuseTracker();

        for (int i = 0; i < 400; i++) a.Observe("shared");
        for (int i = 0; i < 100; i++) a.Observe("only-a");
        for (int i = 0; i < 600; i++) b.Observe("shared");
        for (int i = 0; i < 200; i++) b.Observe("only-b");

        a.Merge(b);

        Assert.Equal(1300, a.TotalObservations);
        Assert.True(a.EstimateCount("shared") >= 1000, $"merged 'shared' estimate {a.EstimateCount("shared")} < 1000");
        Assert.True(a.EstimateCount("only-b") >= 200);

        AbuseReport<string> report = a.Snapshot(3);
        Assert.Equal("shared", report.Offenders[0].Key);
        // The reported offender count must not underestimate the true union frequency, even though the merged
        // Space-Saving count alone could: it is lifted to the exactly-merged Count-Min estimate.
        Assert.True(report.Offenders[0].EstimatedCount >= 1000,
            $"merged offender count {report.Offenders[0].EstimatedCount} underestimated true 1000");
    }

    [Fact]
    public void Merge_ShouldKeepTheOffenderErrorBound_WhenTheOtherSideOverestimates()
    {
        // With one monitor, "b" evicts "a" and inherits its count as error: b is reported as (2, err 1), true count 1.
        // Merge used to re-observe b's upper bound of 2 as if it had happened, reporting (2, err 0) — a range of
        // exactly [2, 2] that excludes the truth.
        var options = new AbuseTrackerOptions { OffenderCapacity = 1, TrackFirstSeen = false };
        var source = new StringAbuseTracker(options);
        source.Observe("a");
        source.Observe("b");
        var merged = new StringAbuseTracker(options);

        merged.Merge(source);

        Offender<string> b = Assert.Single(merged.Snapshot(1).Offenders);
        Assert.Equal("b", b.Key);
        Assert.InRange(1, b.EstimatedCount - b.Error, b.EstimatedCount);
    }

    [Fact]
    public void Snapshot_ShouldTruncateByTheReportedEstimate_WhenAMergeLoweredAnOffenderCount()
    {
        // "attacker" loses its monitor and comes back as (110, err 50), so the merge re-observes only 60 of it: fewer
        // than "y" and "z", though its rate estimate still ranks it first (#748).
        var options = new AbuseTrackerOptions { OffenderCapacity = 3, TrackFirstSeen = false };
        var source = new StringAbuseTracker(options);
        foreach ((string key, int times) in new[] { ("attacker", 50), ("x", 60), ("z", 61), ("y", 70), ("attacker", 60) })
        {
            for (int i = 0; i < times; i++)
                source.Observe(key);
        }

        var merged = new StringAbuseTracker(options);
        merged.Merge(source);

        Offender<string> top = Assert.Single(merged.Snapshot(1).Offenders);
        Assert.Equal("attacker", top.Key);
        Assert.InRange(110, top.EstimatedCount - top.Error, top.EstimatedCount);
        Assert.Equal(new[] { "attacker", "y" }, merged.Snapshot(2).Offenders.Select(o => o.Key));

        // Cut to size, not a window over all three, which would keep the omitted key alive with the report.
        Assert.Equal(2, Assert.IsType<Offender<string>[]>(merged.Snapshot(2).Offenders).Length);

        Assert.Equal(new[] { "attacker", "y", "z" }, merged.Snapshot(3).Offenders.Select(o => o.Key));
    }

    [Fact]
    public void Snapshot_ShouldTruncateByTheReportedEstimate_WhenTheRateSketchOverestimates()
    {
        // No merge here: a rate sketch this coarse is full of collisions, and each one lifts a reported estimate above
        // the offender sketch's own count.
        var tracker = new AbuseTracker<int, Int32WangNaiveHasher>(
            new AbuseTrackerOptions { RateEpsilon = 0.2, RateConfidence = 0.5, TrackFirstSeen = false });
        for (int key = 0; key < 60; key++)
        {
            for (int i = 0; i <= key; i++)
                tracker.Observe(key);
        }

        Offender<int>[] all = tracker.Snapshot(int.MaxValue).Offenders.ToArray();

        Assert.Equal(60, all.Length);
        Assert.Equal(all.Select(o => o.EstimatedCount).OrderDescending(), all.Select(o => o.EstimatedCount));
        for (int topN = 0; topN <= all.Length; topN++)
            Assert.Equal(all.Take(topN), tracker.Snapshot(topN).Offenders);
    }

    [Fact]
    public void Merge_ShouldStillMerge_AnOffenderWhoseSaturatedCountEqualsItsError()
    {
        // Doubling "a" by self-merge saturates its count at long.MaxValue; "b" then evicts it and inherits that count
        // as its error, so b's Count - Error is 0. Re-observing a weight of 0 would throw from TopKSketch.Add.
        var options = new AbuseTrackerOptions { OffenderCapacity = 1, TrackFirstSeen = false };
        var saturated = new StringAbuseTracker(options);
        saturated.Observe("a");
        for (int i = 0; i < 64; i++)
            saturated.Merge(saturated);
        saturated.Observe("b");
        var merged = new StringAbuseTracker(options);

        merged.Merge(saturated);

        Offender<string> b = Assert.Single(merged.Snapshot(1).Offenders);
        Assert.Equal("b", b.Key);
        Assert.InRange(1, b.EstimatedCount - b.Error, b.EstimatedCount);
    }

    [Fact]
    public void Merge_ShouldSaturateTotalObservations_InsteadOfWrappingNegative()
    {
        // 63 self-merges double one observation to 2^63, one past long.MaxValue: an unchecked sum wraps the total
        // to long.MinValue while the rate sketch it bounds sits saturated at long.MaxValue.
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions { TrackFirstSeen = false });
        tracker.Observe("a");
        for (int i = 0; i < 63; i++)
            tracker.Merge(tracker);

        Assert.Equal(long.MaxValue, tracker.TotalObservations);
        Assert.Equal(long.MaxValue, tracker.EstimateCount("a"));

        tracker.Merge(tracker);

        Assert.Equal(long.MaxValue, tracker.TotalObservations);
        Assert.Equal(long.MaxValue, tracker.Snapshot(1).TotalObservations);
    }

    [Fact]
    public void Observe_ShouldSaturateTotalObservations_OnceTheTotalReachesLongMaxValue()
    {
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions { TrackFirstSeen = false });
        tracker.Observe("a");
        for (int i = 0; i < 63; i++)
            tracker.Merge(tracker);

        tracker.Observe("b");

        Assert.Equal(long.MaxValue, tracker.TotalObservations);
    }

    [Fact]
    public void Merge_ShouldReportRangesThatContainEveryOffendersTrueCount()
    {
        var options = new AbuseTrackerOptions { OffenderCapacity = 64, TrackFirstSeen = false };
        var a = new StringAbuseTracker(options);
        var b = new StringAbuseTracker(options);
        var truth = new Dictionary<string, long>();
        var random = new Random(1);
        for (int i = 0; i < 20_000; i++)
        {
            string key = random.Next(4) == 0 ? $"hot-{random.Next(8)}" : $"cold-{random.Next(2_000)}";
            truth[key] = truth.GetValueOrDefault(key) + 1;
            ((i & 1) == 0 ? a : b).Observe(key);
        }

        a.Merge(b);

        AbuseReport<string> report = a.Snapshot(64);
        foreach (Offender<string> offender in report.Offenders)
            Assert.InRange(truth[offender.Key], offender.EstimatedCount - offender.Error, offender.EstimatedCount);

        // Merging the lower bound must not cost detection: the eight hot keys still lead the report.
        Assert.All(report.Offenders.Take(8), offender => Assert.StartsWith("hot-", offender.Key));
    }

    [Fact]
    public void Merge_MismatchedFirstSeenSetting_Throws()
    {
        var withBloom = new StringAbuseTracker(new AbuseTrackerOptions { TrackFirstSeen = true });
        var withoutBloom = new StringAbuseTracker(new AbuseTrackerOptions { TrackFirstSeen = false });

        Assert.Throws<ArgumentException>(() => withBloom.Merge(withoutBloom));
    }

    [Fact]
    public void Clear_ResetsEverything()
    {
        var tracker = new StringAbuseTracker();
        for (int i = 0; i < 100; i++) tracker.Observe("x");

        tracker.Clear();

        Assert.Equal(0, tracker.TotalObservations);
        Assert.Equal(0, tracker.EstimateCount("x"));
        Assert.Empty(tracker.Snapshot(5).Offenders);
        Assert.True(tracker.Observe("x").IsFirstSeen);
    }

    [Fact]
    public void HasProbablySeen_WhenDisabled_Throws()
    {
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions { TrackFirstSeen = false });
        tracker.Observe("x");
        Assert.Throws<InvalidOperationException>(() => tracker.HasProbablySeen("x"));
    }

    [Fact]
    public void HasProbablySeen_NoFalseNegatives()
    {
        var tracker = new StringAbuseTracker();
        tracker.Observe("known");
        Assert.True(tracker.HasProbablySeen("known"));
        // A never-observed key has no false negative: it must report not-seen (bar the small FP rate; this
        // specific key is chosen to be clearly absent).
        Assert.False(tracker.HasProbablySeen("definitely-never-observed-xyz"));
    }

    [Fact]
    public void Constructor_InvalidRateConfidence_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StringAbuseTracker(new AbuseTrackerOptions { RateConfidence = 1.0 }));
    }

    [Fact]
    public void Snapshot_NegativeTopN_Throws()
    {
        var tracker = new StringAbuseTracker();
        Assert.Throws<ArgumentOutOfRangeException>(() => tracker.Snapshot(-1));
    }

    [Fact]
    public void Works_WithIntegerKeys()
    {
        var tracker = new AbuseTracker<long, Int64WangNaiveHasher>();
        for (int i = 0; i < 200; i++) tracker.Observe(42L);
        for (int i = 0; i < 50; i++) tracker.Observe(7L);

        AbuseReport<long> report = tracker.Snapshot(2);
        Assert.Equal(42L, report.Offenders[0].Key);
        Assert.True(report.Offenders[0].EstimatedCount >= 200);
    }
}
