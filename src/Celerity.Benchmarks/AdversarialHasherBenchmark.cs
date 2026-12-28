using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;
using Celerity.Hashing;

/// <summary>
/// The worst case, on purpose. Runs the <see cref="Distribution.Adversarial"/> key
/// set — keys engineered to collapse onto a tiny set of buckets under the naive
/// XOR-fold hasher — through four dictionaries:
/// <list type="bullet">
/// <item>BCL <see cref="Dictionary{TKey, TValue}"/> (baseline): its prime/Fibonacci
///   mix neutralizes the attack, so it stays O(1).</item>
/// <item><see cref="CelerityDictionary{TKey, TValue, THasher}"/> with
///   <see cref="Int32WangNaiveHasher"/>: probe chains degrade toward O(n) — the
///   failure mode docs/choosing-a-hasher.md warns about.</item>
/// <item><see cref="IntDictionary{TValue}"/> with the same hasher, its default: the table
///   spreads that hasher's codes before it masks them, so this set does not hurt it. That
///   is no defence against keys chosen to defeat the spreading as well.</item>
/// <item><see cref="IntDictionary{TValue, THasher}"/> with
///   <see cref="Int32Murmur3Hasher"/>: a full finalizer avalanches the same keys
///   back to a uniform spread, restoring O(1).</item>
/// </list>
/// This is the empirical backing for the "choose the right hasher" guidance: the
/// gap between the naive and Murmur3 rows is the cost of getting that choice wrong.
/// Item counts are bounded by <see cref="KeyDistributions.MaxAdversarialCount"/>.
/// </summary>
[MemoryDiagnoser(false)]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class AdversarialHasherBenchmark
{
    private int[] keys = null!;
    private Dictionary<int, int> dictionary = null!;
    private CelerityDictionary<int, int, Int32WangNaiveHasher> naive = null!;
    private IntDictionary<int> intDictionary = null!;
    private IntDictionary<int, Int32Murmur3Hasher> murmur = null!;

    [Params(1000, 10_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        keys = KeyDistributions.Int32(Distribution.Adversarial, ItemCount);

        dictionary = new Dictionary<int, int>(ItemCount);
        naive = new CelerityDictionary<int, int, Int32WangNaiveHasher>(ItemCount);
        intDictionary = new IntDictionary<int>(ItemCount);
        murmur = new IntDictionary<int, Int32Murmur3Hasher>(ItemCount);
        foreach (var key in keys)
        {
            dictionary[key] = key;
            naive[key] = key;
            intDictionary[key] = key;
            murmur[key] = key;
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Lookup")]
    public int Dictionary_Lookup()
    {
        int acc = 0;
        foreach (var key in keys)
        {
            acc += dictionary[key];
        }
        return acc;
    }

    [Benchmark]
    [BenchmarkCategory("Lookup")]
    public int CelerityDictionary_Naive_Lookup()
    {
        int acc = 0;
        foreach (var key in keys)
        {
            acc += naive[key];
        }
        return acc;
    }

    [Benchmark]
    [BenchmarkCategory("Lookup")]
    public int IntDictionary_Lookup()
    {
        int acc = 0;
        foreach (var key in keys)
        {
            acc += intDictionary[key];
        }
        return acc;
    }

    [Benchmark]
    [BenchmarkCategory("Lookup")]
    public int IntDictionary_Murmur3_Lookup()
    {
        int acc = 0;
        foreach (var key in keys)
        {
            acc += murmur[key];
        }
        return acc;
    }
}
