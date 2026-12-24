using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Tests that every probabilistic sketch routes through <see cref="IHashProvider64{T}"/> when
/// its hasher provides one, and keeps the widened 32-bit path — including the out-of-band
/// <c>null</c> handling — when it does not.
/// </summary>
/// <remarks>
/// <para>
/// The sketches never store their elements, so a hash collision is indistinguishable from a
/// genuine hit forever. A 32-bit hasher widened into 64 bits reaches only 2^32 values, which
/// puts a floor under every sketch's error budget that no amount of memory can lift — the
/// defect this interface exists to remove.
/// </para>
/// <para>
/// The dispatch itself is internal, so it cannot be asserted directly. Instead these tests
/// use <see cref="DisagreeingHasher"/>, whose 32-bit and 64-bit surfaces deliberately
/// disagree: <c>Hash</c> is a constant, so a sketch still on the 32-bit path collapses every
/// element onto one slot, while <c>Hash64</c> separates them. Any sketch that fails to take
/// the 64-bit path shows up as a total loss of resolution.
/// </para>
/// </remarks>
public class SketchHashProvider64Tests
{
    /// <summary>
    /// A hasher whose two surfaces disagree: <c>Hash</c> is constant, <c>Hash64</c> is a
    /// bijective mix. Only useful as a probe — it is deliberately a broken 32-bit hasher.
    /// </summary>
    private struct DisagreeingHasher :
        IHashProvider<long>, IHashProvider<string>, IHashProvider<(string, int)>, IHashProvider<Named>,
        IHashProvider64<long>, IHashProvider64<string>, IHashProvider64<(string, int)>, IHashProvider64<Named>
    {
        public int Hash(long key) => 0;

        public ulong Hash64(long key)
        {
            ulong x = (ulong)key;
            x ^= x >> 33;
            x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33;
            x *= 0xc4ceb9fe1a85ec53UL;
            x ^= x >> 33;
            return x;
        }

        // A string hashes as the number it spells, so sketches over either see the same hashes.
        public int Hash(string key) => 0;

        public ulong Hash64(string key) => Hash64(long.Parse(key));

        public int Hash((string, int) key) => 0;

        public ulong Hash64((string, int) key) => Hash64(key.Item1);

        public int Hash(Named key) => 0;

        public ulong Hash64(Named key) => Hash64(key.Name);
    }

    private readonly record struct Named(string Name);

    /// <summary>The same mix, published only as a 32-bit fold — the reduced-entropy path.</summary>
    private struct Fold32Hasher : IHashProvider<long>
    {
        public int Hash(long key)
        {
            ulong x = default(DisagreeingHasher).Hash64(key);
            return unchecked((int)(x ^ (x >> 32)));
        }
    }

    private const int N = 4_000;

    // ── Every sketch takes the 64-bit path when one is available ─────────────

    [Fact]
    public void HyperLogLog_UsesHash64_WhenTheHasherProvidesOne()
    {
        var hll = new HyperLogLog<long, DisagreeingHasher>();
        for (long i = 0; i < N; i++)
            hll.Add(i);

        // On the 32-bit path every element would hash to the same constant and land in one
        // register, estimating a cardinality of roughly 1.
        long estimate = hll.EstimateCardinality();
        Assert.InRange(estimate, N * 0.9, N * 1.1);
    }

    [Fact]
    public void SlidingHyperLogLog_UsesHash64_WhenTheHasherProvidesOne()
    {
        var sketch = new SlidingHyperLogLog<long, DisagreeingHasher>();
        for (long i = 0; i < N; i++)
            sketch.Add(i, i);

        // On the 32-bit path every element would land in one register with one rank.
        Assert.InRange(sketch.EstimateCardinality(), N * 0.9, N * 1.1);
        Assert.InRange(sketch.EstimateCardinality(N / 2), N / 2 * 0.9, N / 2 * 1.1);
    }

    [Fact]
    public void MinHashSketch_UsesHash64_WhenTheHasherProvidesOne()
    {
        // [0, N) against [N/2, 3N/2): J = 1/3. On the 32-bit path every element would land in
        // one register with one value, so any two non-empty sketches would compare as identical.
        var a = new MinHashSketch<long, DisagreeingHasher>();
        var b = new MinHashSketch<long, DisagreeingHasher>();
        for (long i = 0; i < N; i++)
        {
            a.Add(i);
            b.Add(i + N / 2);
        }

        Assert.InRange(a.EstimateJaccard(b), 0.2, 0.47);
    }

