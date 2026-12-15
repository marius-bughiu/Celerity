using System.Diagnostics.CodeAnalysis;

namespace Celerity.Collections;

/// <summary>
/// A mutable <b>directed acyclic graph</b> over dense vertex ids <c>[0, VertexCount)</c> that keeps a
/// topological order of its vertices current as edges arrive, and rejects any edge that would close a cycle
/// (Pearce &amp; Kelly, <i>A dynamic topological sort algorithm for directed acyclic graphs</i>, 2006).
/// </summary>
/// <remarks>
/// <para>
/// .NET ships nothing for this, and <see cref="CompressedGraph"/> is build-once: its topological order is
/// computed for a fixed edge set, and adding an edge means building a new graph. Graphs that grow one
/// dependency at a time and must <i>stay</i> acyclic are the commoner shape — build-step and package graphs
/// as a project is edited, spreadsheet and reactive-formula cells, task schedulers, lock-order checkers, and
/// any API that must refuse a dependency that would close a cycle. The hand-roll each of those writes keeps a
/// <c>List&lt;int&gt;[]</c> adjacency, runs a depth-first search from the new edge's target looking for its
/// source before every insertion, and runs Kahn's algorithm over the whole graph whenever an order is needed.
/// That search explores everything reachable from the target even when the edge is fine.
/// </para>
/// <para>
/// <b>How it works.</b> The type stores the order itself: a position per vertex and the vertex at each
/// position. An edge <c>from → to</c> whose source already precedes its target costs only a duplicate check.
/// Otherwise only vertices whose positions lie <i>between</i> the two endpoints can be involved, so the type
/// searches forward from <c>to</c> and backward from <c>from</c> inside that window, rejects the edge if the
/// forward search reaches <c>from</c>, and otherwise reassigns the positions of the two (disjoint) sets it
/// found so that every vertex reaching <c>from</c> comes before every vertex reachable from <c>to</c>. Every
/// other vertex keeps its position. Removing an edge never invalidates an order, so it costs only the two
/// adjacency updates.
/// </para>
/// <para>
/// <b>When it wins and when it does not.</b> The hand-roll's check costs whatever a new edge's target reaches;
/// this type's costs whatever lies between the endpoints, and nothing at all for an edge that agrees with the
/// current order. So the lead is set by how far reachability spreads. On a DAG whose edges all agree with one
/// ranking, reachable sets stay small, both are cheap, and the lead is about 1.8x at 1,000 vertices and 2.3x at
/// 10,000 with an average out-degree of 4. Back edges let what a new edge's target reaches grow to a fixed share
/// of the graph, the hand-roll's check becomes <c>O(V)</c> per edge, and the lead is about 2.2x and 3.5x at the
/// same sizes. It loses where an edge's target reaches little but its source has many ancestors placed after
/// the target: a long chain with higher ids than the steps it will feed, with each link, in chain order, then
/// made to precede a step with a lower id than the one the previous link precedes, ran about 55x slower than
/// the hand-roll at 1,000 vertices and 460x slower at 10,000. All of these figures are from an Apple M4; they,
/// and how each was measured, are in <c>docs/api/collections.md</c>.
/// </para>
/// <para>
/// <b>What an insertion costs.</b> An edge that agrees with the order costs a scan of the shorter of
/// <c>from</c>'s successor and <c>to</c>'s predecessor lists. A reordering insertion costs every vertex the two
/// searches find between the endpoints <i>plus the edges they scan</i> (the forward set's successors and the
/// backward set's predecessors), including edges that lead out of the window and are only checked and skipped,
/// so one high-degree vertex inside a narrow window makes it expensive. Reordering then walks the window once
/// when it is less than eight times wider than the two sets together, and sorts the sets otherwise: a fixed
/// rule, not a cost comparison. The worst case is worse than the hand-roll's, because the backward search from
/// <c>from</c> has no counterpart there: an edge whose target reaches little but whose source has many
/// ancestors inside the window costs a search through all of those ancestors and a reordering of them, while
/// the hand-roll's check costs only what the target reaches. On the chain above, every earlier link lies
/// between the new edge's endpoints, so each link's backward search collects all the links before it, and the
/// whole stream costs the type <c>O(V²)</c> and the hand-roll <c>O(V)</c>. With each link's step given a higher
/// id than the previous link's instead, the earlier links lie before every window, and each backward search
/// finds only the new link.
/// </para>
/// <para>
/// <b>Vertices are dense <see cref="int"/> ids, and the type is not generic</b>, for the same reason as
/// <see cref="CompressedGraph"/>: per-vertex payload belongs in the caller's own array indexed by the same id.
/// <see cref="AddVertex"/> appends a vertex at the end of the order; vertices are never removed.
/// </para>
/// <para>
/// <b>Edges are a set.</b> Adding an edge that is already present changes nothing and returns
/// <see langword="true"/>. A self-loop is a cycle and is rejected. <see cref="Successors"/> and
/// <see cref="Predecessors"/> list a vertex's neighbours in no particular order, and removing an edge may
/// reorder them.
/// </para>
/// <para>
/// <b>Spans are views.</b> <see cref="Order"/>, <see cref="Successors"/> and <see cref="Predecessors"/> return
/// views over the type's own arrays. They allocate nothing and are valid until the next mutation; any
/// successful <see cref="TryAddEdge"/>, <see cref="RemoveEdge"/> or <see cref="AddVertex"/> may change or
/// replace what they show. Copy a view with <c>ToArray()</c> to keep it. Not thread-safe.
/// </para>
/// <example>
/// <code>
/// // Four build steps; an edge means "must run before".
/// var steps = new IncrementalTopologicalOrder(4);
/// steps.TryAddEdge(2, 0);                 // 2 before 0: reorders, returns true
/// steps.TryAddEdge(0, 3);                 // agrees with the order: O(1)
/// steps.TryAddEdge(3, 2);                 // 3 -> 2 -> 0 -> 3 would be a cycle: returns false, nothing changes
///
/// foreach (int step in steps.Order)       // a valid build order, always current
///     Console.WriteLine(step);
/// </code>
/// </example>
/// </remarks>
public sealed class IncrementalTopologicalOrder
{
    private const int InitialEdgeCapacity = 4;
    private const int InitialScratchCapacity = 16;

