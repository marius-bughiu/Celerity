using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Celerity.Collections;

/// <summary>
/// An <b>append-only</b>, compressed series of <c>(timestamp, value)</c> samples — a gauge sampled every few
/// seconds, a counter, a sensor feed — stored in typically 5 to 20 bits a point instead of the 128 a
/// <c>List&lt;(long, double)&gt;</c> spends, with a block index that lets a time-range query skip straight to the
/// samples it needs.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it trades.</b> Every read is a bit-level decode, so walking the series is roughly ten times slower
/// than walking a <see cref="List{T}"/>, and there is no random access by position. The type earns its place on
/// memory: keeping hours of per-second samples for many series in process, where the list's sixteen bytes a
/// point are the bill. The BCL has no compressed numeric sequence of any kind, and
/// <see cref="EliasFanoSequence"/>, the nearest type in this library, is build-once and has no value channel.
/// </para>
/// <para>
/// <b>Encoding.</b> Timestamps and values follow Facebook's Gorilla time-series store (Pelkonen et al., VLDB
/// 2015). Each timestamp is written as its <i>delta-of-delta</i> — the change in the interval since the
/// previous sample — in a prefix-coded bucket of 1, 9, 12, 16, 37 or 69 bits, so a perfectly regular interval
/// costs one bit and jitter of a few units costs nine. Each value is XORed with the previous stored value: an
/// unchanged value costs one bit, and otherwise only the run of bits that differ is stored. The previous run's
/// position is reused while the new bits fit inside it and it wastes fewer bits than describing a new run would
/// cost (the check Facebook's Beringei makes); otherwise a new one is described.
/// </para>
/// <para>
/// <b>Decimal erasure.</b> A decimal such as <c>50.3</c> is not exact in binary, so consecutive decimals differ
/// in almost every low mantissa bit and plain XOR compression pays for that noise on every change. Following
/// Elf (Li et al., ICDE 2023), a value that rounds back to itself at <c>d</c> decimal places has the mantissa
/// bits below that digit cleared before the XOR, and the decoder restores it by rounding at <c>d</c> places. The
/// erasure is kept only when the restore reproduces every bit of the original, so it never loses anything; it
/// takes a tenths gauge from about 29 bits a point to about 9. A value that jumps to an unrelated number every
/// sample (random noise, a hash) still costs about the raw eight bytes. <see cref="BitsPerPoint"/> reports what
/// a given series achieved.
/// </para>
/// <para>
/// <b>Blocks.</b> Points are grouped into blocks of <see cref="PointsPerBlock"/> (512 by default). A block
/// opens with its first value stored raw, and that value's erased form, not its raw bits, starts the block's XOR
/// chain. The series keeps one entry per block — its first timestamp and where it starts in the bit stream — so
/// <see cref="GetRange"/> binary-searches the blocks and decodes from the last block that starts before the
/// range, never from the front. Each block costs 192 bits of header and index and restarts the interval and the
/// value window, which is what lets it decode on its own. Past about a thousand points a larger block stops
/// paying for itself: a value window is kept while it wastes fewer bits than a new one would cost, so over a long
/// block it can settle a few bits wider than most values need, and only a new block resets it. A larger block
/// also makes a range query decode more points it then skips.
/// </para>
/// <para>
/// <b>Exactness.</b> Both channels are lossless: timestamps round-trip exactly for any non-decreasing sequence
/// of <see cref="long"/>s, including the full range, and values round-trip bit for bit — <c>-0.0</c> stays
/// distinct from <c>0.0</c>, and a <c>NaN</c> keeps its payload because it is always stored as is, never through
/// the decimal restore, whose arithmetic need not preserve a payload on every platform.
/// </para>
/// <para>
/// Timestamps must be non-decreasing; equal timestamps are allowed and keep their append order. Like the
/// rest of the library the type is not thread-safe. Enumerators fail fast: an <see cref="Append"/> or a
/// <see cref="Clear"/> that removes points invalidates every live enumerator.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var cpu = new CompressedTimeSeries();
/// long start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
/// for (int i = 0; i &lt; 3_600; i++)
///     cpu.Append(start + i * 1_000L, ReadCpuPercent());
///
/// // The last five minutes, decoded from the block that holds them rather than from the front.
/// foreach ((long timestamp, double percent) in cpu.GetRange(start + 3_300_000, long.MaxValue))
///     Plot(timestamp, percent);
/// </code>
/// </example>
public sealed class CompressedTimeSeries : IReadOnlyCollection<TimeSeriesPoint>
{
    /// <summary>The number of points in a block when the constructor is not given one.</summary>
    public const int DefaultPointsPerBlock = 512;

