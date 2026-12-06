using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Decode success at <see cref="InvertibleBloomFilter.RecommendedCellCount"/>, and the size of the
/// filter against the keys it saves sending. The sizing rule promises at least 99% success; these
/// fixed-seed trials (fewer than the 10,000 a size behind the documented figures, to keep CI fast)
/// assert a 98% floor at every hash count, so a regression in the routing or the rule shows up here
/// while chance does not.
/// </summary>
public class InvertibleBloomFilterAccuracyTests
{
    // Builds a filter holding `difference` random keys, each added or removed with equal odds — the
    // state a Subtract of two sets differing by that many keys leaves — and decodes it.
    private static bool DecodesExactly(Random rng, int difference, int hashCount)
    {
        int cells = InvertibleBloomFilter.RecommendedCellCount(difference, hashCount);
        var filter = new InvertibleBloomFilter(cells, hashCount, (ulong)rng.NextInt64());
        var plusKeys = new HashSet<ulong>();
        var minusKeys = new HashSet<ulong>();
        for (int i = 0; i < difference; i++)
        {
            ulong key = (ulong)rng.NextInt64();
            if (plusKeys.Contains(key) || minusKeys.Contains(key))
                continue;
            if (rng.Next(2) == 0) { filter.Add(key); plusKeys.Add(key); }
            else { filter.Remove(key); minusKeys.Add(key); }
        }

        var plus = new List<ulong>();
        var minus = new List<ulong>();
        if (!filter.TryDecode(plus, minus))
            return false;

        // A decode that succeeds must be exact: never a wrong or missing key.
        Assert.True(plusKeys.SetEquals(plus) && plus.Count == plusKeys.Count, "a successful decode listed the wrong added keys");
        Assert.True(minusKeys.SetEquals(minus) && minus.Count == minusKeys.Count, "a successful decode listed the wrong removed keys");
        return true;
    }

    [Theory]
    [InlineData(3, 1, 400)]
    [InlineData(3, 8, 400)]
    [InlineData(3, 50, 400)]
    [InlineData(3, 500, 100)]
    [InlineData(3, 5_000, 20)]
    [InlineData(4, 1, 400)]
    [InlineData(4, 8, 400)]
    [InlineData(4, 32, 400)]
    [InlineData(4, 500, 100)]
    [InlineData(4, 5_000, 20)]
    [InlineData(5, 1, 400)]
    [InlineData(5, 10, 400)]
    [InlineData(5, 100, 200)]
    [InlineData(5, 5_000, 20)]
    public void RecommendedSize_DecodesAtLeast98PercentOfTheTime(int hashCount, int difference, int trials)
    {
        var rng = new Random(hashCount * 1_000_003 + difference);
        int failures = 0;
        for (int t = 0; t < trials; t++)
        {
            if (!DecodesExactly(rng, difference, hashCount))
                failures++;
        }

        Assert.True(failures <= trials / 50,
            $"{failures} of {trials} decodes failed at d = {difference}, k = {hashCount}");
    }

    [Fact]
    public void AHundredKeyDifferenceBetweenTwo100kSets_CostsUnder1PercentOfTheKeyList()
    {
        // The issue's kill criterion: >= 100x smaller than the 800 KB a raw list of 100k keys costs.
        var rng = new Random(690);
        var shared = new HashSet<ulong>();
        while (shared.Count < 100_000)
            shared.Add((ulong)rng.NextInt64());
        ulong[] onlyA = Enumerable.Range(0, 50).Select(_ => (ulong)rng.NextInt64()).Where(k => !shared.Contains(k)).ToArray();
        ulong[] onlyB = Enumerable.Range(0, 50).Select(_ => (ulong)rng.NextInt64()).Where(k => !shared.Contains(k)).ToArray();

        int cells = InvertibleBloomFilter.RecommendedCellCount(100);
        var a = new InvertibleBloomFilter(shared.Concat(onlyA), cells);
        var b = new InvertibleBloomFilter(shared.Concat(onlyB), cells);

        byte[] wire = b.ToArray();
        Assert.True(wire.Length * 100 <= 800_000, $"the filter took {wire.Length} bytes");

        a.Subtract(InvertibleBloomFilter.ReadFrom(wire));
        var listedA = new List<ulong>();
        var listedB = new List<ulong>();
        Assert.True(a.TryDecode(listedA, listedB));
        Assert.Equal(onlyA.Order(), listedA.Order());
        Assert.Equal(onlyB.Order(), listedB.Order());
    }
}
