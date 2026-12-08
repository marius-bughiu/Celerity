using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Deterministic, seeded differential coverage for the probabilistic types' <c>UnionWith</c>
/// merge — the least-exercised correctness path, which touches the raw bit/counter/register
/// state directly rather than going through <c>Add</c> — and for <c>InvertibleBloomFilter</c>'s
/// <c>Subtract</c>. Each test drives two seeded random streams into two equally-parameterised
/// filters (the <c>ThetaSketch</c> pair may differ in precision), merges them, and asserts the
/// type's defining invariant survives the merge: a merged Bloom filter, for example, must report
/// everything either operand held, exactly as a single filter fed both streams would. The nightly
/// <c>Celerity.Fuzz</c> soak runs the same cases at scale; these fixed-seed mirrors run on every
/// CI build so a merge regression is caught before it reaches the soak.
/// </summary>
public class SketchMergeDifferentialTests
{
    private const int MinKey = -8;
    private const int MaxKey = 24;
    private const int Seeds = 200;

    private static int Key(Random rng) => rng.Next(MinKey, MaxKey + 1);
    private static int OpCount(Random rng) => rng.Next(0, 200);

    // Bloom: merge is a bitwise OR, so the no-false-negative guarantee extends to the union and
    // the merged Count is the exact sum of both insertion counters.
    [Fact]
    public void BloomFilter_UnionWith_KeepsEveryElementAndSumsCount()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new BloomFilter<int, Int32WangNaiveHasher>(256);
            var b = new BloomFilter<int, Int32WangNaiveHasher>(256);
            var inA = new HashSet<int>();
            var inB = new HashSet<int>();

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); inA.Add(k); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); inB.Add(k); }

            long expectedCount = a.Count + (long)b.Count;
            a.UnionWith(b);

            foreach (int k in inA)
                Assert.True(a.Contains(k), $"seed {seed}: false negative for {k} (from A) after merge");
            foreach (int k in inB)
                Assert.True(a.Contains(k), $"seed {seed}: false negative for {k} (from B) after merge");
            Assert.Equal(expectedCount, a.Count);
        }
    }

    // Cuckoo: merge re-homes every stored fingerprint. The destination's own elements are never
    // lost even when the merge overflows part-way (it throws); the source's elements are
    // guaranteed present only on a merge that ran to completion.
    [Fact]
    public void CuckooFilter_UnionWith_KeepsDestinationAlwaysAndSourceWhenCompleted()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new CuckooFilter<int, Int32WangNaiveHasher>(512);
            var b = new CuckooFilter<int, Int32WangNaiveHasher>(512);
            var inA = new HashSet<int>();
            var inB = new HashSet<int>();

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = Key(rng); if (a.TryAdd(k)) inA.Add(k); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = Key(rng); if (b.TryAdd(k)) inB.Add(k); }

            bool completed;
            try { a.UnionWith(b); completed = true; }
            catch (InvalidOperationException) { completed = false; }

            foreach (int k in inA)
                Assert.True(a.Contains(k), $"seed {seed}: false negative for {k} (from A) after merge");
            if (completed)
                foreach (int k in inB)
                    Assert.True(a.Contains(k), $"seed {seed}: false negative for {k} (from B) after merge");
        }
    }

    // HyperLogLog: merge takes the per-register maximum, so the merged estimate sits within the
    // same small linear-counting slack of the exact union cardinality as a single estimator. The
    // tiny key domain (<= 33 distinct values) keeps the union deep in the linear-counting regime;
    // a collision-free hasher keeps the estimate exact apart from rare register collisions.
    [Fact]
    public void HyperLogLog_UnionWith_EstimatesUnionWithinSlack()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new HyperLogLog<int, Int32Murmur3Hasher>();
            var b = new HyperLogLog<int, Int32Murmur3Hasher>();
            var union = new HashSet<int>();

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); union.Add(k); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); union.Add(k); }

            a.UnionWith(b);

            long estimate = a.EstimateCardinality();
            int exact = union.Count;
            Assert.True(estimate >= exact - 3 && estimate <= exact + 1,
                $"seed {seed}: merged cardinality estimate {estimate} not within slack of exact {exact}");
        }
    }

    // SlidingHyperLogLog: merge takes the element-wise maximum of every timestamp, which is exactly the
    // state a single sketch fed both streams would hold — so every window of the merged sketch must
    // equal that single sketch's answer exactly, not merely within slack.
    [Fact]
    public void SlidingHyperLogLog_UnionWith_EqualsTheSketchOfBothStreams()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new SlidingHyperLogLog<int, Int32Murmur3Hasher>(8);
            var b = new SlidingHyperLogLog<int, Int32Murmur3Hasher>(8);
            var both = new SlidingHyperLogLog<int, Int32Murmur3Hasher>(8);

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = Key(rng); long t = rng.Next(100); a.Add(k, t); both.Add(k, t); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = Key(rng); long t = rng.Next(100); b.Add(k, t); both.Add(k, t); }

            a.UnionWith(b);

            for (long since = -1; since <= 100; since += 10)
                Assert.True(both.EstimateCardinality(since) == a.EstimateCardinality(since),
                    $"seed {seed}: merged window since {since} differs from the single-stream sketch");
        }
    }

    // MinHash: merge takes the per-register minimum, which is exactly the register state a single
    // sketch fed both streams would hold — so the merged sketch must compare as identical (an
    // estimate of exactly 1) to one built directly from the union, and its similarity to a third
    // sketch must equal the direct sketch's.
    [Fact]
    public void MinHashSketch_UnionWith_IsTheSketchOfTheUnion()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new MinHashSketch<int, Int32Murmur3Hasher>(6);
            var b = new MinHashSketch<int, Int32Murmur3Hasher>(6);
            var direct = new MinHashSketch<int, Int32Murmur3Hasher>(6);
            var probe = new MinHashSketch<int, Int32Murmur3Hasher>(6);

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); direct.Add(k); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); direct.Add(k); }
            int opsP = OpCount(rng);
            for (int i = 0; i < opsP; i++) probe.Add(Key(rng));

            a.UnionWith(b);

            Assert.True(a.EstimateJaccard(direct) == 1d, $"seed {seed}: merged sketch differs from the sketch of the union");
            Assert.True(a.EstimateJaccard(probe) == direct.EstimateJaccard(probe),
                $"seed {seed}: merged and direct sketches compare differently against a third");
        }
    }

    // Theta: a merge lowers the threshold to the smaller of the two and keeps every value of either
    // operand at or below it, trimming to k with a rebuild — so the merged sketch holds exactly the
    // values the union of the two compact snapshots holds below its threshold, and counts the
    // union exactly while it is not sampling. A 64-value domain at k = 16 samples routinely.
    [Fact]
    public void ThetaSketch_UnionWith_KeepsEveryValueBelowTheMergedThreshold()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new ThetaSketch<int, Int32Murmur3Hasher>(4);
            var b = new ThetaSketch<int, Int32Murmur3Hasher>(rng.Next(4, 6));
            var union = new HashSet<int>();

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) { int k = rng.Next(-32, 32); a.Add(k); union.Add(k); }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) { int k = rng.Next(-32, 32); b.Add(k); union.Add(k); }

            CompactThetaSketch<int, Int32Murmur3Hasher> expected = CompactThetaSketch<int, Int32Murmur3Hasher>.Union(a.Compact(), b.Compact());
            a.UnionWith(b);
            CompactThetaSketch<int, Int32Murmur3Hasher> merged = a.Compact();

            Assert.True(CompactThetaSketch<int, Int32Murmur3Hasher>.Except(merged, expected).RetainedCount == 0,
                $"seed {seed}: merged sketch holds a value neither operand did");
            Assert.True(CompactThetaSketch<int, Int32Murmur3Hasher>.Except(expected, merged).RetainedCount == 0,
                $"seed {seed}: merged sketch dropped a value below its threshold");
            if (!a.IsEstimationMode)
                Assert.True(a.EstimateCardinality() == union.Count, $"seed {seed}: exact merge miscounted the union");
        }
    }

    // Count-Min: merge adds counters elementwise, so the never-underestimate guarantee extends to
    // the combined stream and the total count is exactly the sum of both operands' totals.
    [Fact]
    public void CountMinSketch_UnionWith_NeverUnderestimatesAndSumsTotal()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var a = new CountMinSketch<int, Int32WangNaiveHasher>();
            var b = new CountMinSketch<int, Int32WangNaiveHasher>();
            var oracle = new Dictionary<int, long>();
            long totalA = 0, totalB = 0;

            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++)
            {
                int k = Key(rng);
                long w = rng.Next(1, 10);
                a.Add(k, w);
                oracle[k] = oracle.GetValueOrDefault(k) + w;
                totalA += w;
            }
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++)
            {
                int k = Key(rng);
                long w = rng.Next(1, 10);
                b.Add(k, w);
                oracle[k] = oracle.GetValueOrDefault(k) + w;
                totalB += w;
            }

            a.UnionWith(b);

            foreach (var (k, count) in oracle)
                Assert.True(a.EstimateCount(k) >= count,
                    $"seed {seed}: underestimate for {k} after merge: {a.EstimateCount(k)} < {count}");
            Assert.Equal(totalA + totalB, a.TotalCount);
        }
    }

    // Invertible Bloom filter: its merge is a Subtract, cell-wise and linear, so the result is exactly the
    // filter of the two one-sided differences, and with the table sized for that difference it decodes to
    // them. The narrow key domain makes the two sets overlap heavily, so most keys must cancel.
    [Fact]
    public void InvertibleBloomFilter_Subtract_LeavesExactlyTheSymmetricDifference()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            var rng = new Random(seed);
            var inA = new HashSet<ulong>();
            var inB = new HashSet<ulong>();
            int opsA = OpCount(rng);
            for (int i = 0; i < opsA; i++) inA.Add((ulong)(Key(rng) - MinKey));
            int opsB = OpCount(rng);
            for (int i = 0; i < opsB; i++) inB.Add((ulong)(Key(rng) - MinKey));

            const int Cells = 120;   // >= RecommendedCellCount(33): the domain holds 33 keys
            var a = new InvertibleBloomFilter(inA, Cells);
            var b = new InvertibleBloomFilter(inB, Cells);
            a.Subtract(b);

            var direct = new InvertibleBloomFilter(inA.Except(inB), Cells);
            foreach (ulong k in inB.Except(inA))
                direct.Remove(k);
            Assert.True(a.ToArray().AsSpan().SequenceEqual(direct.ToArray()),
                $"seed {seed}: the subtracted filter differs from the filter of the difference");

            var onlyA = new List<ulong>();
            var onlyB = new List<ulong>();
            Assert.True(a.TryDecode(onlyA, onlyB), $"seed {seed}: decode failed");
            Assert.True(inA.Except(inB).Order().SequenceEqual(onlyA.Order()), $"seed {seed}: wrong keys only in A");
            Assert.True(inB.Except(inA).Order().SequenceEqual(onlyB.Order()), $"seed {seed}: wrong keys only in B");
        }
    }
}
