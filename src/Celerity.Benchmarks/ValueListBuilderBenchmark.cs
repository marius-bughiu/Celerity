using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Primitives;

// ValueListBuilder vs the list a caller actually writes for a temporary result: new List<int>(), filled
// one Add at a time, then read. Each invocation builds ItemCount elements from a source array and either
// consumes them in place (Collect) or materializes them (ToArray).
//
// Reading the arms:
//
//   * Collect reads the list through CollectionsMarshal.AsSpan, the fastest way to read a List<T>, so the
//     baseline is not handicapped by its indexer. What separates the arms is the heap object, the array
//     for every growth step, and the GC those leave behind.
//   * The builder starts in a 64-int stackalloc scratch. The 16-item cell fits in it and never touches the
//     pool; 1,000 and 100,000 spill into ArrayPool rentals that go back on Dispose, so the steady state
//     allocates nothing at any size. Both arms copy on growth; the builder's lead at the large sizes comes
//     from its Add loop, which keeps the count and the span in registers (a List<int>.Add reloads _items,
//     _size and _version from the heap object), and from leaving no garbage for the GC.
//   * ToArray has to allocate the result either way. It is there so the cost of materializing is on the
//     card next to the cost of consuming in place.
//   * CollectReused is the careful-caller baseline: one List<int> kept in a field and cleared per call. It
//     allocates nothing either, but it is not reentrant, cannot live in a static helper, and stays rooted at
//     its high-water mark. It has its own op name so it does not displace the List series on the Collect
//     card (the dashboard keeps one BCL series per (collection, op)).
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class ValueListBuilderBenchmark
{
    private const int ScratchLength = 64;

    private int[] source = null!;
    private List<int> reused = null!;

    [Params(16, 1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rng = new Random(12345);
        source = new int[ItemCount];
        for (int i = 0; i < source.Length; i++)
            source[i] = rng.Next();

        reused = new List<int>();
    }

    // ── Collect: build, read in place, discard ───────────────────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("Collect")]
    public long List_Collect()
    {
        int[] items = source;
        var list = new List<int>();
        for (int i = 0; i < items.Length; i++)
            list.Add(items[i]);

        return Sum(CollectionsMarshal.AsSpan(list));
    }

    [Benchmark, BenchmarkCategory("Collect")]
    public long ValueListBuilder_Collect()
    {
        int[] items = source;
        var builder = new ValueListBuilder<int>(stackalloc int[ScratchLength]);
        for (int i = 0; i < items.Length; i++)
            builder.Add(items[i]);

        long sum = Sum(builder.AsSpan());
        builder.Dispose();
        return sum;
    }

    [Benchmark, BenchmarkCategory("Collect")]
    public long List_CollectReused()
    {
        int[] items = source;
        List<int> list = reused;
        list.Clear();
        for (int i = 0; i < items.Length; i++)
            list.Add(items[i]);

        return Sum(CollectionsMarshal.AsSpan(list));
    }

    // ── ToArray: build, materialize ──────────────────────────────────────────────────────

    [Benchmark(Baseline = true), BenchmarkCategory("ToArray")]
    public int[] List_ToArray()
    {
        int[] items = source;
        var list = new List<int>();
        for (int i = 0; i < items.Length; i++)
            list.Add(items[i]);

        return list.ToArray();
    }

    [Benchmark, BenchmarkCategory("ToArray")]
    public int[] ValueListBuilder_ToArray()
    {
        int[] items = source;
        var builder = new ValueListBuilder<int>(stackalloc int[ScratchLength]);
        for (int i = 0; i < items.Length; i++)
            builder.Add(items[i]);

        int[] result = builder.ToArray();
        builder.Dispose();
        return result;
    }

    private static long Sum(ReadOnlySpan<int> values)
    {
        long sum = 0;
        foreach (int value in values)
            sum += value;

        return sum;
    }
}
