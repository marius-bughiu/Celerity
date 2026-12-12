using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Behavioural coverage for <see cref="IncrementalTopologicalOrder"/>: construction and validation, the edge
/// surface (add, duplicate, self-loop, cycle rejection, removal), vertex growth, and the reordering cases a
/// random stream reaches only by luck — a backward set and a forward set whose positions interleave, a pool
/// that one set exhausts first, and a visit stamp that wraps.
///
/// <para>
/// The randomized reconciliation against a depth-first hand-roll lives in
/// <see cref="IncrementalTopologicalOrderDifferentialTests"/>.
/// </para>
/// </summary>
public class IncrementalTopologicalOrderTests
{
    private static void AssertValidOrder(IncrementalTopologicalOrder graph)
    {
        ReadOnlySpan<int> order = graph.Order;
        Assert.Equal(graph.VertexCount, order.Length);
        for (int p = 0; p < order.Length; p++)
            Assert.Equal(p, graph.PositionOf(order[p]));

        for (int v = 0; v < graph.VertexCount; v++)
        {
            foreach (int target in graph.Successors(v))
                Assert.True(graph.PositionOf(v) < graph.PositionOf(target), $"{v} -> {target} points backwards.");
        }
    }

    // ---- construction ------------------------------------------------------------------------------

    [Fact]
    public void Constructor_ShouldStartEmpty_WhenGivenNoVertices()
    {
        var graph = new IncrementalTopologicalOrder();

        Assert.Equal(0, graph.VertexCount);
        Assert.Equal(0, graph.EdgeCount);
        Assert.True(graph.Order.IsEmpty);
    }