    [Fact]
    public void ThetaSketch_UsesHash64_WhenTheHasherProvidesOne()
    {
        // On the 32-bit path every element would hash to one value and the sketch would hold
        // a single entry; the 64-bit path keeps the N elements apart, and N fits in exact mode.
        var sketch = new ThetaSketch<long, DisagreeingHasher>();
        for (long i = 0; i < N; i++)
            sketch.Add(i);

        Assert.False(sketch.IsEstimationMode);
        Assert.Equal(N, sketch.EstimateCardinality());
    }

    [Fact]
    public void BloomFilter_UsesHash64_WhenTheHasherProvidesOne()
    {
        var filter = new BloomFilter<long, DisagreeingHasher>(N, 0.01);
        for (long i = 0; i < N; i++)
            filter.Add(i);

        // A constant hash sets the same k bits for every element, so *every* absent element
        // would come back a false positive. With the 64-bit path the rate stays near 1%.
        int falsePositives = 0;
        for (long i = N; i < N * 2; i++)
        {
            if (filter.Contains(i))
                falsePositives++;
        }

        Assert.True(falsePositives < N / 10,
            $"{falsePositives} false positives out of {N} — the filter looks blind to the element value.");
    }

    [Fact]
    public void CuckooFilter_UsesHash64_WhenTheHasherProvidesOne()
    {
        var filter = new CuckooFilter<long, DisagreeingHasher>(N, 0.01);
        for (long i = 0; i < N; i++)
            Assert.True(filter.TryAdd(i), $"insert of {i} failed");

        int falsePositives = 0;
        for (long i = N; i < N * 2; i++)
        {
            if (filter.Contains(i))
                falsePositives++;
        }

        Assert.True(falsePositives < N / 10,
            $"{falsePositives} false positives out of {N} — the filter looks blind to the element value.");
    }

    [Fact]
    public void MinimalPerfectHash_UsesHash64_WhenTheHasherProvidesOne()
    {
        long[] elements = new long[N];
        for (int i = 0; i < N; i++)
            elements[i] = i;

        // The 32-bit hash is constant, so on that path every key would share one hash and land in the
        // exact table. Keys reaching the levels at all shows the 64-bit result was used.
        var mph = new MinimalPerfectHash<long, DisagreeingHasher>(elements);

        Assert.Equal(N, mph.Count);
        Assert.Equal(0, mph.FallbackCount);
        Assert.True(mph.LevelCount > 0);

        var seen = new bool[N];
        foreach (long e in elements)
        {
            int index = mph.GetIndex(e);
            Assert.False(seen[index], $"index {index} given twice");
            seen[index] = true;
        }
    }

    [Fact]
    public void XorFilter_UsesHash64_WhenTheHasherProvidesOne()
    {
        long[] elements = new long[N];
        for (int i = 0; i < N; i++)
            elements[i] = i;

        // A constant hash makes every element share one key, so the peeling construction
        // could not even separate them; reaching a built filter at all already depends on
        // the 64-bit path.
        var filter = new XorFilter<long, DisagreeingHasher>(elements);

        foreach (long e in elements)
            Assert.True(filter.Contains(e), $"false negative for {e}");

        int falsePositives = 0;
        for (long i = N; i < N * 2; i++)
        {
            if (filter.Contains(i))
                falsePositives++;
        }

        Assert.True(falsePositives < N / 10,
            $"{falsePositives} false positives out of {N} — the filter looks blind to the element value.");
    }

    [Fact]
    public void BinaryFuseFilter_UsesHash64_WhenTheHasherProvidesOne()
    {
        long[] elements = new long[N];
        for (int i = 0; i < N; i++)
            elements[i] = i;

        // As for XorFilter: on the 32-bit path every element shares one key, so the filter would
        // represent a single entry and report everything present.
        var filter = new BinaryFuseFilter<long, DisagreeingHasher>(elements);
        Assert.Equal(N, filter.Count);

        foreach (long e in elements)
            Assert.True(filter.Contains(e), $"false negative for {e}");

        int falsePositives = 0;
        for (long i = N; i < N * 2; i++)
        {
            if (filter.Contains(i))
                falsePositives++;
        }

        Assert.True(falsePositives < N / 10,
            $"{falsePositives} false positives out of {N} — the filter looks blind to the element value.");
    }

    [Fact]
    public void CountMinSketch_UsesHash64_WhenTheHasherProvidesOne()
    {
        var sketch = new CountMinSketch<long, DisagreeingHasher>(0.001, 0.01);
        for (long i = 0; i < N; i++)
            sketch.Add(i);

        // A constant hash pools every element into the same cell of every row, so each
        // element's estimate would be the whole stream. The 64-bit path keeps them apart.
        for (long i = 0; i < N; i += 97)
            Assert.InRange(sketch.EstimateCount(i), 1L, 10L);
    }

