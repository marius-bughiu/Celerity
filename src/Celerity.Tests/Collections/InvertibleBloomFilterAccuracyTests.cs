using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Decode success at <see cref="InvertibleBloomFilter.RecommendedCellCount"/>, and the size of the
/// filter against the keys it saves sending. The sizing rule promises at least 99% success; these
/// fixed-seed trials (fewer than the 10,000 a size behind the documented figures, to keep CI fast)
/// assert a 98% floor at every hash count, so a regression in the routing or the rule shows up here
/// while chance does not. Two more fixed-seed loops pin what misuse may do at the same sizes: a key
/// left at a net count of ±2 never decodes, and keys at +2 and −2 never read as an empty filter.
/// </summary>
public class InvertibleBloomFilterAccuracyTests
{
    // A filter at the recommended size holding `difference` random keys, each added or removed with equal
    // odds — the state a Subtract of two sets differing by that many keys leaves.
    private static InvertibleBloomFilter BuildDifference(
        Random rng, int difference, int hashCount, HashSet<ulong> plusKeys, HashSet<ulong> minusKeys)
    {
        int cells = InvertibleBloomFilter.RecommendedCellCount(difference, hashCount);
        var filter = new InvertibleBloomFilter(cells, hashCount, (ulong)rng.NextInt64());
        for (int i = 0; i < difference; i++)
        {
            ulong key = (ulong)rng.NextInt64();
            if (plusKeys.Contains(key) || minusKeys.Contains(key))
                continue;
            if (rng.Next(2) == 0) { filter.Add(key); plusKeys.Add(key); }
            else { filter.Remove(key); minusKeys.Add(key); }
        }

        return filter;
    }

    private static ulong FreshKey(Random rng, HashSet<ulong> plusKeys, HashSet<ulong> minusKeys)
    {
        ulong key;
        do key = (ulong)rng.NextInt64();
        while (plusKeys.Contains(key) || minusKeys.Contains(key));
        return key;
    }

    // Builds a difference of `difference` keys and decodes it.
    private static bool DecodesExactly(Random rng, int difference, int hashCount)
    {
        var plusKeys = new HashSet<ulong>();
        var minusKeys = new HashSet<ulong>();
        var filter = BuildDifference(rng, difference, hashCount, plusKeys, minusKeys);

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
    public void AKeyAtPlusOrMinusTwo_NeverDecodes_AtTheRecommendedSize()
    {
        // A key added twice to one side only, or removed from a side that does not hold it while the other
        // side holds it, sits at a net count of ±2 after Subtract. It can never peel, so a decode that
        // succeeds has hidden it, and with it whatever key it was mistaken for. 120,000 filters, each a
        // difference of d keys at the recommended size plus one key at ±2, at the sizes where such a key
        // most often shares every cell with another. Under an XOR check sum, 15 of these 120,000 decoded
        // with a wrong list; the count-weighted sum must stall every one.
        var rng = new Random(6_912);
        int trials = 0;
        int decoded = 0;
        for (int hashCount = InvertibleBloomFilter.MinHashCount; hashCount <= InvertibleBloomFilter.MaxHashCount; hashCount++)
        {
            foreach (int difference in new[] { 1, 2, 3, 5, 8, 10, 16, 20 })
            {
                for (int t = 0; t < 5_000; t++)
                {
                    var plusKeys = new HashSet<ulong>();
                    var minusKeys = new HashSet<ulong>();
                    var filter = BuildDifference(rng, difference, hashCount, plusKeys, minusKeys);
                    ulong doubled = FreshKey(rng, plusKeys, minusKeys);
                    if (rng.Next(2) == 0) { filter.Add(doubled); filter.Add(doubled); }
                    else { filter.Remove(doubled); filter.Remove(doubled); }

                    var plus = new List<ulong>();
                    var minus = new List<ulong>();
                    trials++;
                    if (filter.TryDecode(plus, minus))
                        decoded++;
                    else
                        Assert.True(plus.Count == 0 && minus.Count == 0, "a failed decode modified its outputs");
                }
            }
        }

        Assert.True(decoded == 0, $"{decoded} of {trials} filters holding a key at ±2 decoded");
    }

    [Fact]
    public void KeysAtOppositeTwos_NeverReadAsEqualSets_AtTheRecommendedSize()
    {
        // One side added x twice and the other added y twice (or each removed a key only the other holds):
        // x nets +2 and y −2. Where the two share every cell, an XOR check sum cancelled them, so IsEmpty
        // reported equal sets and the decode succeeded with nothing listed: 14 of these 120,000 at the
        // smallest table. Weighted by count they leave 2·(c(x) − c(y)) behind.
        var rng = new Random(6_913);
        int trials = 0;
        int empty = 0;
        int decoded = 0;
        for (int hashCount = InvertibleBloomFilter.MinHashCount; hashCount <= InvertibleBloomFilter.MaxHashCount; hashCount++)
        {
            int cells = InvertibleBloomFilter.RecommendedCellCount(0, hashCount);
            for (int t = 0; t < 40_000; t++)
            {
                var filter = new InvertibleBloomFilter(cells, hashCount, (ulong)rng.NextInt64());
                ulong x = (ulong)rng.NextInt64();
                ulong y;
                do y = (ulong)rng.NextInt64();
                while (y == x);
                filter.Add(x);
                filter.Add(x);
                filter.Remove(y);
                filter.Remove(y);

                trials++;
                if (filter.IsEmpty)
                    empty++;
                if (filter.TryDecode(new List<ulong>(), new List<ulong>()))
                    decoded++;
            }
        }

        Assert.True(empty == 0 && decoded == 0,
            $"of {trials} filters holding keys at +2 and −2, {empty} read as empty and {decoded} decoded");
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
