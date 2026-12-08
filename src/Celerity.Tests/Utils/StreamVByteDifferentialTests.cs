using System;
using System.Collections.Generic;
using Celerity.Primitives;
using CsCheck;
using Xunit;

namespace Celerity.Tests.Utils;

/// <summary>
/// Property-based differential coverage for <see cref="StreamVByte"/> against a deliberately naive reference
/// encoder written from the format description: one value at a time, a <see cref="List{T}"/> of bytes, no
/// tables and no SIMD. CsCheck generates value arrays whose widths vary per element (so every control byte
/// shape occurs), an initial value for delta coding, and some trailing junk; the codec must produce the
/// reference's bytes exactly and decode them back, from an exact block and from a buffer with bytes after it.
/// </summary>
public class StreamVByteDifferentialTests
{
    // A value of random width: a random uint shifted right by 0-31 bits, so small and large values both occur.
    private static readonly Gen<uint> GenValue =
        Gen.Select(Gen.UInt, Gen.Int[0, 31], (value, shift) => value >> shift);

    private static readonly Gen<(uint[] Values, uint Initial, int Junk)> GenCase =
        Gen.Select(GenValue.Array[0, 300], Gen.UInt, Gen.Int[0, 20]);

    [Fact]
    public void Encode_ShouldMatchTheReferenceEncoder()
    {
        GenCase.Sample(c => Check(c.Values, c.Initial, c.Junk));
    }

    private static void Check(uint[] values, uint initial, int junk)
    {
        foreach (bool delta in new[] { false, true })
        {
            byte[] expected = Reference(values, delta ? initial : 0, delta);
            byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(values.Length) + junk];
            new Random(junk).NextBytes(buffer);

            int written = delta
                ? StreamVByte.EncodeDelta(values, buffer, initial)
                : StreamVByte.Encode(values, buffer);
            Assert.Equal(expected, buffer.AsSpan(0, written).ToArray());
            Assert.Equal(written, delta ? StreamVByte.GetEncodedLengthDelta(values, initial) : StreamVByte.GetEncodedLength(values));
            Assert.Equal(written, StreamVByte.GetStreamLength(buffer, values.Length));

            uint[] fromBuffer = new uint[values.Length];
            uint[] fromExact = new uint[values.Length];
            int readBuffer = delta
                ? StreamVByte.DecodeDelta(buffer, fromBuffer, initial)
                : StreamVByte.Decode(buffer, fromBuffer);
            int readExact = delta
                ? StreamVByte.DecodeDelta(expected, fromExact, initial)
                : StreamVByte.Decode(expected, fromExact);

            Assert.Equal(written, readBuffer);
            Assert.Equal(written, readExact);
            Assert.Equal(values, fromBuffer);
            Assert.Equal(values, fromExact);
        }
    }

    // The format, one value at a time: control bytes first, then each value (or its wrapping difference from
    // the one before) in its shortest little-endian width.
    private static byte[] Reference(uint[] values, uint previous, bool delta)
    {
        int controlLength = (values.Length + 3) / 4;
        var control = new byte[controlLength];
        var data = new List<byte>();
        for (int i = 0; i < values.Length; i++)
        {
            uint x = delta ? unchecked(values[i] - previous) : values[i];
            previous = values[i];

            int length = x < 1u << 8 ? 1 : x < 1u << 16 ? 2 : x < 1u << 24 ? 3 : 4;
            control[i / 4] |= (byte)((length - 1) << (2 * (i % 4)));
            for (int b = 0; b < length; b++)
                data.Add((byte)(x >> (8 * b)));
        }

        var result = new byte[controlLength + data.Count];
        control.CopyTo(result, 0);
        data.CopyTo(result, controlLength);
        return result;
    }
}