    // How a sketch asks whether the hasher has a 64-bit result depends on whether the element is a reference or a
    // generic struct that holds one. The tests above cover numbers; the same hashes must give the same answers here.
    [Theory]
    [MemberData(nameof(SketchNames))]
    public void Sketch_UsesHash64_OverElementsThatAreOrHoldAReference(string sketch)
    {
        double overNumbers = Answer<long, DisagreeingHasher>(sketch, i => i);

        Assert.Equal(overNumbers, Answer<string, DisagreeingHasher>(sketch, i => i.ToString()));
        Assert.Equal(overNumbers, Answer<(string, int), DisagreeingHasher>(sketch, i => (i.ToString(), 0)));
        Assert.Equal(overNumbers, Answer<Named, DisagreeingHasher>(sketch, i => new Named(i.ToString())));
    }

    public static TheoryData<string> SketchNames => [.. Sketches<long, DisagreeingHasher>().Keys];

    private static double Answer<T, THasher>(string sketch, Func<int, T> element)
        where THasher : struct, IHashProvider<T>
    {
        T[] added = [.. Enumerable.Range(0, N).Select(element)];
        T[] halfAdded = [.. Enumerable.Range(N / 2, N).Select(element)];
        return Sketches<T, THasher>()[sketch](added, halfAdded);
    }

    // An answer from each sketch that changes when every element has the same hash.
    private static Dictionary<string, Func<T[], T[], double>> Sketches<T, THasher>()
        where THasher : struct, IHashProvider<T> => new()
        {
            ["HyperLogLog"] = (added, _) => new HyperLogLog<T, THasher>(added).EstimateCardinality(),
            ["SlidingHyperLogLog"] = (added, _) =>
            {
                var sketch = new SlidingHyperLogLog<T, THasher>();
                foreach (T item in added)
                    sketch.Add(item, 0);
                return sketch.EstimateCardinality();
            },
            ["ThetaSketch"] = (added, _) => new ThetaSketch<T, THasher>(added).EstimateCardinality(),
            ["MinHashSketch"] = (added, halfAdded) =>
                new MinHashSketch<T, THasher>(added).EstimateJaccard(new MinHashSketch<T, THasher>(halfAdded)),
            ["CountMinSketch"] = (added, _) => new CountMinSketch<T, THasher>(added).EstimateCount(added[0]),
            ["BloomFilter"] = (added, halfAdded) => halfAdded.Count(new BloomFilter<T, THasher>(added).Contains),
            ["XorFilter"] = (added, halfAdded) => halfAdded.Count(new XorFilter<T, THasher>(added).Contains),
            ["BinaryFuseFilter"] = (added, halfAdded) => halfAdded.Count(new BinaryFuseFilter<T, THasher>(added).Contains),
            ["CuckooFilter"] = (added, halfAdded) => halfAdded.Count(new CuckooFilter<T, THasher>(added).Contains),
            ["MinimalPerfectHash"] = (added, _) => new MinimalPerfectHash<T, THasher>(added).LevelCount,
        };

    // ── The 32-bit path still works, and is what a 32-bit-only hasher gets ────

    [Fact]
    public void Sketches_StillWork_WithA32BitOnlyHasher()
    {
        var hll = new HyperLogLog<long, Fold32Hasher>();
        var bloom = new BloomFilter<long, Fold32Hasher>(N, 0.01);
        var cuckoo = new CuckooFilter<long, Fold32Hasher>(N, 0.01);
        var cms = new CountMinSketch<long, Fold32Hasher>(0.001, 0.01);
        var minHash = new MinHashSketch<long, Fold32Hasher>();
        var minHashHalf = new MinHashSketch<long, Fold32Hasher>();
        var theta = new ThetaSketch<long, Fold32Hasher>();

        for (long i = 0; i < N; i++)
        {
            minHash.Add(i);
            if (i < N / 2)
                minHashHalf.Add(i);
            hll.Add(i);
            bloom.Add(i);
            cuckoo.Add(i);
            cms.Add(i);
            theta.Add(i);
        }

        Assert.InRange(hll.EstimateCardinality(), N * 0.9, N * 1.1);
        Assert.Equal(N, theta.EstimateCardinality()); // exact mode: no 32-bit collision in N
        Assert.InRange(minHash.EstimateJaccard(minHashHalf), 0.33, 0.67); // exact J = 0.5
        for (long i = 0; i < N; i++)
        {
            Assert.True(bloom.Contains(i));
            Assert.True(cuckoo.Contains(i));
            Assert.True(cms.EstimateCount(i) >= 1);
        }
    }

    // ── The precondition the shared boxed hasher instance rests on ───────────

