using System.IO;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Primitives;

/// <summary>
/// <see cref="StreamVByte"/> against the varint codecs a caller has today, encoding and decoding blocks of
/// <c>ItemCount</c> 32-bit values (issue #692).
/// </summary>
/// <remarks>
/// <para>
/// Three arms per operation:
/// </para>
/// <list type="bullet">
///   <item><description>
///     <c>BinaryReader</c> / <c>BinaryWriter</c> (the dashboard baseline): <c>Read7BitEncodedInt</c> /
///     <c>Write7BitEncodedInt</c> over a <see cref="MemoryStream"/>, the reader and writer built once in setup, the BCL's only public varint.
///   </description></item>
///   <item><description>
///     <c>VarInt</c>: the same LEB128 format through <see cref="VarInt"/>'s span methods, with no stream. This is
///     the honest baseline, and the one the docs quote; its op names carry a <c>VarInt</c> suffix so the
///     dashboard keeps the BCL series on the card.
///   </description></item>
///   <item><description><c>StreamVByte</c>: the candidate.</description></item>
/// </list>
/// <para>
/// <b>Inputs.</b> <c>Encode</c> / <c>Decode</c> use values whose byte width (1 to 4) is drawn uniformly per value,
/// so a byte-at-a-time decoder's branches cannot be predicted. <c>DecodeSmall</c> uses plain values below 200, which LEB128 stores in one byte below 128 and two above. <c>DecodeDelta</c> uses a sorted sequence with
/// gaps below 300, the shape delta coding is for, and the LEB128 arms decode the same differences and add them
/// up. Each invocation works on the next block of a pool of at least 2^19 values in total, so neither the branch
/// predictor nor the cache sees the same block again soon: a replayed 1,000-value block is learned by the
/// predictor and flatters the branchy arms.
/// </para>
/// </remarks>
[MemoryDiagnoser(false)]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class StreamVByteBenchmark
{
    private const int PoolValues = 1 << 19;

    private uint[][] mixed = null!;
    private uint[][] sorted = null!;
    private uint[][] small = null!;

    private byte[][] svbMixed = null!;
    private byte[][] svbSorted = null!;
    private byte[][] svbSmall = null!;
    private byte[][] lebMixed = null!;
    private byte[][] lebSorted = null!;
    private byte[][] lebSmall = null!;

    private byte[] encodeBuffer = null!;
    private uint[] decodeBuffer = null!;

    private MemoryStream writeStream = null!;
    private BinaryWriter writer = null!;
    private BinaryReader[] mixedReaders = null!;
    private BinaryReader[] sortedReaders = null!;
    private BinaryReader[] smallReaders = null!;

    private int next;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        int blocks = Math.Max(16, PoolValues / ItemCount);
        var rng = new Random(12345);

        mixed = new uint[blocks][];
        sorted = new uint[blocks][];
        small = new uint[blocks][];
        svbMixed = new byte[blocks][];
        svbSorted = new byte[blocks][];
        svbSmall = new byte[blocks][];
        lebMixed = new byte[blocks][];
        lebSorted = new byte[blocks][];
        lebSmall = new byte[blocks][];
        mixedReaders = new BinaryReader[blocks];
        sortedReaders = new BinaryReader[blocks];
        smallReaders = new BinaryReader[blocks];

        for (int b = 0; b < blocks; b++)
        {
            uint[] m = new uint[ItemCount];
            uint[] s = new uint[ItemCount];
            uint[] sm = new uint[ItemCount];
            uint current = (uint)rng.Next();
            for (int i = 0; i < ItemCount; i++)
            {
                int bytes = rng.Next(1, 5);
                uint low = bytes == 1 ? 0 : 1u << (8 * (bytes - 1));
                ulong high = 1UL << (8 * bytes);
                m[i] = (uint)(low + (ulong)(rng.NextDouble() * (high - low)));
                s[i] = current += (uint)rng.Next(0, 300);
                sm[i] = (uint)rng.Next(0, 200);
            }

            mixed[b] = m;
            sorted[b] = s;
            small[b] = sm;

            svbMixed[b] = new byte[StreamVByte.GetEncodedLength(m)];
            StreamVByte.Encode(m, svbMixed[b]);
            svbSorted[b] = new byte[StreamVByte.GetEncodedLengthDelta(s, s[0])];
            StreamVByte.EncodeDelta(s, svbSorted[b], s[0]);
            svbSmall[b] = new byte[StreamVByte.GetEncodedLength(sm)];
            StreamVByte.Encode(sm, svbSmall[b]);

            lebMixed[b] = Leb128(m, 0, delta: false);
            lebSorted[b] = Leb128(s, s[0], delta: true);
            lebSmall[b] = Leb128(sm, 0, delta: false);
            mixedReaders[b] = new BinaryReader(new MemoryStream(lebMixed[b], writable: false));
            sortedReaders[b] = new BinaryReader(new MemoryStream(lebSorted[b], writable: false));
            smallReaders[b] = new BinaryReader(new MemoryStream(lebSmall[b], writable: false));
        }

        encodeBuffer = new byte[ItemCount * VarInt.MaxVarIntLength32];
        decodeBuffer = new uint[ItemCount];
        writeStream = new MemoryStream(encodeBuffer.Length);
        writer = new BinaryWriter(writeStream);
    }

    private int NextBlock()
    {
        int block = next;
        next = block + 1 == mixed.Length ? 0 : block + 1;
        return block;
    }

    // ── Encode ───────────────────────────────────────────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("Encode")]
    public long BinaryWriter_Encode()
    {
        uint[] values = mixed[NextBlock()];
        writeStream.Position = 0;
        foreach (uint value in values)
            writer.Write7BitEncodedInt((int)value);
        writer.Flush();
        return writeStream.Position;
    }

    [Benchmark, BenchmarkCategory("Encode")]
    public int VarInt_EncodeVarInt()
    {
        uint[] values = mixed[NextBlock()];
        Span<byte> destination = encodeBuffer;
        int offset = 0;
        foreach (uint value in values)
        {
            VarInt.TryWriteVarInt(destination.Slice(offset), value, out int written);
            offset += written;
        }

        return offset;
    }

    [Benchmark, BenchmarkCategory("Encode")]
    public int StreamVByte_Encode() => StreamVByte.Encode(mixed[NextBlock()], encodeBuffer);

    // ── Decode ───────────────────────────────────────────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("Decode")]
    public uint BinaryReader_Decode()
    {
        BinaryReader reader = mixedReaders[NextBlock()];
        reader.BaseStream.Position = 0;
        uint[] destination = decodeBuffer;
        for (int i = 0; i < destination.Length; i++)
            destination[i] = (uint)reader.Read7BitEncodedInt();
        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("Decode")]
    public uint VarInt_DecodeVarInt()
    {
        ReadOnlySpan<byte> source = lebMixed[NextBlock()];
        uint[] destination = decodeBuffer;
        int offset = 0;
        for (int i = 0; i < destination.Length; i++)
        {
            VarInt.TryReadVarInt(source.Slice(offset), out uint value, out int read);
            destination[i] = value;
            offset += read;
        }

        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("Decode")]
    public uint StreamVByte_Decode()
    {
        StreamVByte.Decode(svbMixed[NextBlock()], decodeBuffer);
        return decodeBuffer[^1];
    }

    // ── DecodeSmall: plain values below 200 ──────────────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("DecodeSmall")]
    public uint BinaryReader_DecodeSmall()
    {
        BinaryReader reader = smallReaders[NextBlock()];
        reader.BaseStream.Position = 0;
        uint[] destination = decodeBuffer;
        for (int i = 0; i < destination.Length; i++)
            destination[i] = (uint)reader.Read7BitEncodedInt();
        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("DecodeSmall")]
    public uint VarInt_DecodeSmallVarInt()
    {
        ReadOnlySpan<byte> source = lebSmall[NextBlock()];
        uint[] destination = decodeBuffer;
        int offset = 0;
        for (int i = 0; i < destination.Length; i++)
        {
            VarInt.TryReadVarInt(source.Slice(offset), out uint value, out int read);
            destination[i] = value;
            offset += read;
        }

        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("DecodeSmall")]
    public uint StreamVByte_DecodeSmall()
    {
        StreamVByte.Decode(svbSmall[NextBlock()], decodeBuffer);
        return decodeBuffer[^1];
    }

    // ── DecodeDelta: sorted input, differences coded ─────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("DecodeDelta")]
    public uint BinaryReader_DecodeDelta()
    {
        int block = NextBlock();
        BinaryReader reader = sortedReaders[block];
        reader.BaseStream.Position = 0;
        uint[] destination = decodeBuffer;
        uint previous = sorted[block][0];
        for (int i = 0; i < destination.Length; i++)
            destination[i] = previous += (uint)reader.Read7BitEncodedInt();
        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("DecodeDelta")]
    public uint VarInt_DecodeDeltaVarInt()
    {
        int block = NextBlock();
        ReadOnlySpan<byte> source = lebSorted[block];
        uint[] destination = decodeBuffer;
        uint previous = sorted[block][0];
        int offset = 0;
        for (int i = 0; i < destination.Length; i++)
        {
            VarInt.TryReadVarInt(source.Slice(offset), out uint difference, out int read);
            destination[i] = previous += difference;
            offset += read;
        }

        return destination[^1];
    }

    [Benchmark, BenchmarkCategory("DecodeDelta")]
    public uint StreamVByte_DecodeDelta()
    {
        int block = NextBlock();
        StreamVByte.DecodeDelta(svbSorted[block], decodeBuffer, sorted[block][0]);
        return decodeBuffer[^1];
    }

    private static byte[] Leb128(uint[] values, uint previous, bool delta)
    {
        byte[] buffer = new byte[values.Length * VarInt.MaxVarIntLength32];
        int offset = 0;
        foreach (uint value in values)
        {
            uint x = delta ? value - previous : value;
            previous = value;
            VarInt.TryWriteVarInt(buffer.AsSpan(offset), x, out int written);
            offset += written;
        }

        return buffer.AsSpan(0, offset).ToArray();
    }
}
