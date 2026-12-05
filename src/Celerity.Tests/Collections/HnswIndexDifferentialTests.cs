using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Randomized reconciliation of <see cref="HnswIndex{TValue, TDistance}"/> against the exact linear scan it
/// replaces.
/// </summary>
/// <remarks>
/// <para>
/// HNSW is approximate, so the property cannot demand the exact answer everywhere. It splits what is checked
/// into two kinds. The <em>shape</em> of every answer is exact: as many matches as asked for (or as stored),
/// distinct ids, each distance equal to the metric recomputed on the stored vector, each value the one stored
/// with that id, nearest first. And with <see cref="HnswIndex{TValue, TDistance}.EfSearch"/> set to the index's
/// size the search may keep every node it reaches, so it misses a neighbour only if the graph has cut that node
/// off — which is the bug a broken neighbour selection produces. HNSW guarantees no connectivity, and a narrow
/// build very occasionally splits a few nodes off (about one index in 60,000 in the fuzz target), so the floor
/// is 90% recall: far above what a broken selection achieves, and far enough below 100% not to flake. The
/// fixed-seed <see cref="HnswIndexAccuracyTests"/> hold the quality bar deterministically.
/// </para>
/// <para>
/// CsCheck generates the axes that decide which paths a case reaches: the vector count (from empty through
/// several full neighbour rows), the dimension (below, at and past a <see cref="System.Numerics.Vector{T}"/>
/// width, so both the vector loop and its scalar tail run), <c>M</c> (the minimum, 4, gives many layers and constant
/// row re-selection) and the seed that fills the vectors, with a coarse value grid so duplicates and ties occur.
/// </para>
/// </remarks>
public class HnswIndexDifferentialTests
{
    private static readonly Gen<(int Count, int Dimension, int M, int Grid, uint Seed)> GenCases =
        Gen.Select(Gen.Int[0, 150], Gen.Int[1, 20], Gen.Int[4, 12], Gen.Int[2, 1000], Gen.UInt);

    [Fact]
    public void EverySearch_ShouldAgreeWithTheExactScan_UnderGeneratedIndexes()
    {
        GenCases.Sample(c => AssertAgreesWithScan(c.Count, c.Dimension, c.M, c.Grid, c.Seed), iter: 100);
    }

    [Theory]
    [InlineData(1500, 3, 4, 1000, 1u)]
    [InlineData(1000, 33, 6, 7, 2u)]
    [InlineData(2000, 16, 16, 1000, 3u)]
    public void EverySearch_ShouldAgreeWithTheExactScan_OnLargerSeededIndexes(int count, int dimension, int m, int grid, uint seed)
    {
        AssertAgreesWithScan(count, dimension, m, grid, seed);
    }

    private static void AssertAgreesWithScan(int count, int dimension, int m, int grid, uint seed)
    {
        var rand = new Random((int)seed);
        float[][] vectors = Enumerable.Range(0, count).Select(_ => Vector(rand, dimension, grid)).ToArray();
        float[][] queries = Enumerable.Range(0, 12).Select(_ => Vector(rand, dimension, grid)).ToArray();

        var index = new HnswIndex<int, SquaredEuclideanDistance>(dimension, 0, m, efConstruction: 4 * m, seed: seed);
        for (int i = 0; i < count; i++)
            Assert.Equal(i, index.Add(vectors[i], i));
        index.EfSearch = Math.Max(1, count);

        int asked = 0;
        int hits = 0;
        foreach (var query in queries)
        {
            int k = 1 + rand.Next(12);
            var matches = index.Search(query, k);
            int expected = Math.Min(k, count);

            Assert.Equal(expected, matches.Length);
            Assert.Equal(matches.Length, matches.Select(x => x.Id).Distinct().Count());
            for (int i = 0; i < matches.Length; i++)
            {
                Assert.Equal(matches[i].Id, matches[i].Value);
                Assert.Equal(default(SquaredEuclideanDistance).Compute(query, vectors[matches[i].Id]), matches[i].Distance);
                if (i > 0)
                    Assert.True(matches[i - 1].Distance <= matches[i].Distance);
            }

            asked += expected;
            hits += HnswTestData.Hits(HnswTestData.ExactDistances<SquaredEuclideanDistance>(vectors, query, k), matches);
        }

        Assert.True(hits >= 0.9 * asked, $"recall {hits}/{asked} with EfSearch covering the whole index");
    }

    private static float[] Vector(Random rand, int dimension, int grid)
    {
        var v = new float[dimension];
        for (int j = 0; j < dimension; j++)
            v[j] = rand.Next(grid) / (float)grid;
        return v;
    }
}
