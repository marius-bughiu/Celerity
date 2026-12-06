using System.Buffers.Binary;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// The wire format of <see cref="InvertibleBloomFilter"/>: the type exists to be sent to another process,
/// so the bytes are a contract. A golden vector pins the layout <em>and</em> the cell routing and check
/// hash, since a filter written by one release must subtract correctly from a filter built by the next.
/// </summary>
public class InvertibleBloomFilterSerializationTests
{
    // new InvertibleBloomFilter(6, 3, seed: 1) after Add(1), Add(2), Remove(3).
    private const string GoldenHex =
        "49424601" + "03000000" + "06000000" + "0100000000000000"
        + "00000000" + "0200000000000000" + "2299908AD383CFAA"
        + "01000000" + "0200000000000000" + "76C1498238ECF54D"
        + "01000000" + "0200000000000000" + "76C1498238ECF54D"
        + "00000000" + "0200000000000000" + "2299908AD383CFAA"
        + "00000000" + "0000000000000000" + "0000000000000000"
        + "01000000" + "0000000000000000" + "5458D908EB6F3AE7";

    private static InvertibleBloomFilter GoldenFilter()
    {
        var filter = new InvertibleBloomFilter(6, 3, 1);
        filter.Add(1);
        filter.Add(2);
        filter.Remove(3);
        return filter;
    }

    [Fact]
    public void ToArray_MatchesTheGoldenVector()
        => Assert.Equal(GoldenHex, Convert.ToHexString(GoldenFilter().ToArray()));

    [Fact]
    public void ReadFrom_OfTheGoldenVector_CancelsAgainstTheSameKeys()
    {
        var filter = InvertibleBloomFilter.ReadFrom(Convert.FromHexString(GoldenHex));
        Assert.Equal(6, filter.CellCount);
        Assert.Equal(3, filter.HashCount);
        Assert.Equal(1UL, filter.Seed);

        // Keys 1 and 3 share every cell of this tiny table, so it cannot decode on its own; subtracting
        // a filter rebuilt from the same keys today must still cancel it exactly.
        filter.Subtract(GoldenFilter());
        Assert.True(filter.IsEmpty);
    }

    // The same three keys at four and five hashes, which pins the fourth and fifth partitions' routing:
    // the three-hash vector above never reaches them.
    [Theory]
    [InlineData(4, 8,
        "49424601040000000800000001000000000000000000000002000000000000002299908AD383CFAA"
        + "01000000020000000000000076C1498238ECF54D01000000020000000000000076C1498238ECF54D"
        + "0000000002000000000000002299908AD383CFAA0000000000000000000000000000000000000000"
        + "0100000000000000000000005458D908EB6F3AE702000000030000000000000069ACBD65ABE72173"
        + "FFFFFFFF03000000000000003DF4646D40881B94")]
    [InlineData(5, 10,
        "49424601050000000A00000001000000000000000000000002000000000000002299908AD383CFAA"
        + "01000000020000000000000076C1498238ECF54D01000000020000000000000076C1498238ECF54D"
        + "0000000002000000000000002299908AD383CFAA0000000000000000000000000000000000000000"
        + "0100000000000000000000005458D908EB6F3AE702000000030000000000000069ACBD65ABE72173"
        + "FFFFFFFF03000000000000003DF4646D40881B940000000002000000000000002299908AD383CFAA"
        + "01000000020000000000000076C1498238ECF54D")]
    public void GoldenVectors_PinEveryPartitionsRouting(int hashCount, int cellCount, string hex)
    {
        var built = new InvertibleBloomFilter(cellCount, hashCount, 1);
        built.Add(1);
        built.Add(2);
        built.Remove(3);
        Assert.Equal(hex, Convert.ToHexString(built.ToArray()));

        // A filter written by an earlier release cancels exactly against one built today.
        var read = InvertibleBloomFilter.ReadFrom(Convert.FromHexString(hex));
        read.Subtract(built);
        Assert.True(read.IsEmpty);
    }

    [Fact]
    public void RoundTrip_PreservesEveryByte()
    {
        var filter = new InvertibleBloomFilter(Enumerable.Range(0, 500).Select(i => (ulong)i * 7919), 300, 5, 0xFEEDUL);
        byte[] bytes = filter.ToArray();
        Assert.Equal(filter.SerializedSize, bytes.Length);

        var copy = InvertibleBloomFilter.ReadFrom(bytes);
        Assert.Equal(filter.CellCount, copy.CellCount);
        Assert.Equal(filter.HashCount, copy.HashCount);
        Assert.Equal(filter.Seed, copy.Seed);
        Assert.Equal(bytes, copy.ToArray());
    }