    /// <summary>
    /// The 64-bit dispatch calls through one <c>default(THasher)</c> boxed per closed generic
    /// instantiation rather than through each sketch's own <c>_hasher</c> field. That is only
    /// sound while every sketch hashes through <c>default(THasher)</c> itself — which holds
    /// today because each hashes through <c>default(THasher)</c> and none accepts a hasher instance.
    /// </summary>
    /// <remarks>
    /// If a sketch ever gained a hasher-instance constructor, a stateful (for example seeded)
    /// hasher struct would be honoured on the 32-bit path and silently ignored on the 64-bit
    /// one — a divergence no behavioural test would catch, because both paths would still
    /// produce plausible hashes. This test fails the moment such a constructor appears, so the
    /// change has to be a deliberate one that also fixes <c>Hash64Source</c>.
    /// </remarks>
    [Fact]
    public void Sketches_DoNotExposeAHasherInstanceConstructor()
    {
        Type[] sketches =
        [
            typeof(HyperLogLog<,>),
            typeof(SlidingHyperLogLog<,>),
            typeof(BloomFilter<,>),
            typeof(CuckooFilter<,>),
            typeof(XorFilter<,>),
            typeof(BinaryFuseFilter<,>),
            typeof(MinimalPerfectHash<,>),
            typeof(CountMinSketch<,>),
            typeof(MinHashSketch<,>),
            typeof(ThetaSketch<,>),
            typeof(CompactThetaSketch<,>),
        ];

        foreach (Type sketch in sketches)
        {
            // The hasher is the second type parameter on every one of these types.
            Type hasherParameter = sketch.GetGenericArguments()[1];

            foreach (System.Reflection.ConstructorInfo ctor in sketch.GetConstructors())
            {
                Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == hasherParameter);
            }
        }
    }

    // ── Reference-type elements: null still bypasses the hasher ──────────────

    [Fact]
    public void Sketches_WithA64BitStringHasher_HandleNullWithoutCallingTheHasher()
    {
        // The string hashers throw on null; the sketches map null to a fixed hash instead of
        // calling them. That has to hold on the 64-bit path too.
        var hll = new HyperLogLog<string, StringXxHash64Hasher>();
        var bloom = new BloomFilter<string, StringXxHash64Hasher>(16, 0.01);
        var cuckoo = new CuckooFilter<string, StringXxHash64Hasher>(16, 0.01);
        var cms = new CountMinSketch<string, StringXxHash64Hasher>(0.01, 0.01);
        var minHash = new MinHashSketch<string, StringXxHash64Hasher>();
        var minHashOther = new MinHashSketch<string, StringXxHash64Hasher>();

        hll.Add(null!);
        minHash.Add(null!);
        minHashOther.Add(null!);
        bloom.Add(null!);
        Assert.True(cuckoo.TryAdd(null!));
        cms.Add(null!);

        Assert.Equal(1, hll.EstimateCardinality());
        Assert.Equal(1d, minHash.EstimateJaccard(minHashOther));
        Assert.True(bloom.Contains(null!));
        Assert.True(cuckoo.Contains(null!));
        Assert.True(cms.EstimateCount(null!) >= 1);

        var theta = new ThetaSketch<string, StringXxHash64Hasher>([null!, "a", null!]);
        Assert.Equal(2d, theta.EstimateCardinality());

        var xor = new XorFilter<string, StringXxHash64Hasher>(["a", null!, "c"]);
        Assert.True(xor.Contains(null!));
        Assert.True(xor.Contains("a"));
        Assert.True(xor.Contains("c"));

        var fuse = new BinaryFuseFilter<string, StringXxHash64Hasher>(["a", null!, "c"]);
        Assert.True(fuse.Contains(null!));
        Assert.True(fuse.Contains("a"));
        Assert.True(fuse.Contains("c"));

        var mph = new MinimalPerfectHash<string, StringXxHash64Hasher>(["a", null!, "c"]);
        Assert.Equal(3, mph.Count);
        Assert.Equal(3, new[] { mph.GetIndex("a"), mph.GetIndex(null!), mph.GetIndex("c") }.Distinct().Count());
    }

    [Fact]
    public void Sketches_WithA64BitStringHasher_SeparateDistinctStrings()
    {
        var hll = new HyperLogLog<string, StringXxHash64Hasher>();
        var bloom = new BloomFilter<string, StringMetroHash64Hasher>(N, 0.01);
        var cms = new CountMinSketch<string, StringCityHash64Hasher>(0.001, 0.01);

        for (int i = 0; i < N; i++)
        {
            hll.Add($"element-{i}");
            bloom.Add($"element-{i}");
            cms.Add($"element-{i}");
        }

        Assert.InRange(hll.EstimateCardinality(), N * 0.9, N * 1.1);
        for (int i = 0; i < N; i++)
        {
            Assert.True(bloom.Contains($"element-{i}"));
            Assert.InRange(cms.EstimateCount($"element-{i}"), 1L, 10L);
        }
    }
}
