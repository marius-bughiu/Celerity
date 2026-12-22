using System.Reflection;
using Celerity.Collections;
using Celerity.Primitives;

namespace Celerity.Tests.Collections;

/// <summary>
/// The contract of <see cref="HnswIndex{TValue, TDistance}"/>: construction and its validation, ids and stored
/// data, the shape of a search's answer, input validation, determinism, <c>Clear</c>, growth, and the internal
/// paths (upper layers, neighbour-list re-selection, the visit-stamp wrap) that only appear at scale.
/// </summary>
public class HnswIndexTests
{
    // ---- construction ----------------------------------------------------------------------------------

    [Fact]
    public void Constructor_ShouldExposeItsParameters()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(8, capacity: 10, m: 12, efConstruction: 40, seed: 7);

        Assert.Equal(8, index.Dimension);
        Assert.Equal(12, index.M);
        Assert.Equal(40, index.EfConstruction);
        Assert.Equal(HnswIndex<int, SquaredEuclideanDistance>.DefaultEfSearch, index.EfSearch);
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void Constructor_ShouldUseTheDocumentedDefaults()
    {
        var index = new HnswIndex<string, CosineDistance>(3);

        Assert.Equal(16, index.M);
        Assert.Equal(200, index.EfConstruction);
        Assert.Equal(64, index.EfSearch);
    }