    [Fact]
    public void WriteTo_ReturnsTheSize_AndLeavesTheRestOfALargerBufferAlone()
    {
        var filter = GoldenFilter();
        byte[] buffer = new byte[filter.SerializedSize + 8];
        buffer.AsSpan().Fill(0xEE);

        Assert.Equal(filter.SerializedSize, filter.WriteTo(buffer));
        Assert.Equal(GoldenHex, Convert.ToHexString(buffer, 0, filter.SerializedSize));
        Assert.All(buffer.AsSpan(filter.SerializedSize).ToArray(), b => Assert.Equal(0xEE, b));
    }

    [Fact]
    public void WriteTo_RejectsAShortBuffer()
    {
        var filter = GoldenFilter();
        var ex = Assert.Throws<ArgumentException>(() => filter.WriteTo(new byte[filter.SerializedSize - 1]));
        Assert.Equal("destination", ex.ParamName);
    }

    [Fact]
    public void ReconcilesAcrossTheWire()
    {
        // The intended flow: one side serializes, the other reads, subtracts its own and decodes.
        ulong[] serverKeys = Enumerable.Range(0, 20_000).Select(i => (ulong)i).ToArray();
        ulong[] clientKeys = serverKeys.Where(k => k % 1000 != 0).Append(5_000_000UL).ToArray();
        int cells = InvertibleBloomFilter.RecommendedCellCount(25);

        byte[] wire = new InvertibleBloomFilter(clientKeys, cells).ToArray();

        var server = new InvertibleBloomFilter(serverKeys, cells);
        server.Subtract(InvertibleBloomFilter.ReadFrom(wire));

        var missingOnClient = new List<ulong>();
        var extraOnClient = new List<ulong>();
        Assert.True(server.TryDecode(missingOnClient, extraOnClient));
        Assert.Equal(serverKeys.Except(clientKeys).Order(), missingOnClient.Order());
        Assert.Equal(new ulong[] { 5_000_000 }, extraOnClient);

        // 20,000 eight-byte keys would be 160,000 bytes; the filter is a few hundred.
        Assert.True(wire.Length < 2_000, $"the filter took {wire.Length} bytes");
    }

    public static TheoryData<string, byte[]> MalformedInputs()
    {
        byte[] golden = Convert.FromHexString(GoldenHex);

        byte[] WithInt(int offset, int value)
        {
            byte[] copy = (byte[])golden.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset), value);
            return copy;
        }

        byte[] badMagic = (byte[])golden.Clone();
        badMagic[0] ^= 0xFF;
        byte[] badVersion = (byte[])golden.Clone();
        badVersion[3] = 2;

        return new TheoryData<string, byte[]>
        {
            { "empty", Array.Empty<byte>() },
            { "shorter than the header", golden[..(InvertibleBloomFilter.HeaderSize - 1)] },
            { "bad magic", badMagic },
            { "unknown version", badVersion },
            { "hash count below the range", WithInt(4, 2) },
            { "hash count above the range", WithInt(4, 6) },
            { "cell count below the hash count", WithInt(8, 0) },
            { "cell count above the maximum", WithInt(8, InvertibleBloomFilter.MaxCellCount + 3) },
            { "negative cell count", WithInt(8, -6) },
            { "cell count not a multiple of the hash count", WithInt(8, 7) },
            { "truncated body", golden[..^1] },
            { "trailing bytes", golden.Concat(new byte[] { 0 }).ToArray() },
            { "header only", golden[..InvertibleBloomFilter.HeaderSize] },
        };
    }

    [Theory]
    [MemberData(nameof(MalformedInputs))]
    public void ReadFrom_RejectsMalformedInput(string why, byte[] bytes)
    {
        var ex = Assert.Throws<ArgumentException>(() => InvertibleBloomFilter.ReadFrom(bytes));
        Assert.True(ex.ParamName == "source", $"{why}: wrong parameter name {ex.ParamName}");
    }

    [Fact]
    public void ReadFrom_AcceptsTheLargestShapeHeader_ButChecksTheLength()
    {
        // A header claiming MaxCellCount must be rejected for its length, without allocating the table.
        byte[] header = Convert.FromHexString(GoldenHex)[..InvertibleBloomFilter.HeaderSize];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), InvertibleBloomFilter.MaxCellCount);
        Assert.Throws<ArgumentException>(() => InvertibleBloomFilter.ReadFrom(header));
    }
}
