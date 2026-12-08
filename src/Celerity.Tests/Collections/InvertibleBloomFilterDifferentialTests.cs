using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="InvertibleBloomFilter"/> against
/// <see cref="HashSet{T}.SymmetricExceptWith"/> as the oracle. CsCheck generates two key sets drawn
/// from one narrow domain, so they overlap heavily and their difference ranges from empty to total.
///
/// <para>
/// Two claims are asserted. The first is exact and holds for every input: subtraction is cell-wise
/// linear, so <c>IBF(A) − IBF(B)</c> is byte-for-byte the filter of <c>A \ B</c> minus the filter of
/// <c>B \ A</c>, whatever the table size, and survives a serialization round trip. The second is the
/// decode contract: a decode that succeeds lists exactly the oracle's two one-sided differences. A
/// decode at the recommended size may fail by design (under 1% of the time), so failures are counted
/// across the run and bounded rather than asserted absent, and a failure must leave both outputs
/// untouched. The last property drops the set model for a signed-count map, so the decode contract
/// is checked on misuse too: keys left at any net count, in tables small enough that keys share
/// every cell.
/// </para>
/// </summary>
public class InvertibleBloomFilterDifferentialTests
{
    private static readonly Gen<(ulong[] A, ulong[] B, int HashCount, ulong Seed)> Inputs =
        Gen.Select(
            Gen.ULong[0, 600].Array[0, 300],
            Gen.ULong[0, 600].Array[0, 300],
            Gen.Int[InvertibleBloomFilter.MinHashCount, InvertibleBloomFilter.MaxHashCount],
            Gen.ULong);

    [Fact]
    public void Subtract_EqualsTheFilterOfTheTwoOneSidedDifferences()
    {
        Inputs.Sample(input =>
        {
            ulong[] a = input.A.Distinct().ToArray();
            ulong[] b = input.B.Distinct().ToArray();
            const int Cells = 60;

            var left = new InvertibleBloomFilter(a, Cells, input.HashCount, input.Seed);
            left.Subtract(InvertibleBloomFilter.ReadFrom(
                new InvertibleBloomFilter(b, Cells, input.HashCount, input.Seed).ToArray()));

            var right = new InvertibleBloomFilter(a.Except(b), Cells, input.HashCount, input.Seed);
            foreach (ulong key in b.Except(a))
                right.Remove(key);

            Assert.Equal(right.ToArray(), left.ToArray());
            Assert.Equal(a.ToHashSet().SetEquals(b), left.IsEmpty);
        }, iter: 300);
    }

    [Fact]
    public void TryDecode_AtTheRecommendedSize_ListsTheOraclesDifference()
    {
        int runs = 0;
        int failures = 0;
        Inputs.Sample(input =>
        {
            var oracleA = input.A.ToHashSet();
            var oracleB = input.B.ToHashSet();
            var symmetric = new HashSet<ulong>(oracleA);
            symmetric.SymmetricExceptWith(oracleB);

            int cells = InvertibleBloomFilter.RecommendedCellCount(symmetric.Count, input.HashCount);
            var filter = new InvertibleBloomFilter(oracleA, cells, input.HashCount, input.Seed);
            filter.Subtract(new InvertibleBloomFilter(oracleB, cells, input.HashCount, input.Seed));

            var onlyA = new List<ulong> { ulong.MaxValue };
            var onlyB = new List<ulong> { ulong.MaxValue };
            Interlocked.Increment(ref runs);
            if (!filter.TryDecode(onlyA, onlyB))
            {
                Interlocked.Increment(ref failures);
                Assert.Equal(new[] { ulong.MaxValue }, onlyA);
                Assert.Equal(new[] { ulong.MaxValue }, onlyB);
                return;
            }

            // The sentinel is outside the generated domain, so it stays first and is otherwise unique.
            Assert.True(oracleA.Except(oracleB).ToHashSet().SetEquals(onlyA.Skip(1)) && onlyA.Count - 1 == oracleA.Except(oracleB).Count());
            Assert.True(oracleB.Except(oracleA).ToHashSet().SetEquals(onlyB.Skip(1)) && onlyB.Count - 1 == oracleB.Except(oracleA).Count());
        }, iter: 400);

        // Under 1% expected; 5% leaves room for a small run without hiding a broken rule.
        Assert.True(failures * 20 <= runs, $"{failures} of {runs} decodes failed");
    }