    // Reorder walks the window instead of sorting the two sets when the window is narrower than this many
    // positions per vertex in the sets.
    private const int WindowScanFactor = 8;

    // Adjacency in both directions: the forward search walks successors, the backward search predecessors.
    private int[][] _successors;
    private int[] _successorCount;
    private int[][] _predecessors;
    private int[] _predecessorCount;

    // The maintained order: _position[v] is v's place in it and _vertexAt[p] the vertex at place p. Always
    // inverse permutations of each other over [0, _vertexCount).
    private int[] _position;
    private int[] _vertexAt;

    // A stamp per vertex marks the current searches' visits, so nothing is cleared per insertion; the array is
    // cleared only when the counter is about to wrap, once every 32,767 insertions that contradict the order
    // (reordering or rejected). Each such insertion takes two consecutive stamps, one per search (a rejected one
    // uses only the first), so the reordering can tell the two sets apart from the stamp alone.
    private ushort[] _visited;
    private ushort _visitStamp;

    // Reused across insertions: the two search sets (each also the search's worklist), and the vertex list the
    // reordering assigns positions to.
    private int[] _forward = new int[InitialScratchCapacity];
    private int[] _backward = new int[InitialScratchCapacity];
    private int[] _reordered = new int[InitialScratchCapacity];

    private int _vertexCount;
    private long _edgeCount;

    /// <summary>
    /// Creates an empty graph with no vertices. Add vertices with <see cref="AddVertex"/>.
    /// </summary>
    public IncrementalTopologicalOrder()
        : this(0)
    {
    }

    /// <summary>
    /// Creates a graph with <paramref name="vertexCount"/> vertices, ids <c>[0, vertexCount)</c>, and no edges.
    /// The initial order is the identity: vertex <c>v</c> at position <c>v</c>.
    /// </summary>
    /// <param name="vertexCount">The number of vertices. Must be non-negative.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="vertexCount"/> is negative.</exception>
    public IncrementalTopologicalOrder(int vertexCount)
    {
        if (vertexCount < 0)
            throw new ArgumentOutOfRangeException(nameof(vertexCount), vertexCount, "Vertex count must be non-negative.");

        _successors = new int[vertexCount][];
        _predecessors = new int[vertexCount][];
        Array.Fill(_successors, Array.Empty<int>());
        Array.Fill(_predecessors, Array.Empty<int>());
        _successorCount = new int[vertexCount];
        _predecessorCount = new int[vertexCount];
        _position = new int[vertexCount];
        _vertexAt = new int[vertexCount];
        _visited = new ushort[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            _position[v] = v;
            _vertexAt[v] = v;
        }

        _vertexCount = vertexCount;
    }

