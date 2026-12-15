using System.Reflection;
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
    public void TryAddEdge_ShouldSwapTheTwoSearchSets_AndLeaveTheVerticesBetweenThemInPlace()
    {
        // Positions 0..5 hold vertices 0..5. Adding 5 -> 0 finds the forward set {0, 1} (through 0 -> 1) at
        // positions {0, 1} and the backward set {4, 5} (through 4 -> 5) at positions {4, 5}. The backward set must
        // take the pool's lowest positions and the forward set the rest, while 2 and 3, which neither search
        // reaches, keep theirs.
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
        // An edge between the two ends of a 100-wide window. The forward set is {0} and the backward set
        // {99, 98}, three vertices in all, so the reordering sorts them instead of walking 100 positions.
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
        // Adding 3 -> 1 searches the window of positions 1..3. The forward search from 1 must skip 1 -> 4, which
        // leaves the window, and the backward search from 3 must skip 0 -> 3, whose source sits before it.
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

    // Each insertion that contradicts the order, whether it reorders or is rejected, takes two visit stamps from
    // a ushort counter, one per search, so the 32,768th such insertion on a graph is the first that would wrap
    // it. The tests below reach it by flipping one edge back and forth: 1 -> 0, removed, then 0 -> 1, removed,
    // and so on. Every flip contradicts the order the previous one left, so every flip reorders, and none
    // touches a vertex other than 0 and 1.
    private const int FlipsBeforeTheWrap = 32_766;

    private static void FlipZeroAndOne(IncrementalTopologicalOrder graph, int flips)
    {
        for (int i = 0; i < flips; i++)
        {
            int a = i % 2;
            Assert.True(graph.TryAddEdge(1 - a, a));
            Assert.True(graph.PositionOf(1 - a) < graph.PositionOf(a), $"Flip {i}: {1 - a} -> {a} points backwards.");
            Assert.True(graph.RemoveEdge(1 - a, a));
        }
    }

    [Fact]
    public void TryAddEdge_ShouldStayCorrect_AfterTheVisitStampWraps()
    {
        // 70,000 flips wrap the counter twice. A wrap that is not caught hands the forward search 65,535 and the
        // backward search 0, the mark of a vertex no search has visited, while the window walk looks for
        // 65,536, which no mark can equal. The wrapping flip's reordering then loses the backward set, and the
        // check after every flip sees that flip's edge point backwards.
        var graph = new IncrementalTopologicalOrder(3);
        FlipZeroAndOne(graph, 70_000);

        graph.AddEdge(0, 1);
        graph.AddEdge(1, 2);
        Assert.False(graph.TryAddEdge(2, 0));
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldRejectACycleThroughAVertexStampedBeforeTheWrap()
    {
        // The first reordering insertion, 4 -> 3, stamps 3 with the counter's first forward stamp, and nothing
        // stamps 3 again. 32,766 flips later, 5 -> 4 is the insertion that wraps the counter and reuses that
        // stamp, and its forward search must pass through 3 to find the cycle 4 -> 3 -> 5 -> 4. Unless the wrap
        // clears every stale mark, 3 looks already visited and the cycle is accepted.
        var graph = new IncrementalTopologicalOrder(6);
        graph.AddEdge(4, 3);
        FlipZeroAndOne(graph, FlipsBeforeTheWrap);
        graph.AddEdge(3, 5); // agrees with the order, so it takes no stamp

        Assert.False(graph.TryAddEdge(5, 4));

        Assert.Equal(2, graph.EdgeCount);
        Assert.False(graph.ContainsEdge(5, 4));
        AssertValidOrder(graph);
    }

    [Fact]
    public void TryAddEdge_ShouldReorderCorrectly_WhenTheWrappingInsertionMeetsStaleAndUnvisitedVertices()
    {
        // As above, 4 -> 3 leaves stale marks on 3 and 4. Then 7 -> 2 wraps the counter: its forward search
        // from 2 must pass through 3, stamped long ago, to reach 5, and its backward search from 7 must collect
        // 6, which no search has ever stamped. A stale mark read as a fresh one hides 3 and 5 from the forward
        // set, or puts 3 and 4 into the window walk's lists, and 6 is lost if the backward stamp is zero.
        var graph = new IncrementalTopologicalOrder(8);
        graph.AddEdge(4, 3);
        FlipZeroAndOne(graph, FlipsBeforeTheWrap);
        graph.AddEdge(2, 3); // these three agree with the order, so they take no stamps
        graph.AddEdge(3, 5);
        graph.AddEdge(6, 7);

        Assert.True(graph.TryAddEdge(7, 2));

        Assert.Equal(5, graph.EdgeCount);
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

    [Fact]
    public void EdgeCount_ShouldKeepCounting_PastIntMaxValue()
    {
        // A complete DAG on 65,537 vertices holds 2,147,516,416 edges with no adjacency list longer than 65,536,
        // so the count outgrows an int while every list is far from its limit. Building one takes about 17 GB,
        // so start the counter at int.MaxValue instead and take it past the limit on both insertion paths.
        var graph = new IncrementalTopologicalOrder(3);
        typeof(IncrementalTopologicalOrder)
            .GetField("_edgeCount", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(graph, (long)int.MaxValue);

        graph.AddEdge(0, 1);                                  // agrees with the order
        Assert.Equal(int.MaxValue + 1L, graph.EdgeCount);
        graph.AddEdge(2, 0);                                  // reorders
        Assert.Equal(int.MaxValue + 2L, graph.EdgeCount);
        Assert.True(graph.RemoveEdge(0, 1));
        Assert.Equal(int.MaxValue + 1L, graph.EdgeCount);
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
