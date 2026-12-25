namespace Celerity.Sentinel;

/// <summary>
/// Configuration for an <see cref="AbuseTracker{TKey, THasher}"/>: the accuracy / memory trade-offs of the four
/// bounded sketches it fans each observation into. Every setting sizes a fixed-memory structure, so the whole
/// tracker's footprint is a constant chosen here — it never grows with the number of distinct keys, which is
/// the property that lets it survive an attacker rotating keys where a <c>Dictionary&lt;TKey,int&gt;</c> counter
/// would grow unbounded and OOM.
/// </summary>
/// <remarks>
/// A merge combines the underlying sketches, so it needs identical geometry plus a matching first-seen setting
/// (see <see cref="AbuseTracker{TKey, THasher}.Merge"/>) — the shape these options size, not the option values
/// themselves. Constructing both trackers with equal options is the simple way to guarantee that.
/// </remarks>
public sealed class AbuseTrackerOptions
{
    /// <summary>
    /// The Count-Min rate sketch's relative error factor (<c>epsilon</c>), strictly between 0 and 1. A per-key
    /// rate estimate never underestimates and overestimates by at most <c>epsilon × TotalObservations</c>.
    /// Smaller widens the sketch (more memory, tighter estimates). Default <c>0.001</c>.
    /// </summary>
    /// <remarks>
    /// Keep it well below <c>1 / OffenderCapacity</c>. Reports are ranked by these estimates, so coarser ones can push
    /// a true heavy hitter out of a short report.
    /// </remarks>
    public double RateEpsilon { get; init; } = 0.001;

    /// <summary>
    /// The confidence that a rate estimate stays within its <see cref="RateEpsilon"/> bound, strictly between 0
    /// and 1 (the Count-Min <c>delta</c> is <c>1 − RateConfidence</c>). Higher adds rows to the sketch. Default
    /// <c>0.99</c>.
    /// </summary>
    /// <remarks>
    /// A value at or below <c>2^-54</c> (about <c>5.55e-17</c>) is rejected even though it is inside the interval:
    /// <c>1 − RateConfidence</c> rounds to exactly 1 there, which leaves the sketch no confidence to size for.
    /// </remarks>
    public double RateConfidence { get; init; } = 0.99;

    /// <summary>
    /// The number of distinct offenders the Space-Saving sketch monitors at once (<c>k</c>) — its memory is
    /// <c>O(k)</c> regardless of stream cardinality, and it never misses a key whose true frequency exceeds
    /// <c>TotalObservations / OffenderCapacity</c>. Must be between 1 and 805,306,368. Default <c>128</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Merging raises that limit, because a merge takes over only the offenders the other tracker still monitors: a
    /// key can lose up to the other tracker's own <c>TotalObservations / OffenderCapacity</c>. So the limit doubles
    /// when trackers of the same capacity that were not merged before are combined, such as the lanes of a
    /// <see cref="StripedAbuseTracker{TKey, THasher}"/>.
    /// </para>
    /// <para>
    /// If you raise the capacity, lower <see cref="RateEpsilon"/> too, for the reason given there. The limits are for a
    /// report of all <c>OffenderCapacity</c> offenders; a shorter one holds those with the highest estimates.
    /// </para>
    /// </remarks>
    public int OffenderCapacity { get; init; } = 128;

    /// <summary>
    /// The HyperLogLog precision used to estimate the distinct-key count from a fixed register array (memory is
    /// <c>2^precision</c> bytes, error ≈ <c>1.04 / sqrt(2^precision)</c>). Must be between 4 and 16. Default
    /// <c>14</c> (16&#160;KB, ≈0.8% error).
    /// </summary>
    public int DistinctPrecision { get; init; } = 14;

    /// <summary>
    /// Whether to maintain a Bloom first-seen filter so <see cref="AbuseTracker{TKey, THasher}.Observe"/> can
    /// report whether a key had never been seen before (new-key friction). Default <c>true</c>.
    /// </summary>
    /// <remarks>
    /// A Bloom filter is sized for <see cref="ExpectedDistinctKeys"/> and saturates beyond it (everything then
    /// reads as "seen"). For an unbounded stream, reset the tracker on a tumbling interval (see
    /// <see cref="AbuseTracker{TKey, THasher}.Clear"/>) to keep the first-seen signal meaningful.
    /// </remarks>
    public bool TrackFirstSeen { get; init; } = true;

    /// <summary>
    /// The number of distinct keys the first-seen Bloom filter is sized for, at least 1. Ignored when
    /// <see cref="TrackFirstSeen"/> is <c>false</c>. Default <c>1,000,000</c>.
    /// </summary>
    public int ExpectedDistinctKeys { get; init; } = 1_000_000;

    /// <summary>
    /// The target false-positive rate of the first-seen Bloom filter (the chance an actually-new key is reported
    /// as already seen), strictly between 0 and 1. Ignored when <see cref="TrackFirstSeen"/> is <c>false</c>.
    /// Default <c>0.01</c>.
    /// </summary>
    public double FirstSeenFalsePositiveRate { get; init; } = 0.01;
}
