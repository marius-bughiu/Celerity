namespace Celerity.Sentinel.Tests;

/// <summary>
/// Pins every knob on <see cref="AbuseTrackerOptions"/> — both the values it rejects and the behaviour it
/// selects — so a mis-wired option cannot ship behind a green build.
/// </summary>
/// <remarks>
/// <para>
/// The 100% line/branch gate cannot catch a mis-wired option here: <see cref="AbuseTracker{TKey, THasher}"/>'s
/// constructor reads every option on the default path and passes it straight into a sketch constructor, so
/// each line executes on any test that builds a tracker. Coverage therefore stays green whether the option
/// reaches the right sketch or not — which is the wiring these tests exist to check. The sketches themselves are
/// correct in isolation and separately covered by the <c>Celerity.Collections</c> suites, so nothing here
/// re-tests Count-Min, Space-Saving, HyperLogLog or Bloom internals: each test varies one knob and asserts the
/// tracker's own observable output moves in the documented direction.
/// </para>
/// <para>
/// The invalid-value tests assert the exception <em>type</em> that <see cref="AbuseTracker{TKey, THasher}"/>'s
/// constructor documents, and that it is reported against <c>options</c> with the offending option named in the
/// message (#515). Before that fix only <c>RateConfidence</c> was validated by the tracker itself; every other
/// knob was rejected downstream by the sketch it sizes, under a parameter name — <c>epsilon</c>,
/// <c>capacity</c>, <c>expectedItems</c> — that the caller never passed.
/// </para>
/// </remarks>
public class AbuseTrackerOptionsTests
{
    // ---------------------------------------------------------------------------------------------------
    // Validation: every knob rejects what the documentation says it rejects.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    [InlineData(-0.5d)]
    [InlineData(2d)]
    [InlineData(double.NaN)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenRateEpsilonIsOutsideTheUnitInterval(double epsilon) =>
        AssertRejected(new AbuseTrackerOptions { RateEpsilon = epsilon }, nameof(AbuseTrackerOptions.RateEpsilon));

    [Fact]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenFirstSeenFilterWouldExceedItsBitCeiling()
    {
        // Regression for #507: ExpectedDistinctKeys is passed straight to the Bloom filter, which used to
        // clamp its bit array silently and overshoot FirstSeenFalsePositiveRate. It is now rejected — and since
        // #515, against `options` with both knobs that size the filter named, not the filter's `expectedItems`.
        var ex = AssertRejected(
            new AbuseTrackerOptions
            {
                TrackFirstSeen = true,
                ExpectedDistinctKeys = 50_000_000,
                FirstSeenFalsePositiveRate = 1e-6,
            },
            nameof(AbuseTrackerOptions.ExpectedDistinctKeys));
        Assert.Contains(nameof(AbuseTrackerOptions.FirstSeenFalsePositiveRate), ex.Message);
    }

    [Fact]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenRateEpsilonDemandsAnOversizedCounterGrid()
    {
        // 1e-9 is inside (0, 1), so the range check passes — but a relative error that small asks for more
        // Count-Min counters than the sketch will allocate. This is one of the two rejections that is not a
        // simple range test, and the only reason a caller sees it is that RateEpsilon sizes the grid.
        // A single row is already too wide, so the message must not suggest lowering RateConfidence.
        var ex = AssertRejected(new AbuseTrackerOptions { RateEpsilon = 1e-9 }, nameof(AbuseTrackerOptions.RateEpsilon));
        Assert.DoesNotContain(nameof(AbuseTrackerOptions.RateConfidence), ex.Message);
    }

    [Fact]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenRateConfidenceDeepensAnOversizedCounterGrid()
    {
        // The other half of the grid ceiling: 1e-7 fits at the default confidence (5 rows of 2^25 counters,
        // well under 2^30), but a confidence this close to 1 asks for ceil(ln(1e15)) = 35 rows of the same width.
        // Count-Min reports that against its `delta`, which is a name the caller never set — both knobs that size
        // the grid are named instead.
        AbuseTrackerOptions options = new() { RateEpsilon = 1e-7, RateConfidence = 1d - 1e-15 };

        var ex = AssertRejected(options, nameof(AbuseTrackerOptions.RateConfidence));
        Assert.Contains(nameof(AbuseTrackerOptions.RateEpsilon), ex.Message);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    [InlineData(-0.5d)]
    [InlineData(2d)]
    [InlineData(double.NaN)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenRateConfidenceIsOutsideTheUnitInterval(double confidence) =>
        // NaN included: it must be reported against `options`, not against the Count-Min `delta` it would
        // otherwise reach.
        AssertRejected(new AbuseTrackerOptions { RateConfidence = confidence }, nameof(AbuseTrackerOptions.RateConfidence));

    [Theory]
    [InlineData(1e-17)]
    [InlineData(5.5511151231257827E-17)] // exactly 2^-54: 1 - c is a tie, and rounds to even, which is 1
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenOneMinusRateConfidenceRoundsToOne(double confidence)
    {
        // Regression for #515: these are inside (0, 1), which the docs used to call valid, but the Count-Min delta
        // 1 - c rounds to exactly 1.0 and the sketch rejected it under the name `delta`.
        Assert.Equal(1d, 1d - confidence);
        AssertRejected(new AbuseTrackerOptions { RateConfidence = confidence }, nameof(AbuseTrackerOptions.RateConfidence));
    }

    [Fact]
    public void Constructor_ShouldAcceptRateConfidence_JustAboveTheRoundingFloor()
    {
        // The next double above 2^-54 is the smallest confidence whose delta is below 1, so the floor is exact.
        double confidence = Math.BitIncrement(Math.ScaleB(1d, -54));
        Assert.True(1d - confidence < 1d);

        var tracker = new StringAbuseTracker(new AbuseTrackerOptions { RateConfidence = confidence });
        Assert.Equal(1, tracker.Observe("k").EstimatedCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenOffenderCapacityIsNotPositive(int capacity) =>
        AssertRejected(new AbuseTrackerOptions { OffenderCapacity = capacity }, nameof(AbuseTrackerOptions.OffenderCapacity));

    [Theory]
    [InlineData(805_306_369)]
    [InlineData(int.MaxValue)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenOffenderCapacityIsAboveTheSketchMaximum(int capacity) =>
        // Regression for #733: TopKSketch rejects these before allocating, but under its own name `capacity`.
        AssertRejected(new AbuseTrackerOptions { OffenderCapacity = capacity }, nameof(AbuseTrackerOptions.OffenderCapacity));

    [Fact]
    public void OffenderCapacityCeiling_ShouldMatchTheTopKSketchCeiling()
    {
        // The tracker restates TopKSketch's private ceiling, so pin both to the same value. A sketch that large takes
        // tens of gigabytes, so neither side can be checked by building one.
        const int Ceiling = 805_306_368;

        var rejected = Assert.Throws<ArgumentOutOfRangeException>(() => new TopKSketch<string, StringXxHash3Hasher>(Ceiling + 1));
        Assert.Equal("capacity", rejected.ParamName);
        Assert.Contains($"{Ceiling}", rejected.Message);

        // The tracker checks its options in order and before it allocates, so a bad DistinctPrecision is reported only
        // when the OffenderCapacity ahead of it was accepted.
        var ex = AssertRejected(
            new AbuseTrackerOptions { OffenderCapacity = Ceiling, DistinctPrecision = 0 },
            nameof(AbuseTrackerOptions.DistinctPrecision));
        Assert.DoesNotContain(nameof(AbuseTrackerOptions.OffenderCapacity), ex.Message);
    }

    [Theory]
    [InlineData(HyperLogLog<string, StringXxHash3Hasher>.MinPrecision - 1)]
    [InlineData(HyperLogLog<string, StringXxHash3Hasher>.MaxPrecision + 1)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenDistinctPrecisionIsOutsideTheSupportedRange(int precision) =>
        AssertRejected(new AbuseTrackerOptions { DistinctPrecision = precision }, nameof(AbuseTrackerOptions.DistinctPrecision));

    [Theory]
    [InlineData(HyperLogLog<string, StringXxHash3Hasher>.MinPrecision)]
    [InlineData(HyperLogLog<string, StringXxHash3Hasher>.MaxPrecision)]
    public void Constructor_ShouldAcceptDistinctPrecision_AtEitherEndOfTheSupportedRange(int precision) =>
        // The tracker now checks the range itself, so pin that its bounds are inclusive, as HyperLogLog's are.
        Assert.Equal(1, new StringAbuseTracker(new AbuseTrackerOptions { DistinctPrecision = precision }).Observe("k").EstimatedCount);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenExpectedDistinctKeysIsNotPositive(int expectedDistinctKeys) =>
        AssertRejected(
            new AbuseTrackerOptions { TrackFirstSeen = true, ExpectedDistinctKeys = expectedDistinctKeys },
            nameof(AbuseTrackerOptions.ExpectedDistinctKeys));

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    [InlineData(-0.5d)]
    [InlineData(2d)]
    [InlineData(double.NaN)]
    public void Constructor_ShouldThrowArgumentOutOfRange_WhenFirstSeenFalsePositiveRateIsOutsideTheUnitInterval(double rate) =>
        AssertRejected(
            new AbuseTrackerOptions { TrackFirstSeen = true, FirstSeenFalsePositiveRate = rate },
            nameof(AbuseTrackerOptions.FirstSeenFalsePositiveRate));

    [Fact]
    public void StripedConstructor_ShouldReportAnInvalidOptionAgainstOptions()
    {
        // The striped tracker builds its lanes from the same options, so it surfaces the same rejection.
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new StringStripedAbuseTracker(2, new AbuseTrackerOptions { OffenderCapacity = 0 }));
        Assert.Equal("options", ex.ParamName);
        Assert.Contains(nameof(AbuseTrackerOptions.OffenderCapacity), ex.Message);
    }

    [Fact]
    public void Constructor_ShouldIgnoreTheFirstSeenKnobs_WhenTrackFirstSeenIsFalse()
    {
        // Both knobs are documented as ignored when the filter is off. With no filter to size, values that
        // would otherwise be rejected must not be looked at at all.
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions
        {
            TrackFirstSeen = false,
            ExpectedDistinctKeys = -1,
            FirstSeenFalsePositiveRate = 2d,
        });

        Assert.False(tracker.TracksFirstSeen);
        Assert.Equal(1, tracker.Observe("k").EstimatedCount);
    }

    [Fact]
    public void Constructor_ShouldAcceptEveryKnobAtOnce_WhenAllAreValidAndNonDefault()
    {
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions
        {
            RateEpsilon = 0.01,
            RateConfidence = 0.95,
            OffenderCapacity = 32,
            DistinctPrecision = 12,
            TrackFirstSeen = true,
            ExpectedDistinctKeys = 4_096,
            FirstSeenFalsePositiveRate = 0.05,
        });

        Assert.True(tracker.TracksFirstSeen);
        Assert.True(tracker.Observe("k").IsFirstSeen);
        Assert.False(tracker.Observe("k").IsFirstSeen);
    }

    // ---------------------------------------------------------------------------------------------------
    // Wiring: each knob reaches the sketch it is documented to size.
    // ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    public void Snapshot_ShouldMonitorExactlyOffenderCapacityKeys_WhenTheStreamHasMoreDistinctKeys(int capacity)
    {
        // Space-Saving monitors k keys and no more, so the report length is the knob itself: at the default
        // capacity of 128 a tracker that ignored the option would report all 32 keys in the stream.
        AbuseReport<string> report = FrequencyGradient(capacity).Snapshot(GradientKeys * 2);

        Assert.Equal(capacity, report.Offenders.Count);
    }

    [Fact]
    public void Snapshot_ShouldRetainMidTierOffenders_WhenOffenderCapacityIsLarger()
    {
        // The same stream through a 4-key and a 64-key tracker: both keep the heaviest key, only the larger
        // still knows about the middle of the distribution.
        AbuseReport<string> small = FrequencyGradient(4).Snapshot(GradientKeys * 2);
        AbuseReport<string> large = FrequencyGradient(64).Snapshot(GradientKeys * 2);

        // Presence, not position: descending order is Snapshot's own contract and is pinned by
        // AbuseTrackerTests.Snapshot_OffendersAreRankedDescending. What OffenderCapacity decides is which
        // keys are still monitored at all.
        Assert.Contains(small.Offenders, o => o.Key == GradientKey(0));
        Assert.Contains(large.Offenders, o => o.Key == GradientKey(0));

        string midTier = GradientKey(GradientKeys / 2);
        Assert.DoesNotContain(small.Offenders, o => o.Key == midTier);
        Assert.Contains(large.Offenders, o => o.Key == midTier);
    }

    [Fact]
    public void Snapshot_ShouldStillSurfaceAKeyAboveTheFrequencyThreshold_WhenOffenderCapacityIsTiny()
    {
        // The package's headline guarantee, at a capacity a caller would only pick to make it bite: a key
        // whose true frequency exceeds TotalObservations / OffenderCapacity cannot be missed, however many
        // distinct keys wash through the four monitored slots.
        const int capacity = 4;
        const int rotating = 10_000;
        var tracker = new StringAbuseTracker(
            new AbuseTrackerOptions { OffenderCapacity = capacity, TrackFirstSeen = false });

        for (int i = 0; i < rotating; i++)
        {
            tracker.Observe($"rotating-{i}");
            if (i % 2 == 0)
                tracker.Observe("attacker");
        }

        long attackerHits = rotating / 2;
        Assert.True(attackerHits > tracker.TotalObservations / (double)capacity,
            "the test stream must put the attacker above the Space-Saving threshold");

        // The guarantee is that the key cannot be *missed*, so that is what is asserted — not the rank it
        // lands at, which Snapshot decides from the (never-underestimated) Count-Min lift.
        AbuseReport<string> report = tracker.Snapshot(capacity);
        Offender<string> attacker = Assert.Single(report.Offenders, o => o.Key == "attacker");
        Assert.True(attacker.EstimatedCount >= attackerHits,
            $"offender estimate {attacker.EstimatedCount} underestimated the true {attackerHits}");
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    public void Snapshot_ShouldStillSurfaceAKeyAboveTheRaisedLimit_WhenTrackersWereMerged(int levels, bool sameCapacity)
    {
        // One tracker can leave out a key of up to TotalObservations / OffenderCapacity. A merge takes over only what
        // the other tracker still monitors, so it can lose as much of a key as the other could have left out. With one
        // capacity for all, that adds up to the same limit once more for every level of merging.
        int aboveTheLimit = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            int capacity = random.Next(levels + 2, 12);
            var truth = new Dictionary<string, long>();
            double lostInMerges = 0;

            (StringAbuseTracker Tracker, int Capacity) Build(int level)
            {
                int own = sameCapacity ? capacity : random.Next(1, 40);
                var tracker = new StringAbuseTracker(new AbuseTrackerOptions
                {
                    OffenderCapacity = own,
                    RateEpsilon = 0.01,
                    DistinctPrecision = 4,
                    TrackFirstSeen = false,
                });

                if (level == 0)
                {
                    for (int i = random.Next(1, 60); i > 0; i--)
                    {
                        string key = random.Next(2) == 0 ? "hot" : $"cold-{random.Next(1_000)}";
                        truth[key] = truth.GetValueOrDefault(key) + 1;
                        tracker.Observe(key);
                    }
                }
                else
                {
                    for (int lane = random.Next(2, 5); lane > 0; lane--)
                    {
                        (StringAbuseTracker other, int otherCapacity) = Build(level - 1);
                        lostInMerges += other.TotalObservations / (double)otherCapacity;
                        tracker.Merge(other);
                    }
                }

                return (tracker, own);
            }

            (StringAbuseTracker merged, int mergedCapacity) = Build(levels);
            double limit = merged.TotalObservations / (double)mergedCapacity;
            if (sameCapacity)
                Assert.Equal(levels * limit, lostInMerges, tolerance: 1e-6);
            limit += lostInMerges;

            HashSet<string> reported = merged.Snapshot(mergedCapacity).Offenders.Select(o => o.Key).ToHashSet();
            foreach ((string key, long count) in truth)
            {
                if (count <= limit + 1e-6)
                    continue;

                aboveTheLimit++;
                Assert.Contains(key, reported);
            }
        }

        Assert.True(aboveTheLimit > 100, $"only {aboveTheLimit} keys were above the limit");
    }

    [Fact]
    public void EstimateDistinctKeys_ShouldBeMoreAccurate_WhenDistinctPrecisionIsHigher()
    {
        // HyperLogLog's error falls as 1.04 / sqrt(2^precision) — in expectation. A single run is not monotone
        // across neighbouring precisions (8, 10 and 14 all land within a percent of each other on this
        // stream), so the assertion compares the two ends of the supported range, where the gap is three
        // orders of magnitude and not a coin flip.
        //
        // The band on the fine end comes from that curve — the one AbuseTrackerOptions.DistinctPrecision
        // documents — rather than from what this stream happens to measure, so it tracks the contract instead
        // of a snapshot of the implementation, and it is generous: three times the standard error.
        //
        // There is deliberately no floor on the coarse end. 1.04 / sqrt(16) is a *standard error*, not a
        // bound, so a single 16-register estimate is free to land anywhere around the truth — including on
        // top of it, by luck. Asserting that the coarse arm is genuinely coarse would be asserting that luck,
        // and a change to the hasher could flip it with nothing actually wrong. What the wiring needs is that
        // the two arms differ at all: were the option ignored, both trackers would be built at the same
        // precision and return the identical estimate, so `fine < coarse` is false — which is what the
        // mutation check confirms.
        const int distinct = 20_000;
        const int coarsePrecision = HyperLogLog<string, StringXxHash3Hasher>.MinPrecision;
        const int finePrecision = HyperLogLog<string, StringXxHash3Hasher>.MaxPrecision;

        double coarse = DistinctError(coarsePrecision, distinct);
        double fine = DistinctError(finePrecision, distinct);

        Assert.True(fine < coarse,
            $"precision did not tighten the estimate: {Registers(coarsePrecision)} registers {coarse:P2} off, "
            + $"{Registers(finePrecision)} registers {fine:P2} off");
        Assert.True(fine < 3 * StandardError(finePrecision),
            $"{Registers(finePrecision)} registers were {fine:P2} off, against a {StandardError(finePrecision):P2} standard error");
    }

    [Fact]
    public void EstimateCount_ShouldOverestimateLess_WhenRateEpsilonIsNarrower()
    {
        // One key observed once, buried under a flood of distinct keys. Count-Min never underestimates, so the
        // whole difference between the two trackers is collision noise from the row width RateEpsilon buys.
        //
        // The epsilon bound below holds with probability 1 - delta, not always — delta here is the default
        // RateConfidence's 0.01. It is asserted anyway, because it is the only assertion that catches a
        // *narrow* tracker built wide (the wide/narrow comparison alone passes if both are wide), and the
        // stream leaves it far from the edge: the narrow arm measures 1 against a bound of 3, the wide arm
        // 6,209 against 10,001.
        const int noise = 20_000;
        const double wideEpsilon = 0.5;
        const double narrowEpsilon = 0.0001;
        long total = noise + 1;

        long wide = RareKeyEstimate(wideEpsilon, noise);
        long narrow = RareKeyEstimate(narrowEpsilon, noise);

        Assert.True(wide >= 1, "Count-Min underestimated the rare key");
        Assert.True(narrow >= 1, "Count-Min underestimated the rare key");
        Assert.True(wide <= 1 + (wideEpsilon * total), $"estimate {wide} exceeded the epsilon bound");
        Assert.True(narrow <= 1 + (narrowEpsilon * total), $"estimate {narrow} exceeded the epsilon bound");

        // The wiring proof: the wide tracker blows through the narrow tracker's bound, so the two really are
        // sized by the knob rather than both by the default.
        Assert.True(wide > 1 + (narrowEpsilon * total), $"the wide sketch was as tight as the narrow one ({wide})");
    }

    [Fact]
    public void Observe_ShouldStopReportingNewKeysAsFirstSeen_WhenExpectedDistinctKeysIsUndersized()
    {
        // A Bloom filter sized for eight keys saturates almost immediately: past its capacity everything reads
        // as already seen. Sized for the stream, the same keys are all correctly new.
        const int fresh = 500;

        Assert.True(FalseSeenCount(expectedDistinctKeys: 8, fresh) > fresh / 2,
            "an eight-key filter should have saturated long before the 500th distinct key");
        Assert.Equal(0, FalseSeenCount(expectedDistinctKeys: 1_000_000, fresh));
    }

    [Fact]
    public void Observe_ShouldReportFewerFalseSeens_WhenFirstSeenFalsePositiveRateIsStricter()
    {
        // Same filter capacity, same stream: only the target false-positive rate differs, and it decides how
        // many bits the filter buys per key.
        const int fresh = 200;

        int lax = FalseSeenCount(expectedDistinctKeys: fresh, fresh, falsePositiveRate: 0.5);
        int strict = FalseSeenCount(expectedDistinctKeys: fresh, fresh, falsePositiveRate: 0.0001);

        Assert.True(lax > 0, "a 50% target rate produced no false 'already seen' at all");
        Assert.True(strict < lax, $"strict rate reported {strict} false seens, lax reported {lax}");
    }

    [Fact]
    public void Merge_ShouldThrowArgumentException_WhenTheOptionsProduceDifferentSketchGeometry()
    {
        // AbuseTrackerOptions documents that two trackers must be built with equal options to merge. The
        // first-seen mismatch is checked by AbuseTracker itself; these four are caught by the sketches they
        // size, which is the rest of that contract.
        //
        // OffenderCapacity is deliberately not in this list: Space-Saving has no exact merge, so Merge
        // re-observes the other tracker's monitored offenders instead of combining arrays, and that works
        // whatever capacity either side was built with. Asserting either outcome for it would pin a
        // behaviour the documentation does not promise.
        AssertMergeRejects(new AbuseTrackerOptions { RateEpsilon = 0.01 });
        AssertMergeRejects(new AbuseTrackerOptions { RateConfidence = 0.5 });
        AssertMergeRejects(new AbuseTrackerOptions { DistinctPrecision = 10 });
        AssertMergeRejects(new AbuseTrackerOptions { ExpectedDistinctKeys = 4_096 });

        static void AssertMergeRejects(AbuseTrackerOptions other)
        {
            var baseline = new StringAbuseTracker();
            Assert.Throws<ArgumentException>(() => baseline.Merge(new StringAbuseTracker(other)));
        }
    }

    [Fact]
    public void Merge_ShouldLeaveThisTrackerUntouched_WhenItRejectsTheOtherSide()
    {
        // Regression for #458: every sketch-geometry incompatibility used to be found by the sketch being merged at
        // that moment, after the sketches ahead of it had already been summed in. A caller who caught the
        // ArgumentException — rolling an options change across a fleet, say — was left with a tracker whose rate
        // estimates no longer matched its own TotalObservations, with no signal and Clear() the only way back.
        // The TrackFirstSeen row is the exception and is here as a guard, not a regression: that mismatch was
        // always rejected up front, and this asserts it stays that way now the geometry checks sit beside it.
        AssertMergeChangesNothing(new AbuseTrackerOptions { RateEpsilon = 0.01 });             // rate width
        AssertMergeChangesNothing(new AbuseTrackerOptions { RateConfidence = 0.5 });           // rate depth only
        AssertMergeChangesNothing(new AbuseTrackerOptions { DistinctPrecision = 10 });
        AssertMergeChangesNothing(new AbuseTrackerOptions { ExpectedDistinctKeys = 4_096 });   // first-seen bits
        AssertMergeChangesNothing(new AbuseTrackerOptions { FirstSeenFalsePositiveRate = 0.2 });
        AssertMergeChangesNothing(new AbuseTrackerOptions { TrackFirstSeen = false });         // the setting check

        static void AssertMergeChangesNothing(AbuseTrackerOptions other)
        {
            var baseline = new StringAbuseTracker();
            baseline.Observe("a");

            var incompatible = new StringAbuseTracker(other);
            incompatible.Observe("a");
            incompatible.Observe("a");
            incompatible.Observe("b");

            Assert.Throws<ArgumentException>(() => baseline.Merge(incompatible));

            Assert.Equal(1, baseline.TotalObservations);
            Assert.Equal(1, baseline.EstimateCount("a"));
            Assert.Equal(0, baseline.EstimateCount("b"));
            Assert.Equal(1, baseline.EstimateDistinctKeys());
            Assert.False(baseline.HasProbablySeen("b"));

            Offender<string> only = Assert.Single(baseline.Snapshot(10).Offenders);
            Assert.Equal("a", only.Key);
            Assert.Equal(1, only.EstimatedCount);
        }
    }

    [Fact]
    public void Merge_ShouldReject_WhenOnlyTheFirstSeenHashCountDiffers()
    {
        // The Bloom filter rounds its bit count up to a power of two, so two nearby ExpectedDistinctKeys share a
        // BitCount and still disagree on HashCount = round((m / n)·ln 2): at the default 1% rate both 1,000 and
        // 1,200 size to 16,384 bits, with 11 hash functions against 9. Bit count alone cannot see that mismatch,
        // and merging under it would read every element back through the wrong number of probes.
        var baseline = new StringAbuseTracker(new AbuseTrackerOptions { ExpectedDistinctKeys = 1_000 });
        baseline.Observe("a");
        var incompatible = new StringAbuseTracker(new AbuseTrackerOptions { ExpectedDistinctKeys = 1_200 });
        incompatible.Observe("b");

        Assert.Throws<ArgumentException>(() => baseline.Merge(incompatible));

        Assert.Equal(1, baseline.TotalObservations);
        Assert.Equal(0, baseline.EstimateCount("b"));
        Assert.False(baseline.HasProbablySeen("b"));
    }

    // ---------------------------------------------------------------------------------------------------
    // Helpers.
    // ---------------------------------------------------------------------------------------------------

    private const int GradientKeys = 32;

    /// <summary>
    /// Asserts the tracker rejects <paramref name="options"/> against the <c>options</c> parameter, with
    /// <paramref name="option"/> named in the message.
    /// </summary>
    private static ArgumentOutOfRangeException AssertRejected(AbuseTrackerOptions options, string option)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new StringAbuseTracker(options));
        Assert.Equal("options", ex.ParamName);
        Assert.Contains(option, ex.Message);
        return ex;
    }

    private static string GradientKey(int rank) => $"key-{rank:D2}";

    /// <summary>
    /// Feeds <see cref="GradientKeys"/> keys in strictly descending frequency, interleaved so no key arrives
    /// as one contiguous burst, into a tracker with the given offender capacity.
    /// </summary>
    private static StringAbuseTracker FrequencyGradient(int capacity)
    {
        var tracker = new StringAbuseTracker(
            new AbuseTrackerOptions { OffenderCapacity = capacity, TrackFirstSeen = false });

        for (int round = 0; round < GradientKeys * 2; round++)
            for (int rank = 0; rank < GradientKeys; rank++)
                if (round < (GradientKeys * 2) - (rank * 2))
                    tracker.Observe(GradientKey(rank));

        return tracker;
    }

    /// <summary>The register count at a precision. 64-bit, so the shift cannot overflow at any precision.</summary>
    private static long Registers(int precision) => 1L << precision;

    /// <summary>HyperLogLog's documented standard error at a precision: <c>1.04 / sqrt(2^precision)</c>.</summary>
    private static double StandardError(int precision) => 1.04 / Math.Sqrt(Registers(precision));

    private static double DistinctError(int precision, int distinct)
    {
        var tracker = new StringAbuseTracker(
            new AbuseTrackerOptions { DistinctPrecision = precision, TrackFirstSeen = false });

        for (int i = 0; i < distinct; i++)
            tracker.Observe($"key-{i}");

        return Math.Abs(tracker.EstimateDistinctKeys() - distinct) / (double)distinct;
    }

    private static long RareKeyEstimate(double epsilon, int noise)
    {
        var tracker = new StringAbuseTracker(
            new AbuseTrackerOptions { RateEpsilon = epsilon, TrackFirstSeen = false });

        for (int i = 0; i < noise; i++)
            tracker.Observe($"noise-{i}");
        tracker.Observe("rare");

        return tracker.EstimateCount("rare");
    }

    private static int FalseSeenCount(int expectedDistinctKeys, int fresh, double falsePositiveRate = 0.01)
    {
        var tracker = new StringAbuseTracker(new AbuseTrackerOptions
        {
            TrackFirstSeen = true,
            ExpectedDistinctKeys = expectedDistinctKeys,
            FirstSeenFalsePositiveRate = falsePositiveRate,
        });

        int falseSeens = 0;
        for (int i = 0; i < fresh; i++)
            if (!tracker.Observe($"fresh-{i}").IsFirstSeen)
                falseSeens++;

        return falseSeens;
    }
}
