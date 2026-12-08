using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Celerity.Primitives;
using Xunit;

namespace Celerity.Tests.Utils;

/// <summary>
/// Correctness coverage for the <see cref="StreamVByte"/> bulk integer codec (issue #692): the byte layout
/// against hand-computed vectors, plain and delta round trips, every one of the 256 control bytes through the
/// SIMD shuffle table, tightly sized buffers (the byte-at-a-time write path), truncated sources, concatenated
/// blocks, and the length helpers.
/// </summary>
/// <remarks>
/// CI re-runs this class with <c>DOTNET_EnableHWIntrinsic=0</c>, which sends every decode down the scalar loop;
/// the expected outputs are the same either way.
/// </remarks>
public class StreamVByteTests
{
    // ── Layout ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Encode_ShouldMatchTheHandComputedLayout()
    {
        uint[] values = [0, 255, 256, 65_535, 65_536, 16_777_215, 16_777_216, uint.MaxValue, 1];
        byte[] expected =
        [
            // Control bytes: codes 0,0,1,1 / 2,2,3,3 / 0 (first value in the low bits).
            0b01_01_00_00, 0b11_11_10_10, 0b00_00_00_00,
            // Data, little-endian, each in its shortest width.
            0x00,
            0xFF,
            0x00, 0x01,
            0xFF, 0xFF,
            0x00, 0x00, 0x01,
            0xFF, 0xFF, 0xFF,
            0x00, 0x00, 0x00, 0x01,
            0xFF, 0xFF, 0xFF, 0xFF,
            0x01,
        ];

        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];
        int written = StreamVByte.Encode(values, buffer);

        Assert.Equal(expected.Length, written);
        Assert.Equal(expected, buffer.AsSpan(0, written).ToArray());
        Assert.Equal(expected.Length, StreamVByte.GetEncodedLength(values));
        Assert.Equal(expected.Length, StreamVByte.GetStreamLength(buffer, values.Length));