    private const int WordShift = 6;     // log2(64): a bit position >> 6 selects the word
    private const int WordMask = 63;     // a bit position & 63 selects the bit within a word
    private const int NoWindow = 64;     // a leading/trailing-zero count no XOR can reach: a block's first value has no window to reuse
    private const int MaxLeading = 31;   // the leading-zero count is stored in five bits
    private const int Verbatim = 15;     // the storage mode of a value kept as is; modes 0..14 are decimal-place counts
    private const int MinErasedBits = 8; // erasing fewer mantissa bits than this does not pay for its header
    private const int WindowHeaderBits = 11; // a new window's five bits of leading zeros and six of length
    private const ulong InfinityBits = 0x7FF0_0000_0000_0000; // +infinity; with the sign cleared, every NaN is above it

    // 10^d for the decimal-place counts a four-bit mode can carry (15 means verbatim). Every entry is exact as a
    // double.
    private static readonly double[] PowersOfTen =
    [
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14,
    ];

    // floor(log2(10^-d / 4)): the largest power of two below a quarter of one unit in the d-th decimal place. A
    // value with d decimal places can lose every mantissa bit worth less than that and still round back to
    // itself with a wide margin; the exponent of the value's unit in the last place turns it into a bit count.
    private static readonly int[] ErasableMagnitude =
    [
        -2, -6, -9, -12, -16, -19, -22, -26, -29, -32, -36, -39, -42, -46, -49,
    ];

    // _words is the bit stream, written most-significant bit first; every bit at or past _bitLength is zero, which
    // is what lets WriteBits OR into a word instead of masking it. _blockTimestamps[b] is the first timestamp of
    // block b and _blockOffsets[b] the bit position of its raw first value.
    private ulong[] _words;
    private long _bitLength;
    private long[] _blockTimestamps;
    private long[] _blockOffsets;
    private int _blockCount;
    private int _count;
    private int _version;
    private int _blockRemaining;   // how many more points the current block takes; 0 opens a new one
    private readonly int _pointsPerBlock;

    // The encoder's state, which is also the last point: its timestamp, the interval before it, its value's bits,
    // the bits the last changed value (or the block's first) was stored as after erasure, which is the XOR
    // reference, that value's storage mode, and the leading/trailing-zero window of the last XOR that described
    // a new one.
    private long _lastTimestamp;
    private long _lastDelta;
    private ulong _lastBits;
    private ulong _lastStored;
    private int _mode;
    private int _leading;
    private int _trailing;
    private ulong _firstBits;

    /// <summary>Initializes an empty series with blocks of <see cref="DefaultPointsPerBlock"/> points.</summary>
    public CompressedTimeSeries()
        : this(DefaultPointsPerBlock)
    {
    }

