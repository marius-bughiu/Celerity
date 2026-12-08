using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace Celerity.Collections;

/// <summary>
/// A <b>build-once, immutable</b> approximate <b>range</b>-membership filter over <see cref="ulong"/> keys: it
/// answers "may <i>any</i> key lie in <c>[low, high]</c>?" with no false negatives and a false-positive rate
/// bounded for every query, in about <c>log2(L / ε) + 4</c> bits a key, where <c>L</c> is the longest range
/// it is tuned for and <c>ε</c> its false-positive rate on a range that long.
/// </summary>
/// <remarks>
/// <para>
/// The point filters (<see cref="BloomFilter{T, THasher}"/>, <see cref="CuckooFilter{T, THasher}"/>,
/// <see cref="XorFilter{T, THasher}"/>, <see cref="BinaryFuseFilter{T, THasher}"/>) answer whether one key may
/// be present. The question a sorted run, a
/// file segment or a time-partitioned shard asks before paying for a range scan is whether any key in a
/// <i>range</i> may be: "does this segment hold a key between 1,000 and 1,063?", "did this sensor report in
/// this minute?". Probing a point filter once per value costs <c>ℓ</c> lookups for a range of <c>ℓ</c> values
/// and multiplies its false-positive rate by <c>ℓ</c>. The exact answer, a sorted <c>ulong[]</c> and a
/// lower-bound search, costs 64 bits a key, and an <see cref="EliasFanoSequence"/> of the keys about
/// <c>log2(u / n) + 4</c>, where <c>u</c> is the span the keys cover — around 48 bits a key for a million keys
/// spread over the 64-bit range.
/// </para>
/// <para>
/// <b>Construction.</b> This is the Grafite range filter of Costa, Ferragina &amp; Vinciguerra (<i>"Grafite:
/// Taming Adversarial Queries with Optimal Range Filters"</i>, SIGMOD 2024). The key space is cut into blocks of
/// <c>L</c> consecutive values (<see cref="MaxRangeLength"/>). A key's block number is hashed into a reduced
/// universe of <c>r = ⌈n · L / ε⌉</c> values, and the key's offset within its block is added on, modulo
/// <c>r</c>. The block hash is Dietzfelbinger's strongly universal multiply-shift — the top 64 bits of
/// <c>a · block + b</c> modulo <c>2^128</c>, with <c>a</c> and <c>b</c> two random 128-bit coefficients — reduced to
/// <c>[0, r)</c> by a multiply-high. Inside one block the mapping is a shift, so it keeps order and adjacency; across blocks it
/// is a hash. The <c>n</c> mapped values are sorted, deduplicated and stored in an
/// <see cref="EliasFanoSequence"/>. A query range of at most <c>L</c> values covers at most two blocks, so its
/// image is at most two runs of consecutive values (each of which may wrap past <c>r</c>), and each run is
/// answered by one successor query.
/// </para>
/// <para>
/// <b>Guarantee.</b> A false positive needs a key from some other block to land inside the query's image,
/// whose size is the query's length <c>ℓ</c>. The multiply-shift family is pairwise independent, so over a
/// random choice of <c>a</c> and <c>b</c> the 64-bit hashes of two distinct blocks are independent and
/// uniform; the reduction to <c>[0, r)</c> gives each residue at most <c>2^64 / r + 1</c> of them. For any
/// range of <c>ℓ ≤ L</c> values the false-positive probability is therefore at most
/// <c>ℓ · n · (1 / r + 2^-64) ≤ ℓ · ε / L + ℓ · n / 2^64</c> — <see cref="FalsePositiveRate"/> on a range of
/// <c>L</c> values and <c>ε / L</c> on a single key, up to a second term below <c>2^-30</c> whenever
/// <c>n · L</c> is below <c>2^34</c>. The bound holds <b>whatever the queries look like</b>, including the
/// correlated shape that breaks prefix-based range filters — a range starting just past a stored key —
/// because the probability is over the hash, not over the query distribution. It assumes the queries do not
/// depend on <c>a</c> and <c>b</c>. By default they are drawn from <see cref="System.Security.Cryptography.RandomNumberGenerator"/>,
/// uniform and unknown to whoever chooses the queries, which is exactly the premise of the proof. Passing a
/// <c>seed</c> instead expands it into <c>a</c> and <c>b</c> with SplitMix64, which makes the filter
/// reproducible but draws the coefficients from only <c>2^64</c> possibilities, so they are pseudo-random and
/// the bound is then a heuristic rather than a theorem — measured rates match it, but do not pass a seed when
/// an adversary chooses the queries.
/// </para>
/// <para>
/// <b>Exact mode.</b> When the keys span no more than <c>r</c> values, storing each key's distance from the
/// smallest key costs no more than storing its hash, so the filter does that instead and every answer is exact,
/// for ranges of any length (<see cref="IsExact"/>). This is the dense case — keys on average less than
/// <c>L / ε</c> apart — where a filter has nothing to win.
/// </para>
/// <para>
/// <b>Longer ranges.</b> The smallest and largest key are kept exactly, so a range that misses
/// <c>[min, max]</c> is always answered <c>false</c>, and one that overlaps it is clipped to it first. A
/// clipped range longer than <see cref="MaxRangeLength"/> spans more than two blocks and is answered
/// <c>true</c> without a lookup in the hashed mode: still never a false negative, but with no bound on the
/// false-positive rate. Size <c>L</c> for the longest range the workload asks about.
/// </para>
/// <para>
/// <b>Cost.</b> Building sorts the keys and then their mapped values, <c>O(n log n)</c>, in one pooled buffer
/// besides the encoding it keeps. A query is one or two <see cref="EliasFanoSequence.TryGetLowerBound"/> calls
/// plus a division by <c>L</c>; on a small set that is slower than a binary search of a sorted array, and the
/// gain is the space. The type holds no mutable state after construction, so instances are safe to share
/// across threads.
/// </para>
/// <para>
/// Signed keys map to this order-preserving with <c>(ulong)key ^ 0x8000_0000_0000_0000</c>, which sends
/// <see cref="long.MinValue"/> to <c>0</c>; non-negative keys, such as timestamps, can be cast directly.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // The keys one sorted file segment holds; queries ask about ranges of up to 64 keys.
/// var filter = new RangeFilter(segmentKeys, maxRangeLength: 64, falsePositiveRate: 0.01);
///
/// // Skip the segment when no key can fall in [1_000, 1_063]; a true answer is checked against the segment.
/// if (filter.MayContainRange(1_000, 1_063))
///     ScanSegment(1_000, 1_063);
/// </code>
/// </example>
public sealed class RangeFilter
{
    /// <summary>
    /// The largest <c>maxRangeLength</c> the constructor accepts, <c>2^62</c>. The reduced universe has to be
    /// at least as large as a block, and it is held in a non-negative <see cref="long"/>.
    /// </summary>
    public const long MaxRangeLengthLimit = 1L << 62;

