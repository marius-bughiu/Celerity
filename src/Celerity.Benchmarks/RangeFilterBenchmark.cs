using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// RangeFilter vs the exact answer it approximates: a sorted ulong[] and a lower-bound search, which costs 64 bits
// a key. There is no BCL range filter, so the sorted array is the honest baseline, marked Baseline in every
// category and named Array_* so the dashboard classifies it as the reference arm.
//
// The filter is sold on footprint, which a timing benchmark cannot show: [MemoryDiagnoser] reports bytes
// allocated during the run, not bytes the built structure retains. The retained comparison (about 16 bits a
// key at L = 64 and ε = 1%, against the array's 64) is pinned by RangeFilterFalsePositiveTests and carried in
// the docs. What these categories measure is the price of the compression on each path:
//
//   MayContainRange    — random ranges of 64 values, almost all empty: the question a filter is asked most.
//   MayContainRangeHit — ranges of 64 values that each hold a key.
//   Build              — the filter's sort-hash-sort-encode against copying and sorting the array.
//
// Each invocation reads the next QueryCount ranges from a pool of 2^19, so the branch predictor cannot learn
// a replayed order, and both arms of a category walk the same pool with cursors of their own. The loops sit
// in the arms themselves, so neither arm is a one-line inlining root around a shared helper.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class RangeFilterBenchmark
{
    private const int QueryCount = 1000;
    private const int PoolSize = 1 << 19;
    private const ulong RangeLength = 64;
    private const double FalsePositiveRate = 0.01;

    private ulong[] keys = null!;
    private ulong[] sorted = null!;
    private RangeFilter filter = null!;
    private ulong[] missLows = null!;
    private ulong[] hitLows = null!;
    private int arrayMissCursor;
    private int filterMissCursor;
    private int arrayHitCursor;
    private int filterHitCursor;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);

        keys = new ulong[ItemCount];
        for (int i = 0; i < keys.Length; i++)
            keys[i] = (ulong)rand.NextInt64() << 1 ^ (ulong)rand.Next(2);

        sorted = (ulong[])keys.Clone();
        Array.Sort(sorted);
        filter = new RangeFilter(keys, (long)RangeLength, FalsePositiveRate);

        missLows = new ulong[PoolSize];
        hitLows = new ulong[PoolSize];
        for (int i = 0; i < PoolSize; i++)
        {
            // Clamped so low + 63 cannot pass ulong.MaxValue.
            missLows[i] = Math.Min((ulong)rand.NextInt64() << 1, ulong.MaxValue - RangeLength);
            ulong key = sorted[rand.Next(sorted.Length)];
            ulong before = (ulong)rand.Next((int)RangeLength);
            hitLows[i] = Math.Min(key < before ? 0 : key - before, ulong.MaxValue - RangeLength);
        }
    }

    // ---- MayContainRange: random ranges, almost all empty ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("MayContainRange")]
    public int Array_MayContainRange()
    {
        int start = Advance(ref arrayMissCursor);
        ulong[] data = sorted;
        int hits = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            ulong low = missLows[i];
            int index = Array.BinarySearch(data, low);
            if (index < 0)
                index = ~index;
            if (index < data.Length && data[index] <= low + (RangeLength - 1))
                hits++;
        }

        return hits;
    }

    [Benchmark]
    [BenchmarkCategory("MayContainRange")]
    public int RangeFilter_MayContainRange()
    {
        int start = Advance(ref filterMissCursor);
        RangeFilter f = filter;
        int hits = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            ulong low = missLows[i];
            if (f.MayContainRange(low, low + (RangeLength - 1)))
                hits++;
        }

        return hits;
    }

    // ---- MayContainRangeHit: ranges that each hold a key ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("MayContainRangeHit")]
    public int Array_MayContainRangeHit()
    {
        int start = Advance(ref arrayHitCursor);
        ulong[] data = sorted;
        int hits = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            ulong low = hitLows[i];
            int index = Array.BinarySearch(data, low);
            if (index < 0)
                index = ~index;
            if (index < data.Length && data[index] <= low + (RangeLength - 1))
                hits++;
        }

        return hits;
    }

    [Benchmark]
    [BenchmarkCategory("MayContainRangeHit")]
    public int RangeFilter_MayContainRangeHit()
    {
        int start = Advance(ref filterHitCursor);
        RangeFilter f = filter;
        int hits = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            ulong low = hitLows[i];
            if (f.MayContainRange(low, low + (RangeLength - 1)))
                hits++;
        }

        return hits;
    }

    // ---- Build ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Build")]
    public ulong[] Array_Build()
    {
        var copy = (ulong[])keys.Clone();
        Array.Sort(copy);
        return copy;
    }

    [Benchmark]
    [BenchmarkCategory("Build")]
    public RangeFilter RangeFilter_Build() => new(keys, (long)RangeLength, FalsePositiveRate);

    // Returns where this invocation's batch starts and moves the cursor one batch on, wrapping at the end.
    private static int Advance(ref int cursor)
    {
        int start = cursor;
        cursor = start + QueryCount > PoolSize - QueryCount ? 0 : start + QueryCount;
        return start;
    }
}
