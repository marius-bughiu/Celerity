using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Primitives;
using Celerity.Statistics;

// DynamicWeightedSampler vs what a caller writes when weights change between draws. The BCL has no weighted
// sampler at all, and AliasTable must be rebuilt in O(n) to change a weight, so the baselines are the two
// hand-rolls:
//
//   Array      — a double[] of running sums. An update adds the delta to every sum from the changed index on
//                (n/2 adds on average); a draw scales a uniform by the last sum and calls Array.BinarySearch.
//                This is the charted baseline, the same idiom AliasTableBenchmark charts.
//   LinearScan — the weights themselves plus a running total kept by deltas. An update is O(1); a draw walks
//                the array subtracting weights until the target falls inside one (n/2 steps on average).
//                Its arms are named *_Cross* so the dashboard, which keys one baseline and one Celerity value
//                per card, parses them without charting them; BenchmarkDotNet still reports their ratio.
//
// Three ops, each a batch of Ops operations against state that persists across invocations:
//
//   Mixed  — one weight update (a random outcome gets a fresh random weight) then one draw: the workload the
//            type exists for. The pre-registered bars are >=10x the faster hand-roll at 10,000 outcomes and
//            >=2x at 100.
//   Sample — draws only. Here the type's O(log n) descent is a peer of the prefix-sum binary search and the
//            published bar is a cost, not a win: no worse than 1.5x at 10,000. Fixed weights belong in
//            AliasTable.
//   Update — updates only, where LinearScan's O(1) delta is the floor the tree's O(log n) path cannot reach.
//
// Every arm draws its update indices, its new weights and its draw positions from its own Pcg32 stream with
// the same seed, so no arm replays a short batch the branch predictor could learn. Weights are a product of two
// uniforms plus a floor, the same skewed, zero-free shape as AliasTableBenchmark's.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class DynamicWeightedSamplerBenchmark
{
    private const int Ops = 1_000;

    private double[] weights = null!;
    private double[] linearWeights = null!;
    private double linearTotal;
    private double[] prefixSums = null!;
    private DynamicWeightedSampler sampler = null!;
    private Pcg32 samplerRng;
    private Pcg32 linearRng;
    private Pcg32 prefixRng;

    [Params(100, 10_000, 1_000_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        weights = new double[ItemCount];
        for (int i = 0; i < weights.Length; i++)
            weights[i] = NextWeight(random.NextDouble(), random.NextDouble());

        sampler = new DynamicWeightedSampler(weights);

        linearWeights = (double[])weights.Clone();
        linearTotal = 0d;
        foreach (double w in linearWeights)
            linearTotal += w;

        prefixSums = new double[ItemCount];
        double running = 0d;
        for (int i = 0; i < weights.Length; i++)
        {
            running += weights[i];
            prefixSums[i] = running;
        }

        samplerRng = new Pcg32(7UL);
        linearRng = new Pcg32(7UL);
        prefixRng = new Pcg32(7UL);
    }

    [BenchmarkCategory("Mixed")]
    [Benchmark(Baseline = true)]
    public long Array_Mixed()
    {
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
        {
            PrefixUpdate(ref prefixRng);
            checksum += PrefixDraw(ref prefixRng);
        }

        return checksum;
    }

    [BenchmarkCategory("Mixed")]
    [Benchmark]
    public long LinearScan_CrossMixed()
    {
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
        {
            LinearUpdate(ref linearRng);
            checksum += LinearDraw(ref linearRng);
        }

        return checksum;
    }

    [BenchmarkCategory("Mixed")]
    [Benchmark]
    public long DynamicWeightedSampler_Mixed()
    {
        DynamicWeightedSampler s = sampler;
        int n = ItemCount;
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
        {
            int index = samplerRng.NextInt(n);
            s[index] = NextWeight(samplerRng.NextDouble(), samplerRng.NextDouble());
            checksum += s.Sample(ref samplerRng);
        }

        return checksum;
    }

    [BenchmarkCategory("Sample")]
    [Benchmark(Baseline = true)]
    public long Array_Sample()
    {
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
            checksum += PrefixDraw(ref prefixRng);

        return checksum;
    }

    [BenchmarkCategory("Sample")]
    [Benchmark]
    public long LinearScan_CrossSample()
    {
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
            checksum += LinearDraw(ref linearRng);

        return checksum;
    }

    [BenchmarkCategory("Sample")]
    [Benchmark]
    public long DynamicWeightedSampler_Sample()
    {
        DynamicWeightedSampler s = sampler;
        long checksum = 0;
        for (int i = 0; i < Ops; i++)
            checksum += s.Sample(ref samplerRng);

        return checksum;
    }

    [BenchmarkCategory("Update")]
    [Benchmark(Baseline = true)]
    public double Array_Update()
    {
        for (int i = 0; i < Ops; i++)
            PrefixUpdate(ref prefixRng);

        return prefixSums[^1];
    }

    [BenchmarkCategory("Update")]
    [Benchmark]
    public double LinearScan_CrossUpdate()
    {
        for (int i = 0; i < Ops; i++)
            LinearUpdate(ref linearRng);

        return linearTotal;
    }

    [BenchmarkCategory("Update")]
    [Benchmark]
    public double DynamicWeightedSampler_Update()
    {
        DynamicWeightedSampler s = sampler;
        int n = ItemCount;
        for (int i = 0; i < Ops; i++)
        {
            int index = samplerRng.NextInt(n);
            s[index] = NextWeight(samplerRng.NextDouble(), samplerRng.NextDouble());
        }

        return s.TotalWeight;
    }

    private static double NextWeight(double a, double b) => (a * b) + 1e-3d;

    private void PrefixUpdate(ref Pcg32 rng)
    {
        double[] sums = prefixSums;
        int index = rng.NextInt(sums.Length);
        double w = NextWeight(rng.NextDouble(), rng.NextDouble());
        double old = index == 0 ? sums[0] : sums[index] - sums[index - 1];
        double delta = w - old;
        for (int j = index; j < sums.Length; j++)
            sums[j] += delta;
    }

    private int PrefixDraw(ref Pcg32 rng)
    {
        double[] sums = prefixSums;
        double u = rng.NextDouble() * sums[^1];
        int index = Array.BinarySearch(sums, u);
        index = index < 0 ? ~index : index + 1;
        return index < sums.Length ? index : sums.Length - 1;
    }

    private void LinearUpdate(ref Pcg32 rng)
    {
        double[] ws = linearWeights;
        int index = rng.NextInt(ws.Length);
        double w = NextWeight(rng.NextDouble(), rng.NextDouble());
        linearTotal += w - ws[index];
        ws[index] = w;
    }

    private int LinearDraw(ref Pcg32 rng)
    {
        double[] ws = linearWeights;
        double u = rng.NextDouble() * linearTotal;
        for (int j = 0; j < ws.Length; j++)
        {
            double w = ws[j];
            if (u < w)
                return j;

            u -= w;
        }

        return ws.Length - 1;
    }
}
