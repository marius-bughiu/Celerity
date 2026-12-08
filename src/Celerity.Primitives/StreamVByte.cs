using System;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Celerity.Primitives;

/// <summary>
/// A bulk codec for spans of 32-bit unsigned integers in the Stream VByte format: each value takes one to four
/// bytes, and the lengths are kept in a separate control stream so that decoding runs four values at a time
/// through a single SIMD byte shuffle, with no branch on the data.
/// </summary>
/// <remarks>
/// <para>
/// <b>When to use it.</b> <see cref="VarInt"/> (LEB128) encodes one value at a time, and its decoder must look at
/// every byte's continuation bit before it knows where the next value starts: a chain of dependent loads and a
/// branch per byte that mispredicts whenever widths vary. That is the right shape for a single length prefix or a
/// field tag. For a <em>batch</em> of integers (a posting list, a batch of IDs, sorted timestamps, a column chunk,
/// the body of a cache entry or an RPC message) <see cref="StreamVByte"/> reads the same data many times faster.
/// The BCL has no bulk integer codec: <c>BinaryPrimitives</c> writes every value at its full width, and
/// <c>BinaryWriter.Write7BitEncodedInt</c> is LEB128 over a stream.
/// </para>
/// <para>
/// <b>Format.</b> For <c>count</c> values the encoding is <c>(count + 3) / 4</c> control bytes followed by the data
/// bytes. Each value is stored in the fewest little-endian bytes that hold it (1 for values below 2^8, 2 below
/// 2^16, 3 below 2^24, otherwise 4), and its length minus one is a 2-bit code. Control byte <c>k</c> holds the codes
/// of values <c>4k</c> to <c>4k + 3</c>, the first in its two lowest bits; in a final partial group the unused codes
/// are zero. The data bytes follow in value order. This is the layout of Lemire, Kurz and Rupp's
/// <i>Stream VByte: Faster Byte-Oriented Integer Compression</i> (2017). The worst case is
/// <see cref="GetMaxEncodedLength"/>: four bytes a value plus a quarter byte of control, 6.25% over the raw
/// <see cref="uint"/> array.
/// </para>
/// <para>
/// <b>The count is not stored.</b> As in the reference library, the caller records how many values a block holds
/// (a length prefix written with <see cref="VarInt"/> is the usual choice) and decodes into a destination of exactly
/// that length. <see cref="Decode"/> and <see cref="GetStreamLength"/> return the number of bytes the block occupies,
/// so blocks can be concatenated and walked, or skipped without being decoded.
/// </para>
/// <para>
/// <b>Delta coding.</b> <see cref="EncodeDelta"/> stores each value's difference from the one before it (from
/// <c>initial</c> for the first), and <see cref="DecodeDelta"/> undoes it with a SIMD prefix sum. A sorted or slowly
/// changing sequence (document IDs, timestamps, offsets) then becomes a run of small numbers that mostly take one
/// byte each. The arithmetic wraps, so any sequence round-trips; a step downwards simply costs four bytes.
/// </para>
/// <para>
/// <b>Speed.</b> On hosts with <see cref="Vector128"/> acceleration (Arm64, and x64, where the shuffle is one PSHUFB from
/// x86-64-v2 up and a call to a software shuffle below it, since .NET 10 accelerates Vector128 there too), decoding
/// looks up a 16-byte shuffle mask by control byte and shuffles four values into place per step. Other hosts take
/// a scalar loop that produces the same output, and so do the last values of a block when they sit too close to
/// the end of the source for a 16-byte load or do not fill a group of four.
/// </para>
/// <para>
/// <b>Safety.</b> No method reads or writes outside the spans it is given. The input and output spans of a call
/// must not overlap (in-place coding is rejected with <see cref="ArgumentException"/>). A destination that is too short for
/// <see cref="Encode"/>, and a source too short for the values requested from <see cref="Decode"/>, throw
/// <see cref="ArgumentException"/> before anything is written. A source that is long enough always decodes to
/// <em>some</em> values: the format has no checksum, so corrupted bytes are not detected. Input that changes while a
/// call runs (written by another thread, or reached through a second mapping of the same memory) gives an
/// unspecified result or an exception, but the call still stays inside its spans.
/// </para>
/// <example>
/// <code>
/// uint[] ids = { 3, 7, 7, 120, 4_000, 4_001, 70_000 };
/// byte[] buffer = new byte[StreamVByte.GetMaxEncodedLength(ids.Length)];
/// int written = StreamVByte.EncodeDelta(ids, buffer);   // 12 bytes, against 28 raw
///
/// uint[] decoded = new uint[ids.Length];
/// int read = StreamVByte.DecodeDelta(buffer.AsSpan(0, written), decoded);
/// // decoded equals ids, and read == written
/// </code>
/// </example>
/// </remarks>
public static class StreamVByte
{
    private const string VectorDispatchJustification =
        "Hardware dispatch: Vector128.IsHardwareAccelerated and BitConverter.IsLittleEndian are JIT-time constants, " +
        "and the coverage run is on little-endian hosts with SIMD acceleration, so it never takes the scalar-only " +
        "arm. Both vector loops stay measured, and so does the scalar loop, which decodes whatever they leave. CI re-runs " +
        "the StreamVByte tests with DOTNET_EnableHWIntrinsic=0, which sends them down the scalar loop alone.";