    [Fact]
    public void Constructor_ShouldStartFromTheIdentityOrder()
    {
        var graph = new IncrementalTopologicalOrder(5);

        Assert.Equal(5, graph.VertexCount);
        Assert.Equal(0, graph.EdgeCount);
        Assert.Equal([0, 1, 2, 3, 4], graph.Order.ToArray());
        for (int v = 0; v < 5; v++)
        {
            Assert.Equal(v, graph.PositionOf(v));
            Assert.True(graph.Successors(v).IsEmpty);
            Assert.True(graph.Predecessors(v).IsEmpty);
        }
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenVertexCountIsNegative()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new IncrementalTopologicalOrder(-1));
        Assert.Equal("vertexCount", ex.ParamName);
    }

    // ---- vertex validation -------------------------------------------------------------------------

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MinValue)]
    public void VertexArguments_ShouldThrowNamingTheParameter_WhenOutOfRange(int bad)
    {
        var graph = new IncrementalTopologicalOrder(3);

        Assert.Equal("vertex", Assert.Throws<ArgumentOutOfRangeException>(() => graph.PositionOf(bad)).ParamName);
        Assert.Equal("vertex", Assert.Throws<ArgumentOutOfRangeException>(() => graph.Successors(bad)).ParamName);
        Assert.Equal("vertex", Assert.Throws<ArgumentOutOfRangeException>(() => graph.Predecessors(bad)).ParamName);
        Assert.Equal("from", Assert.Throws<ArgumentOutOfRangeException>(() => graph.TryAddEdge(bad, 0)).ParamName);
        Assert.Equal("to", Assert.Throws<ArgumentOutOfRangeException>(() => graph.TryAddEdge(0, bad)).ParamName);
        Assert.Equal("from", Assert.Throws<ArgumentOutOfRangeException>(() => graph.AddEdge(bad, 0)).ParamName);
        Assert.Equal("to", Assert.Throws<ArgumentOutOfRangeException>(() => graph.AddEdge(0, bad)).ParamName);
        Assert.Equal("from", Assert.Throws<ArgumentOutOfRangeException>(() => graph.ContainsEdge(bad, 0)).ParamName);
        Assert.Equal("to", Assert.Throws<ArgumentOutOfRangeException>(() => graph.ContainsEdge(0, bad)).ParamName);
        Assert.Equal("from", Assert.Throws<ArgumentOutOfRangeException>(() => graph.RemoveEdge(bad, 0)).ParamName);
        Assert.Equal("to", Assert.Throws<ArgumentOutOfRangeException>(() => graph.RemoveEdge(0, bad)).ParamName);
    }

    // ---- adding edges ------------------------------------------------------------------------------

    [Fact]
    public void TryAddEdge_ShouldKeepTheOrder_WhenTheEdgeAlreadyAgreesWithIt()
    {
        var graph = new IncrementalTopologicalOrder(4);

        Assert.True(graph.TryAddEdge(0, 3));
        Assert.True(graph.TryAddEdge(1, 2));

        Assert.Equal([0, 1, 2, 3], graph.Order.ToArray());
        Assert.Equal(2, graph.EdgeCount);
        Assert.True(graph.ContainsEdge(0, 3));
        Assert.False(graph.ContainsEdge(3, 0));
        Assert.Equal([3], graph.Successors(0).ToArray());
        Assert.Equal([0], graph.Predecessors(3).ToArray());
    }

    [Fact]
    public void TryAddEdge_ShouldMoveTheSourceAheadOfTheTarget_WhenTheOrderDisagrees()
    {
        var graph = new IncrementalTopologicalOrder(4);

        Assert.True(graph.TryAddEdge(2, 0));

        // Only the two endpoints sit in the window, so they swap positions and nothing else moves.
        Assert.Equal([2, 1, 0, 3], graph.Order.ToArray());
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldReturnTrueAndChangeNothing_WhenTheEdgeIsAlreadyPresent()
    {
        var graph = new IncrementalTopologicalOrder(3);
        graph.AddEdge(0, 2);

        Assert.True(graph.TryAddEdge(0, 2));

        Assert.Equal(1, graph.EdgeCount);
        Assert.Equal([2], graph.Successors(0).ToArray());
        Assert.Equal([0], graph.Predecessors(2).ToArray());
    }

    [Fact]
    public void TryAddEdge_ShouldRejectASelfLoop()
    {
        var graph = new IncrementalTopologicalOrder(2);

        Assert.False(graph.TryAddEdge(1, 1));
        Assert.Equal(0, graph.EdgeCount);
        Assert.Throws<InvalidOperationException>(() => graph.AddEdge(1, 1));
    }

    [Fact]
    public void TryAddEdge_ShouldRejectAnEdgeThatClosesACycle_AndLeaveTheGraphUnchanged()
    {
        var graph = new IncrementalTopologicalOrder(4);
        graph.AddEdge(3, 2);
        graph.AddEdge(2, 1);
        graph.AddEdge(1, 0);
        int[] before = graph.Order.ToArray();

        Assert.False(graph.TryAddEdge(0, 3));

        Assert.Equal(3, graph.EdgeCount);
        Assert.False(graph.ContainsEdge(0, 3));
        Assert.Equal(before, graph.Order.ToArray());
        Assert.True(graph.Successors(0).IsEmpty);
        Assert.True(graph.Predecessors(3).IsEmpty);
    }

    [Fact]
    public void AddEdge_ShouldThrowNamingTheEdge_WhenItClosesACycle()
    {
        var graph = new IncrementalTopologicalOrder(2);
        graph.AddEdge(0, 1);

        var ex = Assert.Throws<InvalidOperationException>(() => graph.AddEdge(1, 0));
        Assert.Contains("1 -> 0", ex.Message);
        Assert.Equal(1, graph.EdgeCount);
    }

    [Fact]
    public void TryAddEdge_ShouldInterleaveTheTwoSearchSets_WhenTheirPositionsAlternate()
    {
        // Positions 0..5 hold vertices 0..5. The chains 4 -> 5 -> ... and ... -> 0 -> 1 are already in order;
        // adding 5 -> 0 must place {4, 5} (which reach 5) before {0, 1} (reachable from 0). Vertex 2 and 3 are
        // unrelated and must keep their positions.
        var graph = new IncrementalTopologicalOrder(6);
        graph.AddEdge(0, 1);
        graph.AddEdge(4, 5);

        graph.AddEdge(5, 0);

        Assert.Equal([4, 5, 2, 3, 0, 1], graph.Order.ToArray());
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldReorderCorrectly_WhenThePositionPoolsInterleave()
    {
        // Backward set positions {1, 3} and forward set positions {0, 2}: the merge must alternate sources.
        var graph = new IncrementalTopologicalOrder(4);
        graph.AddEdge(1, 3); // backward chain: 1 -> 3
        graph.AddEdge(0, 2); // forward chain: 0 -> 2

        graph.AddEdge(3, 0);

        Assert.Equal([1, 3, 0, 2], graph.Order.ToArray());
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldReorderCorrectly_WhenTheWindowIsMuchWiderThanTheSets()
    {
        // Two vertices at opposite ends of a 100-wide window: the reordering sorts the two one-vertex sets
        // instead of walking 100 positions to find them.
        var graph = new IncrementalTopologicalOrder(100);
        graph.AddEdge(98, 99);

        graph.AddEdge(99, 0);

        // The pool is the three positions the sets held — {0, 98, 99} — so 98 and 99 take 0 and 98, 0 takes 99,
        // and every vertex in between keeps its place.
        Assert.Equal(0, graph.PositionOf(98));
        Assert.Equal(98, graph.PositionOf(99));
        Assert.Equal(99, graph.PositionOf(0));
        Assert.Equal(50, graph.PositionOf(50));
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldIgnoreVerticesOutsideTheWindow()
    {
        // 0 -> 4 leaves the window (positions 1..3) when adding 3 -> 1, and 0 -> 1's source sits before it.
        var graph = new IncrementalTopologicalOrder(5);
        graph.AddEdge(1, 4);
        graph.AddEdge(0, 3);
        graph.AddEdge(0, 1);

        graph.AddEdge(3, 1);

        AssertValidOrder(graph);
        Assert.Equal(0, graph.PositionOf(0));
        Assert.Equal(4, graph.PositionOf(4));
    }

    [Fact]
    public void TryAddEdge_ShouldVisitASharedDescendantOnce()
    {
        // A diamond: 0 -> 1 -> 3 and 0 -> 2 -> 3. Adding 4 -> 0 pushes the whole diamond behind 4, and the
        // forward search from 0 reaches 3 twice.
        var graph = new IncrementalTopologicalOrder(5);
        graph.AddEdge(0, 1);
        graph.AddEdge(0, 2);
        graph.AddEdge(1, 3);
        graph.AddEdge(2, 3);

        graph.AddEdge(4, 0);

        Assert.Equal(0, graph.PositionOf(4));
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldVisitASharedAncestorOnce()
    {
        // The mirror of the diamond above, on the backward search: 1 -> 2 -> 4 and 1 -> 3 -> 4, then 4 -> 0
        // pulls the whole diamond ahead of 0, and 1 is reached twice by the backward search.
        var graph = new IncrementalTopologicalOrder(5);
        graph.AddEdge(1, 2);
        graph.AddEdge(1, 3);
        graph.AddEdge(2, 4);
        graph.AddEdge(3, 4);

        graph.AddEdge(4, 0);

        Assert.Equal([1, 2, 3, 4, 0], graph.Order.ToArray());
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldGrowTheSearchScratch_WhenAWindowHoldsManyVertices()
    {
        // A star of 99 successors of vertex 0, then an edge into 0 from the last vertex: the forward set and the
        // reordering buffer both pass their initial capacity in one insertion.
        const int Count = 100;
        var graph = new IncrementalTopologicalOrder(Count + 1);
        for (int v = 1; v < Count; v++)
            graph.AddEdge(0, v);

        graph.AddEdge(Count, 0);

        Assert.Equal(0, graph.PositionOf(Count));
        Assert.Equal(1, graph.PositionOf(0));
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldStayCorrect_AfterTheVisitStampWraps()
    {
        // Each reordering insertion takes a fresh stamp; 70,000 of them wrap a ushort, after which the
        // visited array must be cleared or a stale mark would hide a vertex from a later search.
        var graph = new IncrementalTopologicalOrder(3);
        for (int i = 0; i < 70_000; i++)
        {
            int a = i % 2;
            Assert.True(graph.TryAddEdge(1 - a, a));
            Assert.True(graph.RemoveEdge(1 - a, a));
        }

        graph.AddEdge(0, 1);
        graph.AddEdge(1, 2);
        Assert.False(graph.TryAddEdge(2, 0));
        AssertValidOrder(graph);
    }

    // ---- removing edges ----------------------------------------------------------------------------

    [Fact]
    public void RemoveEdge_ShouldRemoveBothDirections_AndKeepTheOrder()
    {
        var graph = new IncrementalTopologicalOrder(4);
        graph.AddEdge(0, 1);
        graph.AddEdge(0, 2);
        graph.AddEdge(0, 3);
        graph.AddEdge(3, 1);
        int[] before = graph.Order.ToArray();

        Assert.True(graph.RemoveEdge(0, 1));

        Assert.Equal(3, graph.EdgeCount);
        Assert.False(graph.ContainsEdge(0, 1));
        Assert.Equal([2, 3], graph.Successors(0).ToArray().Order());
        Assert.Equal([3], graph.Predecessors(1).ToArray());
        Assert.Equal(before, graph.Order.ToArray());
    }

    [Fact]
    public void RemoveEdge_ShouldReturnFalse_WhenTheEdgeIsAbsent()
    {
        var graph = new IncrementalTopologicalOrder(3);
        graph.AddEdge(0, 1);

        Assert.False(graph.RemoveEdge(1, 0));
        Assert.False(graph.RemoveEdge(0, 2));
        Assert.Equal(1, graph.EdgeCount);
    }

    [Fact]
    public void RemoveEdge_ShouldAllowTheReverseEdge_OnceTheCycleIsBroken()
    {
        var graph = new IncrementalTopologicalOrder(3);
        graph.AddEdge(0, 1);
        graph.AddEdge(1, 2);
        Assert.False(graph.TryAddEdge(2, 0));

        graph.RemoveEdge(1, 2);

        Assert.True(graph.TryAddEdge(2, 0));
        AssertValidOrder(graph);
    }

    // ---- ContainsEdge ------------------------------------------------------------------------------

    [Fact]
    public void ContainsEdge_ShouldScanEitherSide()
    {
        // 0 has three successors and 3 one predecessor, so the lookup takes the predecessor side; 4 has one
        // successor and 1 has two predecessors, so the lookup takes the successor side.
        var graph = new IncrementalTopologicalOrder(5);
        graph.AddEdge(0, 1);
        graph.AddEdge(0, 2);
        graph.AddEdge(0, 3);
        graph.AddEdge(4, 1);

        Assert.True(graph.ContainsEdge(0, 3));
        Assert.True(graph.ContainsEdge(4, 1));
        Assert.False(graph.ContainsEdge(4, 3));
        Assert.False(graph.ContainsEdge(2, 1));
    }

    // ---- vertices ----------------------------------------------------------------------------------

    [Fact]
    public void AddVertex_ShouldAppendAtTheEndOfTheOrder_AndGrowPastTheInitialCapacity()
    {
        var graph = new IncrementalTopologicalOrder();
        for (int i = 0; i < 20; i++)
            Assert.Equal(i, graph.AddVertex());

        Assert.Equal(20, graph.VertexCount);
        Assert.Equal(Enumerable.Range(0, 20), graph.Order.ToArray());

        graph.AddEdge(19, 0);
        int added = graph.AddVertex();
        Assert.Equal(20, graph.PositionOf(added));
        Assert.True(graph.Successors(added).IsEmpty);
        Assert.True(graph.Predecessors(added).IsEmpty);
        graph.AddEdge(added, 19);
        AssertValidOrder(graph);
    }

    [Fact]
    public void AddVertex_ShouldExtendAConstructedGraph()
    {
        var graph = new IncrementalTopologicalOrder(3);
        graph.AddEdge(2, 0);

        Assert.Equal(3, graph.AddVertex());
        Assert.Equal(3, graph.PositionOf(3));
        graph.AddEdge(3, 2);
        AssertValidOrder(graph);
    }
}