    /// <summary>Initializes an empty series with blocks of <paramref name="pointsPerBlock"/> points.</summary>
    /// <param name="pointsPerBlock">
    /// How many points share a block. A range query decodes at most this many points before the range, plus the
    /// first point after it, which ends the scan. Each block costs 192 bits of header and index and restarts the
    /// interval and the value window: a tenths gauge that moves on half its samples takes 9.9 bits a point in
    /// blocks of 128, 9.1 in the default 512 and 9.3 in 4,096.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pointsPerBlock"/> is less than 1.</exception>
    public CompressedTimeSeries(int pointsPerBlock)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pointsPerBlock, 1);

        _pointsPerBlock = pointsPerBlock;
        _words = [];
        _blockTimestamps = [];
        _blockOffsets = [];
        _mode = Verbatim;
        _leading = NoWindow;
        _trailing = NoWindow;
    }

    /// <summary>Gets the number of points in the series.</summary>
    public int Count => _count;

    /// <summary>Gets the number of points that share a block.</summary>
    public int PointsPerBlock => _pointsPerBlock;

    /// <summary>
    /// Gets the average encoded size of a point in bits, counting the bit stream and the block index (two
    /// <see cref="long"/>s a block) but not unused capacity. Compare it against 128, the bits a point costs in a
    /// <c>List&lt;(long, double)&gt;</c>. <c>0</c> for an empty series.
    /// </summary>
    public double BitsPerPoint =>
        _count == 0 ? 0 : (_bitLength + ((long)_blockCount * 2 * 64)) / (double)_count;

    /// <summary>
    /// Gets the size in bytes of the arrays the series holds — the bit stream and the block index — including
    /// capacity reserved for later appends. <see cref="TrimExcess"/> releases that capacity.
    /// </summary>
    /// <remarks>
    /// This is payload, not retained-object size: it excludes the CLR's per-array header and the instance's own
    /// fields, the same accounting <see cref="EliasFanoSequence.MemoryUsageInBytes"/> uses.
    /// </remarks>
    public long MemoryUsageInBytes =>
        ((long)_words.Length + _blockTimestamps.Length + _blockOffsets.Length) * sizeof(ulong);

    /// <summary>Appends a sample to the end of the series.</summary>
    /// <param name="timestamp">
    /// The sample's timestamp, which must be at least the last one appended. Equal timestamps are allowed.
    /// </param>
    /// <param name="value">The sample's value; any <see cref="double"/>, stored bit for bit.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timestamp"/> is smaller than the last timestamp in the series.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The bit stream cannot reserve room for another point: it would pass <see cref="Array.MaxLength"/> words,
    /// about 16 GiB of encoded points. The series is left unchanged.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The series already holds <see cref="int.MaxValue"/> points. The series is left unchanged.
    /// </exception>
    /// <remarks>
    /// Amortized <c>O(1)</c>: a few bit operations and, when the bit stream is full, a doubling of its array.
    /// </remarks>
    public void Append(long timestamp, double value)
    {
        int count = _count;
        if (count != 0 && timestamp < _lastTimestamp)
            ThrowOutOfOrder(timestamp, _lastTimestamp);

        int next = checked(count + 1);

        // Every allocation a point can need happens here, before any state changes, so an append that runs out
        // of memory, or finds the stream already as long as an array can be, leaves the series exactly as it was
        // rather than holding half a point. A point is at most 69 timestamp bits and 83 value bits, under three
        // words but able to straddle four; the writer touches only the words its bits land in, and the decoder's
        // 64-bit peek reads one word past the last bit. The reservation, the point's first word and five more,
        // keeps one word spare beyond that.
        int word = (int)(_bitLength >> WordShift);
        if (word + 6 > _words.Length)
            Grow(word + 6);

        // The block index cannot reach Array.MaxLength first: every block opens with a raw 64-bit value, so the
        // index never has more entries than the stream has words, and the stream's check above throws before
        // the index could need to pass the cap.
        if (_blockRemaining == 0 && _blockCount == _blockTimestamps.Length)
        {
            int size = (int)Math.Min(Math.Max(4L, (long)_blockCount * 2), Array.MaxLength);
            long[] timestamps = new long[size];
            long[] offsets = new long[size];
            Array.Copy(_blockTimestamps, timestamps, _blockCount);
            Array.Copy(_blockOffsets, offsets, _blockCount);
            _blockTimestamps = timestamps;
            _blockOffsets = offsets;
        }

        _version++;

        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value);
        if (_blockRemaining == 0)
        {
            OpenBlock(timestamp, bits);
            if (count == 0)
                _firstBits = bits;
        }
        else
        {
            WriteTimestamp(timestamp);
            WriteValue(bits);
            _blockRemaining--;
        }

        _count = next;
    }

    /// <summary>Gets the first point of the series.</summary>
    /// <param name="point">The first point, or <c>default</c> when the series is empty.</param>
    /// <returns><c>true</c> unless the series is empty.</returns>
    /// <remarks><c>O(1)</c>; no decoding.</remarks>
    public bool TryGetFirst(out TimeSeriesPoint point)
    {
        if (_count == 0)
        {
            point = default;
            return false;
        }

        point = new TimeSeriesPoint(_blockTimestamps[0], BitConverter.Int64BitsToDouble((long)_firstBits));
        return true;
    }

    /// <summary>Gets the last point of the series.</summary>
    /// <param name="point">The last point, or <c>default</c> when the series is empty.</param>
    /// <returns><c>true</c> unless the series is empty.</returns>
    /// <remarks><c>O(1)</c>; the encoder keeps the last point, so nothing is decoded.</remarks>
    public bool TryGetLast(out TimeSeriesPoint point)
    {
        if (_count == 0)
        {
            point = default;
            return false;
        }

        point = new TimeSeriesPoint(_lastTimestamp, BitConverter.Int64BitsToDouble((long)_lastBits));
        return true;
    }

    /// <summary>
    /// Returns the points whose timestamps lie in <c>[<paramref name="fromInclusive"/>, <paramref name="toInclusive"/>]</c>,
    /// in order, without allocating.
    /// </summary>
    /// <param name="fromInclusive">The smallest timestamp to return.</param>
    /// <param name="toInclusive">The largest timestamp to return. A bound below <paramref name="fromInclusive"/> yields nothing.</param>
    /// <returns>An allocation-free enumerable over the points in the range.</returns>
    /// <remarks>
    /// The enumerator binary-searches the block index for the last block that starts before
    /// <paramref name="fromInclusive"/>, decodes from there, and stops at the first point past
    /// <paramref name="toInclusive"/>: <c>O(log b + k + PointsPerBlock)</c> for <c>b</c> blocks and <c>k</c> points
    /// returned. The search runs when enumeration starts, so a range taken before further appends sees them.
    /// </remarks>
    public RangeEnumerable GetRange(long fromInclusive, long toInclusive) => new(this, fromInclusive, toInclusive);

    /// <summary>
    /// Removes every point. The arrays are kept, so a series refilled to a similar size does not reallocate;
    /// <see cref="TrimExcess"/> releases them.
    /// </summary>
    /// <remarks>
    /// Clearing an already-empty series changes nothing and leaves live enumerators valid, as everywhere else in
    /// the library; clearing a populated one invalidates them.
    /// </remarks>
    public void Clear()
    {
        if (_count == 0)
            return;

        _version++;
        Array.Clear(_words, 0, WordCount(_bitLength));
        _bitLength = 0;
        _blockCount = 0;
        _blockRemaining = 0;
        _count = 0;
        _lastTimestamp = 0;
        _lastDelta = 0;
        _lastBits = 0;
        _lastStored = 0;
        _mode = Verbatim;
        _firstBits = 0;
        _leading = NoWindow;
        _trailing = NoWindow;
    }

    /// <summary>
    /// Shrinks the block index to exactly what the points use, and the bit stream to the words its bits fill plus
    /// one zero word, which the decoder's 64-bit read needs. A series that is done growing (or will grow slowly)
    /// then holds no capacity reserved for appends; the next append grows the arrays again.
    /// </summary>
    /// <remarks>
    /// Does not invalidate enumerators: the points are unchanged.
    /// </remarks>
    public void TrimExcess()
    {
        // The decoder peeks 64 bits at a time, so a non-empty stream keeps one zero word past its last bit.
        Array.Resize(ref _words, _bitLength == 0 ? 0 : WordCount(_bitLength) + 1);
        Array.Resize(ref _blockTimestamps, _blockCount);
        Array.Resize(ref _blockOffsets, _blockCount);
    }

    /// <summary>Returns an enumerator that decodes every point in order without allocating.</summary>
    /// <returns>A struct enumerator over the series.</returns>
    public Enumerator GetEnumerator() => new(this, long.MinValue, long.MaxValue);

    IEnumerator<TimeSeriesPoint> IEnumerable<TimeSeriesPoint>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // A block opens with its value stored raw; its timestamp lives in the index only, which is where a range
    // query's binary search and the decoder both read it. The value's erased form and mode, which the decoder
    // recomputes from the raw bits, start the block's XOR chain, so the next value is not XORed against the raw
    // value's binary noise. Erase is a pure function of the bits: it never computes with a NaN, and IEEE 754
    // rounds the rest of its arithmetic identically on every platform, so the decoder lands on the same reference.
    private void OpenBlock(long timestamp, ulong bits)
    {
        int block = _blockCount;
        _blockTimestamps[block] = timestamp;
        _blockOffsets[block] = _bitLength;
        _blockCount = block + 1;

        WriteBits(bits, 64);

        _lastTimestamp = timestamp;
        _lastDelta = 0;
        _lastBits = bits;
        _mode = Erase(bits, out ulong stored);
        _lastStored = stored;
        _leading = NoWindow;
        _trailing = NoWindow;
        _blockRemaining = _pointsPerBlock - 1;
    }

    // Delta-of-delta in prefix-coded buckets: 0 → "0"; [-64, 64) → "10" + 7 bits; [-256, 256) → "110" + 9;
    // [-2048, 2048) → "1110" + 12; the int range → "11110" + 32; anything else → "11111" + 64. The arithmetic
    // is two's-complement throughout, so a delta past long.MaxValue (timestamps spanning the full range)
    // wraps on the way in and unwraps identically on the way out.
    private void WriteTimestamp(long timestamp)
    {
        long delta = unchecked(timestamp - _lastTimestamp);
        long dod = unchecked(delta - _lastDelta);
        _lastTimestamp = timestamp;
        _lastDelta = delta;

        ulong raw = (ulong)dod;
        if (dod == 0)
            WriteBits(0, 1);
        else if (unchecked(raw + 64) < 128)
            WriteBits((0b10UL << 7) | (raw & 0x7F), 9);
        else if (unchecked(raw + 256) < 512)
            WriteBits((0b110UL << 9) | (raw & 0x1FF), 12);
        else if (unchecked(raw + 2048) < 4096)
            WriteBits((0b1110UL << 12) | (raw & 0xFFF), 16);
        else if (dod == (int)dod)
            WriteBits((0b11110UL << 32) | (raw & 0xFFFF_FFFF), 37);
        else
        {
            WriteBits(0b11111, 5);
            WriteBits(raw, 64);
        }
    }

    // An unchanged value → "0". A changed one → "1", then its storage mode — "0" for the same mode as the last
    // changed value, "1" + 4 bits for a new one (a decimal-place count, or 15 for verbatim) — then the XOR of the
    // stored bits against the last stored bits. A series of one kind (all integers, all two-decimal prices) stays
    // in one mode and pays one bit for it.
    private void WriteValue(ulong bits)
    {
        if (bits == _lastBits)
        {
            WriteBits(0, 1);
            return;
        }

        _lastBits = bits;
        ulong stored;
        int mode = _mode;
        bool sameMode;
        if (mode == Verbatim)
        {
            mode = Erase(bits, out stored);
            sameMode = mode == Verbatim;
        }
        else
        {
            sameMode = TryEraseAt(bits, mode, out stored);
            if (!sameMode)
                mode = Erase(bits, out stored);
        }

        // In an unchanged mode the stored bits always differ from the last stored bits — the same mode restores
        // equal stored bits to the same value — so the XOR needs no zero case there. After a change of mode it
        // can be zero (the new value's erased form equal to the last value's stored form), and one more bit says
        // whether it is.
        ulong xor = stored ^ _lastStored;
        if (sameMode)
        {
            WriteBits(0b10, 2);
        }
        else
        {
            WriteBits((0b11UL << 5) | ((uint)mode << 1) | (xor == 0 ? 0UL : 1UL), 7);
            _mode = mode;
        }

        if (xor != 0)
            WriteXor(xor);

        _lastStored = stored;
    }

    // Decimal erasure, after Elf (Li et al., ICDE 2023). A value that is the double nearest some decimal with d
    // fractional digits — 50.3, 0.25, 1234 — carries mantissa bits below that digit that are only binary noise
    // (50.3 is 50.2999999999999971578…). Clearing them leaves a double that rounds back to the value at d places
    // and whose XOR with a neighbour has far fewer meaningful bits. The mode is the smallest d at which the erased
    // form restores to every bit of the original — the test is the restore itself, not a property of the value —
    // so a value the arithmetic cannot round-trip is stored verbatim and nothing is ever lost. Returns Verbatim
    // (with `stored` the value itself) when no erasure clears enough bits to pay for a change of mode.
    private static int Erase(ulong bits, out ulong stored)
    {
        stored = bits;
        int exponent = (int)((bits >> 52) & 0x7FF);
        if (exponent == 0 || exponent == 0x7FF)
            return Verbatim; // zero, subnormal, infinity or NaN: nothing below a decimal digit to clear

        int ulpLog = exponent - 1075; // the value's unit in the last place is 2^ulpLog
        for (int decimals = 0; decimals < PowersOfTen.Length; decimals++)
        {
            int erasable = ErasableMagnitude[decimals] - ulpLog;
            if (erasable < MinErasedBits)
                return Verbatim; // and fewer still at every larger count

            ulong candidate = bits & ~((1UL << Math.Min(erasable, 52)) - 1);
            if (Restore(candidate, decimals) != bits)
                continue;

            // An integer, or a binary fraction such as 0.25, already ends in zeros: nothing to erase.
            if (candidate == bits)
                return Verbatim;

            stored = candidate;
            return decimals;
        }

        return Verbatim;
    }

    // Stores a value in the current decimal mode when it round-trips there, however few bits that clears — no
    // header is paid to stay — so 50.0 in a series of tenths keeps the mode rather than leaving it and coming back.
    //
    // A NaN never stays. Its restore would pass it through a multiply, a round and a divide, and the check below
    // would only show that this one run of that arithmetic handed its payload back. x64 and ARM64 hand back a NaN
    // operand's payload every time, but WebAssembly lets each NaN result carry a payload of its choosing, so the
    // decoder's restore could return a different one. So a NaN leaves the mode and Erase stores it verbatim. An
    // infinity stays: IEEE 754 arithmetic restores it exactly on every platform.
    private static bool TryEraseAt(ulong bits, int decimals, out ulong stored)
    {
        if ((bits & ~(1UL << 63)) > InfinityBits)
        {
            stored = bits;
            return false;
        }

        int ulpLog = Math.Max((int)((bits >> 52) & 0x7FF), 1) - 1075;
        int erasable = Math.Clamp(ErasableMagnitude[decimals] - ulpLog, 0, 52);
        stored = bits & ~((1UL << erasable) - 1);
        return Restore(stored, decimals) == bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Restore(ulong stored, int decimals)
    {
        double scale = PowersOfTen[decimals];
        return BitConverter.DoubleToUInt64Bits(Math.Round(BitConverter.UInt64BitsToDouble(stored) * scale) / scale);
    }

    // A non-zero XOR against the previous stored value: inside the last window → "0" + the window's bits;
    // otherwise "1" + 5 bits of leading zeros (capped at 31) + 6 bits of length (64 stored as 0) + the meaningful
    // bits, which becomes the window the next value tries.
    //
    // Reusing a window spends the zeros it holds beyond this XOR's meaningful bits, and a new window spends its
    // header, so the last window is reused only while it wastes fewer bits than that header. Otherwise one wide
    // window, opened against a value with binary noise in every bit, would be paid for by every value after it
    // until the block ends. On a tie the new window wins, as in Facebook's Beringei: this value costs the same
    // either way, and the narrower window is cheaper for the values after it that fit it.
    private void WriteXor(ulong xor)
    {
        int leading = Math.Min(BitOperations.LeadingZeroCount(xor), MaxLeading);
        int trailing = BitOperations.TrailingZeroCount(xor);
        if (leading >= _leading && trailing >= _trailing
            && (leading - _leading) + (trailing - _trailing) < WindowHeaderBits)
        {
            WriteBits(0, 1);
            WriteBits(xor >> _trailing, 64 - _leading - _trailing);
            return;
        }

        int length = 64 - leading - trailing;
        WriteBits((1UL << 11) | ((ulong)leading << 6) | ((ulong)length & 63), 12);
        WriteBits(xor >> trailing, length);
        _leading = leading;
        _trailing = trailing;
    }

    // Writes the low `count` bits of `value` (count in [1, 64], no bits above them set), most-significant first.
    // Append has already reserved room for the whole point and two words past it, so a write that straddles
    // two words needs no capacity check here.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteBits(ulong value, int count)
    {
        long bit = _bitLength;
        int word = (int)(bit >> WordShift);
        ulong[] words = _words;
        int free = 64 - (int)(bit & WordMask);
        if (count <= free)
        {
            words[word] |= value << (free - count);
        }
        else
        {
            int spill = count - free;
            words[word] |= value >> spill;
            words[word + 1] = value << (64 - spill);
        }

        _bitLength = bit + count;
    }

    private void Grow(int minimumWords) => Array.Resize(ref _words, GrowCapacity(_words.Length, minimumWords));

    // The bit stream's next length: double it (16 words at least), or more when the point needs more, but never
    // past Array.MaxLength. A stream that cannot reach `minimumWords` even there is full, and the append that
    // needed the room throws here, before it has changed anything.
    private static int GrowCapacity(int length, int minimumWords)
    {
        if (minimumWords > Array.MaxLength)
            ThrowFull();
        return (int)Math.Min(Math.Max(Math.Max(16L, length * 2L), minimumWords), Array.MaxLength);
    }

    [DoesNotReturn]
    private static void ThrowFull() =>
        throw new InvalidOperationException(
            "The series cannot hold another point: its bit stream would pass the largest array .NET allows.");

    private static int WordCount(long bitCount) => (int)((bitCount + WordMask) >> WordShift);

    [DoesNotReturn]
    private static void ThrowOutOfOrder(long timestamp, long last) =>
        throw new ArgumentOutOfRangeException(
            nameof(timestamp), timestamp, $"Timestamps must be non-decreasing, but the last one appended was {last}.");

    [DoesNotReturn]
    private static void ThrowVersionChanged() =>
        throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

    // The last block whose first timestamp is strictly below `from`, or 0 when there is none. Every point of an
    // earlier block is at most that block's first timestamp, so it is below `from` too and can be skipped; a
    // block whose first timestamp equals `from` can be preceded by points equal to it, which is why the
    // comparison is strict.
    private int StartBlock(long from)
    {
        int lo = 0;
        int hi = _blockCount - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo + 1) >> 1);
            if (_blockTimestamps[mid] < from)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo;
    }

    // The 64 bits starting at `bit`, most-significant first. The stream always holds a word past the one `bit`
    // falls in (the writer grows ahead of itself and TrimExcess keeps a spare), so both loads are in range and
    // the bits past the end read as zero. The second word is shifted in two steps so that a word-aligned `bit`
    // (used = 0) shifts it out entirely rather than by 64, which C# would treat as a shift by 0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Peek(ulong[] words, long bit)
    {
        int word = (int)(bit >> WordShift);
        int used = (int)(bit & WordMask);
        return (words[word] << used) | ((words[word + 1] >> 1) >> (63 - used));
    }

    // Reads `count` bits (count in [1, 64]) at `bit`.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadBits(ulong[] words, ref long bit, int count)
    {
        ulong value = Peek(words, bit) >> (64 - count);
        bit += count;
        return value;
    }

    /// <summary>
    /// An allocation-free view of the points whose timestamps lie in a closed range, returned by
    /// <see cref="GetRange"/>.
    /// </summary>
    public readonly struct RangeEnumerable : IEnumerable<TimeSeriesPoint>
    {
        private readonly CompressedTimeSeries _series;
        private readonly long _from;
        private readonly long _to;

        internal RangeEnumerable(CompressedTimeSeries series, long from, long to)
        {
            _series = series;
            _from = from;
            _to = to;
        }

        /// <summary>Returns an enumerator over the points in the range.</summary>
        /// <returns>A struct enumerator that starts at the first block that can hold a point in the range.</returns>
        public Enumerator GetEnumerator() => new(_series, _from, _to);

        IEnumerator<TimeSeriesPoint> IEnumerable<TimeSeriesPoint>.GetEnumerator() => GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Decodes points in order without allocating, optionally limited to a closed range of timestamps.
    /// </summary>
    public struct Enumerator : IEnumerator<TimeSeriesPoint>
    {
        private readonly CompressedTimeSeries _series;
        private readonly int _version;
        private readonly long _from;
        private readonly long _to;
        private readonly int _startBlock;

        private long _bit;
        private int _index;          // points decoded so far, including skipped ones
        private int _block;          // the block being decoded
        private int _blockRemaining; // points left in that block
        private long _lastTimestamp;
        private long _lastDelta;
        private ulong _lastBits;
        private ulong _lastStored;
        private int _mode;
        private int _leading;
        private int _trailing;
        private TimeSeriesPoint _current;

        internal Enumerator(CompressedTimeSeries series, long from, long to)
        {
            _series = series;
            _version = series._version;
            _from = from;
            _to = to;
            _startBlock = from > to || series._count == 0 ? -1 : series.StartBlock(from);
            Reset();
        }

        /// <summary>Gets the point at the current position.</summary>
        public readonly TimeSeriesPoint Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Decodes the next point in the range.</summary>
        /// <returns><c>true</c> while a point remains; otherwise <c>false</c>.</returns>
        /// <exception cref="InvalidOperationException">The series was modified after the enumerator was created.</exception>
        public bool MoveNext()
        {
            CompressedTimeSeries series = _series;
            if (_version != series._version)
                ThrowVersionChanged();

            ulong[] words = series._words;
            int count = series._count;
            long bit = _bit;
            int index = _index;
            int blockRemaining = _blockRemaining;
            long lastTimestamp = _lastTimestamp;
            long lastDelta = _lastDelta;
            ulong lastBits = _lastBits;
            ulong lastStored = _lastStored;
            int mode = _mode;
            int leading = _leading;
            int trailing = _trailing;

            // Erase, below, is a call the JIT does not inline, and a call in the loop leaves fewer registers for the
            // locals that live across it. So found is assigned only on the way out of the loop, the block's
            // reference goes through a local of Erase's own (handing it lastStored's address would put the loop's
            // hottest local on the stack, a load and a store on every changed value), and lastDelta is reset after
            // the call.
            bool found;
            while (true)
            {
                if (index >= count)
                {
                    found = false;
                    break;
                }

                if (blockRemaining == 0)
                {
                    int block = ++_block;
                    bit = series._blockOffsets[block];
                    lastTimestamp = series._blockTimestamps[block];
                    lastBits = ReadBits(words, ref bit, 64);
                    mode = Erase(lastBits, out ulong stored); // the encoder's reference, recomputed (OpenBlock)
                    lastStored = stored;
                    lastDelta = 0;
                    leading = NoWindow;
                    trailing = NoWindow;
                    blockRemaining = series._pointsPerBlock - 1;
                }
                else
                {
                    lastDelta = unchecked(lastDelta + ReadDeltaOfDelta(words, ref bit));
                    lastTimestamp = unchecked(lastTimestamp + lastDelta);
                    ulong window = Peek(words, bit);
                    if ((long)window >= 0)
                    {
                        bit += 1; // unchanged
                    }
                    else
                    {
                        // A changed value: its storage mode, then its XOR against the last stored bits, which can
                        // be zero only after a change of mode.
                        if ((window & (1UL << 62)) == 0)
                        {
                            bit += 2;
                            lastStored ^= ReadXor(words, ref bit, ref leading, ref trailing);
                        }
                        else
                        {
                            mode = (int)((window >> 58) & 15);
                            bit += 7;
                            if ((window & (1UL << 57)) != 0)
                                lastStored ^= ReadXor(words, ref bit, ref leading, ref trailing);
                        }

                        lastBits = mode == Verbatim ? lastStored : Restore(lastStored, mode);
                    }

                    blockRemaining--;
                }

                index++;
                if (lastTimestamp > _to)
                {
                    index = count;
                    found = false;
                    break;
                }

                if (lastTimestamp >= _from)
                {
                    found = true;
                    break;
                }
            }

            _bit = bit;
            _index = index;
            _blockRemaining = blockRemaining;
            _lastTimestamp = lastTimestamp;
            _lastDelta = lastDelta;
            _lastBits = lastBits;
            _lastStored = lastStored;
            _mode = mode;
            _leading = leading;
            _trailing = trailing;
            _current = found ? new TimeSeriesPoint(lastTimestamp, BitConverter.Int64BitsToDouble((long)lastBits)) : default;
            return found;
        }

        /// <summary>Resets the enumerator to before the first point in the range.</summary>
        /// <exception cref="InvalidOperationException">The series was modified after the enumerator was created.</exception>
        public void Reset()
        {
            if (_version != _series._version)
                ThrowVersionChanged();

            _bit = 0;
            _block = _startBlock - 1;
            _blockRemaining = 0;
            _index = _startBlock < 0 ? _series._count : _startBlock * _series._pointsPerBlock;
            _lastTimestamp = 0;
            _lastDelta = 0;
            _lastBits = 0;
            _lastStored = 0;
            _mode = Verbatim;
            _leading = NoWindow;
            _trailing = NoWindow;
            _current = default;
        }

        /// <summary>Does nothing; the enumerator holds no resources.</summary>
        public readonly void Dispose()
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long ReadDeltaOfDelta(ulong[] words, ref long bit)
        {
            // One peek covers the prefix and every payload but the 64-bit one: the count of leading ones is the
            // bucket, and an arithmetic shift sign-extends the payload in place.
            ulong window = Peek(words, bit);
            if ((long)window >= 0)
            {
                bit += 1;
                return 0;
            }

            switch (BitOperations.LeadingZeroCount(~window))
            {
                case 1:
                    bit += 9;
                    return (long)(window << 2) >> 57;
                case 2:
                    bit += 12;
                    return (long)(window << 3) >> 55;
                case 3:
                    bit += 16;
                    return (long)(window << 4) >> 52;
                case 4:
                    bit += 37;
                    return (long)(window << 5) >> 32;
                default:
                    bit += 5;
                    return (long)ReadBits(words, ref bit, 64);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong ReadXor(ulong[] words, ref long bit, ref int leading, ref int trailing)
        {
            ulong window = Peek(words, bit);
            int length;
            int skip;
            if ((long)window >= 0)
            {
                // Inside the last window: "0" + its bits.
                length = 64 - leading - trailing;
                skip = 1;
            }
            else
            {
                // A new window: "1" + 5 bits of leading zeros + 6 bits of length (0 meaning 64) + the bits.
                leading = (int)((window >> 58) & 31);
                length = (int)((window >> 52) & 63);
                if (length == 0)
                    length = 64;

                trailing = 64 - leading - length;
                skip = 12;
            }

            // The payload usually fits in what the peek already holds; only a long one needs a second.
            ulong payload = length <= 64 - skip
                ? (window << skip) >> (64 - length)
                : Peek(words, bit + skip) >> (64 - length);
            bit += skip + length;
            return payload << trailing;
        }
    }
}
