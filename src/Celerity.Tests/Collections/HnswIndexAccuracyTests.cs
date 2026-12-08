using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Recall of <see cref="HnswIndex{TValue, TDistance}"/> against the exact scan, over fixed-seed data: the
/// documented recall at the default width, and the documented knob — a wider <see cref="HnswIndex{TValue, TDistance}.EfSearch"/>
/// never finds less.
/// </summary>
/// <remarks>
/// The thresholds sit below what the seeds measure (noted beside each), so they catch a broken graph — a
/// neighbour selection that disconnects regions, a search that stops early — rather than rounding noise.
/// </remarks>
public class HnswIndexAccuracyTests
{
    private const int K = 10;

    [Fact]
    public void Recall_AtTheDefaultWidth_ShouldBeHigh_OnClusteredData()
    {
        var vectors = HnswTestData.Clustered(2000, 24, clusters: 20, seed: 1);
        var queries = HnswTestData.Clustered(100, 24, clusters: 20, seed: 1 + 1000);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors);

        double recall = Recall(index, vectors, queries);

        Assert.True(recall >= 0.97, $"recall@10 was {recall}"); // measures 0.982: the queries sit between the data's clusters
    }

    [Fact]
    public void Recall_ShouldNotFall_AsEfSearchGrows()
    {
        var vectors = HnswTestData.Uniform(1500, 12, seed: 2);
        var queries = HnswTestData.Uniform(80, 12, seed: 3);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 8, efConstruction: 64);

        double previous = 0;
        foreach (int width in new[] { 10, 20, 40, 80, 160 })
        {
            index.EfSearch = width;
            double recall = Recall(index, vectors, queries);
            Assert.True(recall >= previous - 0.01, $"recall fell from {previous} to {recall} at EfSearch {width}");
            previous = recall;
        }

        Assert.True(previous >= 0.97, $"recall@10 at EfSearch 160 was {previous}"); // measures 1.000
    }

    [Fact]
    public void Recall_UnderCosine_ShouldBeHigh_OnClusteredData()
    {
        var vectors = HnswTestData.Clustered(1500, 24, clusters: 20, seed: 4);
        var queries = HnswTestData.Clustered(80, 24, clusters: 20, seed: 5);
        var index = HnswTestData.Build<CosineDistance>(vectors);

        double recall = Recall(index, vectors, queries);

        Assert.True(recall >= 0.95, $"recall@10 was {recall}"); // measures 0.995
    }

    private static double Recall<TDistance>(HnswIndex<int, TDistance> index, float[][] vectors, float[][] queries)
        where TDistance : struct, IVectorDistance
    {
        var destination = new HnswMatch<int>[K];
        int hits = 0;
        foreach (var query in queries)
        {
            int written = index.Search(query, destination);
            hits += HnswTestData.Hits(HnswTestData.ExactDistances<TDistance>(vectors, query, K), destination.AsSpan(0, written));
        }

        return hits / (double)(queries.Length * K);
    }
}
