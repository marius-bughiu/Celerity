using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// HammingIndex<int> vs the linear scan it replaces. .NET has no index over fingerprints under Hamming distance, so
// the honest baseline is what a caller writes instead: the fingerprints in one flat ulong[] and a loop doing one
// BitOperations.PopCount(stored ^ query) per fingerprint. That loop is about as cheap per item as a scan gets
// (a load, an XOR, a population count and a compare), so the index has to win on the number of items it touches,
// not on a slower inner loop. The baseline arms are named Array_* so the dashboard classifies them as the
// reference series, the convention KdTree and HnswIndex use.
//
// The data is uniformly random 64-bit fingerprints, which is what a good SimHash or perceptual hash produces.
// Queries are a realistic dedup stream: half are near-duplicates of a stored fingerprint (1 to 3 random bits
// flipped, so they have at least one match) and half are fresh random fingerprints (almost always no match).
// Every invocation takes the next 100 queries of a pool of 16,000 distinct ones, so the branch predictor cannot
// learn one replayed batch; both arms advance the same cursor by the same 100. The scan loop is written out in
// each baseline arm, with its distance a constant, rather than shared through a helper.
//
// Categories:
//   CountWithin      — distance 3 (the usual SimHash threshold) on an index built with MaxDistance 3: four
//                      16-bit blocks.
//   CountWithinWide  — distance 7 on an index built with MaxDistance 7: eight 8-bit blocks, so each block value
//                      is shared by about ItemCount / 256 fingerprints and the candidates grow with the size.
//   Build            — Add every fingerprint to a pre-sized MaxDistance-3 index, against copying them into the
//                      scan's flat array.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class HammingIndexBenchmark
{
    private const int QueryCount = 100;

    // 160 batches of QueryCount: far more distinct queries than a predictor can hold before the order repeats.
    private const int QueryPoolSize = 160 * QueryCount;

    private const int NarrowDistance = 3;
    private const int WideDistance = 7;

    private ulong[] fingerprints = null!;
    private ulong[] queries = null!;
    private int cursor;
    private HammingIndex<int> narrow = null!;
    private HammingIndex<int> wide = null!;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);
        fingerprints = new ulong[ItemCount];
        for (int i = 0; i < ItemCount; i++)
            fingerprints[i] = NextUInt64(rand);

        queries = new ulong[QueryPoolSize];
        for (int q = 0; q < QueryPoolSize; q++)
        {
            if ((q & 1) == 0)
            {
                ulong near = fingerprints[rand.Next(ItemCount)];
                int flips = 1 + rand.Next(3);
                for (int f = 0; f < flips; f++)
                    near ^= 1UL << rand.Next(64);
                queries[q] = near;
            }
            else
            {
                queries[q] = NextUInt64(rand);
            }
        }

        narrow = BuildIndex(NarrowDistance);
        wide = BuildIndex(WideDistance);
    }

    // ---- CountWithin: distance 3, four 16-bit blocks ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("CountWithin")]
    public int Array_CountWithin()
    {
        ulong[] stored = fingerprints;
        int total = 0;
        foreach (ulong query in NextQueries())
        {
            for (int i = 0; i < stored.Length; i++)
            {
                if (BitOperations.PopCount(stored[i] ^ query) <= NarrowDistance)
                    total++;
            }
        }

        return total;
    }

    [Benchmark]
    [BenchmarkCategory("CountWithin")]
    public int HammingIndex_CountWithin()
    {
        int total = 0;
        foreach (ulong query in NextQueries())
            total += narrow.CountWithin(query, NarrowDistance);
        return total;
    }

    // ---- CountWithinWide: distance 7, eight 8-bit blocks ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("CountWithinWide")]
    public int Array_CountWithinWide()
    {
        ulong[] stored = fingerprints;
        int total = 0;
        foreach (ulong query in NextQueries())
        {
            for (int i = 0; i < stored.Length; i++)
            {
                if (BitOperations.PopCount(stored[i] ^ query) <= WideDistance)
                    total++;
            }
        }

        return total;
    }

    [Benchmark]
    [BenchmarkCategory("CountWithinWide")]
    public int HammingIndex_CountWithinWide()
    {
        int total = 0;
        foreach (ulong query in NextQueries())
            total += wide.CountWithin(query, WideDistance);
        return total;
    }

    // ---- Build: the index's construction against copying the fingerprints into the scan's flat array ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Build")]
    public ulong[] Array_Build()
    {
        var copy = new ulong[ItemCount];
        fingerprints.AsSpan().CopyTo(copy);
        return copy;
    }

    [Benchmark]
    [BenchmarkCategory("Build")]
    public HammingIndex<int> HammingIndex_Build() => BuildIndex(NarrowDistance);

    // The next QueryCount queries of the pool, wrapping at its end.
    private ReadOnlySpan<ulong> NextQueries()
    {
        int start = cursor;
        cursor = (start + QueryCount) % QueryPoolSize;
        return queries.AsSpan(start, QueryCount);
    }

    private HammingIndex<int> BuildIndex(int maxDistance)
    {
        // Pre-sized, as the baseline's array is, so neither side measures growth the other avoids.
        var built = new HammingIndex<int>(maxDistance, ItemCount);
        for (int i = 0; i < ItemCount; i++)
            built.Add(fingerprints[i], i);
        return built;
    }

    // NextInt64() never sets the top bit, so draw it separately.
    private static ulong NextUInt64(Random rand) => (ulong)rand.NextInt64() ^ ((ulong)rand.Next(2) << 63);
}