    private const string EndiannessJustification =
        "BitConverter.IsLittleEndian is a JIT-time constant and every supported host is little-endian, so the " +
        "byte-swap arm is never taken.";

    // Lengths[c] is the number of data bytes a full group with control byte c occupies (4 to 16).
    private static readonly byte[] Lengths = BuildLengths();

    // Shuffles[16c .. 16c + 15] gathers the data bytes of a full group with control byte c into four
    // little-endian uint lanes. Index 0xFF selects zero: both PSHUFB and TBL return 0 for it, which is the only
    // out-of-range index the table holds, so Vector128.ShuffleNative needs no fix-up for it on either ISA.
    private static readonly byte[] Shuffles = BuildShuffles();

    /// <summary>
    /// Returns the largest number of bytes <paramref name="count"/> values can encode to:
    /// <c>(count + 3) / 4 + 4 * count</c>. A destination of this length is always long enough for
    /// <see cref="Encode"/> and <see cref="EncodeDelta"/>.
    /// </summary>
    /// <param name="count">The number of values.</param>
    /// <returns>The worst-case encoded length, in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="count"/> is negative, or its worst case exceeds <see cref="int.MaxValue"/> bytes (more than
    /// about 505 million values).
    /// </exception>
    public static int GetMaxEncodedLength(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return ToLength(ControlLength(count) + 4L * count, nameof(count));
    }

    /// <summary>
    /// Returns the exact number of bytes <see cref="Encode"/> writes for <paramref name="values"/>, without
    /// writing them.
    /// </summary>
    /// <param name="values">The values to measure.</param>
    /// <returns>The encoded length, in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The encoding would exceed <see cref="int.MaxValue"/> bytes.</exception>
    public static int GetEncodedLength(ReadOnlySpan<uint> values) =>
        ToLength(EncodedLength(values, 0, 0), nameof(values));

    /// <summary>
    /// Returns the exact number of bytes <see cref="EncodeDelta"/> writes for <paramref name="values"/> and
    /// <paramref name="initial"/>, without writing them.
    /// </summary>
    /// <param name="values">The values to measure.</param>
    /// <param name="initial">The value the first difference is taken from.</param>
    /// <returns>The encoded length, in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The encoding would exceed <see cref="int.MaxValue"/> bytes.</exception>
    public static int GetEncodedLengthDelta(ReadOnlySpan<uint> values, uint initial = 0) =>
        ToLength(EncodedLength(values, initial, uint.MaxValue), nameof(values));

