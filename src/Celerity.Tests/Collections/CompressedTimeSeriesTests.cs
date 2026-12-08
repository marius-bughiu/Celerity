using System.Reflection;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Unit coverage for <see cref="CompressedTimeSeries"/>: construction, the append guards, every timestamp
/// delta-of-delta bucket and every value-XOR shape at its boundaries, bit-exact values (NaN payloads, signed
/// zero, infinities), the first/last accessors, block boundaries, <c>Clear</c> / <c>TrimExcess</c>, and the
/// compression figures the documentation quotes.
/// </summary>
public class CompressedTimeSeriesTests
{
    private static List<TimeSeriesPoint> Decode(CompressedTimeSeries series)
    {
        var points = new List<TimeSeriesPoint>();
        foreach (TimeSeriesPoint point in series)
            points.Add(point);
        return points;
    }

    private static void AssertRoundTrips(IReadOnlyList<(long Timestamp, double Value)> expected, int pointsPerBlock)
    {
        var series = new CompressedTimeSeries(pointsPerBlock);
        foreach ((long timestamp, double value) in expected)
            series.Append(timestamp, value);

        List<TimeSeriesPoint> decoded = Decode(series);
        Assert.Equal(expected.Count, decoded.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Timestamp, decoded[i].Timestamp);
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i].Value), BitConverter.DoubleToInt64Bits(decoded[i].Value));
        }
    }

    [Fact]
    public void NewSeries_ShouldBeEmpty()
    {
        var series = new CompressedTimeSeries();

        Assert.Empty(series);
        Assert.Equal(0, series.Count);
        Assert.Equal(CompressedTimeSeries.DefaultPointsPerBlock, series.PointsPerBlock);
        Assert.Equal(0, series.BitsPerPoint);
        Assert.Equal(0, series.MemoryUsageInBytes);
        Assert.False(series.TryGetFirst(out TimeSeriesPoint first));
        Assert.Equal(default, first);
        Assert.False(series.TryGetLast(out TimeSeriesPoint last));
        Assert.Equal(default, last);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_ShouldThrow_WhenPointsPerBlockIsBelowOne(int pointsPerBlock)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new CompressedTimeSeries(pointsPerBlock));
        Assert.Equal("pointsPerBlock", ex.ParamName);
    }

    [Fact]
    public void Append_ShouldThrow_WhenTheTimestampGoesBackwards_AndLeaveTheSeriesUnchanged()
    {
        var series = new CompressedTimeSeries();
        series.Append(100, 1.0);
        series.Append(200, 2.0);
        CompressedTimeSeries.Enumerator live = series.GetEnumerator();

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => series.Append(199, 3.0));
        Assert.Equal("timestamp", ex.ParamName);
        Assert.Equal(199L, ex.ActualValue);

        Assert.Equal(2, series.Count);
        Assert.True(live.MoveNext()); // the rejected append did not bump the version
        series.Append(200, 4.0);      // equal to the last is allowed
        Assert.Equal(new long[] { 100, 200, 200 }, Decode(series).Select(p => p.Timestamp));
    }

    private static readonly FieldInfo BitLengthField =
        typeof(CompressedTimeSeries).GetField("_bitLength", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("CompressedTimeSeries no longer has a _bitLength field.");

    [Fact]
    public void Append_ShouldThrow_WhenTheBitStreamCannotGrow_AndLeaveTheSeriesUnchanged()
    {
        var series = new CompressedTimeSeries();
        series.Append(100, 1.0);
        series.Append(200, 2.5);
        CompressedTimeSeries.Enumerator live = series.GetEnumerator();
        long memory = series.MemoryUsageInBytes;

        // Reaching the ceiling honestly takes a bit stream of Array.MaxLength words, 16 GiB; parking the stream's
        // length five words short of it reaches the first append Append's reservation rejects, without the
        // allocation. Append reserves the word the point starts in plus five more (a point is under three words
        // but can straddle four, the decoder's peek reads one word past its last bit, and one more is spare), so
        // from here it asks for Array.MaxLength + 1 words and must throw before writing anything or allocating.
        // Six words short would ask for exactly Array.MaxLength and really allocate it.
        long length = (long)BitLengthField.GetValue(series)!;
        BitLengthField.SetValue(series, (long)(Array.MaxLength - 5) * 64);
        Assert.Throws<InvalidOperationException>(() => series.Append(300, 3.0));
        BitLengthField.SetValue(series, length);

        Assert.Equal(2, series.Count);
        Assert.Equal(memory, series.MemoryUsageInBytes);
        Assert.True(live.MoveNext()); // the rejected append did not bump the version
        AssertSeriesEquals(series, [(100, 1.0), (200, 2.5)]);

        series.Append(300, 3.0);
        AssertSeriesEquals(series, [(100, 1.0), (200, 2.5), (300, 3.0)]);
    }

    private static readonly FieldInfo CountField =
        typeof(CompressedTimeSeries).GetField("_count", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("CompressedTimeSeries no longer has a _count field.");

    [Fact]
    public void Append_ShouldThrow_WhenTheCountWouldPassIntMaxValue_AndLeaveTheSeriesUnchanged()
    {
        var series = new CompressedTimeSeries();
        series.Append(100, 1.0);
        series.Append(200, 2.5);
        CompressedTimeSeries.Enumerator live = series.GetEnumerator();

        // Reaching int.MaxValue points honestly takes two billion appends; parking the count there reaches the
        // append that would wrap it, which must throw before anything changes.
        CountField.SetValue(series, int.MaxValue);
        Assert.Throws<OverflowException>(() => series.Append(300, 3.0));
        CountField.SetValue(series, 2);

        Assert.True(live.MoveNext()); // the rejected append did not bump the version
        AssertSeriesEquals(series, [(100, 1.0), (200, 2.5)]);
    }

    [Fact]
    public void Append_ShouldAcceptAnyFirstTimestamp()
    {
        AssertRoundTrips([(long.MinValue, 0.5)], 4);
        AssertRoundTrips([(long.MaxValue, 0.5)], 4);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(63L)]
    [InlineData(-64L)]
    [InlineData(64L)]
    [InlineData(-65L)]
    [InlineData(255L)]
    [InlineData(-256L)]
    [InlineData(256L)]
    [InlineData(-257L)]
    [InlineData(2047L)]
    [InlineData(-2048L)]
    [InlineData(2048L)]
    [InlineData(-2049L)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    [InlineData((long)int.MaxValue + 1)]
    [InlineData((long)int.MinValue - 1)]
    public void Timestamps_ShouldRoundTrip_AtEveryDeltaOfDeltaBucketBoundary(long deltaOfDelta)
    {
        // A base interval of 1e12 leaves room for a negative delta-of-delta without the timestamps going
        // backwards; the third point carries the delta-of-delta under test.
        const long Interval = 1_000_000_000_000;
        AssertRoundTrips(
            [(0, 1.0), (Interval, 1.0), ((2 * Interval) + deltaOfDelta, 1.0), ((3 * Interval) + deltaOfDelta, 1.0)],
            pointsPerBlock: 16);
    }

    [Fact]
    public void Timestamps_ShouldRoundTrip_WhenTheyJumpAcrossTheWholeLongRange()
    {
        // The delta here is past long.MaxValue, so it wraps; the decoder must unwrap it identically.
        AssertRoundTrips(
            [(long.MinValue, 1.0), (long.MinValue, 2.0), (long.MaxValue, 3.0), (long.MaxValue, 4.0), (long.MaxValue, 5.0)],
            pointsPerBlock: 16);
        AssertRoundTrips(
            [(long.MinValue, 1.0), (0, 2.0), (long.MaxValue, 3.0)],
            pointsPerBlock: 16);
    }

    [Fact]
    public void Values_ShouldRoundTripBitForBit_IncludingSpecialValues()
    {
        double negativeZero = BitConverter.Int64BitsToDouble(unchecked((long)0x8000_0000_0000_0000UL));
        double payloadNaN = BitConverter.Int64BitsToDouble(0x7FF8_0000_DEAD_BEEF);
        double negativeNaN = BitConverter.Int64BitsToDouble(unchecked((long)0xFFF0_0000_0000_0001UL));
        double[] values =
        [
            0.0, negativeZero, 0.0, double.NaN, payloadNaN, negativeNaN, double.PositiveInfinity,
            double.NegativeInfinity, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, 1.0, 1.0,
        ];

        AssertRoundTrips(values.Select((v, i) => ((long)i, v)).ToList(), pointsPerBlock: 64);
    }

    [Fact]
    public void Values_ShouldRoundTrip_ForEveryXorShape()
    {
        // Hand-built bit patterns that force each value encoding: an unchanged value ("0"), an XOR inside the
        // previous window ("10"), a new window ("11"), a full-width 64-bit XOR (stored length 0), and a leading
        // run past the 31 the five-bit field can hold.
        ulong[] bits =
        [
            0x4000_0000_0000_0000UL,
            0x4000_0000_0000_0000UL, // unchanged
            0x4000_0000_00F0_0000UL, // new window
            0x4000_0000_0030_0000UL, // inside the window
            0x4000_0000_0010_0000UL, // inside the window again
            0xC000_0000_0010_0001UL, // full width: bit 63 and bit 0 differ
            0x4000_0000_0010_0000UL, // full width again, inside the 64-bit window
            0xC000_0000_0010_0001UL,
            0xC000_0000_0010_0000UL, // a single low bit: 63 leading zeros, capped at 31
            0xC000_0000_0010_0001UL, // the same bit back, inside the capped window
            0x0000_0000_0000_0000UL,
            0xFFFF_FFFF_FFFF_FFFFUL,
        ];

        AssertRoundTrips(
            bits.Select((b, i) => ((long)i * 10, BitConverter.Int64BitsToDouble(unchecked((long)b)))).ToList(),
            pointsPerBlock: 64);
    }

    [Fact]
    public void ValueWindow_ShouldBeReused_OnlyWhileItWastesFewerBitsThanANewWindowsHeader()
    {
        // Every append below lands on the same timestamp (one bit) and is a changed value in the verbatim mode
        // ("1" + "0"), so each costs 3 bits plus its XOR: reusing the last window costs 1 + its width, and a new
        // window 12 + the XOR's meaningful bits. The window is reused only while it wastes fewer zeros around
        // those bits than the 11 a new window's header costs; a tie describes the new, narrower window. A tie costs
        // that value the same either way, so the two values after it show which window was kept; with the reuse at
        // a waste of 10 before it, they pin the threshold at exactly 11.
        (ulong Bits, int XorBits)[] steps =
        [
            (0x4000_0000_00F0_0000UL, 12 + 13), // XOR 0x00F0_0000: no window yet, so a new one (31, 20), 13 bits wide
            (0x4000_0000_0030_0000UL, 1 + 13),  // XOR 0x00C0_0000 (31, 22): inside, wasting 2
            (0x4000_0004_0030_0000UL, 12 + 1),  // XOR bit 34 (29, 34): outside on the leading side
            (0x4000_0000_0030_0001UL, 12 + 35), // XOR bits 34 and 0 (29, 0): outside on the trailing side
            (0x4000_0004_0030_0401UL, 1 + 35),  // XOR bits 34 and 10 (29, 10): inside, wasting 10, so reused
            (0x4000_0000_0030_0C01UL, 12 + 24), // XOR bits 34 and 11 (29, 11): wasting 11, a tie at 36, so replaced
            (0x4000_0004_0030_0401UL, 1 + 24),  // the same XOR back and forth, inside the new (29, 11) window;
            (0x4000_0000_0030_0C01UL, 1 + 24),  // had the tie kept the old (29, 0) window, each would cost 1 + 35
            (0x4000_0000_7030_0C01UL, 12 + 5),  // XOR bits 30-28 (33 capped to 31, 28): wasting 19, so replaced
            (0x4000_0000_1030_0C01UL, 1 + 5),   // XOR bits 30-29 (33 capped to 31, 29): inside, wasting 1
        ];

        var series = new CompressedTimeSeries();
        var expected = new List<(long, double)> { (0, BitConverter.Int64BitsToDouble(0x4000_0000_0000_0000)) };
        series.Append(0, expected[0].Item2);
        foreach ((ulong bits, int xorBits) in steps)
        {
            long before = (long)BitLengthField.GetValue(series)!;
            double value = BitConverter.Int64BitsToDouble(unchecked((long)bits));
            series.Append(0, value);
            expected.Add((0, value));
            Assert.Equal(3 + xorBits, (long)BitLengthField.GetValue(series)! - before);
        }

        AssertSeriesEquals(series, expected);
    }

    [Fact]
    public void ValueWindow_ShouldBeReplaced_WhenTheValuesAfterItNeedFarFewerBits()
    {
        // A reading with binary noise in every bit, 64 + 1/3, in a series of tenths: its XOR against 64.0, and the
        // next tenth's against it, open a window 45 bits wide. Every tenth after that fits inside the window, so a
        // window reused whenever the bits fit cost 46 bits a changed value until the block ended, about 49 bits a
        // point. The tenths differ in two bits, so the window is replaced, and a point costs about 6 bits with
        // its timestamp and header.
        var points = new List<(long, double)>();
        for (int i = 0; i < 4_096; i++)
            points.Add((i * 1_000L, i == 0 ? 64.0 : i == 1 ? 64 + (1.0 / 3) : i % 2 == 0 ? 64.1 : 64.0));

        var series = new CompressedTimeSeries(4_096);
        foreach ((long timestamp, double value) in points)
            series.Append(timestamp, value);

        AssertSeriesEquals(series, points);
        Assert.InRange(series.BitsPerPoint, 5, 7);
    }

    [Fact]
    public void Block_ShouldStartItsXorChainFromTheErasedFormOfItsRawFirstValue()
    {
        // A block stores its first value raw, but that value's erased form, in its decimal mode, starts the block's
        // XOR chain. Against the raw 50.3, the erased 50.4 would differ in 44 bits of 50.3's binary noise and pay
        // for a change of mode; against the erased 50.3 it differs in 3 bits and stays in the mode.
        var series = new CompressedTimeSeries();
        series.Append(0, 50.3);
        long before = (long)BitLengthField.GetValue(series)!;
        series.Append(1_000, 50.4);
        series.Append(2_000, 50.3);

        // 50.4: a delta-of-delta of 1,000 (16 bits), a changed value in the same mode ("10"), and a new window
        // (12 bits) around the 3 bits that differ. 50.3: a regular interval (1 bit), "10", and that window again.
        Assert.Equal((16 + 2 + 12 + 3) + (1 + 2 + 1 + 3), (long)BitLengthField.GetValue(series)! - before);
        AssertSeriesEquals(series, [(0, 50.3), (1_000, 50.4), (2_000, 50.3)]);
    }

    private static readonly FieldInfo ModeField =
        typeof(CompressedTimeSeries).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("CompressedTimeSeries no longer has a _mode field.");

    private static readonly FieldInfo EnumeratorModeField =
        typeof(CompressedTimeSeries.Enumerator).GetField("_mode", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("CompressedTimeSeries.Enumerator no longer has a _mode field.");

    [Fact]
    public void NaN_ShouldLeaveADecimalMode_AndBeStoredVerbatim_WhileAnInfinityStays()
    {
        // In a decimal mode the decoder restores a value as Math.Round(stored * 10^d) / 10^d. A NaN would come
        // back through that only if the arithmetic handed its payload back unchanged, which x64 and ARM64 do and
        // WebAssembly does not promise, so a NaN leaves the mode and is stored verbatim: the decoder reads its bits
        // back as they are. An infinity restores exactly on every IEEE 754 platform and stays in the mode. The
        // block opens on an integer, which has nothing to erase, so the series starts in the verbatim mode.
        const int Verbatim = 15;
        double quiet = BitConverter.Int64BitsToDouble(0x7FF8_0000_DEAD_BEEF);
        double negativeQuiet = BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8_0000_0000_0042UL));
        (long, double)[] points =
        [
            (0, 50.0), (1, 50.4), (2, double.PositiveInfinity), (3, quiet), (4, 50.6), (5, negativeQuiet), (6, 50.7),
        ];
        int[] modes = [Verbatim, 1, 1, Verbatim, 1, Verbatim, 1];

        var series = new CompressedTimeSeries();
        for (int i = 0; i < points.Length; i++)
        {
            series.Append(points[i].Item1, points[i].Item2);
            Assert.Equal(modes[i], (int)ModeField.GetValue(series)!);
        }

        AssertSeriesEquals(series, points);

        // The decoder reads the mode change from the stream, so it hands each NaN back from its stored bits.
        CompressedTimeSeries.Enumerator enumerator = series.GetEnumerator();
        for (int i = 0; i < points.Length; i++)
        {
            Assert.True(enumerator.MoveNext());
            Assert.Equal(modes[i], (int)EnumeratorModeField.GetValue(enumerator)!);
        }
    }

    [Fact]
    public void Values_ShouldRoundTrip_AcrossEveryStorageModeTransition()
    {
        // Decimal erasure picks a storage mode per value — verbatim, or a decimal-place count — and the stream
        // records a change of mode. This walks every transition: verbatim → tenths → hundredths → tenths (a value
        // that also fits the current mode stays in it) → verbatim (a value with no short decimal form, a huge
        // value, a tiny one, a subnormal, NaN, infinity) and back, plus decimal values the restore arithmetic
        // must round-trip exactly.
        double[] values =
        [
            7, 8, 50.3, 50.4, 50.0, 50.37, 50.4, 50.25, 0.1 + 0.2, 50.3, 1e300, 50.3, 0.0123456789012345678, 50.3,
            double.Epsilon, 50.3, double.NaN, 50.3, double.PositiveInfinity, 50.3, -50.3, -0.0, 123456.789,
            123456.78, 1e-7, 3.0e-5, 0.1, 0.7, 1e15 + 0.5, 99.99, 100.01, 4503599627370495.5,
        ];

        AssertRoundTrips(values.Select((v, i) => ((long)i, v)).ToList(), pointsPerBlock: 64);
    }

    [Fact]
    public void Values_ShouldRoundTrip_WhenAnErasedValueEqualsTheLastStoredBits()
    {
        // 50.3 erased at one decimal place clears its low 41 mantissa bits. Store exactly that erased double
        // first (50.296875, a binary fraction with nothing to erase, so the block opens in the verbatim mode), then
        // 50.3: the new value changes mode and its stored form XORs to zero against the last stored bits — the one
        // case the stream spends a bit on.
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(50.3);
        double erased = BitConverter.Int64BitsToDouble((long)(bits & ~((1UL << 41) - 1)));
        Assert.NotEqual(50.3, erased);

        AssertRoundTrips([(0, erased), (1, 50.3), (2, erased), (3, 50.3)], pointsPerBlock: 16);
    }

    [Fact]
    public void DecimalValues_ShouldCompressFarBelowTheirBinaryNoise()
    {
        // A two-decimal price that moves every sample: plain XOR compression would pay for ~40 mantissa bits of
        // binary noise per value; erasure leaves the handful a cent needs.
        var series = new CompressedTimeSeries();
        var rand = new Random(3);
        double price = 100;
        for (int i = 0; i < 10_000; i++)
        {
            price = Math.Round(price + ((rand.Next(2) * 2) - 1) * 0.01, 2);
            series.Append(i, price);
        }

        Assert.InRange(series.BitsPerPoint, 1, 20);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(512)]
    public void Series_ShouldRoundTrip_AcrossBlockBoundaries(int pointsPerBlock)
    {
        var rand = new Random(17);
        var points = new List<(long, double)>();
        long timestamp = 1_700_000_000_000;
        double value = 50;
        for (int i = 0; i < 2_000; i++)
        {
            timestamp += 1_000 + rand.Next(-3, 4);
            value += Math.Round(rand.NextDouble() - 0.5, 2);
            points.Add((timestamp, value));
        }

        AssertRoundTrips(points, pointsPerBlock);
    }

    [Fact]
    public void TryGetFirstAndLast_ShouldReturnTheEndpoints_WithoutDecoding()
    {
        var series = new CompressedTimeSeries(2);
        series.Append(10, 1.5);
        Assert.True(series.TryGetFirst(out TimeSeriesPoint first));
        Assert.True(series.TryGetLast(out TimeSeriesPoint last));
        Assert.Equal((10L, 1.5), (first.Timestamp, first.Value));
        Assert.Equal((10L, 1.5), (last.Timestamp, last.Value));

        series.Append(20, 2.5);
        series.Append(35, -0.0);
        Assert.True(series.TryGetFirst(out first));
        Assert.True(series.TryGetLast(out last));
        Assert.Equal((10L, 1.5), (first.Timestamp, first.Value));
        Assert.Equal(35L, last.Timestamp);
        Assert.True(double.IsNegative(last.Value));
    }

    [Fact]
    public void Clear_ShouldEmptyTheSeries_AndLetItBeRefilledFromAnyTimestamp()
    {
        var series = new CompressedTimeSeries(4);
        for (int i = 0; i < 100; i++)
            series.Append(1_000 + i, i * 0.25);
        long capacity = series.MemoryUsageInBytes;

        series.Clear();

        Assert.Empty(series);
        Assert.False(series.TryGetFirst(out _));
        Assert.False(series.TryGetLast(out _));
        Assert.Equal(0, series.BitsPerPoint);
        Assert.Equal(capacity, series.MemoryUsageInBytes); // the arrays are kept

        // A timestamp below the cleared series' last one is fine: the order guard starts over.
        AssertSeriesEquals(series, []);
        series.Append(5, 3.0);
        series.Append(6, 4.0);
        AssertSeriesEquals(series, [(5, 3.0), (6, 4.0)]);
        Assert.True(series.TryGetFirst(out TimeSeriesPoint first));
        Assert.Equal(5, first.Timestamp);
    }

    [Fact]
    public void Clear_OnAnEmptySeries_ShouldDoNothing()
    {
        var series = new CompressedTimeSeries();
        series.Clear();
        Assert.Empty(series);
        series.Append(1, 1);
        Assert.Single(series);
    }

    [Fact]
    public void TrimExcess_ShouldReleaseSpareCapacity_AndKeepThePoints()
    {
        var series = new CompressedTimeSeries(8);
        var expected = new List<(long, double)>();
        for (int i = 0; i < 1_000; i++)
        {
            series.Append(i * 60L, Math.Sin(i / 50.0));
            expected.Add((i * 60L, Math.Sin(i / 50.0)));
        }

        long before = series.MemoryUsageInBytes;
        series.TrimExcess();
        long after = series.MemoryUsageInBytes;

        Assert.True(after <= before);
        long encodedBits = (long)Math.Round(series.BitsPerPoint * series.Count) - (series.Count + 7) / 8 * 128;
        // The bit stream keeps one spare word past its last bit, which the decoder's 64-bit peek reads.
        Assert.Equal((((encodedBits + 63) / 64) + 1) * 8 + ((series.Count + 7) / 8 * 16), after);
        AssertSeriesEquals(series, expected);

        // Appending after a trim grows the arrays again from their exact size.
        for (int i = 1_000; i < 1_100; i++)
        {
            series.Append(i * 60L, Math.Sin(i / 50.0));
            expected.Add((i * 60L, Math.Sin(i / 50.0)));
        }

        AssertSeriesEquals(series, expected);
    }

    [Fact]
    public void TrimExcess_OnAnEmptySeries_ShouldLeaveNoArrays()
    {
        var series = new CompressedTimeSeries();
        series.Append(1, 1);
        series.Clear();
        series.TrimExcess();
        Assert.Equal(0, series.MemoryUsageInBytes);

        series.Append(2, 2);
        AssertSeriesEquals(series, [(2, 2)]);
    }

    [Fact]
    public void RegularSeries_ShouldCompressToAFewBitsAPoint()
    {
        // A per-second gauge with a constant interval and a value that changes rarely: the timestamp costs one
        // bit, an unchanged value one bit, so the series lands near two bits a point plus the block overhead.
        var series = new CompressedTimeSeries();
        for (int i = 0; i < 100_000; i++)
            series.Append(1_700_000_000L + i, i / 1_000);

        Assert.InRange(series.BitsPerPoint, 2.0, 3.0);
        Assert.True(series.MemoryUsageInBytes * 30 < series.Count * 16L);
    }

    [Fact]
    public void BitsPerPoint_ShouldCountTheBlockIndex()
    {
        // One point per block: the 64 raw bits of the value plus the two-long index entry.
        var series = new CompressedTimeSeries(1);
        for (int i = 0; i < 10; i++)
            series.Append(i, i);

        Assert.Equal(64 + 128, series.BitsPerPoint);
    }

    [Fact]
    public void BitsPerPoint_ShouldMatchTheFiguresTheDocumentationQuotes()
    {
        // The benchmark's tenths gauge in the default blocks: 9.1 bits a point, 113,264 bytes after TrimExcess,
        // 14.1x smaller than a List's 1,600,000.
        CompressedTimeSeries series = BenchmarkGauge(seed: 42, CompressedTimeSeries.DefaultPointsPerBlock);
        Assert.Equal(9.1, series.BitsPerPoint, 1);
        series.TrimExcess();
        Assert.Equal(113_264, series.MemoryUsageInBytes);
        Assert.Equal(14.1, 1_600_000.0 / series.MemoryUsageInBytes, 1);

        // Each block costs 192 bits of header and index and restarts the interval and the value window: 9.9 bits a
        // point in blocks of 128. Past about a thousand points a larger block stops paying for itself, because a
        // window is kept while it wastes fewer bits than a new one's header and so can settle a few bits wider than
        // most values need until the next block: 9.3 bits a point in blocks of 4,096.
        Assert.Equal(9.9, BenchmarkGauge(seed: 42, 128).BitsPerPoint, 1);
        Assert.Equal(9.3, BenchmarkGauge(seed: 42, 4_096).BitsPerPoint, 1);

        // This draw opens a block next to a binary boundary, which once left a window 53 bits wide in use until the
        // block ended: 16.5 bits a point in 16,384-point blocks. The erased block reference keeps that window from
        // opening, so the window cost check never fires on this draw, and either fix alone brings it to about 9.7:
        // this figure pins neither on its own. The ValueWindow tests pin the cost check, and so does seed 22 below,
        // where every window the check replaces is a tie; keeping them, or having no check, gives 9.104 bits a point.
        Assert.Equal(9.7, BenchmarkGauge(seed: 6, 16_384).BitsPerPoint, 1);
        Assert.Equal(8.9, BenchmarkGauge(seed: 6, CompressedTimeSeries.DefaultPointsPerBlock).BitsPerPoint, 1);

        // Thirty other draws of the generator land between 8.8 and 9.1 bits a point in the default blocks.
        for (int seed = 1; seed <= 30; seed++)
            Assert.InRange(BenchmarkGauge(seed, CompressedTimeSeries.DefaultPointsPerBlock).BitsPerPoint, 8.8, 9.1);
    }

    // CompressedTimeSeriesBenchmark's data: 100,000 per-second samples of a gauge in tenths that moves by 0.1 on
    // half of them, with one timestamp in ten jittered by up to 5 ms.
    private static CompressedTimeSeries BenchmarkGauge(int seed, int pointsPerBlock)
    {
        var rand = new Random(seed);
        var series = new CompressedTimeSeries(pointsPerBlock);
        long timestamp = 1_700_000_000_000;
        double value = 50.0;
        for (int i = 0; i < 100_000; i++)
        {
            timestamp += 1_000 + (rand.Next(10) == 0 ? rand.Next(-5, 6) : 0);
            if (rand.Next(2) == 0)
                value = Math.Round(Math.Clamp(value + (rand.Next(2) == 0 ? 0.1 : -0.1), 0, 100), 1);
            series.Append(timestamp, value);
        }

        return series;
    }

    [Fact]
    public void TimeSeriesPoint_ShouldExposeItsParts()
    {
        var point = new TimeSeriesPoint(42, 2.5);
        (long timestamp, double value) = point;

        Assert.Equal(42, point.Timestamp);
        Assert.Equal(2.5, point.Value);
        Assert.Equal(42, timestamp);
        Assert.Equal(2.5, value);
        Assert.Equal($"(42, {2.5})", point.ToString());
    }

    private static void AssertSeriesEquals(CompressedTimeSeries series, IReadOnlyList<(long Timestamp, double Value)> expected)
    {
        List<TimeSeriesPoint> decoded = Decode(series);
        Assert.Equal(expected.Count, series.Count);
        Assert.Equal(expected.Count, decoded.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Timestamp, decoded[i].Timestamp);
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i].Value), BitConverter.DoubleToInt64Bits(decoded[i].Value));
        }
    }
}
