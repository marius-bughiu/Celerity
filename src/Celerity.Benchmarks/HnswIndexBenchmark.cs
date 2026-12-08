using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// HnswIndex<int, SquaredEuclideanDistance> vs the exact scan it replaces. .NET has no nearest-neighbour index at
// any dimension, so the honest baseline is what a caller writes instead: the vectors in one flat float[] and a
// loop that measures every one of them, keeping the best k in a small sorted buffer. The scan uses the very same
// Vector<float> distance kernel the index does, so the comparison is between search strategies, not between a
// vectorized and a scalar inner loop. The baseline arms are named Array_* so the dashboard classifies them as the
// reference series, the convention KdTree and FenwickTree use.
//
// The data is embedding-shaped: 64 dimensions, 100 Gaussian clusters with a spread of 0.15 around centres drawn
// from [-1, 1)^64, and queries drawn from the same distribution. Uniform random vectors in high dimensions are the
// adversarial case for every approximate index (all pairwise distances concentrate), and are not what embedding
// models produce, so they would measure a workload nobody runs.
//
// Two categories. KNearest asks for the 10 nearest of 100 queries; the index runs at its default EfSearch (64).
// Every invocation takes the next 100 queries of a pool of 16,000 distinct ones, so no invocation replays the
// last one's. One fixed batch of 100, replayed by every invocation, touched the same ~54,000 nodes at 100,000
// vectors each time, about 14 MB that the caches could keep, and repeated the same ~81,000 data-dependent search
// steps for the branch predictor to learn, while the scan streams every vector whatever the query. Both arms
// advance the same cursor by the same 100, so their invocations do statistically identical work.
// The index is approximate, which a benchmark cannot show, so the recall that goes with each number is measured
// separately and quoted next to it in the docs: on this data the default width returns about 99% of the true
// 10 nearest. Build is the price of the index — each Add is itself a search of width EfConstruction — against
// the baseline's copy into a flat array; a caller recovers it only by querying the index many times.
//
// What a development machine (Apple M4) measured with Stopwatch while choosing these shapes, before BDN:
//
//     100,000 vectors   exact scan 628 us/query   index 31.5 us/query   ~20x   recall@10 0.991
//       1,000 vectors   exact scan  19 us/query   index   35 us/query   ~0.5x (the scan wins)
//     build             ~66 us per vector at 100,000 (6.6 s), against a copy
//
// At a thousand vectors the scan already finishes in microseconds with perfect recall, and the index is slower;
// the docs say so rather than rounding it away.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class HnswIndexBenchmark
{
    private const int Dimension = 64;
    private const int Clusters = 100;
    private const int QueryCount = 100;

    // Distinct queries the invocations rotate through, 160 batches of QueryCount: at 100,000 vectors that is about
    // 13 million distance evaluations before the order repeats, far more than a predictor or a cache can hold.
    private const int QueryPoolSize = 160 * QueryCount;
    private const int NeighbourCount = 10;

    private float[][] vectors = null!;
    private float[] flat = null!;
    private float[][] queries = null!;
    private int cursor;
    private HnswIndex<int, SquaredEuclideanDistance> index = null!;
    private HnswMatch<int>[] matches = null!;
    private int[] bestIds = null!;
    private float[] bestDistances = null!;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);
        var centres = new float[Clusters][];
        for (int c = 0; c < Clusters; c++)
        {
            centres[c] = new float[Dimension];
            for (int j = 0; j < Dimension; j++)
                centres[c][j] = (float)((rand.NextDouble() * 2) - 1);
        }

        float[] Draw()
        {
            float[] centre = centres[rand.Next(Clusters)];
            var v = new float[Dimension];
            for (int j = 0; j < Dimension; j++)
            {
                double u1 = 1 - rand.NextDouble();
                double u2 = rand.NextDouble();
                v[j] = centre[j] + (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) * 0.15);
            }

            return v;
        }

        vectors = new float[ItemCount][];
        flat = new float[ItemCount * Dimension];
        for (int i = 0; i < ItemCount; i++)
        {
            vectors[i] = Draw();
            vectors[i].CopyTo(flat, i * Dimension);
        }

        // Drawn after the vectors, so the data and the first batch are what the fixed batch used to be.
        queries = new float[QueryPoolSize][];
        for (int q = 0; q < QueryPoolSize; q++)
            queries[q] = Draw();

        index = BuildIndex();
        matches = new HnswMatch<int>[NeighbourCount];
        bestIds = new int[NeighbourCount];
        bestDistances = new float[NeighbourCount];
    }

    // ---- KNearest: the ten nearest vectors to each query ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("KNearest")]
    public int Array_KNearest()
    {
        var metric = default(SquaredEuclideanDistance);
        int checksum = 0;
        foreach (float[] next in NextQueries())
        {
            ReadOnlySpan<float> query = next;
            int held = 0;
            for (int i = 0; i < ItemCount; i++)
            {
                float distance = metric.Compute(query, flat.AsSpan(i * Dimension, Dimension));
                if (held == NeighbourCount && distance >= bestDistances[NeighbourCount - 1])
                    continue;

                // Insertion into the sorted top-k buffer: k is small, so a shift beats a heap.
                int slot = held < NeighbourCount ? held++ : NeighbourCount - 1;
                while (slot > 0 && bestDistances[slot - 1] > distance)
                {
                    bestDistances[slot] = bestDistances[slot - 1];
                    bestIds[slot] = bestIds[slot - 1];
                    slot--;
                }

                bestDistances[slot] = distance;
                bestIds[slot] = i;
            }

            checksum += bestIds[0];
        }

        return checksum;
    }

    [Benchmark]
    [BenchmarkCategory("KNearest")]
    public int HnswIndex_KNearest()
    {
        int checksum = 0;
        foreach (float[] query in NextQueries())
        {
            index.Search(query, matches);
            checksum += matches[0].Id;
        }

        return checksum;
    }

    // ---- Build: the index's construction against copying the vectors into the scan's flat array ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Build")]
    public float[] Array_Build()
    {
        var copy = new float[ItemCount * Dimension];
        for (int i = 0; i < ItemCount; i++)
            vectors[i].CopyTo(copy, i * Dimension);
        return copy;
    }

    [Benchmark]
    [BenchmarkCategory("Build")]
    public HnswIndex<int, SquaredEuclideanDistance> HnswIndex_Build() => BuildIndex();

    // The next QueryCount queries of the pool, wrapping at its end.
    private ReadOnlySpan<float[]> NextQueries()
    {
        int start = cursor;
        cursor = (start + QueryCount) % QueryPoolSize;
        return queries.AsSpan(start, QueryCount);
    }

    private HnswIndex<int, SquaredEuclideanDistance> BuildIndex()
    {
        // Pre-sized, as the baseline's array is, so neither side measures growth the other avoids.
        var built = new HnswIndex<int, SquaredEuclideanDistance>(Dimension, ItemCount);
        for (int i = 0; i < ItemCount; i++)
            built.Add(vectors[i], i);
        return built;
    }
}