    /// <summary>
    /// Encodes <paramref name="values"/> into <paramref name="destination"/> and returns the number of bytes
    /// written.
    /// </summary>
    /// <param name="values">The values to encode. The count is not stored; record it to decode the block.</param>
    /// <param name="destination">
    /// The buffer to write to. A length of <see cref="GetMaxEncodedLength"/> always suffices; a shorter one is
    /// accepted when it holds the exact <see cref="GetEncodedLength"/>.
    /// </param>
    /// <returns>
    /// The number of bytes written, from the start of <paramref name="destination"/>. No byte past it is touched.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than the encoding, or overlaps <paramref name="values"/>. Nothing is
    /// written.
    /// </exception>
    public static int Encode(ReadOnlySpan<uint> values, Span<byte> destination) =>
        EncodeCore(values, destination, 0, 0);

    /// <summary>
    /// Delta-encodes <paramref name="values"/> into <paramref name="destination"/>: each value is stored as its
    /// wrapping difference from the value before it, the first from <paramref name="initial"/>. Returns the number
    /// of bytes written.
    /// </summary>
    /// <param name="values">
    /// The values to encode, best sorted ascending or slowly changing. The count is not stored; record it to
    /// decode the block.
    /// </param>
    /// <param name="destination">
    /// The buffer to write to. A length of <see cref="GetMaxEncodedLength"/> always suffices; a shorter one is
    /// accepted when it holds the exact <see cref="GetEncodedLengthDelta"/>.
    /// </param>
    /// <param name="initial">
    /// The value the first difference is taken from. Pass the same value to <see cref="DecodeDelta"/>. Chaining
    /// blocks with the previous block's last value keeps the first difference of each block small.
    /// </param>
    /// <returns>
    /// The number of bytes written, from the start of <paramref name="destination"/>. No byte past it is touched.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than the encoding, or overlaps <paramref name="values"/>. Nothing is
    /// written.
    /// </exception>
    public static int EncodeDelta(ReadOnlySpan<uint> values, Span<byte> destination, uint initial = 0) =>
        EncodeCore(values, destination, initial, uint.MaxValue);

    /// <summary>
    /// Decodes <c>destination.Length</c> values from <paramref name="source"/> into <paramref name="destination"/>
    /// and returns the number of bytes they occupied.
    /// </summary>
    /// <param name="source">
    /// The encoded block, starting at its first control byte. Bytes after the block are ignored, so a buffer of
    /// concatenated blocks can be passed whole.
    /// </param>
    /// <param name="destination">The buffer to fill. Its length is the number of values to decode.</param>
    /// <returns>The number of bytes the block occupies in <paramref name="source"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="source"/> is too short to hold <c>destination.Length</c> values, or
    /// <paramref name="destination"/> overlaps it. Nothing is written.
    /// </exception>
    public static int Decode(ReadOnlySpan<byte> source, Span<uint> destination) =>
        DecodeCore(source, destination, 0, delta: false);

    /// <summary>
    /// Decodes <c>destination.Length</c> delta-encoded values from <paramref name="source"/> into
    /// <paramref name="destination"/>, adding each difference to the value before it (the first to
    /// <paramref name="initial"/>), and returns the number of bytes they occupied.
    /// </summary>
    /// <param name="source">
    /// The block <see cref="EncodeDelta"/> wrote, starting at its first control byte. Bytes after the block are
    /// ignored.
    /// </param>
    /// <param name="destination">The buffer to fill. Its length is the number of values to decode.</param>
    /// <param name="initial">The value <see cref="EncodeDelta"/> was given.</param>
    /// <returns>The number of bytes the block occupies in <paramref name="source"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="source"/> is too short to hold <c>destination.Length</c> values, or
    /// <paramref name="destination"/> overlaps it. Nothing is written.
    /// </exception>
    public static int DecodeDelta(ReadOnlySpan<byte> source, Span<uint> destination, uint initial = 0) =>
        DecodeCore(source, destination, initial, delta: true);

