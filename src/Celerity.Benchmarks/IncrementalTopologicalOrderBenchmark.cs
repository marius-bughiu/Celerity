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
// Both streams are ItemCount * 4 edges. Nine in ten join a random vertex pair oriented by a hidden random
// ranking, so the vertex ids say nothing about the order. The streams differ in the other tenth, and that
// difference decides the result, because the hand-roll's cost is the size of what a new edge's target reaches:
//
// AddEdges is the stream #712's kill criterion specified: exactly 10% of the edges close a cycle, so every
// accepted edge agrees with the ranking. Each cycle-closing edge is drawn by walking 1 to 8 steps along edges
// already in the stream and pointing the last vertex back at the first. A DAG whose edges all agree with one
// ranking is shallow — each step lands higher in the ranking, where vertices have fewer edges left to take —
// so reachable sets stay small: the hand-roll's check visits about 8 vertices per accepted edge at 1,000
// vertices and 10 at 10,000. Setup asserts both arms accept exactly the other 90%.
//
// AddEdgesReversed instead reverses each edge against the ranking with probability 10%. About a fifth of the
// reversed edges already have a path running the other way and are rejected; the rest, about 8% of the
// stream, stay as back edges. Those let a search climb the ranking and come back down, so another 5% of the
// stream, edges that agree with the ranking, close a cycle through a back edge and are rejected too (about 7%
// in all), and what a new edge's target reaches grows to a fixed share of the graph: the hand-roll's check
// visits about 8% of the vertices per accepted edge, and about 19% in the last quarter of the stream, so it
// costs O(V) per edge. This was the stream of the prototype that motivated #712.
//
// Sizes are 1,000 and 10,000 vertices rather than the suite's usual 100,000: on AddEdgesReversed the hand-roll
// is O(V) per insertion, so an invocation of it at 100,000 vertices would take about a hundred times as long
// as at 10,000 (ten times the insertions, each searching ten times the vertices).
//
// An invocation inserts one whole stream into an empty graph: 4,000 edges at 1,000 vertices, 40,000 at 10,000.
// A replayed 4,000-edge stream is short enough for the branch predictor to learn, so the invocations rotate
// through distinct streams built the same way from consecutive seeds, 128 at 1,000 vertices and 13 at 10,000:
// about 500,000 insertions pass before a stream repeats. Setup checks every stream: both arms accept exactly
// 90% of each AddEdges stream, and agree on which edges of each reversed stream close a cycle.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class IncrementalTopologicalOrderBenchmark
{
    private const int AverageOutDegree = 4;
    private const int CycleClosingPercent = 10;
    private const int MaxCyclePathLength = 8;

    private const int ReversedPercent = 10;

    // Insertions that pass before an invocation replays a stream: 128 streams at 1,000 vertices, 13 at 10,000.
    private const int InsertionsBeforeRepeat = 512_000;

    private const int FirstSeed = 42;

    private int[][] froms = null!;
    private int[][] tos = null!;
    private int[][] reversedFroms = null!;
    private int[][] reversedTos = null!;
    private int next;
    private int sink;

    [Params(1000, 10_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        int edgeCount = ItemCount * AverageOutDegree;
        int expected = edgeCount - edgeCount * CycleClosingPercent / 100;
        int streamCount = (InsertionsBeforeRepeat + edgeCount - 1) / edgeCount;
        froms = new int[streamCount][];
        tos = new int[streamCount][];
        reversedFroms = new int[streamCount][];
        reversedTos = new int[streamCount][];
        for (int s = 0; s < streamCount; s++)
        {
            BuildStreams(ItemCount, FirstSeed + s, out froms[s], out tos[s], out reversedFroms[s], out reversedTos[s]);

            if (HandRoll(froms[s], tos[s]) != expected || Incremental(froms[s], tos[s]) != expected)
                throw new InvalidOperationException($"Stream {s}'s cycle-closing share is not what it was built to be.");

            if (HandRoll(reversedFroms[s], reversedTos[s]) != Incremental(reversedFroms[s], reversedTos[s]))
                throw new InvalidOperationException($"The two arms disagreed on which edges of reversed stream {s} close a cycle.");
        }
    }

    // One AddEdges stream and one AddEdgesReversed stream, both oriented by the same hidden ranking, from one seed.
    private static void BuildStreams(
        int itemCount, int seed, out int[] froms, out int[] tos, out int[] reversedFroms, out int[] reversedTos)
    {
        var rand = new Random(seed);
        int[] rankToVertex = new int[itemCount];
        for (int i = 0; i < itemCount; i++)
            rankToVertex[i] = i;
        rand.Shuffle(rankToVertex);

        int edgeCount = itemCount * AverageOutDegree;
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

        var successors = new List<int>[itemCount];
        for (int v = 0; v < itemCount; v++)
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

            int a = rand.Next(itemCount);
            int b = rand.Next(itemCount - 1);
            if (b >= a)
                b++;
            if (a > b)
                (a, b) = (b, a);

            froms[i] = rankToVertex[a];
            tos[i] = rankToVertex[b];
            if (!successors[froms[i]].Contains(tos[i]))
                successors[froms[i]].Add(tos[i]);
        }

        reversedFroms = new int[edgeCount];
        reversedTos = new int[edgeCount];
        for (int i = 0; i < edgeCount; i++)
        {
            int a = rand.Next(itemCount);
            int b = rand.Next(itemCount - 1);
            if (b >= a)
                b++;
            if (a > b)
                (a, b) = (b, a);

            bool reversed = rand.Next(100) < ReversedPercent;
            reversedFroms[i] = rankToVertex[reversed ? b : a];
            reversedTos[i] = rankToVertex[reversed ? a : b];
        }
    }

    // The stream this invocation inserts. Each benchmark case runs in its own process, so every arm starts from
    // stream 0 and takes the streams in the same order.
    private int NextStream()
    {
        int s = next;
        next = s + 1 == froms.Length ? 0 : s + 1;
        return s;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("AddEdges")]
    public int List_AddEdges()
    {
        int s = NextStream();
        return HandRoll(froms[s], tos[s]);
    }

    [Benchmark]
    [BenchmarkCategory("AddEdges")]
    public int IncrementalTopologicalOrder_AddEdges()
    {
        int s = NextStream();
        return Incremental(froms[s], tos[s]);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("AddEdgesReversed")]
    public int List_AddEdgesReversed()
    {
        int s = NextStream();
        return HandRoll(reversedFroms[s], reversedTos[s]);
    }

    [Benchmark]
    [BenchmarkCategory("AddEdgesReversed")]
    public int IncrementalTopologicalOrder_AddEdgesReversed()
    {
        int s = NextStream();
        return Incremental(reversedFroms[s], reversedTos[s]);
    }

    // Each body is far too large to inline, so an arm costs one call and one stream pick per invocation and
    // nothing per edge.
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
