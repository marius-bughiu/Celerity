using System.Buffers.Binary;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// The cases where cells hold more than one key: keys that share every cell, structured (sequential)
/// keys, and tables tampered with on the wire. Decoding must stall cleanly in each — return
/// <c>false</c> and touch neither output — and never report a key that is not in the difference or loop
/// forever on a table no honest filter could produce.
/// </summary>
public class InvertibleBloomFilterCollisionTests
{
    private const int Header = InvertibleBloomFilter.HeaderSize;
    private const int CellSize = InvertibleBloomFilter.SerializedCellSize;

    [Fact]
    public void TwoKeysSharingEveryCell_CannotBeSeparated()
    {
        // With one cell a partition every key shares every cell, so two keys always form a stopping set.
        var filter = new InvertibleBloomFilter(3, 3);
        filter.Add(10);
        filter.Add(20);
        Assert.False(filter.TryDecode(new List<ulong>(), new List<ulong>()));

        // One added and one removed cancel the count to zero in every cell; still undecodable.
        var mixed = new InvertibleBloomFilter(3, 3);
        mixed.Add(10);
        mixed.Remove(20);
        Assert.False(mixed.IsEmpty);
        Assert.False(mixed.TryDecode(new List<ulong>(), new List<ulong>()));
    }

    [Fact]
    public void SharedKeysCancel_EvenWhenTheyShareEveryCell()
    {
        // Subtraction removes a shared key exactly, whatever else shares its cells.
        var a = new InvertibleBloomFilter(new ulong[] { 1, 2, 3 }, 3, 3);
        var b = new InvertibleBloomFilter(new ulong[] { 1, 3 }, 3, 3);
        a.Subtract(b);

        var plus = new List<ulong>();
        Assert.True(a.TryDecode(plus, new List<ulong>()));
        Assert.Equal(new ulong[] { 2 }, plus);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void SequentialKeys_SpreadAcrossTheCells(int hashCount)
    {
        // Database IDs are dense runs; the routing hash must not map them onto a few cells.
        ulong[] a = Enumerable.Range(0, 50_000).Select(i => (ulong)i).ToArray();
        ulong[] b = a.Where(k => k % 500 != 7).Concat(Enumerable.Range(50_000, 100).Select(i => (ulong)i)).ToArray();
        int cells = InvertibleBloomFilter.RecommendedCellCount(200, hashCount);

        var fa = new InvertibleBloomFilter(a, cells, hashCount);
        fa.Subtract(new InvertibleBloomFilter(b, cells, hashCount));

        var onlyA = new List<ulong>();
        var onlyB = new List<ulong>();
        Assert.True(fa.TryDecode(onlyA, onlyB));
        Assert.Equal(a.Except(b).Order(), onlyA.Order());
        Assert.Equal(b.Except(a).Order(), onlyB.Order());
    }

    [Fact]
    public void ACraftedCycle_FailsInsteadOfLoopingForever()
    {
        // Keep only the first of a key's three cells. Peeling it pushes the key, negated, into the other
        // two; peeling one of those pushes it back. An honest table never does this, and the peel bound
        // turns the cycle into a failure.
        var filter = new InvertibleBloomFilter(3, 3);
        filter.Add(42);
        byte[] bytes = filter.ToArray();
        bytes.AsSpan(Header + CellSize).Clear();

        var tampered = InvertibleBloomFilter.ReadFrom(bytes);
        var plus = new List<ulong>();
        var minus = new List<ulong>();
        Assert.False(tampered.TryDecode(plus, minus));
        Assert.Empty(plus);
        Assert.Empty(minus);
    }

    [Fact]
    public void AKeyInACellItDoesNotRouteTo_IsNeverReported()
    {
        // A cell holding one key with a matching check hash is still not pure unless that key routes to
        // it. Move a lone key's partition-0 cell to the other slot of partition 0 and drop its other
        // cells: the table must fail to decode rather than report the key.
        var filter = new InvertibleBloomFilter(6, 3, 5);
        filter.Add(1234);
        byte[] bytes = filter.ToArray();

        int occupied = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(Header)) != 0 ? 0 : 1;
        byte[] moved = new byte[bytes.Length];
        bytes.AsSpan(0, Header).CopyTo(moved);
        bytes.AsSpan(Header + occupied * CellSize, CellSize).CopyTo(moved.AsSpan(Header + (1 - occupied) * CellSize));

        var tampered = InvertibleBloomFilter.ReadFrom(moved);
        Assert.False(tampered.IsEmpty);
        var plus = new List<ulong>();
        Assert.False(tampered.TryDecode(plus, new List<ulong>()));
        Assert.Empty(plus);
    }

    [Fact]
    public void ACorruptedCheckHash_StallsDecoding()
    {
        var filter = new InvertibleBloomFilter(new ulong[] { 9 }, 30, 3);
        byte[] bytes = filter.ToArray();
        for (int i = 0; i < filter.CellCount; i++)
            bytes[Header + i * CellSize + 12] ^= 1;   // flip one bit of every check-hash sum

        Assert.False(InvertibleBloomFilter.ReadFrom(bytes).TryDecode(new List<ulong>(), new List<ulong>()));
    }

    [Fact]
    public void DifferentSeeds_RouteTheSameKeysDifferently()
    {
        // Two keys that collide everywhere under one seed are, under another, not likely to.
        ulong[] keys = Enumerable.Range(0, 64).Select(i => (ulong)i).ToArray();
        byte[] first = new InvertibleBloomFilter(keys, 120, 4, 1).ToArray();
        byte[] second = new InvertibleBloomFilter(keys, 120, 4, 2).ToArray();
        Assert.NotEqual(first.AsSpan(Header).ToArray(), second.AsSpan(Header).ToArray());
    }
}
