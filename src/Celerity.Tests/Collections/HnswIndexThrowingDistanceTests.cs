using System.Reflection;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// An <see cref="IVectorDistance"/> that throws partway through <see cref="HnswIndex{TValue, TDistance}.Add"/> must
/// leave the index exactly as it was (#732).
///
/// <para>
/// <c>Add</c> used to count the new node before its first distance call, and to rewrite its neighbours' link rows
/// between later ones. A throw therefore left a node that <c>Count</c> and the indexer reported but that was linked
/// to some of its neighbours or to none, so even a search as wide as the index could miss it.
/// </para>
/// </summary>
public class HnswIndexThrowingDistanceTests
{
    private const int Dimension = 3;

    /// <summary>
    /// Attempts each add with the distance armed to throw on its 1st, 2nd, 3rd, … call until one attempt completes.
    /// The model is a twin that only sees the completed adds. After every failure, and after the attempt that
    /// completes, the index must hold the twin's state down to each link. With M = 2 the rows fill within a few
    /// nodes and half the nodes reach an upper layer, so throws land between, during and after re-selections.
    /// </summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 12)]
    [InlineData(4, 40)]
    public void Add_ShouldLeaveTheIndexUnchanged_WhicheverDistanceThrows(int m, int efConstruction)
    {
        float[][] vectors = HnswTestData.Uniform(48, Dimension, seed: 5);
        var index = new HnswIndex<string, ArmableDistance>(Dimension, 0, m, efConstruction);
        var twin = new HnswIndex<string, ArmableDistance>(Dimension, 0, m, efConstruction);
        int failures = 0;
        for (int i = 0; i < vectors.Length; i++)
        {
            string value = $"v{i}";
            int[] unchanged = StateOf(twin);
            int failAt = 1;
            while (!TryAdd(index, vectors[i], value, failAt))
            {
                Assert.True(unchanged.AsSpan().SequenceEqual(StateOf(index)), $"node {i}, distance call {failAt}");
                failAt++;
            }

            failures += failAt - 1;
            Assert.Equal(i, twin.Add(vectors[i], value));
            Assert.True(StateOf(twin).AsSpan().SequenceEqual(StateOf(index)), $"node {i} after {failAt - 1} failed attempts");
        }

        Assert.Equal(twin, index);
        Assert.True(failures > 1000, $"only {failures} failures were injected");
    }

    [Fact]
    public void FullWidthSearch_ShouldStayExact_AfterFailedAdds()
    {
        // Each vector gets one attempt, most of which fail, so the stream mixes kept and rejected vectors.
        float[][] vectors = HnswTestData.Uniform(400, Dimension, seed: 6);
        var random = new Random(7);
        var index = new HnswIndex<int, ArmableDistance>(Dimension, 0, m: 2, efConstruction: 8);
        var kept = new List<float[]>();
        for (int i = 0; i < vectors.Length; i++)
        {
            if (TryAdd(index, vectors[i], i, failAt: random.Next(1, 120)))
                kept.Add(vectors[i]);
        }

        Assert.InRange(kept.Count, 40, vectors.Length - 40);
        Assert.Equal(kept.Count, index.Count);
        index.EfSearch = index.Count;
        foreach (float[] query in HnswTestData.Uniform(20, Dimension, seed: 8))
        {
            int[] expected = Enumerable.Range(0, kept.Count)
                .OrderBy(id => default(SquaredEuclideanDistance).Compute(query, kept[id])).ToArray();
            Assert.Equal(expected, index.Search(query, index.Count).Select(match => match.Id));
        }
    }

