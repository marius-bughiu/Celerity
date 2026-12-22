using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Coverage for enumerating a <see cref="HnswIndex{TValue, TDistance}"/>'s values: id order through the struct
/// and interface enumerators, the concurrent-modification guard, and <see cref="IEnumerator.Reset"/>.
/// </summary>
public class HnswIndexEnumerationTests
{
    private static HnswIndex<string, SquaredEuclideanDistance> IndexOf(params string[] values)
    {
        var index = new HnswIndex<string, SquaredEuclideanDistance>(2);
        for (int i = 0; i < values.Length; i++)
            index.Add(new float[] { i, -i }, values[i]);
        return index;
    }

    [Fact]
    public void Enumerator_ShouldYieldTheValuesInIdOrder()
    {
        var index = IndexOf("c", "a", "b");

        var seen = new List<string>();
        foreach (string value in index)
            seen.Add(value);

        Assert.Equal(new[] { "c", "a", "b" }, seen);
        Assert.Equal(new[] { "c", "a", "b" }, index.ToList());
    }

    [Fact]
    public void Enumerator_OnAnEmptyIndex_ShouldYieldNothing()
    {
        var enumerator = new HnswIndex<int, CosineDistance>(3).GetEnumerator();

        Assert.False(enumerator.MoveNext());
        Assert.Equal(0, enumerator.Current);
    }

    [Fact]
    public void Enumerator_ShouldResetCurrentAfterTheEnd()
    {
        var enumerator = IndexOf("a").GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current);
        Assert.False(enumerator.MoveNext());
        Assert.Null(enumerator.Current);
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void NonGenericEnumerator_ShouldYieldBoxedValues()
    {
        IEnumerable enumerable = IndexOf("x", "y");
        var enumerator = enumerable.GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("x", enumerator.Current);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("y", enumerator.Current);
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenTheIndexIsModified()
    {
        var index = IndexOf("a", "b");
        var enumerator = index.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        index.Add(new float[] { 9, 9 }, "z");

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenTheFirstVectorIsAdded()
    {
        HnswIndex<string, SquaredEuclideanDistance> index = IndexOf();
        var enumerator = index.GetEnumerator();

        index.Add([1f, -1f], "a");

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenTheIndexIsCleared()
    {
        var index = IndexOf("a");
        IEnumerator<string> enumerator = ((IEnumerable<string>)index).GetEnumerator();

        index.Clear();

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldSurviveASearch()
    {
        // A search mutates only scratch buffers, so it is not a modification an enumerator should notice.
        var index = IndexOf("a", "b", "c");
        var enumerator = index.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        index.Search(new float[] { 1, -1 }, 2);

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current);
    }

    [Fact]
    public void Reset_ShouldRestartTheEnumeration()
    {
        var enumerator = IndexOf("a", "b").GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.True(enumerator.MoveNext());

        enumerator.Reset();

        Assert.Null(enumerator.Current);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current);
        enumerator.Dispose();
    }

    [Fact]
    public void IReadOnlyList_ShouldExposeCountAndIndexer()
    {
        IReadOnlyList<string> list = IndexOf("p", "q");

        Assert.Equal(2, list.Count);
        Assert.Equal("q", list[1]);
    }
}
