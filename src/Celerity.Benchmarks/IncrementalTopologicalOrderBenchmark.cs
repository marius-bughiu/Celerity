using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// IncrementalTopologicalOrder vs the hand-roll it replaces. There is no BCL counterpart of any kind, so the
// baseline is what a caller writes to keep a growing graph acyclic: a List<int>[] adjacency, a depth-first
// search from each new edge's target looking for its source before the edge goes in, and one Kahn pass at the
// end to produce the order. The arm is named List_* so the dashboard classifies it as the reference series.
//
// The hand-roll is written tightly rather than idiomatically, so the ratio is the algorithm and not the
// bookkeeping: an int[] stack instead of a Stack<int>, an int stamp per vertex instead of a cleared bool[] or a
// HashSet<int>, and a flat int[] queue for Kahn. It deduplicates edges as the type does, with List.Contains on
// the source's list. Its one structural handicap is the one the type exists to remove: the search from the
// target explores everything that target reaches, even when the edge is fine. The type searches only the
// vertices whose positions lie between the two endpoints, and an edge that already agrees with its order
// searches nothing. Both arms produce a complete order, so the comparison includes the Kahn pass the type never
// needs.
//
// The stream is ItemCount * 4 edges between random vertex pairs, oriented by a hidden random ranking (so the
// graph is acyclic and the vertex ids say nothing about the order), with 10% of them reversed against that
// ranking. A reversed edge closes a cycle whenever a path already runs the other way, which is most of the
// time once the graph has filled in, so both arms reject a share of the stream. The ratio grows with density
// (the hand-roll's reachable sets grow faster than the type's windows) and shrinks toward parity on very
// sparse graphs: a scratch probe measured about 1.4x at an average out-degree of 2 and about 8x at 8, against
// the 3.3-3.7x this class measured at out-degree 4 on an Apple M4.
//
// Sizes are 1,000 and 10,000 vertices rather than the suite's usual 100,000: the hand-roll is O(V) per
// insertion on this shape, so at 100,000 vertices one invocation of it runs for minutes. Every invocation
// replays the same stream, which cannot teach the branch predictor anything: one invocation is millions of
// data-dependent visits, far past what a predictor holds.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class IncrementalTopologicalOrderBenchmark
{
    private const int AverageOutDegree = 4;
    private const int ReversedPercent = 10;

    private int[] froms = null!;
    private int[] tos = null!;

    [Params(1000, 10_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);
        int[] rankToVertex = new int[ItemCount];
        for (int i = 0; i < ItemCount; i++)
            rankToVertex[i] = i;
        rand.Shuffle(rankToVertex);

        int edgeCount = ItemCount * AverageOutDegree;
        froms = new int[edgeCount];
        tos = new int[edgeCount];
        for (int i = 0; i < edgeCount; i++)
        {
            int a = rand.Next(ItemCount);
            int b = rand.Next(ItemCount - 1);
            if (b >= a)
                b++;
            if (a > b)
                (a, b) = (b, a);

            bool reversed = rand.Next(100) < ReversedPercent;
            froms[i] = rankToVertex[reversed ? b : a];
            tos[i] = rankToVertex[reversed ? a : b];
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("AddEdges")]
    public int List_AddEdges()
    {
        int n = ItemCount;
        var successors = new List<int>[n];
        for (int v = 0; v < n; v++)
            successors[v] = [];

        int[] stamps = new int[n];
        int[] stack = new int[n];
        int stamp = 0;
        int accepted = 0;

        for (int e = 0; e < froms.Length; e++)
        {
            int from = froms[e];
            int to = tos[e];

            // Does `to` already reach `from`? Then the edge would close a cycle.
            stamp++;
            bool cycle = false;
            int top = 0;
            stack[top++] = to;
            stamps[to] = stamp;
            while (top > 0 && !cycle)
            {
                List<int> targets = successors[stack[--top]];
                for (int i = 0; i < targets.Count; i++)
                {
                    int target = targets[i];
                    if (target == from)
                    {
                        cycle = true;
                        break;
                    }

                    if (stamps[target] != stamp)
                    {
                        stamps[target] = stamp;
                        stack[top++] = target;
                    }
                }
            }

            if (cycle)
                continue;

            if (!successors[from].Contains(to))
                successors[from].Add(to);
            accepted++;
        }

        // Kahn's algorithm, once, for the order the type keeps current throughout.
        int[] indegree = new int[n];
        for (int v = 0; v < n; v++)
        {
            List<int> targets = successors[v];
            for (int i = 0; i < targets.Count; i++)
                indegree[targets[i]]++;
        }

        int head = 0;
        int tail = 0;
        for (int v = 0; v < n; v++)
        {
            if (indegree[v] == 0)
                stack[tail++] = v;
        }

        while (head < tail)
        {
            List<int> targets = successors[stack[head++]];
            for (int i = 0; i < targets.Count; i++)
            {
                if (--indegree[targets[i]] == 0)
                    stack[tail++] = targets[i];
            }
        }

        return accepted + stack[n - 1];
    }

    [Benchmark]
    [BenchmarkCategory("AddEdges")]
    public int IncrementalTopologicalOrder_AddEdges()
    {
        var graph = new IncrementalTopologicalOrder(ItemCount);
        int accepted = 0;
        for (int e = 0; e < froms.Length; e++)
        {
            if (graph.TryAddEdge(froms[e], tos[e]))
                accepted++;
        }

        return accepted + graph.Order[ItemCount - 1];
    }
}