    /// <summary>The number of vertices.</summary>
    public int VertexCount => _vertexCount;

    /// <summary>The number of distinct edges.</summary>
    /// <remarks>
    /// A <see langword="long"/>, because the edges sit in per-vertex lists rather than one array: a complete DAG
    /// on 65,537 vertices has 2,147,516,416 edges, more than <see cref="int.MaxValue"/>, with no list longer than
    /// 65,536.
    /// </remarks>
    public long EdgeCount => _edgeCount;

    /// <summary>
    /// The vertices in a valid topological order: for every edge <c>from → to</c>, <c>from</c> appears before
    /// <c>to</c>. Element <c>p</c> is the vertex at position <c>p</c>, so <c>Order[PositionOf(v)] == v</c>.
    /// </summary>
    /// <remarks>
    /// A view over the type's own array, valid until the next mutation. Among the valid orders, which one this
    /// is depends on the sequence of insertions; it is deterministic for a given sequence.
    /// </remarks>
    public ReadOnlySpan<int> Order => _vertexAt.AsSpan(0, _vertexCount);

    /// <summary>
    /// Returns <paramref name="vertex"/>'s position in <see cref="Order"/>. If an edge <c>a → b</c> exists,
    /// <c>PositionOf(a) &lt; PositionOf(b)</c>; the converse does not hold, since unrelated vertices are ordered
    /// too.
    /// </summary>
    /// <param name="vertex">The vertex.</param>
    /// <returns>The vertex's position, in <c>[0, VertexCount)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="vertex"/> is outside <c>[0, VertexCount)</c>.</exception>
    public int PositionOf(int vertex)
    {
        ValidateVertex(vertex, nameof(vertex));
        return _position[vertex];
    }

    /// <summary>
    /// Returns the targets of <paramref name="vertex"/>'s outgoing edges, in no particular order.
    /// </summary>
    /// <param name="vertex">The vertex.</param>
    /// <returns>A view over the type's own array, valid until the next mutation.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="vertex"/> is outside <c>[0, VertexCount)</c>.</exception>
    public ReadOnlySpan<int> Successors(int vertex)
    {
        ValidateVertex(vertex, nameof(vertex));
        return _successors[vertex].AsSpan(0, _successorCount[vertex]);
    }

    /// <summary>
    /// Returns the sources of <paramref name="vertex"/>'s incoming edges, in no particular order.
    /// </summary>
    /// <param name="vertex">The vertex.</param>
    /// <returns>A view over the type's own array, valid until the next mutation.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="vertex"/> is outside <c>[0, VertexCount)</c>.</exception>
    public ReadOnlySpan<int> Predecessors(int vertex)
    {
        ValidateVertex(vertex, nameof(vertex));
        return _predecessors[vertex].AsSpan(0, _predecessorCount[vertex]);
    }

    /// <summary>
    /// Adds a vertex with no edges at the end of the order and returns its id, which is the previous
    /// <see cref="VertexCount"/>.
    /// </summary>
    /// <returns>The new vertex's id.</returns>
    /// <exception cref="InvalidOperationException">The graph already holds <see cref="Array.MaxLength"/> vertices.</exception>
    public int AddVertex()
    {
        int vertex = _vertexCount;
        if (vertex == _position.Length)
            GrowVertexCapacity();

        _successors[vertex] = Array.Empty<int>();
        _predecessors[vertex] = Array.Empty<int>();
        _successorCount[vertex] = 0;
        _predecessorCount[vertex] = 0;
        _position[vertex] = vertex;
        _vertexAt[vertex] = vertex;
        _vertexCount = vertex + 1;
        return vertex;
    }

    /// <summary>
    /// Returns whether the edge <c>from → to</c> is present.
    /// </summary>
    /// <param name="from">The edge's source.</param>
    /// <param name="to">The edge's target.</param>
    /// <returns><see langword="true"/> if the edge is present.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="from"/> or <paramref name="to"/> is outside <c>[0, VertexCount)</c>.</exception>
    public bool ContainsEdge(int from, int to)
    {
        ValidateVertex(from, nameof(from));
        ValidateVertex(to, nameof(to));
        return ContainsEdgeCore(from, to);
    }

