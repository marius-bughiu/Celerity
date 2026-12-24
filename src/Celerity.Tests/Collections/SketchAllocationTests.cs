using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Sketches over strings, and over generic structs that hold one, allocate nothing for an element they hash. The
/// runtime compiles one body for all reference types, and one for all the instantiations of such a struct over them,
/// where asking whether the hasher has a 64-bit result can box the hasher on every call.
/// </summary>
public class SketchAllocationTests
{
    private const int N = 64;

    private static readonly long[] Numbers = [.. Enumerable.Range(1, N).Select(i => (long)i)];
    private static readonly string[] Strings = [.. Numbers.Select(i => $"{(char)i}-element")];
    private static readonly (string, int)[] Pairs = [.. Strings.Select((s, i) => (s, i))];

    public static TheoryData<string> CallNames => [.. Calls<string, StringFnV1AHasher>().Keys];

    public static TheoryData<string> ConstructorNames => [.. Constructors<string, StringFnV1AHasher>().Keys];

    [Theory]
    [MemberData(nameof(CallNames))]
    public void Call_ShouldNotAllocate_OverStringsWithA32BitHasher(string call) =>
        AssertDoesNotAllocate<string, StringFnV1AHasher>(call, Strings);

    [Theory]
    [MemberData(nameof(CallNames))]
    public void Call_ShouldNotAllocate_OverStringsWithA64BitHasher(string call) =>
        AssertDoesNotAllocate<string, StringXxHash3Hasher>(call, Strings);

    [Theory]
    [MemberData(nameof(CallNames))]
    public void Call_ShouldNotAllocate_OverAStructThatHoldsAString_WithA32BitHasher(string call) =>
        AssertDoesNotAllocate<(string, int), NumberHasher32>(call, Pairs);

    [Theory]
    [MemberData(nameof(CallNames))]
    public void Call_ShouldNotAllocate_OverAStructThatHoldsAString_WithA64BitHasher(string call) =>
        AssertDoesNotAllocate<(string, int), NumberHasher64>(call, Pairs);

    // A constructor allocates the sketch itself, so it is held against the same constructor over numbers with the
    // same hashes, which builds an identical sketch.
    [Theory]
    [MemberData(nameof(ConstructorNames))]
    public void Constructor_ShouldAllocateTheSameOverStringsAsOverNumbers_WithA32BitHasher(string sketch) =>
        Assert.Equal(
            AllocatedBuilding<long, NumberHasher32>(sketch, Numbers),
            AllocatedBuilding<string, NumberHasher32>(sketch, Strings));

    [Theory]
    [MemberData(nameof(ConstructorNames))]
    public void Constructor_ShouldAllocateTheSameOverStringsAsOverNumbers_WithA64BitHasher(string sketch) =>
        Assert.Equal(
            AllocatedBuilding<long, NumberHasher64>(sketch, Numbers),
            AllocatedBuilding<string, NumberHasher64>(sketch, Strings));

    private static void AssertDoesNotAllocate<T, THasher>(string call, T[] items)
        where THasher : struct, IHashProvider<T>
    {
        Action run = Calls<T, THasher>()[call](items);
        run(); // a hasher is boxed once per process, and the first run may still grow the sketch
        Assert.Equal(0, AllocationProbe.Quietest(run));
    }

    private static long AllocatedBuilding<T, THasher>(string sketch, T[] items)
        where THasher : struct, IHashProvider<T>
    {
        Func<T[], object> build = Constructors<T, THasher>()[sketch];
        Action run = () => GC.KeepAlive(build(items));
        run();
        return AllocationProbe.Quietest(run);
    }