    [Fact]
    public void Add_ShouldKeepEnumeratorsValidAndReuseTheId_WhenTheDistanceThrows()
    {
        var index = new HnswIndex<string, ArmableDistance>(2);
        index.Add([0f, 0f], "p0");
        index.Add([1f, 0f], "p1");
        index.Add([0f, 1f], "p2");
        var enumerator = index.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        Assert.False(TryAdd(index, [5f, 5f], "p3", failAt: 1));

        Assert.Equal(3, index.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => index[3]);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("p1", enumerator.Current);

        Assert.Equal(3, index.Add([5f, 5f], "p3"));
        Assert.Equal("p3", index.Search([5f, 5f], 1)[0].Value);
        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Add_ShouldNotRetainTheValue_WhenTheDistanceThrows()
    {
        var index = new HnswIndex<string, ArmableDistance>(2);
        index.Add([0f, 0f], "p0");

        Assert.False(TryAdd(index, [1f, 0f], "p1", failAt: 1));

        Assert.All(Field<string?[]>(index, "_values").Skip(1), Assert.Null);
    }

    [Theory]
    [InlineData("Add")]
    [InlineData("Search")]
    [InlineData("Clear")]
    public void TheDistance_ShouldNotCallBackIntoTheIndex_DuringAnAdd(string member)
    {
        float[][] vectors = HnswTestData.Uniform(40, Dimension, seed: 10);
        HnswIndex<int, ArmableDistance> index = HnswTestData.Build<ArmableDistance>(vectors[..39], m: 2);
        HnswIndex<int, ArmableDistance> twin = HnswTestData.Build<ArmableDistance>(vectors[..39], m: 2);
        Action callBack = member switch
        {
            "Add" => () => index.Add(vectors[0], 99),
            "Search" => () => index.Search(vectors[0], 3),
            _ => index.Clear,
        };

        int refused = 0;
        try
        {
            // The call is refused, and an exception that the metric lets out fails the add like any other.
            ArmableDistance.OnCompute = callBack;
            Assert.Throws<InvalidOperationException>(() => index.Add(vectors[39], 39));
            Assert.Equal(StateOf(twin), StateOf(index));

            // A metric that swallows it does no harm: refused calls change nothing, so the add goes through as usual.
            ArmableDistance.OnCompute = () =>
            {
                Assert.Throws<InvalidOperationException>(callBack);
                refused++;
            };
            Assert.Equal(39, index.Add(vectors[39], 39));
        }
        finally
        {
            ArmableDistance.OnCompute = null;
        }

        twin.Add(vectors[39], 39);
        Assert.Equal(StateOf(twin), StateOf(index));
        Assert.True(refused > 10, $"only {refused} calls were refused");

        // The same call is welcome once the add is over.
        callBack();
    }

    [Fact]
    public void Search_ShouldChangeNothing_WhicheverDistanceThrows()
    {
        float[][] vectors = HnswTestData.Uniform(60, Dimension, seed: 9);
        HnswIndex<int, ArmableDistance> index = HnswTestData.Build<ArmableDistance>(vectors, m: 3);
        float[] query = [0.25f, -0.5f, 0.75f];
        HnswMatch<int>[] expected = index.Search(query, 5);
        int[] state = StateOf(index);

        int failAt = 1;
        var destination = new HnswMatch<int>[5];
        while (!Attempt(() => index.Search(query, destination), failAt))
        {
            Assert.All(destination, match => Assert.Equal(default, match));
            Assert.True(state.AsSpan().SequenceEqual(StateOf(index)), $"distance call {failAt}");
            Assert.Equal(expected, index.Search(query, 5));
            failAt++;
        }

        Assert.Equal(expected, destination);
        Assert.True(failAt > 20, $"only {failAt - 1} failures were injected");
    }

    private static bool TryAdd<TValue>(HnswIndex<TValue, ArmableDistance> index, float[] vector, TValue value, int failAt) =>
        Attempt(() => index.Add(vector, value), failAt);

    // Runs the action with its failAt-th distance call throwing. False if that call was reached.
    private static bool Attempt(Action action, int failAt)
    {
        ArmableDistance.CallsUntilThrow = failAt;
        try
        {
            action();
            return true;
        }
        catch (InjectedException)
        {
            return false;
        }
        finally
        {
            ArmableDistance.CallsUntilThrow = 0;
        }
    }

    // The counters and the graph: per node, its links on every layer in order, its spanning-tree parent and its child
    // count. A search shows a lost link only sometimes, so compare the graph itself. A level generator that moved when
    // it should not have shows in the levels of the nodes added next.
    private static int[] StateOf<TValue>(HnswIndex<TValue, ArmableDistance> index)
    {
        var state = new List<int>
        {
            index.Count, Field<int>(index, "_version"), Field<int>(index, "_entryPoint"), Field<int>(index, "_topLayer"),
        };

        var links0 = Field<int[]>(index, "_links0");
        var upper = Field<int[]?[]>(index, "_upper");
        var parent = Field<int[]>(index, "_parent");
        var childCount = Field<int[]>(index, "_childCount");
        for (int id = 0; id < index.Count; id++)
        {
            state.Add(parent[id]);
            state.Add(childCount[id]);
            AddRow(links0.AsSpan(id * ((2 * index.M) + 1)));
            int[] rows = upper[id] ?? [];
            state.Add(rows.Length);
            for (int start = 0; start < rows.Length; start += index.M + 1)
                AddRow(rows.AsSpan(start));
        }

        return state.ToArray();

        // A row is its link count and then that many ids; what lies past them is stale.
        void AddRow(ReadOnlySpan<int> row) => state.AddRange(row[..(row[0] + 1)]);
    }

    private static T Field<T>(object index, string name)
    {
        FieldInfo? field = index.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return Assert.IsType<T>(field.GetValue(index), exactMatch: false);
    }

    private sealed class InjectedException : Exception;

    // The squared Euclidean distance, throwing once armed. The index calls the metric through default(TDistance), so
    // the countdown cannot live in the struct; [ThreadStatic] keeps it private to the running test.
    private readonly struct ArmableDistance : IVectorDistance
    {
        /// <summary>The number of calls until one throws: 1 fails the next. 0 never throws.</summary>
        [ThreadStatic]
        public static int CallsUntilThrow;

        /// <summary>Runs before every distance, when set, but not for the distances it causes itself.</summary>
        [ThreadStatic]
        public static Action? OnCompute;

        public float Compute(ReadOnlySpan<float> x, ReadOnlySpan<float> y)
        {
            if (OnCompute is { } callBack)
            {
                OnCompute = null;
                try
                {
                    callBack();
                }
                finally
                {
                    OnCompute = callBack;
                }
            }

            if (CallsUntilThrow > 0 && --CallsUntilThrow == 0)
                throw new InjectedException();
            return default(SquaredEuclideanDistance).Compute(x, y);
        }
    }
}