    /// <summary>
    /// Adds the edge <c>from → to</c> unless it would close a cycle, updating <see cref="Order"/> so that
    /// <c>from</c> precedes <c>to</c>.
    /// </summary>
    /// <param name="from">The edge's source.</param>
    /// <param name="to">The edge's target.</param>
    /// <returns>
    /// <see langword="true"/> if the edge is in the graph after the call — added, or already present;
    /// <see langword="false"/> if <paramref name="to"/> already reaches <paramref name="from"/> (or the two are
    /// the same vertex), in which case the edge would close a cycle and nothing changes.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="from"/> or <paramref name="to"/> is outside <c>[0, VertexCount)</c>.</exception>
    public bool TryAddEdge(int from, int to)
    {
        ValidateVertex(from, nameof(from));
        ValidateVertex(to, nameof(to));
        if (from == to)
            return false;

        int lower = _position[to];
        int upper = _position[from];
        if (upper < lower)
        {
            // The order already agrees. A present edge can only be one that agrees, so this is the only arm
            // that needs the duplicate check.
            if (!ContainsEdgeCore(from, to))
            {
                ReserveEdge(from, to);
                Link(from, to);
            }

            return true;
        }

        ushort forwardStamp = NextVisitStamps();
        if (!SearchForward(to, upper, forwardStamp, out int forwardCount))
            return false;

        ushort backwardStamp = (ushort)(forwardStamp + 1);
        int backwardCount = SearchBackward(from, lower, backwardStamp);

        // Both adjacency lists get their room before the order changes, and Reorder allocates its buffer before
        // it writes anything, so an OutOfMemoryException leaves the order and the edge set as they were.
        ReserveEdge(from, to);
        Reorder(lower, upper, forwardStamp, forwardCount, backwardCount);
        Link(from, to);
        return true;
    }

    /// <summary>
    /// Adds the edge <c>from → to</c>, updating <see cref="Order"/> so that <c>from</c> precedes <c>to</c>.
    /// Adding an edge that is already present changes nothing.
    /// </summary>
    /// <param name="from">The edge's source.</param>
    /// <param name="to">The edge's target.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="from"/> or <paramref name="to"/> is outside <c>[0, VertexCount)</c>.</exception>
    /// <exception cref="InvalidOperationException">The edge would close a cycle; the graph is unchanged.</exception>
    public void AddEdge(int from, int to)
    {
        if (!TryAddEdge(from, to))
            throw new InvalidOperationException($"The edge {from} -> {to} would close a cycle.");
    }

    /// <summary>
    /// Removes the edge <c>from → to</c>. <see cref="Order"/> is unchanged, since removing an edge never
    /// invalidates a topological order.
    /// </summary>
    /// <param name="from">The edge's source.</param>
    /// <param name="to">The edge's target.</param>
    /// <returns><see langword="true"/> if the edge was present and has been removed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="from"/> or <paramref name="to"/> is outside <c>[0, VertexCount)</c>.</exception>
    public bool RemoveEdge(int from, int to)
    {
        ValidateVertex(from, nameof(from));
        ValidateVertex(to, nameof(to));
        if (!RemoveFrom(_successors[from], ref _successorCount[from], to))
            return false;

        RemoveFrom(_predecessors[to], ref _predecessorCount[to], from);
        _edgeCount--;
        return true;
    }

    // ---- internals --------------------------------------------------------------------------------------

    private void ValidateVertex(int vertex, string paramName)
    {
        if ((uint)vertex >= (uint)_vertexCount)
            throw new ArgumentOutOfRangeException(paramName, vertex, "Vertex must be in the range [0, VertexCount).");
    }

    // Scans whichever side of the edge has the shorter list.
    private bool ContainsEdgeCore(int from, int to)
    {
        int outDegree = _successorCount[from];
        int inDegree = _predecessorCount[to];
        return outDegree <= inDegree
            ? _successors[from].AsSpan(0, outDegree).Contains(to)
            : _predecessors[to].AsSpan(0, inDegree).Contains(from);
    }