    [Fact]
    public void Constructor_ShouldRaiseEfConstructionToM()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2, m: 32, efConstruction: 5);

        Assert.Equal(32, index.EfConstruction);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(HnswIndex<int, SquaredEuclideanDistance>.MaxDimension + 1)]
    public void Constructor_ShouldRejectAnOutOfRangeDimension(int dimension)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new HnswIndex<int, SquaredEuclideanDistance>(dimension));
        Assert.Equal("dimension", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldAcceptTheExtremeDimensions()
    {
        Assert.Equal(1, new HnswIndex<int, SquaredEuclideanDistance>(1).Dimension);
        Assert.Equal(1 << 20, new HnswIndex<int, SquaredEuclideanDistance>(1 << 20).Dimension);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(513)]
    public void Constructor_ShouldRejectAnOutOfRangeM(int m)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new HnswIndex<int, SquaredEuclideanDistance>(4, m: m));
        Assert.Equal("m", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldAcceptTheExtremeMs()
    {
        Assert.Equal(2, new HnswIndex<int, SquaredEuclideanDistance>(4, m: 2).M);
        Assert.Equal(512, new HnswIndex<int, SquaredEuclideanDistance>(4, m: 512).M);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Constructor_ShouldRejectANonPositiveEfConstruction(int efConstruction)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new HnswIndex<int, SquaredEuclideanDistance>(4, efConstruction: efConstruction));
        Assert.Equal("efConstruction", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldRejectANegativeCapacity()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new HnswIndex<int, SquaredEuclideanDistance>(4, capacity: -1));
        Assert.Equal("capacity", ex.ParamName);
    }

    [Fact]
    public void Constructor_ShouldRejectACapacityNoArrayCanHold_BeforeAllocating()
    {
        // 4,096 vectors of 2^20 floats is 2^32 floats, past Array.MaxLength: rejected before any allocation.
        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new HnswIndex<int, SquaredEuclideanDistance>(1 << 20, capacity: 4096));
        Assert.Equal("capacity", ex.ParamName);
    }

    [Fact]
    public void Constructor_WithCapacity_ShouldHoldThatManyWithoutChangingTheAnswer()
    {
        var vectors = HnswTestData.Uniform(50, 5, seed: 3);
        var presized = new HnswIndex<int, SquaredEuclideanDistance>(5, capacity: 50);
        for (int i = 0; i < vectors.Length; i++)
            presized.Add(vectors[i], i);
        var grown = HnswTestData.Build<SquaredEuclideanDistance>(vectors);

        foreach (var query in HnswTestData.Uniform(10, 5, seed: 4))
            Assert.Equal(grown.Search(query, 5).Select(m => m.Id), presized.Search(query, 5).Select(m => m.Id));
    }

    // ---- EfSearch -------------------------------------------------------------------------------------

    [Fact]
    public void EfSearch_ShouldBeSettable()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2) { EfSearch = 1 };
        Assert.Equal(1, index.EfSearch);

        index.EfSearch = 500;
        Assert.Equal(500, index.EfSearch);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void EfSearch_ShouldRejectANonPositiveWidth(int width)
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        Assert.Throws<ArgumentOutOfRangeException>(() => index.EfSearch = width);
        Assert.Equal(HnswIndex<int, SquaredEuclideanDistance>.DefaultEfSearch, index.EfSearch);
    }

    // ---- Add, ids and stored data ---------------------------------------------------------------------

    [Fact]
    public void Add_ShouldReturnDenseIds_AndStoreACopyOfTheVector()
    {
        var index = new HnswIndex<string, SquaredEuclideanDistance>(3);
        float[] first = { 1, 2, 3 };

        Assert.Equal(0, index.Add(first, "a"));
        Assert.Equal(1, index.Add(new float[] { 4, 5, 6 }, "b"));
        first[0] = 99;

        Assert.Equal(2, index.Count);
        Assert.Equal(new float[] { 1, 2, 3 }, index.GetVector(0).ToArray());
        Assert.Equal(new float[] { 4, 5, 6 }, index.GetVector(1).ToArray());
        Assert.Equal("a", index[0]);
        Assert.Equal("b", index[1]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void IndexerAndGetVector_ShouldRejectAnIdNotHandedOut(int id)
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(1);
        index.Add(new float[] { 1 }, 10);
        index.Add(new float[] { 2 }, 20);

        Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => index[id]).ParamName);
        Assert.Equal("id", Assert.Throws<ArgumentOutOfRangeException>(() => index.GetVector(id).ToArray()).ParamName);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Add_ShouldRejectAVectorOfTheWrongLength(int length)
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(3);
        var ex = Assert.Throws<ArgumentException>(() => index.Add(new float[length], 0));
        Assert.Equal("vector", ex.ParamName);
        Assert.Equal(0, index.Count);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(1.01e15f)]
    [InlineData(-1.01e15f)]
    public void Add_ShouldRejectANonFiniteOrOversizedComponent(float bad)
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(3);
        var ex = Assert.Throws<ArgumentException>(() => index.Add(new float[] { 0, bad, 0 }, 0));
        Assert.Equal("vector", ex.ParamName);
        Assert.Equal(0, index.Count);
    }

    [Fact]
    public void Add_ShouldAcceptComponentsAtTheMagnitudeLimit()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        index.Add(new[] { 1e15f, -1e15f }, 0);
        index.Add(new[] { -1e15f, 1e15f }, 1);

        var matches = index.Search(new[] { 1e15f, -1e15f }, 2);

        Assert.Equal(new[] { 0, 1 }, matches.Select(m => m.Id));
        Assert.True(float.IsFinite(matches[1].Distance));
    }

    // ---- Search ---------------------------------------------------------------------------------------

    [Fact]
    public void Search_OnAnEmptyIndex_ShouldFindNothing()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        var destination = new HnswMatch<int>[3];

        Assert.Equal(0, index.Search(new float[] { 1, 2 }, destination));
        Assert.Empty(index.Search(new float[] { 1, 2 }, 3));
    }

    [Fact]
    public void Search_WithAnEmptyDestinationOrZeroCount_ShouldFindNothing()
    {
        var index = HnswTestData.Build<SquaredEuclideanDistance>(HnswTestData.Uniform(10, 2, seed: 1));

        Assert.Equal(0, index.Search(new float[] { 0, 0 }, Span<HnswMatch<int>>.Empty));
        Assert.Empty(index.Search(new float[] { 0, 0 }, 0));
    }

    [Fact]
    public void Search_ShouldRejectANegativeCount()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        Assert.Equal("count", Assert.Throws<ArgumentOutOfRangeException>(() => index.Search(new float[2], -1)).ParamName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Search_ShouldRejectAQueryOfTheWrongLength(int length)
    {
        var index = HnswTestData.Build<SquaredEuclideanDistance>(HnswTestData.Uniform(5, 2, seed: 1));

        Assert.Equal("query", Assert.Throws<ArgumentException>(() => index.Search(new float[length], 1)).ParamName);
        Assert.Equal("query", Assert.Throws<ArgumentException>(
            () => index.Search(new float[length], new HnswMatch<int>[1])).ParamName);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(2e15f)]
    public void Search_ShouldRejectANonFiniteOrOversizedQuery(float bad)
    {
        var index = HnswTestData.Build<SquaredEuclideanDistance>(HnswTestData.Uniform(5, 2, seed: 1));

        Assert.Equal("query", Assert.Throws<ArgumentException>(() => index.Search(new[] { bad, 0f }, 1)).ParamName);
    }

    [Fact]
    public void Search_ShouldValidateTheQuery_EvenWhenNothingCouldBeFound()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);

        Assert.Throws<ArgumentException>(() => index.Search(new float[3], Span<HnswMatch<int>>.Empty));
        Assert.Throws<ArgumentException>(() => index.Search(new[] { float.NaN, 0f }, 0));
    }

    [Fact]
    public void Search_ShouldReturnTheExactNeighbours_OnASmallLine()
    {
        var index = new HnswIndex<string, SquaredEuclideanDistance>(1);
        foreach (int x in new[] { 10, 0, 7, 3, 5 })
            index.Add(new float[] { x }, "x" + x);

        var matches = index.Search(new float[] { 4.4f }, 3);

        Assert.Equal(new[] { "x5", "x3", "x7" }, matches.Select(m => m.Value));
        Assert.Equal(new[] { 4, 3, 2 }, matches.Select(m => m.Id));
        Assert.Equal(0.6f * 0.6f, matches[0].Distance, 4);
        Assert.Equal(1.4f * 1.4f, matches[1].Distance, 4);
        Assert.Equal(2.6f * 2.6f, matches[2].Distance, 4);
    }

    [Fact]
    public void Search_ForMoreThanCount_ShouldReturnEveryVectorInOrder()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(1);
        for (int i = 0; i < 6; i++)
            index.Add(new float[] { i * 10 }, i);

        var matches = index.Search(new float[] { 22 }, 50);
        var span = new HnswMatch<int>[9];
        int written = index.Search(new float[] { 22 }, span);

        Assert.Equal(new[] { 2, 3, 1, 4, 0, 5 }, matches.Select(m => m.Value));
        Assert.Equal(6, written);
        Assert.Equal(matches.Select(m => m.Id), span.Take(6).Select(m => m.Id));
        Assert.Equal(default, span[6]);
    }

    [Fact]
    public void Search_ShouldWidenItselfToTheNumberOfNeighboursAskedFor()
    {
        // EfSearch = 1 would keep a single candidate; asking for 30 must still return the 30 nearest.
        var vectors = HnswTestData.Uniform(300, 4, seed: 11);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors);
        index.EfSearch = 1;
        var query = HnswTestData.Uniform(1, 4, seed: 12)[0];

        var matches = index.Search(query, 30);

        Assert.Equal(30, matches.Length);
        Assert.Equal(30, HnswTestData.Hits(HnswTestData.ExactDistances<SquaredEuclideanDistance>(vectors, query, 30), matches));
    }

    [Fact]
    public void Search_ShouldReturnMatchesNearestFirst_WithTheirStoredDistanceAndValue()
    {
        var vectors = HnswTestData.Uniform(400, 6, seed: 21);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors);

        foreach (var query in HnswTestData.Uniform(20, 6, seed: 22))
        {
            var matches = index.Search(query, 15);
            Assert.Equal(15, matches.Length);
            Assert.Equal(15, matches.Select(m => m.Id).Distinct().Count());
            for (int i = 0; i < matches.Length; i++)
            {
                Assert.Equal(matches[i].Id, matches[i].Value);
                Assert.Equal(default(SquaredEuclideanDistance).Compute(query, vectors[matches[i].Id]), matches[i].Distance);
                if (i > 0)
                    Assert.True(matches[i - 1].Distance <= matches[i].Distance);
            }
        }
    }

    [Fact]
    public void Search_WithAWidthCoveringTheIndex_ShouldBeExact()
    {
        var vectors = HnswTestData.Uniform(250, 8, seed: 5);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 4, efConstruction: 32);
        index.EfSearch = vectors.Length;

        foreach (var query in HnswTestData.Uniform(25, 8, seed: 6))
        {
            var matches = index.Search(query, 10);
            Assert.Equal(HnswTestData.ExactIds<SquaredEuclideanDistance>(vectors, query, 10), matches.Select(m => m.Id));
        }
    }

    [Fact]
    public void Search_ForAStoredVector_ShouldFindItAtDistanceZero()
    {
        var vectors = HnswTestData.Clustered(1000, 8, clusters: 10, seed: 8);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors);

        for (int i = 0; i < vectors.Length; i += 37)
        {
            var nearest = index.Search(vectors[i], 1)[0];
            Assert.Equal(i, nearest.Id);
            Assert.Equal(0f, nearest.Distance);
        }
    }

    [Fact]
    public void Search_ShouldCopeWithManyIdenticalVectors()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2, m: 4);
        for (int i = 0; i < 100; i++)
            index.Add(new float[] { 1, 1 }, i);
        index.Add(new float[] { 5, 5 }, 100);

        var matches = index.Search(new float[] { 1, 1 }, 5);
        var far = index.Search(new float[] { 6, 6 }, 1);

        Assert.Equal(5, matches.Length);
        Assert.All(matches, m => Assert.Equal(0f, m.Distance));
        Assert.Equal(100, far[0].Value);
    }

    [Fact]
    public void Search_ShouldWorkWithEveryShippedMetric()
    {
        var vectors = HnswTestData.Uniform(300, 12, seed: 31);
        var normalised = vectors.Select(Normalise).ToArray();
        var queries = HnswTestData.Uniform(10, 12, seed: 32);

        AssertNearExact<SquaredEuclideanDistance>(vectors, queries);
        AssertNearExact<CosineDistance>(vectors, queries);
        AssertNearExact<DotProductDistance>(normalised, queries.Select(Normalise).ToArray());

        static void AssertNearExact<TDistance>(float[][] vectors, float[][] queries)
            where TDistance : struct, IVectorDistance
        {
            var index = HnswTestData.Build<TDistance>(vectors);
            index.EfSearch = vectors.Length;
            foreach (var query in queries)
            {
                var matches = index.Search(query, 5);
                Assert.Equal(5, HnswTestData.Hits(HnswTestData.ExactDistances<TDistance>(vectors, query, 5), matches));
            }
        }

        static float[] Normalise(float[] v)
        {
            float norm = MathF.Sqrt(v.Sum(x => x * x));
            return v.Select(x => x / norm).ToArray();
        }
    }

    // ---- determinism ----------------------------------------------------------------------------------

    [Fact]
    public void Build_ShouldBeDeterministic_ForTheSameSeedAndOrder()
    {
        var vectors = HnswTestData.Clustered(600, 8, clusters: 6, seed: 41);
        var a = HnswTestData.Build<SquaredEuclideanDistance>(vectors, seed: 99);
        var b = HnswTestData.Build<SquaredEuclideanDistance>(vectors, seed: 99);
        a.EfSearch = b.EfSearch = 8;

        foreach (var query in HnswTestData.Uniform(50, 8, seed: 42))
            Assert.Equal(a.Search(query, 10).Select(m => m.Id), b.Search(query, 10).Select(m => m.Id));
    }

    // ---- Clear ----------------------------------------------------------------------------------------

    [Fact]
    public void Clear_ShouldEmptyTheIndex_AndRestartIdsAtZero()
    {
        var index = new HnswIndex<string, SquaredEuclideanDistance>(2);
        index.Add(new float[] { 1, 1 }, "a");
        index.Add(new float[] { 2, 2 }, "b");

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.Empty(index.Search(new float[] { 1, 1 }, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => index[0]);
        Assert.Equal(0, index.Add(new float[] { 3, 3 }, "c"));
        Assert.Equal("c", Assert.Single(index.Search(new float[] { 1, 1 }, 5)).Value);
    }

    [Fact]
    public void Clear_ThenRebuild_ShouldReproduceTheSameGraph()
    {
        var vectors = HnswTestData.Clustered(800, 8, clusters: 8, seed: 51);
        var queries = HnswTestData.Uniform(40, 8, seed: 52);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 4);
        index.EfSearch = 4;
        var before = queries.Select(q => index.Search(q, 5).Select(m => m.Id).ToArray()).ToArray();

        index.Clear();
        for (int i = 0; i < vectors.Length; i++)
            index.Add(vectors[i], i);
        var after = queries.Select(q => index.Search(q, 5).Select(m => m.Id).ToArray()).ToArray();

        Assert.Equal(before, after);
    }

    [Fact]
    public void Clear_OnAnEmptyIndex_ShouldDoNothing()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        index.Clear();
        Assert.Equal(0, index.Count);
        Assert.Equal(0, index.Add(new float[] { 1, 2 }, 5));
    }

    // ---- paths that need scale ------------------------------------------------------------------------

    [Fact]
    public void ManyLayers_WithASmallM_ShouldStillAnswerAccurately()
    {
        // The minimum M puts half the nodes on layer 1 and gives the graph ~10 layers at this size, exercising
        // the greedy descent, the full-row re-selection and the spanning tree's descent on every layer.
        var vectors = HnswTestData.Uniform(1500, 3, seed: 61);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 2, efConstruction: 20);
        index.EfSearch = 64;

        int hits = 0;
        var queries = HnswTestData.Uniform(100, 3, seed: 62);
        foreach (var query in queries)
            hits += HnswTestData.Hits(HnswTestData.ExactDistances<SquaredEuclideanDistance>(vectors, query, 5), index.Search(query, 5));

        Assert.True(hits >= 0.9 * queries.Length * 5, $"recall {hits / (queries.Length * 5.0)}");
    }

    [Theory]
    [InlineData(2, 40)]
    [InlineData(4, 200)]
    [InlineData(16, 120)]
    public void EveryVector_ShouldStayReachable_WhenAFullRowHasNoTargetWithAnotherWayIn(int m, int dimension)
    {
        // An origin and then distinct one-hot vectors: each one-hot vector is nearer the origin than any other,
        // so it links only to the origin, and the origin's row fills with targets whose only way in is that row.
        // When the row overflows, no kept target has another inbound link to spare — the dropped one must still
        // stay reachable, so a search as wide as the index must find every vector.
        var index = new HnswIndex<int, SquaredEuclideanDistance>(dimension, 0, m);
        index.Add(new float[dimension], -1);
        for (int i = 0; i < dimension; i++)
        {
            var oneHot = new float[dimension];
            oneHot[i] = 1;
            index.Add(oneHot, i);
        }

        index.EfSearch = index.Count;
        for (int i = 0; i < dimension; i++)
        {
            var oneHot = new float[dimension];
            oneHot[i] = 1;
            var nearest = index.Search(oneHot, 1)[0];
            Assert.Equal(i, nearest.Value);
            Assert.Equal(0f, nearest.Distance);
        }

        Assert.Equal(index.Count, index.Search(new float[dimension], index.Count).Length);
    }

    [Fact]
    public void EveryVector_ShouldStayReachable_WhenTheSearchFindsOnlyFullParents()
    {
        // Every one-hot vector's nearest node is the origin, which fills with M children at once, and a search
        // of width M finds little else, so many inserts find no node with room for a child. The tree then hangs
        // the new node from the one added just before it — constant work, rather than a walk down a full
        // subtree that would make the build quadratic — and every vector must still be reachable.
        const int Count = 1200;
        var index = new HnswIndex<int, SquaredEuclideanDistance>(Count, 0, m: 2, efConstruction: 1);
        index.Add(new float[Count], -1);
        for (int i = 0; i < Count; i++)
        {
            var oneHot = new float[Count];
            oneHot[i] = 1;
            index.Add(oneHot, i);
        }

        index.EfSearch = index.Count;
        Assert.Equal(index.Count, index.Search(new float[Count], index.Count).Length);
        for (int i = 0; i < Count; i += 97)
        {
            var oneHot = new float[Count];
            oneHot[i] = 1;
            Assert.Equal(i, index.Search(oneHot, 1)[0].Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    public void Add_ShouldDrawEachTopLayerFromTheSeededGenerator(int m)
    {
        // Replays the documented draw. An add that did not move the generator on would give every node the same top
        // layer, which leaves the answers right and only makes a search slower.
        const ulong Seed = 5;
        var index = HnswTestData.Build<SquaredEuclideanDistance>(
            HnswTestData.Uniform(300, 3, seed: 1), m: m, efConstruction: 8, seed: Seed);
        FieldInfo field = index.GetType().GetField("_upper", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var upper = (int[]?[])field.GetValue(index)!;

        var generator = new SplitMix64(Seed);
        for (int id = 0; id < index.Count; id++)
        {
            // An upper row holds its length and up to M links.
            int layers = (upper[id]?.Length ?? 0) / (m + 1);
            Assert.Equal((int)(-Math.Log(1.0 - generator.NextDouble()) * (1.0 / Math.Log(m))), layers);
        }
    }

    [Fact]
    public void Add_ShouldFillRows_WhenTheConstructionWidthIsNoWiderThanM()
    {
        // Re-selecting a full base row ranks 2M + 1 candidates, more than a search this narrow ever returned.
        float[][] vectors = HnswTestData.Uniform(300, 8, seed: 1);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 64, efConstruction: 64);

        index.EfSearch = index.Count;
        Assert.Equal(7, index.Search(vectors[7], 1)[0].Id);
    }

    [Fact]
    public void VisitStamp_ShouldSurviveWrappingAround()
    {
        // The visited marks are 16-bit stamps; 70,000 searches wrap them, after which stale marks must not be
        // mistaken for fresh ones (which would make a search skip nodes it never saw).
        // The loop runs at the narrowest width to stay cheap; the final search is exhaustive.
        var vectors = HnswTestData.Uniform(40, 2, seed: 71);
        var index = HnswTestData.Build<SquaredEuclideanDistance>(vectors, m: 4);
        var query = new float[] { 0.1f, -0.2f };
        int[] expected = HnswTestData.ExactIds<SquaredEuclideanDistance>(vectors, query, 10);
        var destination = new HnswMatch<int>[10];

        index.EfSearch = 1;
        var one = new HnswMatch<int>[1];
        for (int i = 0; i < 70_000; i++)
            index.Search(query, one);
        index.EfSearch = vectors.Length;
        index.Search(query, destination);

        Assert.Equal(expected, destination.Select(m => m.Id));
    }
}
