using BenchmarkDotNet.Attributes;
using Celerity.Collections;

// InvertibleBloomFilter vs HashSet<ulong>. The question both sides answer is "which keys does exactly
// one of these two sets hold?" — set reconciliation. HashSet answers it with SymmetricExceptWith, which
// needs both sets in one process, so in a real reconciliation one side first ships its whole key list
// (8 bytes a key). The filter is built on each side for the expected difference, one side ships it
// (about 20 · 1.5 · d bytes: 30,660 for the 100k case here against 800,000 for the key list), and the
// receiver subtracts and decodes. Bytes on the wire are the filter's win and are not something BDN
// measures; these arms measure what that win costs in CPU.
//
// The two sets are ItemCount keys each and differ by Difference keys, half on each side (1% of the set,
// and at least 10). Add builds one side's structure from scratch; HashSet is pre-sized, as the filter's
// table is. Reconcile is the whole computation: HashSet builds A and folds B in; the filter arm builds
// both sides' filters, subtracts and decodes. It deliberately charges the filter for both builds, since
// both happen somewhere, while charging HashSet nothing for the transfer it needs.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkDotNet.Configs.BenchmarkLogicalGroupRule.ByCategory)]
public class InvertibleBloomFilterBenchmark
{
    private ulong[] keysA = null!;
    private ulong[] keysB = null!;
    private int cellCount;

    [Params(1000, 100_000)]
    public int ItemCount;

    public int Difference => Math.Max(10, ItemCount / 100);

    [GlobalSetup]
    public void Setup()
    {
        int half = Difference / 2;
        int shared = ItemCount - half;
        var values = new HashSet<ulong>(shared + 2 * half);
        Random rand = new(42);
        while (values.Count < shared + 2 * half)
            values.Add((ulong)rand.NextInt64());

        ulong[] all = values.ToArray();
        keysA = all[..ItemCount];                      // shared + the first half
        keysB = all[..shared].Concat(all[ItemCount..]).ToArray();   // shared + the last half
        cellCount = InvertibleBloomFilter.RecommendedCellCount(Difference);

        // The fixed seed must decode; fail the run rather than publish a number for a failing arm.
        if (InvertibleBloomFilter_Reconcile() != Difference)
            throw new InvalidOperationException("The benchmark's reconciliation failed to decode.");
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Add")]
    public int HashSet_Add()
    {
        var set = new HashSet<ulong>(ItemCount);
        foreach (ulong key in keysA)
            set.Add(key);
        return set.Count;
    }

    [Benchmark]
    [BenchmarkCategory("Add")]
    public int InvertibleBloomFilter_Add()
    {
        var filter = new InvertibleBloomFilter(cellCount);
        foreach (ulong key in keysA)
            filter.Add(key);
        return filter.CellCount;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Reconcile")]
    public int HashSet_Reconcile()
    {
        var set = new HashSet<ulong>(ItemCount);
        foreach (ulong key in keysA)
            set.Add(key);
        set.SymmetricExceptWith(keysB);
        return set.Count;
    }

    [Benchmark]
    [BenchmarkCategory("Reconcile")]
    public int InvertibleBloomFilter_Reconcile()
    {
        var a = new InvertibleBloomFilter(cellCount);
        foreach (ulong key in keysA)
            a.Add(key);
        var b = new InvertibleBloomFilter(cellCount);
        foreach (ulong key in keysB)
            b.Add(key);

        a.Subtract(b);
        var onlyA = new List<ulong>();
        var onlyB = new List<ulong>();
        return a.TryDecode(onlyA, onlyB) ? onlyA.Count + onlyB.Count : -1;
    }
}