    // Makes room for one more entry in from's successor list and in to's predecessor list. Both growths happen
    // before Link writes either half, so an OutOfMemoryException cannot leave an edge listed in one direction
    // only. A growth that succeeds before the other fails only adds capacity, which changes nothing observable.
    private void ReserveEdge(int from, int to)
    {
        if (_successorCount[from] == _successors[from].Length)
            _successors[from] = Grow(_successors[from]);
        if (_predecessorCount[to] == _predecessors[to].Length)
            _predecessors[to] = Grow(_predecessors[to]);
    }

    // Writes both halves of the edge. Allocates nothing: ReserveEdge has made room in both lists.
    private void Link(int from, int to)
    {
        _successors[from][_successorCount[from]++] = to;
        _predecessors[to][_predecessorCount[to]++] = from;
        _edgeCount++;
    }

    private static bool RemoveFrom(int[] list, ref int count, int value)
    {
        int index = list.AsSpan(0, count).IndexOf(value);
        if (index < 0)
            return false;

        list[index] = list[--count];
        return true;
    }

    // Collects every vertex reachable from `to` whose position is below `upper` (from's position) into
    // _forward. Reaching position `upper` means reaching `from` itself: the edge would close a cycle. The set
    // doubles as the search's worklist, so the walk is breadth-first and needs no separate stack.
    private bool SearchForward(int to, int upper, ushort stamp, out int count)
    {
        int[][] successors = _successors;
        int[] successorCount = _successorCount;
        int[] position = _position;
        ushort[] visited = _visited;
        int[] found = _forward;

        visited[to] = stamp;
        found[0] = to;
        int length = 1;
        for (int i = 0; i < length; i++)
        {
            int vertex = found[i];
            ReadOnlySpan<int> targets = successors[vertex].AsSpan(0, successorCount[vertex]);
            foreach (int target in targets)
            {
                int place = position[target];
                if (place == upper)
                {
                    _forward = found;
                    count = 0;
                    return false;
                }

                if (place < upper && visited[target] != stamp)
                {
                    visited[target] = stamp;
                    if (length == found.Length)
                        found = Grow(found);
                    found[length++] = target;
                }
            }
        }

        _forward = found;
        count = length;
        return true;
    }

    // Collects every vertex that reaches `from` whose position is above `lower` (to's position) into
    // _backward. Cannot meet the forward set: a vertex in both would put `from` on a path out of `to`, which
    // SearchForward has already ruled out.
    private int SearchBackward(int from, int lower, ushort stamp)
    {
        int[][] predecessors = _predecessors;
        int[] predecessorCount = _predecessorCount;
        int[] position = _position;
        ushort[] visited = _visited;
        int[] found = _backward;

        visited[from] = stamp;
        found[0] = from;
        int length = 1;
        for (int i = 0; i < length; i++)
        {
            int vertex = found[i];
            ReadOnlySpan<int> sources = predecessors[vertex].AsSpan(0, predecessorCount[vertex]);
            foreach (int source in sources)
            {
                if (position[source] > lower && visited[source] != stamp)
                {
                    visited[source] = stamp;
                    if (length == found.Length)
                        found = Grow(found);
                    found[length++] = source;
                }
            }
        }

        _backward = found;
        return length;
    }