    // Every instance member that hashes an element or asks which kind of hasher it has, each on a sketch of its own.
    private static Dictionary<string, Func<T[], Action>> Calls<T, THasher>()
        where THasher : struct, IHashProvider<T> => new()
        {
            ["BloomFilter.Add"] = items => Each(items, new BloomFilter<T, THasher>(N).Add),
            ["BloomFilter.Contains"] = items => Each(items, new BloomFilter<T, THasher>(items).Contains),
            ["CountMinSketch.Add"] = items => Each(items, new CountMinSketch<T, THasher>(0.01).Add),
            ["CountMinSketch.Add with a count"] = items =>
            {
                var sketch = new CountMinSketch<T, THasher>(0.01);
                return Each(items, item => sketch.Add(item, 2));
            },
            ["CountMinSketch.EstimateCount"] = items =>
                Each(items, new CountMinSketch<T, THasher>(items, 0.01).EstimateCount),
            ["CuckooFilter.Add and Remove"] = items =>
            {
                var filter = new CuckooFilter<T, THasher>(N);
                return Each(items, item =>
                {
                    filter.Add(item);
                    filter.Remove(item);
                });
            },
            ["CuckooFilter.TryAdd and Remove"] = items =>
            {
                var filter = new CuckooFilter<T, THasher>(N);
                return Each(items, item =>
                {
                    filter.TryAdd(item);
                    filter.Remove(item);
                });
            },
            ["CuckooFilter.Contains"] = items => Each(items, new CuckooFilter<T, THasher>(items).Contains),
            ["XorFilter.Contains"] = items => Each(items, new XorFilter<T, THasher>(items).Contains),
            ["BinaryFuseFilter.Contains"] = items => Each(items, new BinaryFuseFilter<T, THasher>(items).Contains),
            ["MinHashSketch.Add"] = items => Each(items, new MinHashSketch<T, THasher>().Add),
            ["ThetaSketch.Add"] = items => Each(items, new ThetaSketch<T, THasher>().Add),
            ["MinimalPerfectHash.GetIndex"] = items => Each(items, new MinimalPerfectHash<T, THasher>(items).GetIndex),
            ["HyperLogLog.Add"] = items => Each(items, new HyperLogLog<T, THasher>(8).Add),
            ["HyperLogLog.EstimateCardinality"] = items =>
            {
                var sketch = new HyperLogLog<T, THasher>(items, 8);
                return () => sketch.EstimateCardinality();
            },
            ["SlidingHyperLogLog.Add"] = items =>
            {
                var sketch = new SlidingHyperLogLog<T, THasher>(8);
                return Each(items, item => sketch.Add(item, 1));
            },
            ["SlidingHyperLogLog.EstimateCardinality"] = _ =>
            {
                var sketch = new SlidingHyperLogLog<T, THasher>(8);
                return () => sketch.EstimateCardinality(1);
            },
        };

    private static Dictionary<string, Func<T[], object>> Constructors<T, THasher>()
        where THasher : struct, IHashProvider<T> => new()
        {
            ["BloomFilter"] = items => new BloomFilter<T, THasher>(items),
            ["CountMinSketch"] = items => new CountMinSketch<T, THasher>(items, 0.01),
            ["CuckooFilter"] = items => new CuckooFilter<T, THasher>(items),
            ["XorFilter"] = items => new XorFilter<T, THasher>(items),
            ["BinaryFuseFilter"] = items => new BinaryFuseFilter<T, THasher>(items),
            ["MinHashSketch"] = items => new MinHashSketch<T, THasher>(items),
            ["ThetaSketch"] = items => new ThetaSketch<T, THasher>(items),
            ["MinimalPerfectHash"] = items => new MinimalPerfectHash<T, THasher>(items),
            ["HyperLogLog"] = items => new HyperLogLog<T, THasher>(items, 8),
        };

    private static Action Each<T>(T[] items, Action<T> call) => () =>
    {
        foreach (T item in items)
            call(item);
    };

    private static Action Each<T, TResult>(T[] items, Func<T, TResult> call) => () =>
    {
        foreach (T item in items)
            call(item);
    };

    /// <summary>Hashes the number an element was made from, so an element has the same hash whatever its type.</summary>
    private struct NumberHasher32 : IHashProvider<long>, IHashProvider<string>, IHashProvider<(string, int)>
    {
        public int Hash(long key) => default(Int64Murmur3Hasher).Hash(key);

        public int Hash(string key) => Hash((long)key[0]);

        public int Hash((string, int) key) => Hash(key.Item1);
    }

    /// <summary>The same with a 64-bit result.</summary>
    private struct NumberHasher64 :
        IHashProvider<long>, IHashProvider<string>, IHashProvider<(string, int)>,
        IHashProvider64<long>, IHashProvider64<string>, IHashProvider64<(string, int)>
    {
        public int Hash(long key) => (int)Hash64(key);

        public int Hash(string key) => (int)Hash64(key);

        public int Hash((string, int) key) => (int)Hash64(key);

        public ulong Hash64(long key) => default(UInt64WangHasher).Hash64((ulong)key);

        public ulong Hash64(string key) => Hash64((long)key[0]);

        public ulong Hash64((string, int) key) => Hash64(key.Item1);
    }
}