        uint[] decoded = new uint[values.Length];
        Assert.Equal(written, StreamVByte.Decode(buffer.AsSpan(0, written), decoded));
        Assert.Equal(values, decoded);
    }

    [Fact]
    public void EncodeDelta_ShouldStoreDifferencesFromInitial()
    {
        // The documented example: differences 3, 4, 0, 113, 3880, 1, 65999 take 1,1,1,1,2,1,3 bytes.
        uint[] ids = [3, 7, 7, 120, 4_000, 4_001, 70_000];
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(ids.Length)];

        int written = StreamVByte.EncodeDelta(ids, buffer);

        Assert.Equal(12, written);
        Assert.Equal(12, StreamVByte.GetEncodedLengthDelta(ids));
        Assert.Equal(new byte[] { 0b00_00_00_00, 0b00_10_00_01, 3, 4, 0, 113, 0x28, 0x0F, 1, 0xCF, 0x01, 0x01 },
            buffer.AsSpan(0, written).ToArray());

        uint[] decoded = new uint[ids.Length];
        Assert.Equal(written, StreamVByte.DecodeDelta(buffer.AsSpan(0, written), decoded));
        Assert.Equal(ids, decoded);
    }

    [Fact]
    public void EmptyInput_ShouldEncodeToNothing()
    {
        Assert.Equal(0, StreamVByte.GetMaxEncodedLength(0));
        Assert.Equal(0, StreamVByte.GetEncodedLength([]));
        Assert.Equal(0, StreamVByte.GetEncodedLengthDelta([], 5));
        Assert.Equal(0, StreamVByte.Encode([], Span<byte>.Empty));
        Assert.Equal(0, StreamVByte.EncodeDelta([], Span<byte>.Empty, 5));
        Assert.Equal(0, StreamVByte.Decode(ReadOnlySpan<byte>.Empty, Span<uint>.Empty));
        Assert.Equal(0, StreamVByte.DecodeDelta(ReadOnlySpan<byte>.Empty, Span<uint>.Empty, 5));
        Assert.Equal(0, StreamVByte.GetStreamLength(ReadOnlySpan<byte>.Empty, 0));
    }

    // ── Round trips ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(35)]
    [InlineData(1_000)]
    [InlineData(10_003)]
    public void RoundTrip_ShouldRecoverMixedWidths(int count)
    {
        uint[] values = MixedWidths(count, seed: count);

        AssertRoundTrip(values);
        AssertDeltaRoundTrip(values, initial: 0);
        AssertDeltaRoundTrip(values, initial: 123_456_789);
    }

    [Fact]
    public void RoundTrip_ShouldCoverEveryControlByte()
    {
        // Group c holds four values whose widths spell control byte c, so the shuffle table and the length
        // table are each exercised at all 256 entries, in a block long enough for the vector loop.
        uint[] values = new uint[256 * 4];
        var rng = new Random(256);
        for (int control = 0; control < 256; control++)
        {
            for (int lane = 0; lane < 4; lane++)
            {
                int code = (control >> (2 * lane)) & 3;
                values[control * 4 + lane] = WithWidth(code + 1, rng);
            }
        }

        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];
        int written = StreamVByte.Encode(values, buffer);
        Assert.Equal(StreamVByte.GetEncodedLength(values), written);
        for (int control = 0; control < 256; control++)
            Assert.Equal((byte)control, buffer[control]);

        AssertRoundTrip(values);
    }

    [Fact]
    public void DeltaRoundTrip_ShouldWrapOnADecreasingSequence()
    {
        uint[] values = [10, 5, 0, uint.MaxValue, 3, 2, 1, 0, uint.MaxValue - 1, 7];

        AssertDeltaRoundTrip(values, initial: 0);
        AssertDeltaRoundTrip(values, initial: uint.MaxValue);

        // A step down wraps to a large difference, which costs four bytes rather than corrupting the data.
        Assert.Equal(1 + 4, StreamVByte.GetEncodedLengthDelta([4u], initial: 5));
    }

    [Fact]
    public void DeltaRoundTrip_ShouldStayCompactOnASortedSequence()
    {
        var rng = new Random(7);
        uint[] values = new uint[4_000];
        uint current = 1_000_000;
        for (int i = 0; i < values.Length; i++)
            values[i] = current += (uint)rng.Next(0, 200);

        AssertDeltaRoundTrip(values, initial: 1_000_000);

        // Every difference is below 256, so each value takes one byte; plain coding needs three.
        int controlLength = (values.Length + 3) / 4;
        Assert.Equal(controlLength + values.Length, StreamVByte.GetEncodedLengthDelta(values, 1_000_000));
        Assert.Equal(controlLength + 3 * values.Length, StreamVByte.GetEncodedLength(values));
    }

    [Fact]
    public void DeltaBlocks_ShouldChainOnThePreviousBlocksLastValue()
    {
        uint[] values = Enumerable.Range(0, 3_000).Select(i => (uint)(i * 37)).ToArray();
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];

        int first = StreamVByte.EncodeDelta(values.AsSpan(0, 1_001), buffer);
        int second = StreamVByte.EncodeDelta(values.AsSpan(1_001), buffer.AsSpan(first), initial: values[1_000]);

        uint[] decoded = new uint[values.Length];
        Assert.Equal(first, StreamVByte.DecodeDelta(buffer.AsSpan(0, first + second), decoded.AsSpan(0, 1_001)));
        Assert.Equal(second, StreamVByte.DecodeDelta(buffer.AsSpan(first, second), decoded.AsSpan(1_001), decoded[1_000]));
        Assert.Equal(values, decoded);
    }

    // ── Buffer sizing ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(1_001)]
    public void Encode_ShouldFitAnExactlySizedDestination(int count)
    {
        // A destination of exactly the encoded length forces the last values down the byte-at-a-time path,
        // since a full 4-byte store would run past its end.
        foreach (uint[] values in new[] { MixedWidths(count, seed: count), SmallValues(count, seed: count) })
        {
            int length = StreamVByte.GetEncodedLength(values);
            byte[] exact = new byte[length];
            Assert.Equal(length, StreamVByte.Encode(values, exact));

            byte[] roomy = new byte[StreamVByte.GetMaxEncodedLength(count)];
            StreamVByte.Encode(values, roomy);
            Assert.Equal(roomy.AsSpan(0, length).ToArray(), exact);

            int deltaLength = StreamVByte.GetEncodedLengthDelta(values, 9);
            byte[] exactDelta = new byte[deltaLength];
            Assert.Equal(deltaLength, StreamVByte.EncodeDelta(values, exactDelta, 9));
            uint[] decoded = new uint[count];
            StreamVByte.DecodeDelta(exactDelta, decoded, 9);
            Assert.Equal(values, decoded);
        }
    }

    [Fact]
    public void Encode_ShouldThrowWithoutWritingWhenTheDestinationIsOneByteShort()
    {
        uint[] values = MixedWidths(50, seed: 3);
        int length = StreamVByte.GetEncodedLength(values);
        byte[] shortBuffer = Enumerable.Repeat((byte)0xAB, length - 1).ToArray();

        var ex = Assert.Throws<ArgumentException>(() => StreamVByte.Encode(values, shortBuffer));
        Assert.Equal("destination", ex.ParamName);
        Assert.All(shortBuffer, b => Assert.Equal(0xAB, b));

        int deltaLength = StreamVByte.GetEncodedLengthDelta(values);
        byte[] shortDelta = new byte[deltaLength - 1];
        Assert.Throws<ArgumentException>(() => StreamVByte.EncodeDelta(values, shortDelta));
    }

    [Fact]
    public void Encode_ShouldThrowOnAnEmptyDestinationForOneValue()
    {
        Assert.Throws<ArgumentException>(() => StreamVByte.Encode([1u], Span<byte>.Empty));
    }

    [Fact]
    public void GetMaxEncodedLength_ShouldBeTheWorstCase()
    {
        Assert.Equal(1 + 4, StreamVByte.GetMaxEncodedLength(1));
        Assert.Equal(1 + 16, StreamVByte.GetMaxEncodedLength(4));
        Assert.Equal(2 + 20, StreamVByte.GetMaxEncodedLength(5));

        uint[] widest = Enumerable.Repeat(uint.MaxValue, 9).ToArray();
        Assert.Equal(StreamVByte.GetMaxEncodedLength(9), StreamVByte.GetEncodedLength(widest));
    }

    [Fact]
    public void GetMaxEncodedLength_ShouldRejectANegativeCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StreamVByte.GetMaxEncodedLength(-1));
    }

    [Fact]
    public void GetMaxEncodedLength_ShouldThrowPastIntMaxValueBytes()
    {
        // The largest count whose worst case fits in an int, and the first that does not.
        const int Largest = 505_290_269;
        Assert.Equal((Largest + 3L) / 4 + 4L * Largest, StreamVByte.GetMaxEncodedLength(Largest));
        Assert.True((Largest + 4L) / 4 + 4L * (Largest + 1) > int.MaxValue);

        Assert.Throws<ArgumentOutOfRangeException>(() => StreamVByte.GetMaxEncodedLength(Largest + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StreamVByte.GetMaxEncodedLength(int.MaxValue));
    }

    // ── Decoding untrusted lengths ───────────────────────────────────────────────

    [Fact]
    public void Decode_ShouldThrowWithoutWritingWhenTheControlBytesAreMissing()
    {
        uint[] destination = Enumerable.Repeat(0xDEADBEEFu, 9).ToArray();

        var ex = Assert.Throws<ArgumentException>(() => StreamVByte.Decode(new byte[2], destination));
        Assert.Equal("source", ex.ParamName);
        Assert.All(destination, v => Assert.Equal(0xDEADBEEFu, v));

        Assert.Throws<ArgumentException>(() => StreamVByte.GetStreamLength(new byte[2], 9));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(64)]
    [InlineData(1_000)]
    public void Decode_ShouldThrowWithoutWritingOnATruncatedBlock(int count)
    {
        uint[] values = MixedWidths(count, seed: 11);
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(count)];
        int written = StreamVByte.Encode(values, buffer);

        uint[] destination = Enumerable.Repeat(0xDEADBEEFu, count).ToArray();
        Assert.Throws<ArgumentException>(() => StreamVByte.Decode(buffer.AsSpan(0, written - 1), destination));
        Assert.Throws<ArgumentException>(() => StreamVByte.DecodeDelta(buffer.AsSpan(0, written - 1), destination));
        Assert.All(destination, v => Assert.Equal(0xDEADBEEFu, v));

        Assert.Throws<ArgumentException>(() => StreamVByte.GetStreamLength(buffer.AsSpan(0, written - 1), count));
    }

    [Fact]
    public void Decode_ShouldStopAtTheEndOfTheBlockInAConcatenatedBuffer()
    {
        // Trailing bytes let the vector loop run every full group, so it ends on the group count rather than
        // on the end of the source.
        uint[] first = MixedWidths(1_003, seed: 1);
        uint[] second = SmallValues(517, seed: 2);
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(first.Length) + StreamVByte.GetMaxEncodedLength(second.Length)];
        int a = StreamVByte.Encode(first, buffer);
        int b = StreamVByte.Encode(second, buffer.AsSpan(a));

        Assert.Equal(a, StreamVByte.GetStreamLength(buffer, first.Length));
        Assert.Equal(b, StreamVByte.GetStreamLength(buffer.AsSpan(a), second.Length));

        uint[] decodedFirst = new uint[first.Length];
        uint[] decodedSecond = new uint[second.Length];
        Assert.Equal(a, StreamVByte.Decode(buffer, decodedFirst));
        Assert.Equal(b, StreamVByte.Decode(buffer.AsSpan(a), decodedSecond));
        Assert.Equal(first, decodedFirst);
        Assert.Equal(second, decodedSecond);
    }

    [Fact]
    public void Decode_ShouldIgnoreUnusedCodesInThePartialGroup()
    {
        // Two values in a group of four: the high codes are not part of the block, whatever they hold.
        byte[] block = [0b11_11_00_00, 0x05, 0x06];
        uint[] decoded = new uint[2];

        Assert.Equal(3, StreamVByte.Decode(block, decoded));
        Assert.Equal(new uint[] { 5, 6 }, decoded);
        Assert.Equal(3, StreamVByte.GetStreamLength(block, 2));
    }

    [Fact]
    public void GetStreamLength_ShouldRejectANegativeCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StreamVByte.GetStreamLength(new byte[4], -1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(100)]
    [InlineData(4_097)]
    public void GetStreamLength_ShouldMatchTheEncodedLength(int count)
    {
        // Counts on both sides of 32 values (eight control bytes, one SWAR word) and with every remainder.
        uint[] values = MixedWidths(count, seed: count + 100);
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(count) + 16];
        int written = StreamVByte.Encode(values, buffer);

        Assert.Equal(written, StreamVByte.GetStreamLength(buffer, count));
        Assert.Equal(written, StreamVByte.GetStreamLength(buffer.AsSpan(0, written), count));
    }

    [Fact]
    public void Decode_ShouldRejectADestinationThatOverlapsTheSource()
    {
        // [0, 255, 2] decoded into two uints over the same storage would overwrite the control byte after it
        // had been validated (#693 review). Every decode and encode entry point must refuse aliasing buffers.
        byte[] storage = new byte[64];
        storage[0] = 0b00_00_00_00;
        storage[1] = 255;
        storage[2] = 2;
        Span<uint> aliased = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(storage.AsSpan()).Slice(0, 2);

        var ex = Assert.Throws<ArgumentException>(() => StreamVByte.Decode(storage, System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(storage.AsSpan()).Slice(0, 2)));
        Assert.Equal("destination", ex.ParamName);
        Assert.Throws<ArgumentException>(() => StreamVByte.DecodeDelta(storage.AsSpan(4), System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(storage.AsSpan()).Slice(1, 2)));
        Assert.Equal(new byte[] { 0, 255, 2 }, storage.AsSpan(0, 3).ToArray());
        Assert.Equal(2, aliased.Length);

        // Adjacent but disjoint ranges are fine.
        uint[] values = [5, 6];
        byte[] encoded = new byte[StreamVByte.GetMaxEncodedLength(2)];
        int written = StreamVByte.Encode(values, encoded);
        byte[] both = new byte[16];
        encoded.AsSpan(0, written).CopyTo(both);
        Span<uint> after = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(both.AsSpan(8, 8));
        Assert.Equal(written, StreamVByte.Decode(both.AsSpan(0, 8), after));
        Assert.Equal(values, after.ToArray());
    }

    [Fact]
    public void Encode_ShouldRejectADestinationThatOverlapsTheValues()
    {
        uint[] values = MixedWidths(16, seed: 5);
        uint[] snapshot = (uint[])values.Clone();
        Span<byte> aliased = System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan());

        var ex = Assert.Throws<ArgumentException>(() => StreamVByte.Encode(values, System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan())));
        Assert.Equal("destination", ex.ParamName);
        Assert.Throws<ArgumentException>(() => StreamVByte.EncodeDelta(values.AsSpan(8), System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()).Slice(0, 40)));
        Assert.Equal(snapshot, values);
        Assert.Equal(64, aliased.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(100)]
    public void Encode_ShouldNotTouchBytesPastTheReturnedLength(int count)
    {
        // A final 4-byte store used to clobber up to three bytes after the block (#693 review), which corrupts a
        // following frame when a block is rewritten in a shared buffer. Small values make that slack the largest.
        uint[] values = Enumerable.Range(1, count).Select(i => (uint)(i % 7)).ToArray();
        foreach (bool delta in new[] { false, true })
        {
            byte[] buffer = Enumerable.Repeat((byte)0xCC, StreamVByte.GetMaxEncodedLength(count) + 8).ToArray();
            int written = delta ? StreamVByte.EncodeDelta(values, buffer) : StreamVByte.Encode(values, buffer);
            Assert.All(buffer.AsSpan(written).ToArray(), b => Assert.Equal(0xCC, b));
        }
    }

    [Fact]
    public void Decode_ShouldAcceptADisjointDestinationPastTwoGibibytes()
    {
        // 2^29 uints is 2 GiB, which MemoryMarshal.AsBytes cannot represent; the overlap check must not convert.
        // The span is never touched: the one-byte source is rejected as truncated before any write.
        // Both come from one array, the source first, so they are disjoint by construction (a separate array could
        // sit inside the fake 2 GiB range on the heap).
        byte[] block = new byte[64];
        Span<byte> source = block.AsSpan(0, 1);
        Span<uint> huge = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
            ref System.Runtime.CompilerServices.Unsafe.As<byte, uint>(ref block[8]), 1 << 29);

        string? param = null;
        try { StreamVByte.Decode(source, huge); }
        catch (ArgumentException ex) { param = ex.ParamName; }
        Assert.Equal("source", param);
    }

    [Fact]
    public void EmptySlices_ShouldNotCountAsOverlapping()
    {
        // An empty slice whose reference points inside the other buffer overlaps nothing (#693 review).
        uint[] storage = MixedWidths(8, seed: 9);
        Span<byte> bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan());

        Assert.Equal(0, StreamVByte.Encode(storage.AsSpan(0, 0), System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan())));
        Assert.Equal(0, StreamVByte.EncodeDelta(storage.AsSpan(2, 0), System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan())));
        Assert.Equal(0, StreamVByte.Decode(System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan()), storage.AsSpan(0, 0)));
        Assert.Equal(0, StreamVByte.DecodeDelta(System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan()), storage.AsSpan(3, 0)));

        // And the other way round: an empty byte span inside the uints.
        Assert.Equal(0, StreamVByte.Decode(bytes.Slice(4, 0), Span<uint>.Empty));
        Assert.Throws<ArgumentException>(() => StreamVByte.Encode(storage.AsSpan(0, 1), System.Runtime.InteropServices.MemoryMarshal.AsBytes(storage.AsSpan()).Slice(2, 0)));
    }

    [Fact]
    public async Task Encode_ShouldStayInsideTheDestination_WhenAnotherThreadChangesTheValues()
    {
        // The block is sized from one read of the values and encoded from a second. Here another thread flips the
        // last four values between 0 and uint.MaxValue, so a value can grow between the reads. The call may then
        // throw or encode garbage, but it must not store past an exactly sized destination (#693 review: before
        // the byte-by-byte stores were checked, a few percent of these calls wrote up to 12 bytes past it).
        const int Count = 64;
        uint[] values = new uint[Count];
        int exact = StreamVByte.GetEncodedLength(values);   // 16 control bytes and 64 one-byte values
        byte[] frame = new byte[exact + 32];
        using var stop = new CancellationTokenSource();
        Task writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                for (int i = Count - 4; i < Count; i++)
                    values[i] = ~values[i];
            }
        });

        try
        {
            for (int call = 0; call < 100_000; call++)
            {
                frame.AsSpan(exact).Fill(0x5A);
                try
                {
                    int written = (call & 1) == 0
                        ? StreamVByte.Encode(values, frame.AsSpan(0, exact))
                        : StreamVByte.EncodeDelta(values, frame.AsSpan(0, exact));
                    Assert.InRange(written, 0, exact);
                }
                catch (ArgumentException)
                {
                    // The sizing read saw a value that had already grown.
                }
                catch (IndexOutOfRangeException)
                {
                    // A value grew after the sizing read, and a checked store stopped at the end.
                }

                Assert.Equal(-1, frame.AsSpan(exact).IndexOfAnyExcept((byte)0x5A));
            }
        }
        finally
        {
            stop.Cancel();
            await writer;
        }
    }

    [Fact]
    public async Task Decode_ShouldStayInsideTheSource_WhenAnotherThreadChangesTheControlBytes()
    {
        // The control bytes are validated once and read again as the values are decoded. Here another thread
        // flips the last two between 0 (one-byte values) and 0xFF (four-byte values). The call may then throw or
        // decode garbage, but it must not read past the source (#693 review: before the scalar loop's reads were
        // checked, about one call in eight decoded bytes from beyond it). Plain decoding is enough to show it:
        // delta decoding runs the same scalar loop.
        uint[] zeros = new uint[64];
        int length = StreamVByte.GetEncodedLength(zeros);   // 16 control bytes and 64 one-byte values
        byte[] buffer = new byte[length + 64];
        StreamVByte.Encode(zeros, buffer);
        buffer.AsSpan(16, 64).Fill(0x11);                    // every value decodes to some run of 0x11 bytes
        buffer.AsSpan(length).Fill(0xEE);                    // past the end of the source span
        uint[] output = new uint[64];
        using var stop = new CancellationTokenSource();
        Task writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                buffer[14] = 0xFF;
                buffer[15] = 0xFF;
                buffer[14] = 0;
                buffer[15] = 0;
            }
        });

        try
        {
            for (int call = 0; call < 100_000; call++)
            {
                try
                {
                    Assert.Equal(length, StreamVByte.Decode(buffer.AsSpan(0, length), output));
                }
                catch (ArgumentException)
                {
                    // The length check saw the four-byte codes.
                }
                catch (IndexOutOfRangeException)
                {
                    // The codes changed after the length check, and a checked read stopped at the end.
                }

                Assert.Equal(-1, System.Runtime.InteropServices.MemoryMarshal.AsBytes(output.AsSpan()).IndexOf((byte)0xEE));
            }
        }
        finally
        {
            stop.Cancel();
            await writer;
        }
    }

    [Fact]
    public async Task Decode_ShouldReturnTheValidatedLength_WhenTheControlBytesChangeWithinTheSource()
    {
        // The reverse of the race above: the source is long enough for both forms of the last group, so the
        // decoder can consume more or fewer bytes than the length check validated without leaving the span. The
        // call then returns the validated length with unspecified values. A Debug build used to assert that the
        // two lengths agree, and a failed assertion terminates the process (#693 review).
        uint[] wide = new uint[64];
        wide.AsSpan().Fill(uint.MaxValue);
        int length = StreamVByte.GetEncodedLength(wide);    // 16 control bytes and 64 four-byte values
        int shorter = length - 12;                           // the last group as one-byte values
        byte[] buffer = new byte[length];
        StreamVByte.Encode(wide, buffer);
        int[] validated = [length, shorter];
        uint[] output = new uint[64];
        using var stop = new CancellationTokenSource();
        Task writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                buffer[15] = 0;
                buffer[15] = 0xFF;
            }
        });

        try
        {
            for (int call = 0; call < 100_000; call++)
            {
                Assert.Contains(StreamVByte.Decode(buffer, output), validated);
            }
        }
        finally
        {
            stop.Cancel();
            await writer;
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    internal static void AssertRoundTrip(uint[] values)
    {
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];
        int written = StreamVByte.Encode(values, buffer);
        Assert.Equal(StreamVByte.GetEncodedLength(values), written);

        // Decode from the exact block (the vector loop stops short of the end) and from the roomy buffer
        // (it runs every full group).
        uint[] exact = new uint[values.Length];
        Assert.Equal(written, StreamVByte.Decode(buffer.AsSpan(0, written), exact));
        Assert.Equal(values, exact);

        uint[] roomy = new uint[values.Length];
        Assert.Equal(written, StreamVByte.Decode(buffer, roomy));
        Assert.Equal(values, roomy);
    }

    internal static void AssertDeltaRoundTrip(uint[] values, uint initial)
    {
        byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length)];
        int written = StreamVByte.EncodeDelta(values, buffer, initial);
        Assert.Equal(StreamVByte.GetEncodedLengthDelta(values, initial), written);

        uint[] exact = new uint[values.Length];
        Assert.Equal(written, StreamVByte.DecodeDelta(buffer.AsSpan(0, written), exact, initial));
        Assert.Equal(values, exact);

        uint[] roomy = new uint[values.Length];
        Assert.Equal(written, StreamVByte.DecodeDelta(buffer, roomy, initial));
        Assert.Equal(values, roomy);
    }

    internal static uint[] MixedWidths(int count, int seed)
    {
        var rng = new Random(seed);
        uint[] values = new uint[count];
        for (int i = 0; i < count; i++)
            values[i] = WithWidth(rng.Next(1, 5), rng);
        return values;
    }

    private static uint[] SmallValues(int count, int seed)
    {
        var rng = new Random(seed);
        uint[] values = new uint[count];
        for (int i = 0; i < count; i++)
            values[i] = (uint)rng.Next(0, 256);
        return values;
    }

    // A random value whose shortest little-endian encoding is exactly `bytes` long.
    private static uint WithWidth(int bytes, Random rng)
    {
        uint low = bytes == 1 ? 0 : 1u << (8 * (bytes - 1));
        ulong high = 1UL << (8 * bytes);
        return (uint)(low + (ulong)(rng.NextDouble() * (high - low)));
    }
}
