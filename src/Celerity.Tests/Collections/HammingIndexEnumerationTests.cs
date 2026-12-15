using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Coverage for enumerating a <see cref="HammingIndex{TValue}"/>'s entries: the struct and interface enumerators,
/// the concurrent-modification guard (and the changes that must not trip it), and <see cref="IEnumerator.Reset"/>.
/// </summary>
public class HammingIndexEnumerationTests
{
    private static HammingIndex<string> IndexOf(params string[] values)
    {
        var index = new HammingIndex<string>(3);
        for (int i = 0; i < values.Length; i++)
            index.Add((ulong)(i + 1) * 0x1111UL, values[i]);
        return index;
    }

    [Fact]
    public void Enumerator_ShouldYieldEveryEntry_InInsertionOrderUntilARemoval()
    {
        var index = IndexOf("c", "a", "b");

        var seen = new List<KeyValuePair<ulong, string>>();
        foreach (var entry in index)
            seen.Add(entry);

        Assert.Equal(new[] { "c", "a", "b" }, seen.Select(e => e.Value));
        Assert.Equal(new[] { 0x1111UL, 0x2222UL, 0x3333UL }, seen.Select(e => e.Key));
        Assert.Equal(3, ((IReadOnlyCollection<KeyValuePair<ulong, string>>)index).Count);
    }

    [Fact]
    public void Enumerator_OnAnEmptyIndex_ShouldYieldNothing()
    {
        var enumerator = new HammingIndex<int>(0).GetEnumerator();

        Assert.False(enumerator.MoveNext());
        Assert.Equal(default, enumerator.Current);
    }

    [Fact]
    public void Enumerator_ShouldResetCurrentAfterTheEnd()
    {
        var enumerator = IndexOf("a").GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current.Value);
        Assert.False(enumerator.MoveNext());
        Assert.Null(enumerator.Current.Value);
        Assert.Equal(0UL, enumerator.Current.Key);
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void NonGenericEnumerator_ShouldYieldBoxedEntries()
    {
        IEnumerable enumerable = IndexOf("x", "y");
        var enumerator = enumerable.GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Equal(new KeyValuePair<ulong, string>(0x1111UL, "x"), enumerator.Current);
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenAnEntryIsAdded()
    {
        var index = IndexOf("a", "b");
        var enumerator = index.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        index.Add(9, "z");

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
        Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenAnEntryIsRemoved()
    {
        var index = IndexOf("a", "b");
        IEnumerator<KeyValuePair<ulong, string>> enumerator = ((IEnumerable<KeyValuePair<ulong, string>>)index).GetEnumerator();

        Assert.True(index.Remove(0x1111UL, "a"));

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldThrow_WhenTheIndexIsCleared()
    {
        var index = IndexOf("a");
        var enumerator = index.GetEnumerator();

        index.Clear();

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void Enumerator_ShouldSurviveQueriesAndAFailedRemove()
    {
        // Neither a query nor a Remove that finds nothing changes the index, so neither invalidates.
        var index = IndexOf("a", "b", "c");
        var enumerator = index.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        index.CountWithin(0x1111UL, 3);
        index.GetWithin(0x2222UL, 2);
        index.TryFindNearest(0x3333UL, out _);
        Assert.False(index.Remove(0x1111UL, "missing"));

        Assert.True(enumerator.MoveNext());
        Assert.Equal("b", enumerator.Current.Value);
    }

    [Fact]
    public void Enumerator_ShouldReflectTheMoveARemovalMakes()
    {
        // Removing the first entry moves the last one into its place.
        var index = IndexOf("a", "b", "c");
        Assert.True(index.Remove(0x1111UL, "a"));

        Assert.Equal(new[] { "c", "b" }, index.Select(e => e.Value));
    }

    [Fact]
    public void Reset_ShouldRestartTheEnumeration()
    {
        var enumerator = IndexOf("a", "b").GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.True(enumerator.MoveNext());

        enumerator.Reset();

        Assert.Null(enumerator.Current.Value);
        Assert.True(enumerator.MoveNext());
        Assert.Equal("a", enumerator.Current.Value);
        enumerator.Dispose();
    }
}