    /// <summary>
    /// Returns the number of bytes an encoded block of <paramref name="count"/> values occupies, reading only its
    /// control bytes. Use it to skip a block without decoding it. Delta-encoded blocks have the same layout.
    /// </summary>
    /// <param name="source">The encoded block, starting at its first control byte.</param>
    /// <param name="count">The number of values in the block.</param>
    /// <returns>The block's length in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="source"/> is shorter than the block its control bytes describe.
    /// </exception>
    public static int GetStreamLength(ReadOnlySpan<byte> source, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return StreamLength(source, count, nameof(source));
    }

    // ── Encoding ────────────────────────────────────────────────────────────────

    // The 2-bit length code of x: 0 for one byte, up to 3 for four. Log2 of (x | 1) is the index of the highest
    // set bit (0 for x = 0), and every 8 bits of it is one more byte. Branch-free, so mixed widths cost nothing.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Code(uint x) => BitOperations.Log2(x | 1) >> 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ControlLength(int count) => (int)(((uint)count + 3) >> 2);

    // keep is 0 for plain coding (prev stays 0, so x is the value) and all ones for delta coding.
    private static long EncodedLength(ReadOnlySpan<uint> values, uint prev, uint keep)
    {
        long total = ControlLength(values.Length) + (long)values.Length;
        foreach (uint value in values)
        {
            total += Code(value - prev);
            prev = value & keep;
        }

        return total;
    }

    private static int ToLength(long length, string paramName)
    {
        if (length > int.MaxValue)
            throw new ArgumentOutOfRangeException(paramName, "The encoding would exceed int.MaxValue bytes.");
        return (int)length;
    }

