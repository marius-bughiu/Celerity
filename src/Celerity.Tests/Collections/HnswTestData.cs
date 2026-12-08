using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Shared fixtures for the <see cref="HnswIndex{TValue, TDistance}"/> suites: seeded vector generators and the
/// exact linear scan every approximate answer is judged against.
/// </summary>
internal static class HnswTestData
{
    /// <summary>Uniform vectors in [-1, 1)^dimension.</summary>
    public static float[][] Uniform(int count, int dimension, int seed)
    {
        var rand = new Random(seed);
        var vectors = new float[count][];
        for (int i = 0; i < count; i++)
        {
            vectors[i] = new float[dimension];
            for (int j = 0; j < dimension; j++)
                vectors[i][j] = (float)((rand.NextDouble() * 2) - 1);
        }

        return vectors;
    }

    /// <summary>
    /// Embedding-like data: Gaussian blobs around <paramref name="clusters"/> random centres, which is the shape
    /// HNSW is built for and the one the benchmark measures.
    /// </summary>
    public static float[][] Clustered(int count, int dimension, int clusters, int seed)
    {
        var rand = new Random(seed);
        var centres = Uniform(clusters, dimension, seed + 1);
        var vectors = new float[count][];
        for (int i = 0; i < count; i++)
        {
            float[] centre = centres[rand.Next(clusters)];
            vectors[i] = new float[dimension];
            for (int j = 0; j < dimension; j++)
            {
                double u1 = 1 - rand.NextDouble();
                double u2 = rand.NextDouble();
                double gaussian = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
                vectors[i][j] = centre[j] + (float)(gaussian * 0.15);
            }
        }

        return vectors;
    }

    /// <summary>Builds an index holding <paramref name="vectors"/>, each valued by its position.</summary>
    public static HnswIndex<int, TDistance> Build<TDistance>(
        float[][] vectors, int m = HnswIndex<int, TDistance>.DefaultM,
        int efConstruction = HnswIndex<int, TDistance>.DefaultEfConstruction,
        ulong seed = HnswIndex<int, TDistance>.DefaultSeed)
        where TDistance : struct, IVectorDistance
    {
        int dimension = vectors.Length == 0 ? 1 : vectors[0].Length;
        var index = new HnswIndex<int, TDistance>(dimension, 0, m, efConstruction, seed);
        for (int i = 0; i < vectors.Length; i++)
            Assert.Equal(i, index.Add(vectors[i], i));
        return index;
    }

    /// <summary>The exact <paramref name="k"/> nearest distances to <paramref name="query"/>, ascending.</summary>
    public static float[] ExactDistances<TDistance>(float[][] vectors, float[] query, int k)
        where TDistance : struct, IVectorDistance =>
        vectors.Select(v => default(TDistance).Compute(query, v)).OrderBy(d => d).Take(k).ToArray();

    /// <summary>The ids of the exact <paramref name="k"/> nearest vectors, ties broken by id.</summary>
    public static int[] ExactIds<TDistance>(float[][] vectors, float[] query, int k)
        where TDistance : struct, IVectorDistance =>
        Enumerable.Range(0, vectors.Length)
            .OrderBy(i => default(TDistance).Compute(query, vectors[i]))
            .ThenBy(i => i)
            .Take(k)
            .ToArray();

    /// <summary>
    /// The recall of an answer: how many of the exact <c>k</c> nearest distances it found. A match strictly
    /// nearer than the k-th distance counts; matches tied at the k-th distance count only up to how many of the
    /// exact answer sit at that distance, so returning two ties in place of a missed nearer vector scores one.
    /// </summary>
    public static int Hits(float[] exactDistances, ReadOnlySpan<HnswMatch<int>> found)
    {
        if (exactDistances.Length == 0)
            return 0;

        float kth = exactDistances[^1];
        int nearer = 0;
        int tied = 0;
        foreach (var match in found)
        {
            if (match.Distance < kth)
                nearer++;
            else if (match.Distance == kth)
                tied++;
        }

        return nearer + Math.Min(tied, exactDistances.Count(d => d == kth));
    }
}
