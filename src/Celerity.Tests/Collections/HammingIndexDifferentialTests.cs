using System.Numerics;
using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Randomized reconciliation of <see cref="HammingIndex{TValue}"/> against the linear scan it replaces, over
/// generated operation sequences.
/// </summary>
/// <remarks>
/// <para>
/// The index is exact, so the property demands the exact answer: after every batch of operations, every query's
/// matches — as a multiset of (fingerprint, value, distance) — equal those of a scan over a plain list of the
/// entries, at a distance drawn anywhere in <c>[0, MaxDistance]</c>, and the nearest match's distance is the
/// scan's minimum.
/// </para>
/// <para>
/// CsCheck generates the axes that decide which paths a case reaches: <see cref="HammingIndex{TValue}.MaxDistance"/>
/// over its whole range (so every block layout, from one 64-bit block to sixteen 4-bit ones, is tried), the
/// operation count (through several table growths), the number of bits the fingerprints vary in (from 1, where
/// every fingerprint shares one bucket in most blocks, to 64, where the key tables fill and grow), the share of
/// removals, and the seed that drives the sequence.
/// </para>
/// </remarks>
public class HammingIndexDifferentialTests
{
    private static readonly Gen<(int MaxDistance, int Ops, int VaryingBits, int RemovePercent, uint Seed)> GenCases =
        Gen.Select(Gen.Int[0, HammingIndex<int>.MaxSupportedDistance], Gen.Int[0, 400], Gen.Int[1, 64], Gen.Int[0, 60], Gen.UInt);

    [Fact]
    public void EveryQuery_ShouldAgreeWithTheLinearScan_UnderGeneratedSequences()
    {
        GenCases.Sample(c => AssertAgreesWithScan(c.MaxDistance, c.Ops, c.VaryingBits, c.RemovePercent, c.Seed), iter: 100);
    }

    [Theory]
    [InlineData(3, 3000, 64, 30, 1u)]
    [InlineData(3, 3000, 14, 45, 2u)]
    [InlineData(7, 2000, 20, 40, 3u)]
    [InlineData(0, 2000, 10, 50, 4u)]
    [InlineData(15, 1500, 64, 30, 5u)]
    public void EveryQuery_ShouldAgreeWithTheLinearScan_OnLongerSeededSequences(int maxDistance, int ops, int varyingBits, int removePercent, uint seed)
    {
        AssertAgreesWithScan(maxDistance, ops, varyingBits, removePercent, seed);
    }

    private static void AssertAgreesWithScan(int maxDistance, int ops, int varyingBits, int removePercent, uint seed)
    {
        var rand = new Random((int)seed);
        ulong baseFingerprint = HammingIndexTests.NextUInt64(rand);

        // The bit positions the fingerprints may differ in, chosen once per case.
        int[] positions = Enumerable.Range(0, 64).OrderBy(_ => rand.Next()).Take(varyingBits).ToArray();
        ulong Draw()
        {
            ulong fingerprint = baseFingerprint;
            foreach (int position in positions)
            {
                if (rand.Next(2) == 0)
                    fingerprint ^= 1UL << position;
            }

            return fingerprint;
        }

        var index = new HammingIndex<int>(maxDistance, rand.Next(3) == 0 ? rand.Next(64) : 0);
        var model = new List<(ulong Fingerprint, int Value)>();
        for (int op = 0; op < ops; op++)
        {
            if (model.Count > 0 && rand.Next(100) < removePercent)
            {
                var victim = model[rand.Next(model.Count)];
                Assert.True(index.Remove(victim.Fingerprint, victim.Value));
                model.Remove(victim);
            }
            else
            {
                // Values repeat, so duplicates of (fingerprint, value) occur when the fingerprints collide.
                ulong fingerprint = Draw();
                int value = rand.Next(8);
                index.Add(fingerprint, value);
                model.Add((fingerprint, value));
            }

            if (op % 40 == 0)
                HammingIndexTests.AssertMatchesModel(index, model, rand, maxDistance);
        }

        HammingIndexTests.AssertMatchesModel(index, model, rand, maxDistance);

        // A query exactly at the limit from a stored fingerprint, with every differing bit inside the varying set.
        if (model.Count > 0 && varyingBits > maxDistance)
        {
            ulong stored = model[rand.Next(model.Count)].Fingerprint;
            ulong query = stored;
            foreach (int position in positions.Take(maxDistance))
                query ^= 1UL << position;
            int expected = model.Count(e => BitOperations.PopCount(e.Fingerprint ^ query) <= maxDistance);
            Assert.Equal(expected, index.CountWithin(query, maxDistance));
        }
    }
}
