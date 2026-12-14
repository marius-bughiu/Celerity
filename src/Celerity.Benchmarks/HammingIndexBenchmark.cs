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
// Every invocation takes the next 100 queries of a pool of 1,000,000, generated once in GlobalSetup; both arms
// advance the same cursor by the same 100. The pool has to be that large. A first cut replayed 16,000 queries,
// and the Apple M4 learned that order: at distance 3 the index took 2.2 us per 100 queries on it at 1,000
// fingerprints and 5.9 us at 100,000, against 4.2 us and 7.0 us on this pool, while the scan did not move.
// Timed in one process against a stream that never repeats, this pool came within 2% of it at both sizes, and
// the 16,000 pool was 1.59x and 1.10x faster. The scan loop is written out in each baseline arm, with its
// distance a constant, rather than shared through a helper.
//
// Categories:
//   CountWithin      — distance 3 (the usual SimHash threshold) on an index built with MaxDistance 3: four
//                      16-bit blocks.
//   CountWithinWide  — distance 7 on an index built with MaxDistance 7: eight 8-bit blocks, so each block value
//                      is shared by about ItemCount / 256 fingerprints and the candidates grow with the size.
//   Build            — Add every fingerprint to a pre-sized MaxDistance-3 index, against copying them into the
//                      scan's flat array.
//
// HammingIndexDistanceBenchmark, in the extended suite, sweeps the distance from 10 to 15 on the same stream to
// find where the scan catches up.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class HammingIndexBenchmark
{
    internal const int QueryCount = 100;

    // 10,000 batches of QueryCount, so the order repeats too seldom for the branch predictor to learn (see above).
    internal const int QueryPoolSize = 10_000 * QueryCount;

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
        fingerprints = RandomFingerprints(rand, ItemCount);
        queries = DedupQueries(rand, fingerprints, QueryPoolSize);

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

    private HammingIndex<int> BuildIndex(int maxDistance) => BuildIndex(fingerprints, maxDistance);

    // Pre-sized, as the baseline's array is, so neither side measures growth the other avoids.
    internal static HammingIndex<int> BuildIndex(ulong[] fingerprints, int maxDistance)
    {
        var built = new HammingIndex<int>(maxDistance, fingerprints.Length);
        for (int i = 0; i < fingerprints.Length; i++)
            built.Add(fingerprints[i], i);
        return built;
    }

    internal static ulong[] RandomFingerprints(Random rand, int count)
    {
        var drawn = new ulong[count];
        for (int i = 0; i < count; i++)
            drawn[i] = NextUInt64(rand);
        return drawn;
    }

    // The dedup stream: even positions are near-duplicates of a stored fingerprint (1 to 3 random bits flipped),
    // odd ones fresh random fingerprints.
    internal static ulong[] DedupQueries(Random rand, ulong[] fingerprints, int count)
    {
        var drawn = new ulong[count];
        for (int q = 0; q < count; q++)
        {
            if ((q & 1) == 0)
            {
                ulong near = fingerprints[rand.Next(fingerprints.Length)];
                int flips = 1 + rand.Next(3);
                for (int f = 0; f < flips; f++)
                    near ^= 1UL << rand.Next(64);
                drawn[q] = near;
            }
            else
            {
                drawn[q] = NextUInt64(rand);
            }
        }

        return drawn;
    }

    // NextInt64() never sets the top bit, so draw it separately.
    private static ulong NextUInt64(Random rand) => (ulong)rand.NextInt64() ^ ((ulong)rand.Next(2) << 63);
}
