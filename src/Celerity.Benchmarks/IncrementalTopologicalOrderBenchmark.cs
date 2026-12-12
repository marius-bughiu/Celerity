using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// IncrementalTopologicalOrder vs the hand-roll it replaces. There is no BCL counterpart of any kind, so the
// baseline is what a caller writes to keep a growing graph acyclic: a List<int>[] adjacency, a depth-first
// search from each new edge's target looking for its source before the edge goes in, and one Kahn pass at the
// end to produce the order. The arms are named List_* so the dashboard classifies them as the reference series.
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
// Both streams are ItemCount * 4 edges whose non-rejected edges join random vertex pairs oriented by a hidden
// random ranking, so the vertex ids say nothing about the order. They differ in how the rest are made, and that
// difference decides the result, because the hand-roll's cost is the size of what a new edge's target reaches:
//
// AddEdges is the stream #712's kill criterion specified: exactly 10% of the edges close a cycle, so every
// accepted edge agrees with the ranking. Each cycle-closing edge is drawn by walking 1 to 8 steps along edges
// already in the stream and pointing the last vertex back at the first. A DAG whose edges all agree with one
// ranking is shallow — each step lands higher in the ranking, where vertices have fewer edges left to take —
// so reachable sets stay small and both arms are cheap. Setup asserts both arms accept exactly the other 90%.
//
// AddEdgesReversed reverses 10% of the edges against the ranking instead. A reversed edge is rejected when a
// path already runs the other way, and kept as a back edge when none does (about 3% of the stream here). Those
// back edges let a search climb the ranking and come back down, so reachable sets span most of the graph and
// the hand-roll's check costs O(V) per edge. This was the stream of the prototype that motivated #712.
//
// Sizes are 1,000 and 10,000 vertices rather than the suite's usual 100,000: on AddEdgesReversed the hand-roll
// is O(V) per insertion, so at 100,000 vertices one invocation of it runs for minutes. Every invocation replays
// the same stream; one invocation is tens of thousands of insertions with data-dependent searches, far past
// what a branch predictor holds.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class IncrementalTopologicalOrderBenchmark
{
    private const int AverageOutDegree = 4;
    private const int CycleClosingPercent = 10;
    private const int MaxCyclePathLength = 8;

    private const int ReversedPercent = 10;

    private int[] froms = null!;
    private int[] tos = null!;
    private int[] reversedFroms = null!;
    private int[] reversedTos = null!;
    private int sink;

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
        int cycleClosing = edgeCount * CycleClosingPercent / 100;
        froms = new int[edgeCount];
        tos = new int[edgeCount];

        // Which slots close a cycle: exactly cycleClosing of them, none before the graph has an edge to walk.
        bool[] closesCycle = new bool[edgeCount];
        for (int placed = 0; placed < cycleClosing;)
        {
            int slot = 1 + rand.Next(edgeCount - 1);
            if (!closesCycle[slot])
            {
                closesCycle[slot] = true;
                placed++;
            }
        }

        var successors = new List<int>[ItemCount];
        for (int v = 0; v < ItemCount; v++)
            successors[v] = [];

        for (int i = 0; i < edgeCount; i++)
        {
            if (closesCycle[i])
            {
                // Walk forward from a vertex that has an outgoing edge; the walk's end reaches its start, so an
                // edge from the end back to the start closes a cycle.
                int start;
                do
                    start = froms[rand.Next(i)];
                while (successors[start].Count == 0);

                int end = start;
                int steps = 1 + rand.Next(MaxCyclePathLength);
                for (int step = 0; step < steps && successors[end].Count > 0; step++)
                    end = successors[end][rand.Next(successors[end].Count)];

                froms[i] = end;
                tos[i] = start;
                continue;
            }

            int a = rand.Next(ItemCount);
            int b = rand.Next(ItemCount - 1);
            if (b >= a)
                b++;
            if (a > b)
                (a, b) = (b, a);

            froms[i] = rankToVertex[a];
            tos[i] = rankToVertex[b];
            if (!successors[froms[i]].Contains(tos[i]))
                successors[froms[i]].Add(tos[i]);
        }

        int expected = edgeCount - cycleClosing;
        if (List_AddEdges() != expected || IncrementalTopologicalOrder_AddEdges() != expected)
            throw new InvalidOperationException("The stream's cycle-closing share is not what it was built to be.");

        reversedFroms = new int[edgeCount];
        reversedTos = new int[edgeCount];
        for (int i = 0; i < edgeCount; i++)
        {
            int a = rand.Next(ItemCount);
            int b = rand.Next(ItemCount - 1);
            if (b >= a)
                b++;
            if (a > b)
                (a, b) = (b, a);

            bool reversed = rand.Next(100) < ReversedPercent;
            reversedFroms[i] = rankToVertex[reversed ? b : a];
            reversedTos[i] = rankToVertex[reversed ? a : b];
        }

        if (List_AddEdgesReversed() != IncrementalTopologicalOrder_AddEdgesReversed())
            throw new InvalidOperationException("The two arms disagreed on which reversed edges close a cycle.");
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("AddEdges")]
    public int List_AddEdges() => HandRoll(froms, tos);

    [Benchmark]
    [BenchmarkCategory("AddEdges")]
    public int IncrementalTopologicalOrder_AddEdges() => Incremental(froms, tos);

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("AddEdgesReversed")]
    public int List_AddEdgesReversed() => HandRoll(reversedFroms, reversedTos);

    [Benchmark]
    [BenchmarkCategory("AddEdgesReversed")]
    public int IncrementalTopologicalOrder_AddEdgesReversed() => Incremental(reversedFroms, reversedTos);

    // Both arms of a category run the same stream; each body is far too large to inline, so the one-line arms
    // cost one call per invocation and nothing per edge.
    private int HandRoll(int[] edgeFroms, int[] edgeTos)
    {
        int n = ItemCount;
        var successors = new List<int>[n];
        for (int v = 0; v < n; v++)
            successors[v] = [];

        int[] stamps = new int[n];
        int[] stack = new int[n];
        int stamp = 0;
        int accepted = 0;

        for (int e = 0; e < edgeFroms.Length; e++)
        {
            int from = edgeFroms[e];
            int to = edgeTos[e];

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

        sink = stack[n - 1];
        return accepted;
    }

    private int Incremental(int[] edgeFroms, int[] edgeTos)
    {
        var graph = new IncrementalTopologicalOrder(ItemCount);
        int accepted = 0;
        for (int e = 0; e < edgeFroms.Length; e++)
        {
            if (graph.TryAddEdge(edgeFroms[e], edgeTos[e]))
                accepted++;
        }

        sink = graph.Order[ItemCount - 1];
        return accepted;
    }
}