    // Pearce–Kelly's reassignment. The two sets together occupy a pool of positions; every backward vertex
    // (reaches `from`) must end up before every forward vertex (reachable from `to`), and each set keeps its
    // own relative order. So list the backward vertices by position, then the forward vertices by position,
    // and hand them the pooled positions in ascending order.
    //
    // Both sets lie inside the window [lower, upper], so there are two ways to get each set's positions in
    // ascending order: sort them, or walk the window once and pick out the stamped vertices, which yields both
    // lists already sorted. The walk is linear in the window and the sort is n log n in the sets, so the walk
    // wins unless the window is much wider than the sets it holds.
    private void Reorder(int lower, int upper, ushort forwardStamp, int forwardCount, int backwardCount)
    {
        int[] position = _position;
        int[] vertexAt = _vertexAt;
        int total = forwardCount + backwardCount;

        // The one allocation, made before anything is written.
        if (_reordered.Length < total)
            _reordered = new int[Math.Max(total, 2 * _reordered.Length)];

        Span<int> forward = _forward.AsSpan(0, forwardCount);
        Span<int> backward = _backward.AsSpan(0, backwardCount);
        if (upper - lower < WindowScanFactor * total)
        {
            ushort[] visited = _visited;
            int f = 0;
            int b = 0;
            for (int place = lower; place <= upper; place++)
            {
                ushort mark = visited[vertexAt[place]];
                if (mark == forwardStamp)
                    forward[f++] = place;
                else if (mark == forwardStamp + 1)
                    backward[b++] = place;
            }
        }
        else
        {
            for (int i = 0; i < forward.Length; i++)
                forward[i] = position[forward[i]];
            for (int i = 0; i < backward.Length; i++)
                backward[i] = position[backward[i]];
            forward.Sort();
            backward.Sort();
        }

        Span<int> reordered = _reordered.AsSpan(0, total);
        for (int i = 0; i < backward.Length; i++)
            reordered[i] = vertexAt[backward[i]];
        for (int i = 0; i < forward.Length; i++)
            reordered[backwardCount + i] = vertexAt[forward[i]];

        // Merge the two sorted position lists into the pool, assigning as it goes. Every vertex was read out
        // of vertexAt above, so overwriting it here cannot lose one.
        int nextBackward = 0;
        int nextForward = 0;
        for (int k = 0; k < total; k++)
        {
            int place = nextForward == forwardCount
                || (nextBackward < backwardCount && backward[nextBackward] < forward[nextForward])
                ? backward[nextBackward++]
                : forward[nextForward++];
            int vertex = reordered[k];
            position[vertex] = place;
            vertexAt[place] = vertex;
        }
    }

    // Returns the first of two consecutive fresh stamps: the forward search's, then the backward search's.
    private ushort NextVisitStamps()
    {
        if (_visitStamp >= ushort.MaxValue - 1)
        {
            // The next pair would wrap: stale stamps could then collide with new ones, so start over from a clean
            // array.
            Array.Clear(_visited);
            _visitStamp = 0;
        }

        _visitStamp += 2;
        return (ushort)(_visitStamp - 1);
    }

    // Grows an adjacency list or a search set. Neither can exceed VertexCount entries (edges are a set with no
    // self-loops, and a search visits each vertex once), so the doubling is clamped to Array.MaxLength, which
    // VertexCount never exceeds, rather than checked.
    private static int[] Grow(int[] list)
    {
        int capacity = list.Length == 0
            ? InitialEdgeCapacity
            : (int)Math.Min(2u * (uint)list.Length, (uint)Array.MaxLength);
        Array.Resize(ref list, capacity);
        return list;
    }

    // AddVertex decides whether to grow from _position's length alone, so all seven arrays must grow together.
    // Each is resized into a local and the fields are assigned only once every allocation has succeeded: an
    // OutOfMemoryException partway leaves all seven at the old capacity, and the next AddVertex retries the
    // whole growth.
    private void GrowVertexCapacity()
    {
        int capacity = NextVertexCapacity(_position.Length);
        int[][] successors = _successors;
        int[][] predecessors = _predecessors;
        int[] successorCount = _successorCount;
        int[] predecessorCount = _predecessorCount;
        int[] position = _position;
        int[] vertexAt = _vertexAt;
        ushort[] visited = _visited;
        Array.Resize(ref successors, capacity);
        Array.Resize(ref predecessors, capacity);
        Array.Resize(ref successorCount, capacity);
        Array.Resize(ref predecessorCount, capacity);
        Array.Resize(ref position, capacity);
        Array.Resize(ref vertexAt, capacity);
        Array.Resize(ref visited, capacity);

        _successors = successors;
        _predecessors = predecessors;
        _successorCount = successorCount;
        _predecessorCount = predecessorCount;
        _position = position;
        _vertexAt = vertexAt;
        _visited = visited;
    }

    // The growth ceiling. Doubling stops at Array.MaxLength, and at Array.MaxLength itself there is nowhere
    // left to grow. Reaching either needs over a billion vertices — tens of gigabytes across the per-vertex
    // arrays — which no CI runner has.
    [ExcludeFromCodeCoverage(Justification = "Needs over 2^30 vertices (tens of GB of per-vertex arrays), " +
        "beyond any CI runner's memory.")]
    private static int NextVertexCapacity(int current)
    {
        if (current == Array.MaxLength)
            throw new InvalidOperationException("The graph has reached its maximum vertex count.");

        return current == 0 ? InitialEdgeCapacity : (int)Math.Min(2u * (uint)current, (uint)Array.MaxLength);
    }
}
