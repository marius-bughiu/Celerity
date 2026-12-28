using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

/// <summary>
/// Sweeps the integer dictionaries across <see cref="Distribution.Uniform"/>,
/// <see cref="Distribution.Sequential"/>, and <see cref="Distribution.Clustered"/>
/// key shapes for both 1k and 100k items, against the BCL
/// <see cref="Dictionary{TKey, TValue}"/> baseline.
/// </summary>
/// <remarks>
/// The original suite measured a single random distribution only, which hides the
/// effect of key shape. Lookups are measured for present and for absent keys, because
/// a shape can be ideal for one and O(n) for the other: sequential ids once made a miss
/// in <see cref="IntDictionary{TValue}"/> walk the whole table while every hit read one
/// slot (issue #773). The <see cref="Distribution.Adversarial"/> shape is covered
/// separately by <see cref="AdversarialHasherBenchmark"/> because it is capped at
/// <see cref="KeyDistributions.MaxAdversarialCount"/> distinct keys.
/// </remarks>
[MemoryDiagnoser(false)]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class DistributionBenchmark
{
    private int[] keys = null!;
    private int[] absentKeys = null!;
    private Dictionary<int, int> dictionary = null!;
    private IntDictionary<int> intDictionary = null!;

    [Params(Distribution.Uniform, Distribution.Sequential, Distribution.Clustered)]
    public Distribution Distribution;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        keys = KeyDistributions.Int32(Distribution, ItemCount);

        dictionary = new Dictionary<int, int>(ItemCount);
        intDictionary = new IntDictionary<int>(ItemCount);
        foreach (var key in keys)
        {
            dictionary[key] = key;
            intDictionary[key] = key;
        }

        // Drawn from the whole range rather than from just past the stored keys: the ids that follow a sequential run
        // land in the empty slots after it, which would hide the cost of a miss.
        absentKeys = new int[ItemCount];
        Random rand = new(4242);
        for (int i = 0; i < absentKeys.Length; i++)
        {
            int key;
            do
            {
                key = rand.Next(1, int.MaxValue);
            }
            while (dictionary.ContainsKey(key));
            absentKeys[i] = key;
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Insert")]
    public void Dictionary_Insert()
    {
        var map = new Dictionary<int, int>();
        foreach (var key in keys)
        {
            map[key] = key;
        }
    }

    [Benchmark]
    [BenchmarkCategory("Insert")]
    public void IntDictionary_Insert()
    {
        var map = new IntDictionary<int>();
        foreach (var key in keys)
        {
            map[key] = key;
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
    public int IntDictionary_Lookup()
    {
        int acc = 0;
        foreach (var key in keys)
        {
            acc += intDictionary[key];
        }
        return acc;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("LookupMissing")]
    public int Dictionary_LookupMissing()
    {
        int found = 0;
        foreach (var key in absentKeys)
        {
            if (dictionary.TryGetValue(key, out _))
            {
                found++;
            }
        }
        return found;
    }

    [Benchmark]
    [BenchmarkCategory("LookupMissing")]
    public int IntDictionary_LookupMissing()
    {
        int found = 0;
        foreach (var key in absentKeys)
        {
            if (intDictionary.TryGetValue(key, out _))
            {
                found++;
            }
        }
        return found;
    }
}