    private static int EncodeCore(ReadOnlySpan<uint> values, Span<byte> destination, uint prev, uint keep)
    {
        // The sizing check below reads every value before the first write, and the loop then reads them again: a
        // destination that aliased the values would overwrite some before they were encoded. (Values that change
        // between the two reads for any other reason cannot push a store past the destination: see Put.)
        if (Overlap(ref Unsafe.As<uint, byte>(ref MemoryMarshal.GetReference(values)), (nuint)values.Length * sizeof(uint),
                ref MemoryMarshal.GetReference(destination), (nuint)destination.Length))
            throw new ArgumentException("Destination must not overlap the values being encoded.", nameof(destination));

        int n = values.Length;
        int controlLength = ControlLength(n);

        // A destination shorter than the worst case is fine if the actual encoding fits; check before writing.
        if (destination.Length < controlLength + 4L * n &&
            EncodedLength(values, prev, keep) > destination.Length)
        {
            throw new ArgumentException(
                "Destination is too short for the encoded values. Size it with GetMaxEncodedLength, or with " +
                "GetEncodedLength / GetEncodedLengthDelta.",
                nameof(destination));
        }

        ref byte dst = ref MemoryMarshal.GetReference(destination);
        ref uint src = ref MemoryMarshal.GetReference(values);

        // A value is written as a full 4-byte store and the cursor advances by its real length, which leaves up to
        // three bytes of garbage past it. That is safe only while at least three more values follow, since each
        // writes at least one byte over the garbage; the last three values are written byte by byte, so nothing past
        // the returned length is touched. The wide store must also fit inside the destination.
        int lastWide = destination.Length - sizeof(uint);
        int d = controlLength;
        int i = 0;
        int wideGroups = Math.Max(0, (n - 3) >> 2);

        for (int g = 0; g < wideGroups; g++)
        {
            uint v0 = Unsafe.Add(ref src, i);
            uint v1 = Unsafe.Add(ref src, i + 1);
            uint v2 = Unsafe.Add(ref src, i + 2);
            uint v3 = Unsafe.Add(ref src, i + 3);
            uint x0 = v0 - prev;
            uint x1 = v1 - (v0 & keep);
            uint x2 = v2 - (v1 & keep);
            uint x3 = v3 - (v2 & keep);
            prev = v3 & keep;

            int c0 = Code(x0), c1 = Code(x1), c2 = Code(x2), c3 = Code(x3);
            Put(destination, ref dst, ref d, lastWide, x0, c0);
            Put(destination, ref dst, ref d, lastWide, x1, c1);
            Put(destination, ref dst, ref d, lastWide, x2, c2);
            Put(destination, ref dst, ref d, lastWide, x3, c3);
            Unsafe.Add(ref dst, g) = (byte)(c0 | (c1 << 2) | (c2 << 4) | (c3 << 6));
            i += 4;
        }

        // The remaining 0 to 6 values, the last three of them byte by byte.
        int control = 0;
        for (; i < n; i++)
        {
            uint value = Unsafe.Add(ref src, i);
            uint x = value - prev;
            prev = value & keep;
            int code = Code(x);
            Put(destination, ref dst, ref d, i < n - 3 ? lastWide : -1, x, code);
            control |= code << (2 * (i & 3));
            if ((i & 3) == 3 || i == n - 1)
            {
                Unsafe.Add(ref dst, i >> 2) = (byte)control;
                control = 0;
            }
        }

        return d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Put(Span<byte> destination, ref byte dst, ref int d, int lastWide, uint x, int code)
    {
        if (d <= lastWide)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, d), LittleEndian(x));
        }
        else
        {
            // The block was sized from an earlier read of the values. If one has since grown (another thread
            // wrote it, or the same memory is mapped twice), the bytes no longer fit, so these stores are checked:
            // the call throws rather than writing past the end of the destination. A wide store needs no check,
            // since d <= lastWide keeps all four bytes inside it.
            for (int b = 0; b <= code; b++)
                destination[d + b] = (byte)(x >> (8 * b));
        }

        d += code + 1;
    }

    // Whether two byte ranges share an address: MemoryExtensions.Overlaps's arithmetic, on lengths in bytes that
    // need not fit an int (a span of 2^29 or more uints is past what MemoryMarshal.AsBytes can return).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Overlap(ref byte first, nuint firstLength, ref byte second, nuint secondLength)
    {
        // An empty range overlaps nothing, wherever its reference points (MemoryExtensions.Overlaps checks this first).
        if (firstLength == 0 || secondLength == 0)
            return false;

        nint offset = Unsafe.ByteOffset(ref first, ref second);
        return (nuint)offset < firstLength || (nuint)(-offset) < secondLength;
    }

    [ExcludeFromCodeCoverage(Justification = EndiannessJustification)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint LittleEndian(uint x) =>
        BitConverter.IsLittleEndian ? x : BinaryPrimitives.ReverseEndianness(x);

    // ── Decoding ────────────────────────────────────────────────────────────────

    // Validates that source holds the control bytes and the data bytes they describe for count values, and
    // returns the block's length. Runs before any decoding writes, so a truncated source never half-fills the
    // destination, and proves the control bytes in range, which the decoders below read without bounds checks.
    private static int StreamLength(ReadOnlySpan<byte> source, int count, string paramName)
    {
        int controlLength = ControlLength(count);
        if (source.Length < controlLength)
        {
            throw new ArgumentException(
                $"Source holds {source.Length} bytes, fewer than the {controlLength} control bytes of {count} values.",
                paramName);
        }

        ref byte src = ref MemoryMarshal.GetReference(source);
        int fullGroups = count >> 2;

        // A full group occupies 4 bytes plus the sum of its four codes. Sum the codes of eight control bytes at a
        // time inside one ulong (SWAR): pairs of codes, then nibbles, leave each byte holding its own code sum
        // (at most 12), and the multiply adds the eight bytes into the top one (at most 96, so nothing carries).
        // A byte sum does not depend on byte order, so this holds on any host.
        long codeSum = 0;
        int g = 0;
        for (; g + 8 <= fullGroups; g += 8)
        {
            ulong x = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, g));
            x = (x & 0x3333_3333_3333_3333UL) + ((x >> 2) & 0x3333_3333_3333_3333UL);
            x = (x & 0x0F0F_0F0F_0F0F_0F0FUL) + ((x >> 4) & 0x0F0F_0F0F_0F0F_0F0FUL);
            codeSum += (long)((x * 0x0101_0101_0101_0101UL) >> 56);
        }

        ref byte lengths = ref MemoryMarshal.GetArrayDataReference(Lengths);
        for (; g < fullGroups; g++)
            codeSum += Unsafe.Add(ref lengths, Unsafe.Add(ref src, g)) - 4;

        long total = controlLength + 4L * fullGroups + codeSum;
        int remainder = count & 3;
        if (remainder != 0)
        {
            int control = Unsafe.Add(ref src, fullGroups);
            for (int lane = 0; lane < remainder; lane++)
                total += ((control >> (2 * lane)) & 3) + 1;
        }

        if (total > source.Length)
        {
            throw new ArgumentException(
                $"Source holds {source.Length} bytes, but the control bytes of {count} values describe a block of {total}.",
                paramName);
        }

        return (int)total;
    }

    private static int DecodeCore(ReadOnlySpan<byte> source, Span<uint> destination, uint prev, bool delta)
    {
        // The length check reads the control bytes before the first write, and the decoders read them again: a
        // destination that aliased the source would overwrite control and data bytes before they were decoded.
        // (Control bytes that change between the two reads for any other reason cannot send a read past the
        // source: the vector loops stop at lastLoad, and the scalar loop below reads its data bytes checked.)
        if (Overlap(ref MemoryMarshal.GetReference(source), (nuint)source.Length,
                ref Unsafe.As<uint, byte>(ref MemoryMarshal.GetReference(destination)), (nuint)destination.Length * sizeof(uint)))
            throw new ArgumentException("Destination must not overlap the source being decoded.", nameof(destination));

        int n = destination.Length;
        int total = StreamLength(source, n, nameof(source));

        int d = ControlLength(n);
        int i = DecodeVector(source, destination, ref d, ref prev, delta);

        // The scalar loop decodes whatever the vector loop left: on a SIMD host, the values whose 16-byte load
        // would run past the end of source and the final partial group; on any other host, everything.
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref uint dst = ref MemoryMarshal.GetReference(destination);
        uint keep = delta ? uint.MaxValue : 0;
        for (; i < n; i++)
        {
            int code = (Unsafe.Add(ref src, i >> 2) >> (2 * (i & 3))) & 3;
            uint x = 0;

            // Checked reads: the control bytes were validated once, by StreamLength. If one has changed since
            // (another thread wrote it, or the same memory is mapped twice), its data may no longer end inside
            // source, and the call throws rather than reading past it.
            for (int b = 0; b <= code; b++)
                x |= (uint)source[d + b] << (8 * b);
            d += code + 1;

            x += prev;
            prev = x & keep;
            Unsafe.Add(ref dst, i) = x;
        }

        // d equals total unless the control bytes changed after the length check, in which case the values are
        // unspecified but every read stayed inside source; the call still reports the length it validated.
        return total;
    }

    // Returns the number of values decoded (a multiple of four), advancing d past their data and prev to the last
    // of them when delta coding.
    [ExcludeFromCodeCoverage(Justification = VectorDispatchJustification)]
    private static int DecodeVector(ReadOnlySpan<byte> source, Span<uint> destination, ref int d, ref uint prev, bool delta)
    {
        if (!Vector128.IsHardwareAccelerated || !BitConverter.IsLittleEndian)
            return 0;

        return delta
            ? DecodeDeltaVector(source, destination, ref d, ref prev)
            : DecodePlainVector(source, destination, ref d);
    }

    private static int DecodePlainVector(ReadOnlySpan<byte> source, Span<uint> destination, ref int d)
    {
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref uint dst = ref MemoryMarshal.GetReference(destination);
        ref byte shuffles = ref MemoryMarshal.GetArrayDataReference(Shuffles);
        ref byte lengths = ref MemoryMarshal.GetArrayDataReference(Lengths);

        int fullGroups = destination.Length >> 2;
        int lastLoad = source.Length - Vector128<byte>.Count;
        int pos = d;
        int g = 0;

        // Each step reads 16 bytes at pos whatever the group's real length (4 to 16), so it runs only while that
        // whole load stays inside source.
        for (; g < fullGroups && pos <= lastLoad; g++)
        {
            int control = Unsafe.Add(ref src, g);
            Vector128<byte> data = Vector128.LoadUnsafe(ref src, (nuint)pos);
            Vector128<byte> mask = Vector128.LoadUnsafe(ref shuffles, (nuint)(control << 4));
            Vector128.ShuffleNative(data, mask).AsUInt32().StoreUnsafe(ref dst, (nuint)(g << 2));
            pos += Unsafe.Add(ref lengths, control);
        }

        d = pos;
        return g << 2;
    }

    private static int DecodeDeltaVector(ReadOnlySpan<byte> source, Span<uint> destination, ref int d, ref uint prev)
    {
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref uint dst = ref MemoryMarshal.GetReference(destination);
        ref byte shuffles = ref MemoryMarshal.GetArrayDataReference(Shuffles);
        ref byte lengths = ref MemoryMarshal.GetArrayDataReference(Lengths);

        int fullGroups = destination.Length >> 2;
        int lastLoad = source.Length - Vector128<byte>.Count;
        int pos = d;
        int g = 0;
        Vector128<uint> carry = Vector128.Create(prev);

        for (; g < fullGroups && pos <= lastLoad; g++)
        {
            int control = Unsafe.Add(ref src, g);
            Vector128<byte> data = Vector128.LoadUnsafe(ref src, (nuint)pos);
            Vector128<byte> mask = Vector128.LoadUnsafe(ref shuffles, (nuint)(control << 4));
            Vector128<uint> v = Vector128.ShuffleNative(data, mask).AsUInt32();

            // In-register inclusive prefix sum of the four differences, then add the running total. Shuffle
            // index 4 is out of range for four lanes and selects zero.
            v += Vector128.Shuffle(v, Vector128.Create(4u, 0, 1, 2));
            v += Vector128.Shuffle(v, Vector128.Create(4u, 4, 0, 1));
            v += carry;
            carry = Vector128.Shuffle(v, Vector128.Create(3u));

            v.StoreUnsafe(ref dst, (nuint)(g << 2));
            pos += Unsafe.Add(ref lengths, control);
        }

        d = pos;
        prev = carry.ToScalar();
        return g << 2;
    }

    // ── Tables ──────────────────────────────────────────────────────────────────

    private static byte[] BuildLengths()
    {
        byte[] table = new byte[256];
        for (int control = 0; control < 256; control++)
        {
            int sum = 0;
            for (int lane = 0; lane < 4; lane++)
                sum += ((control >> (2 * lane)) & 3) + 1;
            table[control] = (byte)sum;
        }

        return table;
    }

    private static byte[] BuildShuffles()
    {
        byte[] table = new byte[256 * 16];
        for (int control = 0; control < 256; control++)
        {
            int source = 0;
            for (int lane = 0; lane < 4; lane++)
            {
                int length = ((control >> (2 * lane)) & 3) + 1;
                for (int b = 0; b < 4; b++)
                    table[(control << 4) + (lane << 2) + b] = b < length ? (byte)(source + b) : (byte)0xFF;
                source += length;
            }
        }

        return table;
    }
}