    [Fact]
    public void AddAndRemoveSequences_DecodeToTheNetMembership()
    {
        int runs = 0;
        int failures = 0;
        // Interleaved adds and removes of keys that are each touched at most once net: the decode lists
        // the keys left at +1 and -1, exactly as a signed-count oracle does.
        Gen.Select(Gen.ULong[0, 200].Array[0, 120], Gen.Bool.Array[120], Gen.ULong).Sample(input =>
        {
            var net = new Dictionary<ulong, int>();
            var filter = new InvertibleBloomFilter(InvertibleBloomFilter.RecommendedCellCount(120) * 2, 4, input.Item3);
            for (int i = 0; i < input.Item1.Length; i++)
            {
                ulong key = input.Item1[i];
                int count = net.GetValueOrDefault(key);
                // Keep every key's net count in {-1, 0, +1}: the filter models a set.
                bool add = count switch { 1 => false, -1 => true, _ => input.Item2[i] };
                if (add) filter.Add(key); else filter.Remove(key);
                net[key] = count + (add ? 1 : -1);
            }

            var plus = new List<ulong>();
            var minus = new List<ulong>();
            Interlocked.Increment(ref runs);
            if (!filter.TryDecode(plus, minus))
            {
                Interlocked.Increment(ref failures);   // rare at twice the recommended size; bounded below
                return;
            }

            Assert.Equal(net.Where(p => p.Value == 1).Select(p => p.Key).Order(), plus.Order());
            Assert.Equal(net.Where(p => p.Value == -1).Select(p => p.Key).Order(), minus.Order());
        }, iter: 300);

        Assert.True(failures * 20 <= runs, $"{failures} of {runs} decodes failed");
    }

    [Fact]
    public void AnyNetCounts_DecodeExactlyOrFail()
    {
        // Unclamped adds and removes over a narrow domain leave keys at any net count, misuse included (a key
        // added twice, or removed more often than it was added), in tables down to one cell a partition, where
        // every key shares every cell. Whatever the counts, the oracle is a signed-count map: IsEmpty holds
        // exactly when every count is zero, and a decode that succeeds implies every count is -1, 0 or +1 and
        // lists exactly the keys at +1 and -1. An XOR check sum broke both: a key at +2 sharing every cell with
        // one at -1 read as that key at +1, and keys at +2 and -2 cancelled.
        Gen.Select(
            Gen.ULong[0, 40].Array[0, 60],
            Gen.Bool.Array[60],
            Gen.Int[InvertibleBloomFilter.MinHashCount, InvertibleBloomFilter.MaxHashCount],
            Gen.Int[1, 12],
            Gen.ULong).Sample((keys, adds, hashCount, partitionLength, seed) =>
        {
            var net = new Dictionary<ulong, int>();
            var filter = new InvertibleBloomFilter(hashCount * partitionLength, hashCount, seed);
            for (int i = 0; i < keys.Length; i++)
            {
                if (adds[i]) filter.Add(keys[i]); else filter.Remove(keys[i]);
                net[keys[i]] = net.GetValueOrDefault(keys[i]) + (adds[i] ? 1 : -1);
            }

            Assert.Equal(net.Values.All(n => n == 0), filter.IsEmpty);

            var plus = new List<ulong> { ulong.MaxValue };
            var minus = new List<ulong> { ulong.MaxValue };
            if (!filter.TryDecode(plus, minus))
            {
                Assert.Equal(new[] { ulong.MaxValue }, plus);
                Assert.Equal(new[] { ulong.MaxValue }, minus);
                return;
            }

            Assert.All(net.Values, n => Assert.InRange(n, -1, 1));
            Assert.Equal(net.Where(p => p.Value == 1).Select(p => p.Key).Order(), plus.Skip(1).Order());
            Assert.Equal(net.Where(p => p.Value == -1).Select(p => p.Key).Order(), minus.Skip(1).Order());
        }, iter: 20_000);
    }
}
