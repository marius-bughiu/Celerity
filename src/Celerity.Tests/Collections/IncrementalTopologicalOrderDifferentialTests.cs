using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Randomized reconciliation of <see cref="IncrementalTopologicalOrder"/> against the hand-roll it replaces: an
/// edge set plus a depth-first reachability search before every insertion, which decides from scratch whether
/// an edge would close a cycle.
///
/// <para>
/// Two things are on trial, and a fixture is poorly placed to catch either. The first is the cycle decision:
/// the type searches only the window of positions between an edge's endpoints, so a window bound off by one
/// accepts an edge that closes a cycle — and only on graphs where the path back runs through the window's edge.
/// The second is the reordering: a position pool merged in the wrong order leaves an edge pointing backwards,
/// which nothing reports until a later insertion trusts the broken order. So after every operation the whole
/// state is checked: the order is a permutation, <see cref="IncrementalTopologicalOrder.PositionOf"/> inverts
/// it, every edge points forward in it, and both adjacency directions match the oracle's edge set. At the end
/// of each stream <see cref="IncrementalTopologicalOrder.ContainsEdge"/> is reconciled over every ordered pair
/// of vertices, absent edges included.
/// </para>
///
/// <para>
/// Three layers, narrowest first. The CsCheck property generates operation streams from its own axes — vertex
/// count, operation count and the share of removals and vertex additions — so a disagreement shrinks with the
/// seed printed. The seeded theory drives larger graphs at fixed shapes. The exhaustive sweep inserts
/// <i>every</i> ordered sequence of distinct non-loop edges on three vertices (1,957 of them), the only layer
/// that proves no small case was merely missed by sampling.
/// </para>
/// </summary>
public class IncrementalTopologicalOrderDifferentialTests
{
    private static readonly Gen<(int VertexCount, int OperationCount, int RemovePercent, int AddVertexPercent, uint Seed)> GenStreams =
        Gen.Select(Gen.Int[1, 30], Gen.Int[0, 200], Gen.Int[0, 40], Gen.Int[0, 10], Gen.UInt);

    [Fact]
    public void EveryOperation_ShouldMatchADepthFirstOracle_UnderGeneratedStreams()
    {
        GenStreams.Sample(spec =>
            RunStream(spec.VertexCount, spec.OperationCount, spec.RemovePercent, spec.AddVertexPercent, spec.Seed),
            iter: 400);
    }

    [Theory]
    [InlineData(100, 1_000, 0, 0, 1u)]
    [InlineData(200, 3_000, 10, 1, 2u)]
    [InlineData(50, 2_000, 30, 0, 3u)]
    [InlineData(2, 500, 20, 5, 4u)]
    public void EveryOperation_ShouldMatchADepthFirstOracle_OnLargerSeededStreams(
        int vertexCount, int operationCount, int removePercent, int addVertexPercent, uint seed)
    {
        RunStream(vertexCount, operationCount, removePercent, addVertexPercent, seed);
    }

    [Fact]
    public void EveryInsertion_ShouldMatchADepthFirstOracle_AcrossEveryEdgeSequenceOnThreeVertices()
    {
        (int From, int To)[] candidates = [(0, 1), (0, 2), (1, 0), (1, 2), (2, 0), (2, 1)];
        int sequences = 0;
        var prefix = new List<(int, int)>();

        void Extend(int used)
        {
            sequences++;
            var graph = new IncrementalTopologicalOrder(3);
            var oracle = new Oracle(3);
            foreach ((int from, int to) in prefix)
            {
                Assert.Equal(oracle.TryAddEdge(from, to), graph.TryAddEdge(from, to));
                AssertAgrees(graph, oracle);
            }

            AssertEveryLookupAgrees(graph, oracle);

            for (int i = 0; i < candidates.Length; i++)
            {
                if ((used & (1 << i)) != 0)
                    continue;

                prefix.Add(candidates[i]);
                Extend(used | (1 << i));
                prefix.RemoveAt(prefix.Count - 1);
            }
        }

        Extend(0);
        Assert.Equal(1_957, sequences);
    }