    // The reduced universe n * L / ε has to fit a non-negative long with room for one block added on top.
    private const double MaxUniverse = MaxRangeLengthLimit;


    private readonly EliasFanoSequence _values;
    private readonly int _count;
    private readonly ulong _min;
    private readonly ulong _max;
    private readonly ulong _rangeLength;
    private readonly long _universe;     // r in the hashed mode; unused in the exact mode
    private readonly long _firstValue;   // the smallest stored value, for a run that wraps past r
    private readonly UInt128 _multiplier;   // a, b of the multiply-shift block hash
    private readonly UInt128 _increment;
    private readonly bool _exact;
    private readonly double _falsePositiveRate;

    /// <summary>
    /// Builds a filter over <paramref name="keys"/>, tuned for ranges of up to
    /// <paramref name="maxRangeLength"/> values at a false-positive rate of
    /// <paramref name="falsePositiveRate"/> on a range that long.
    /// </summary>
    /// <param name="keys">
    /// The keys, in any order; repeats are allowed and count once. They are copied, so the caller's buffer may
    /// be reused. A <c>ulong[]</c> converts implicitly; a <see cref="List{T}"/> reaches it through
    /// <see cref="CollectionsMarshal.AsSpan{T}(List{T})"/> without a copy.
    /// </param>
    /// <param name="maxRangeLength">
    /// <c>L</c>, the length of the longest range the filter answers with a bounded false-positive rate: the
    /// range <c>[low, high]</c> has <c>high - low + 1</c> values. Over <c>[1, </c><see cref="MaxRangeLengthLimit"/><c>]</c>.
    /// </param>
    /// <param name="falsePositiveRate">
    /// <c>ε</c>, the false-positive rate on a range of <paramref name="maxRangeLength"/> values; a shorter range
    /// of <c>ℓ</c> values gets <c>ℓ · ε / L</c>. Over <c>(0, 1)</c>.
    /// </param>
    /// <param name="seed">
    /// <c>null</c> (the default) draws the block hash's two 128-bit coefficients from
    /// <see cref="System.Security.Cryptography.RandomNumberGenerator"/>, which is what the false-positive bound
    /// is proven for. A value expands into them with SplitMix64 instead, so two filters built from the same keys,
    /// parameters and seed are identical; the coefficients are then pseudo-random, and the bound holds as a
    /// heuristic rather than a proof (see the type's remarks).
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxRangeLength"/> is outside <c>[1, </c><see cref="MaxRangeLengthLimit"/><c>]</c>;
    /// <paramref name="falsePositiveRate"/> is not strictly between 0 and 1; or the reduced universe
    /// <c>n · L / ε</c> for this many distinct keys exceeds <see cref="MaxRangeLengthLimit"/>.
    /// </exception>
    public RangeFilter(ReadOnlySpan<ulong> keys, long maxRangeLength, double falsePositiveRate, ulong? seed = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRangeLength, 1L);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRangeLength, MaxRangeLengthLimit);
        if (!(falsePositiveRate > 0d && falsePositiveRate < 1d))
            throw new ArgumentOutOfRangeException(nameof(falsePositiveRate), falsePositiveRate, "The false-positive rate must be strictly between 0 and 1.");

        _rangeLength = (ulong)maxRangeLength;
        if (seed is ulong state)
        {
            _multiplier = new UInt128(SplitMix(ref state), SplitMix(ref state));
            _increment = new UInt128(SplitMix(ref state), SplitMix(ref state));
        }
        else
        {
            Span<ulong> words = stackalloc ulong[4];
            RandomNumberGenerator.Fill(MemoryMarshal.AsBytes(words));
            _multiplier = new UInt128(words[0], words[1]);
            _increment = new UInt128(words[2], words[3]);
        }

        ulong[] buffer = ArrayPool<ulong>.Shared.Rent(keys.Length);
        try
        {
            Span<ulong> sorted = buffer.AsSpan(0, keys.Length);
            keys.CopyTo(sorted);
            sorted.Sort();
            _count = Deduplicate(sorted);
            if (_count == 0)
            {
                _values = new EliasFanoSequence([]);
                return;
            }

            sorted = sorted[.._count];
            _min = sorted[0];
            _max = sorted[^1];

            double universe = Math.Ceiling(_count * (double)maxRangeLength / falsePositiveRate);
            if (universe > MaxUniverse)
                throw new ArgumentOutOfRangeException(nameof(falsePositiveRate), falsePositiveRate, "The reduced universe (distinct keys * maxRangeLength / falsePositiveRate) exceeds 2^62; raise the rate or shorten the range.");

            _universe = (long)universe;
            Span<long> values = MemoryMarshal.Cast<ulong, long>(sorted);
            if (_max - _min < (ulong)_universe)
            {
                // Exact mode: the distances from the smallest key are already sorted and distinct.
                _exact = true;
                for (int i = 0; i < values.Length; i++)
                    values[i] = (long)(sorted[i] - _min);
            }
            else
            {
                _falsePositiveRate = falsePositiveRate;
                for (int i = 0; i < values.Length; i++)
                {
                    ulong key = sorted[i];
                    ulong block = key / _rangeLength;
                    values[i] = Map(block, key - (block * _rangeLength));
                }

                values.Sort();
                values = values[..Deduplicate(MemoryMarshal.Cast<long, ulong>(values))];
            }

            _firstValue = values[0];
            _values = new EliasFanoSequence(values);
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(buffer);
        }
    }

    /// <summary>Gets the number of distinct keys the filter was built from.</summary>
    public int Count => _count;

    /// <summary>Gets <c>L</c>, the longest range answered with a bounded false-positive rate.</summary>
    public long MaxRangeLength => (long)_rangeLength;

    /// <summary>
    /// Gets the bound on the false-positive rate of a range of <see cref="MaxRangeLength"/> values; a range of
    /// <c>ℓ</c> values is bounded by <c>ℓ / MaxRangeLength</c> times this. <c>0</c> when the filter
    /// <see cref="IsExact">is exact</see> or empty.
    /// </summary>
    public double FalsePositiveRate => _falsePositiveRate;

    /// <summary>
    /// Gets whether the filter stores the keys themselves and so answers every query exactly, at any length.
    /// That happens when the keys span no more values than the reduced universe would hold, which makes them
    /// no more expensive to store than their hashes. An empty filter is exact.
    /// </summary>
    public bool IsExact => _exact || _count == 0;

    /// <summary>
    /// Gets the size in bytes of the encoding — the <see cref="EliasFanoSequence.MemoryUsageInBytes"/> of the
    /// stored values. The instance's own fields add a fixed few dozen bytes.
    /// </summary>
    public long MemoryUsageInBytes => _values.MemoryUsageInBytes;

    /// <summary>Gets <see cref="MemoryUsageInBytes"/> in bits per distinct key; <c>0</c> for an empty filter.</summary>
    public double BitsPerKey => _count == 0 ? 0d : MemoryUsageInBytes * 8d / _count;

    /// <summary>Determines whether <paramref name="key"/> may be one of the keys.</summary>
    /// <param name="key">The key to test.</param>
    /// <returns>
    /// <c>false</c> if the key is certainly absent; <c>true</c> if it is present or, with probability at most
    /// <c>FalsePositiveRate / MaxRangeLength</c>, a false positive.
    /// </returns>
    public bool MayContain(ulong key) => MayContainRange(key, key);

    /// <summary>
    /// Determines whether any key may lie in <c>[<paramref name="low"/>, <paramref name="high"/>]</c>, both ends
    /// included.
    /// </summary>
    /// <param name="low">The smallest value of the range.</param>
    /// <param name="high">The largest value of the range.</param>
    /// <returns>
    /// <c>false</c> if no key lies in the range; <c>true</c> if one does or, for a range of <c>ℓ</c> values
    /// with <c>ℓ ≤ MaxRangeLength</c>, with probability at most <c>ℓ · FalsePositiveRate / MaxRangeLength</c>,
    /// a false positive. A range that, clipped to the smallest and largest key, still spans more than
    /// <see cref="MaxRangeLength"/> values returns <c>true</c> unless the filter <see cref="IsExact">is exact</see>.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="low"/> is greater than <paramref name="high"/>.</exception>
    public bool MayContainRange(ulong low, ulong high)
    {
        if (low > high)
            ThrowInvertedRange();

        if (_count == 0 || high < _min || low > _max)
            return false;

        ulong lo = Math.Max(low, _min);
        ulong hi = Math.Min(high, _max);
        if (_exact)
        {
            // The clipped range ends at or below the largest key, so a lower bound always exists.
            _values.TryGetLowerBound((long)(lo - _min), out long bound);
            return bound <= (long)(hi - _min);
        }

        ulong span = hi - lo;
        if (span >= _rangeLength)
            return true;

        // One division locates lo's block. The range is shorter than a block, so hi sits in that block or the
        // next one; hi >= loStart, so the comparison cannot overflow even in the last block of the key space.
        ulong loBlock = lo / _rangeLength;
        ulong loStart = loBlock * _rangeLength;
        ulong loOffset = lo - loStart;
        if (hi - loStart < _rangeLength)
            return ProbeRun(Map(loBlock, loOffset), span);

        // The range straddles one block boundary: the tail of lo's block, then the head of the next one.
        ulong tail = _rangeLength - 1 - loOffset;
        return ProbeRun(Map(loBlock, loOffset), tail)
            || ProbeRun(Map(loBlock + 1, 0), span - tail - 1);
    }

    // Maps a key, given as its block number and its offset inside the block, into [0, r): the multiply-shift
    // hash of the block (the top 64 bits of a * block + b mod 2^128, strongly universal for 64-bit inputs),
    // reduced to [0, r) by a multiply-high, plus the offset, wrapped once. The hash is below r and
    // the offset below L <= r, so the sum is below 2r <= 2^63 and a single subtraction wraps it.
    private long Map(ulong block, ulong offset)
    {
        ulong hash = (ulong)(unchecked((_multiplier * block) + _increment) >> 64);
        ulong value = Math.BigMul(hash, (ulong)_universe, out _) + offset;
        if (value >= (ulong)_universe)
            value -= (ulong)_universe;

        return (long)value;
    }

    // Whether a stored value lies in [start, start + length], a run that wraps to the front past r - 1. The
    // length is below L <= r, so the run wraps at most once.
    private bool ProbeRun(long start, ulong length)
    {
        long end = start + (long)length;
        if (end < _universe)
            return _values.TryGetLowerBound(start, out long bound) && bound <= end;

        return _values.TryGetLowerBound(start, out _) || _firstValue <= end - _universe;
    }

    // One step of SplitMix64, which expands a caller's 64-bit seed into the 256 bits of a and b. Those are then
    // pseudo-random, not the uniform coefficients the bound is proven for; the default path draws those.
    private static ulong SplitMix(ref ulong state)
    {
        state += 0x9E37_79B9_7F4A_7C15;
        ulong value = state;
        value = (value ^ (value >> 30)) * 0xBF58_476D_1CE4_E5B9;
        value = (value ^ (value >> 27)) * 0x94D0_49BB_1331_11EB;
        return value ^ (value >> 31);
    }

    // Collapses runs of equal values in a sorted span to one and returns the distinct count.
    private static int Deduplicate(Span<ulong> sorted)
    {
        if (sorted.IsEmpty)
            return 0;

        int write = 1;
        for (int read = 1; read < sorted.Length; read++)
        {
            if (sorted[read] != sorted[write - 1])
                sorted[write++] = sorted[read];
        }

        return write;
    }

    [DoesNotReturn]
    private static void ThrowInvertedRange() =>
        throw new ArgumentException("The low end of the range must not be greater than the high end.", "low");
}
