using System.Numerics;
using BenchmarkDotNet.Attributes;
using Celerity.Collections;

// Where the linear scan catches up with HammingIndex as the distance grows: the sweep behind the crossover the
// docs quote. HammingIndexBenchmark measures distances 3 and 7 on every merge; this class rides the extended
// suite, since it answers a question asked once while choosing a structure, not on every merge.
//
// An index built for distance k cuts the 64 bits into k + 1 blocks, and a query computes a distance for every
// entry of the k + 1 buckets its blocks select: about Count * (the sum of 2^-w over the blocks) of them for
// uniformly random fingerprints, w being a block's width. That share is what the sweep moves through:
//
//     k = 10   nine 6-bit and two 5-bit blocks     13/64, about a fifth of the collection
//     k = 12   twelve 5-bit and one 4-bit block    7/16
//     k = 14   four 5-bit and eleven 4-bit blocks  13/16
//     k = 15   sixteen 4-bit blocks                all of it
//
// The scan does the same work for each fingerprint it visits (a load, an XOR, a population count and a compare),
// so the index's lead should shrink to about the inverse of that share and vanish at 15.
//
// The data and queries are HammingIndexBenchmark's: uniformly random fingerprints, and a stream of half
// near-duplicates (1 to 3 bits flipped) and half fresh fingerprints, 100 a call from a pool of 1,000,000 that
// repeats too seldom for the branch predictor to learn. Each index is built with MaxDistance equal to the
// distance it is queried at, as a caller would build it. The scan's distance is a parameter here rather than a
// constant; on the M4 the scan took the same time either way (about 160 us for 1,000 fingerprints and 16 ms for
// 100,000, here and in HammingIndexBenchmark).
//
//   dotnet run -c Release -- --filter '*HammingIndexDistance*'
[MemoryDiagnoser]
public class HammingIndexDistanceBenchmark
{
    private ulong[] fingerprints = null!;
    private ulong[] queries = null!;
    private int cursor;
    private HammingIndex<int> index = null!;

    [Params(10, 12, 14, 15)]
    public int Distance;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);
        fingerprints = HammingIndexBenchmark.RandomFingerprints(rand, ItemCount);
        queries = HammingIndexBenchmark.DedupQueries(rand, fingerprints, HammingIndexBenchmark.QueryPoolSize);
        index = HammingIndexBenchmark.BuildIndex(fingerprints, Distance);
    }

    [Benchmark(Baseline = true)]
    public int Array_CountWithin()
    {
        ulong[] stored = fingerprints;
        int distance = Distance;
        int total = 0;
        foreach (ulong query in NextQueries())
        {
            for (int i = 0; i < stored.Length; i++)
            {
                if (BitOperations.PopCount(stored[i] ^ query) <= distance)
                    total++;
            }
        }

        return total;
    }

    [Benchmark]
    public int HammingIndex_CountWithin()
    {
        HammingIndex<int> searched = index;
        int distance = Distance;
        int total = 0;
        foreach (ulong query in NextQueries())
            total += searched.CountWithin(query, distance);
        return total;
    }

    // The next QueryCount queries of the pool, wrapping at its end.
    private ReadOnlySpan<ulong> NextQueries()
    {
        int start = cursor;
        cursor = (start + HammingIndexBenchmark.QueryCount) % HammingIndexBenchmark.QueryPoolSize;
        return queries.AsSpan(start, HammingIndexBenchmark.QueryCount);
    }
}