    private static void RunStream(int vertexCount, int operationCount, int removePercent, int addVertexPercent, uint seed)
    {
        var random = new Random((int)seed);
        var graph = new IncrementalTopologicalOrder(vertexCount);
        var oracle = new Oracle(vertexCount);

        for (int op = 0; op < operationCount; op++)
        {
            int roll = random.Next(100);
            if (roll < addVertexPercent)
            {
                Assert.Equal(oracle.AddVertex(), graph.AddVertex());
            }
            else if (roll < addVertexPercent + removePercent && oracle.Edges.Count > 0)
            {
                // Mostly present edges, so removal does something; sometimes an absent one.
                (int from, int to) = random.Next(4) == 0
                    ? (random.Next(oracle.VertexCount), random.Next(oracle.VertexCount))
                    : oracle.Edges.ElementAt(random.Next(oracle.Edges.Count));
                Assert.Equal(oracle.RemoveEdge(from, to), graph.RemoveEdge(from, to));
            }
            else
            {
                int from = random.Next(oracle.VertexCount);
                int to = random.Next(oracle.VertexCount);
                Assert.Equal(oracle.TryAddEdge(from, to), graph.TryAddEdge(from, to));
            }

            AssertAgrees(graph, oracle);
        }

        AssertEveryLookupAgrees(graph, oracle);
    }

    // ContainsEdge over every ordered pair, absent edges and self-pairs included. AssertAgrees reconciles the
    // adjacency lists after every operation; this checks the lookup that scans whichever list is shorter.
    private static void AssertEveryLookupAgrees(IncrementalTopologicalOrder graph, Oracle oracle)
    {
        for (int from = 0; from < oracle.VertexCount; from++)
        {
            for (int to = 0; to < oracle.VertexCount; to++)
                Assert.Equal(oracle.Edges.Contains((from, to)), graph.ContainsEdge(from, to));
        }
    }

    private static void AssertAgrees(IncrementalTopologicalOrder graph, Oracle oracle)
    {
        int n = oracle.VertexCount;
        Assert.Equal(n, graph.VertexCount);
        Assert.Equal(oracle.Edges.Count, graph.EdgeCount);

        ReadOnlySpan<int> order = graph.Order;
        Assert.Equal(n, order.Length);
        var seen = new bool[n];
        for (int p = 0; p < n; p++)
        {
            int v = order[p];
            Assert.False(seen[v]);
            seen[v] = true;
            Assert.Equal(p, graph.PositionOf(v));
        }

        var expectedPredecessors = new List<int>[n];
        for (int v = 0; v < n; v++)
            expectedPredecessors[v] = [];
        foreach ((int from, int to) in oracle.Edges)
            expectedPredecessors[to].Add(from);

        for (int v = 0; v < n; v++)
        {
            int[] successors = graph.Successors(v).ToArray();
            int[] predecessors = graph.Predecessors(v).ToArray();
            Assert.Equal(oracle.SuccessorsOf(v).Order(), successors.Order());
            Assert.Equal(expectedPredecessors[v].Order(), predecessors.Order());
            foreach (int target in successors)
                Assert.True(graph.PositionOf(v) < graph.PositionOf(target));
        }
    }

    // The hand-roll: per-vertex successor sets, and a fresh depth-first search from `to` for `from` before each
    // insertion.
    private sealed class Oracle
    {
        private readonly List<HashSet<int>> _successors = [];

        public Oracle(int vertexCount)
        {
            for (int v = 0; v < vertexCount; v++)
                _successors.Add([]);
        }

        public int VertexCount => _successors.Count;

        public HashSet<(int From, int To)> Edges { get; } = [];

        public IEnumerable<int> SuccessorsOf(int vertex) => _successors[vertex];

        public int AddVertex()
        {
            _successors.Add([]);
            return _successors.Count - 1;
        }

        public bool TryAddEdge(int from, int to)
        {
            if (Reaches(to, from))
                return false;

            Edges.Add((from, to));
            _successors[from].Add(to);
            return true;
        }

        public bool RemoveEdge(int from, int to)
        {
            _successors[from].Remove(to);
            return Edges.Remove((from, to));
        }

        private bool Reaches(int start, int goal)
        {
            var visited = new HashSet<int> { start };
            var stack = new Stack<int>([start]);
            while (stack.Count > 0)
            {
                int vertex = stack.Pop();
                if (vertex == goal)
                    return true;

                foreach (int next in _successors[vertex])
                {
                    if (visited.Add(next))
                        stack.Push(next);
                }
            }

            return false;
        }
    }
}
