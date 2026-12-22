using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Primitives;

namespace Celerity.Collections;

/// <summary>
/// An <strong>approximate nearest-neighbour index</strong> over fixed-length <see cref="float"/> vectors —
/// embeddings, feature vectors, fingerprints — built as a <em>Hierarchical Navigable Small World</em> graph
/// (Malkov &amp; Yashunin, <em>IEEE TPAMI</em> 2018). A query for the <c>k</c> nearest vectors visits several
/// hundred of them instead of measuring all <c>n</c>.
/// </summary>
/// <remarks>
/// <para>
/// .NET has no nearest-neighbour index at any dimension, and <see cref="KdTree{TValue}"/> and the other
/// spatial types here index only the plane. Past a dozen or so dimensions a space-partitioning tree prunes
/// almost nothing, so the alternative at 64–1,536 dimensions is the exact scan: the distance to every stored
/// vector and a bounded heap of the best <c>k</c>, <c>O(n · d)</c> per query.
/// </para>
/// <para>
/// HNSW keeps every vector as a node of a proximity graph, linked to up to <see cref="M"/> near neighbours
/// (<c>2 · M</c> on the base layer). Each node is also given a random top layer, drawn so that each layer
/// above the base holds about <c>1 / M</c> of the one below, which makes the upper layers a sparse
/// express network. A query walks greedily down from the top, then runs a best-first search of the base layer
/// that keeps the <see cref="EfSearch"/> nearest nodes it has seen and stops once no unexplored node can beat
/// them. Adding a vector runs the same search, with <see cref="EfConstruction"/> as its width, and links the new
/// node to a diverse subset of what it found: a candidate is skipped when it is nearer to an already chosen
/// neighbour than to the new node, which keeps links pointing in different directions.
/// </para>
/// <para>
/// The answer is <strong>approximate</strong>. A search can miss a true neighbour when the greedy walk settles
/// in the wrong region, and nothing reports when that happened. Raising <see cref="EfSearch"/> raises recall
/// (the fraction of the true <c>k</c> nearest that are returned) at a roughly proportional cost in time, and a
/// higher <see cref="M"/> or <see cref="EfConstruction"/> builds a better graph more slowly. The base layer keeps
/// a spanning tree of links that are never dropped, so no node is ever cut off: a search whose width is at
/// least <see cref="Count"/> is exact, though no faster than a scan. When the exact answer matters, scan.
/// </para>
/// <para>
/// The distance is a struct passed as <typeparamref name="TDistance"/>, so the JIT specializes the index for
/// it: <see cref="SquaredEuclideanDistance"/>, <see cref="CosineDistance"/>, or <see cref="DotProductDistance"/>
/// for unit-length embeddings. Every vector must have exactly <see cref="Dimension"/> components, each finite
/// and at most <see cref="MaxMagnitude"/> in magnitude, so that no distance overflows.
/// </para>
/// <para>
/// The index is <strong>append-only</strong>: <see cref="Add"/> returns a dense id, <c>0</c> for the first
/// vector and one more for each after, and there is no removal — deleting a node from an HNSW graph without
/// eroding its connectivity is an open problem that tombstone schemes paper over by letting recall decay.
/// <see cref="Clear"/> empties it. For a given seed and insertion order the graph, and so every answer, is
/// deterministic on one machine and runtime configuration, but not across them: the distances are summed in
/// <c>Vector&lt;float&gt;</c> lanes, four wide on ARM64 and eight on x64 with AVX2, and another summation order
/// can round a distance differently and build a different graph.
/// </para>
/// <para>
/// Each vector costs <c>4 · Dimension</c> bytes, plus about <c>4 · (2 · M + 1)</c> bytes of base-layer links,
/// 18 bytes of bookkeeping in a 64-bit process (an upper-layer row reference, a visit stamp, a spanning-tree
/// parent and a child count) and its value; about one node in <c>M</c> also holds upper-layer links. The index
/// is not thread-safe, and a query is a write: it reuses the index's own search buffers, so even concurrent
/// searches with no writer need external locking.
/// </para>
/// </remarks>
/// <typeparam name="TValue">The type of the value stored with each vector.</typeparam>
/// <typeparam name="TDistance">The distance between two vectors.</typeparam>
public sealed class HnswIndex<TValue, TDistance> : IReadOnlyList<TValue>
    where TDistance : struct, IVectorDistance
{
    /// <summary>The default <see cref="M"/>, the number of links a node keeps on each upper layer.</summary>
    public const int DefaultM = 16;

    /// <summary>The default <see cref="EfConstruction"/>, the search width used while adding a vector.</summary>
    public const int DefaultEfConstruction = 200;

    /// <summary>The default <see cref="EfSearch"/>, the search width used by a query.</summary>
    public const int DefaultEfSearch = 64;

    /// <summary>The default seed of the generator that draws each node's top layer.</summary>
    public const ulong DefaultSeed = 0x484E_5357_5345_4544UL;

    /// <summary>The smallest <see cref="M"/> the constructor accepts.</summary>
    public const int MinM = 2;

    /// <summary>The largest <see cref="M"/> the constructor accepts.</summary>
    public const int MaxM = 512;

    /// <summary>The largest <see cref="Dimension"/> the constructor accepts.</summary>
    public const int MaxDimension = 1 << 20;

    /// <summary>
    /// The largest magnitude a vector component may have. At <see cref="MaxDimension"/> components of this size
    /// a squared distance, a dot product and a squared norm all stay below <see cref="float.MaxValue"/>.
    /// </summary>
    public const float MaxMagnitude = 1e15f;

    // Caps the drawn top layer. With M = 2 a node reaches layer 30 with probability 2^-30 per insert, so the
    // cap never binds in practice; it only bounds the upper-link arrays against a pathological draw.
    private const int MaxLayer = 30;

    // Initial length of the search heaps and the drain buffer; they double as a search needs more.
    private const int InitialScratchLength = 16;

    // SelectNeighbors' verdicts on a candidate, ordered so that a top-up threshold can compare them.
    private const byte Kept = 0;
    private const byte Redundant = 1;
    private const byte Duplicate = 2;

    private static readonly Comparison<Candidate> ByDistance = static (a, b) => a.Distance.CompareTo(b.Distance);

    private readonly int _dimension;
    private readonly int _m;
    private readonly int _maxM0;
    private readonly int _stride0;
    private readonly int _strideUpper;
    private readonly int _efConstruction;
    private readonly int _maxNodes;
    private readonly double _levelMultiplier;
    private readonly ulong _seed;

    // Node i's vector is _vectors[i * _dimension .. (i + 1) * _dimension).
    private float[] _vectors;
    private TValue[] _values;

    // Node i's base-layer row is _links0[i * _stride0 ..]: the link count, then up to _maxM0 node ids.
    private int[] _links0;

    // Node i's rows for layers 1..top, each _strideUpper long (count, then up to _m ids); null at top 0.
    private int[]?[] _upper;

    // The base layer's spanning tree. Per node: its parent (-1 for the first node) and how many children it has.
    // The links between a node and its parent are never dropped, in either direction, so every node can walk up
    // to the root and back down to any other: the base layer stays strongly connected however rows are
    // re-selected, and a search as wide as the index reaches every node.
    private int[] _parent;
    private int[] _childCount;

    // Per node: the stamp of the last search that visited it. A search takes a fresh stamp instead of
    // clearing the array.
    private ushort[] _visited;
    private ushort _visitStamp;

    // Search scratch: a min-heap of nodes still to expand, a max-heap of the best found so far, a buffer the
    // results drain into in ascending order, and the buffer a full neighbour list is re-selected in.
    private Candidate[] _candidates;
    private Candidate[] _results;
    private Candidate[] _drain;
    private readonly Candidate[] _prune;
    private byte[] _passedOver;
    private int _candidateCount;
    private int _resultCount;

    // The rows an add has re-selected for full neighbours, end to end in the order Link takes them. They wait here
    // until no distance is left to compute, so a distance that throws has not changed a row of the graph.
    private int[] _reselected;
    private int _reselectedLength;

    // Set while an add computes distances. The distance is caller code. A call from it into Add or Search would
    // overwrite the slots and scratch buffers that the add is still using, and Clear would drop the rows it is walking,
    // so those throw instead.
    private bool _adding;

    private SplitMix64 _rng;
    private int _capacity;
    private int _count;
    private int _entryPoint;
    private int _topLayer;
    private int _efSearch;
    private int _version;

    /// <summary>Initializes a new, empty index.</summary>
    /// <param name="dimension">
    /// The number of components in every vector. Must be between 1 and <see cref="MaxDimension"/>.
    /// </param>
    /// <param name="capacity">The number of vectors to allocate room for up front. Must not be negative.</param>
    /// <param name="m">
    /// The number of links a node keeps on each upper layer; the base layer keeps twice as many. Must be
    /// between <see cref="MinM"/> and <see cref="MaxM"/>. Higher values raise recall and memory; 12–48 is the
    /// usual range.
    /// </param>
    /// <param name="efConstruction">
    /// The search width used while adding a vector. Must be at least 1; a value below <paramref name="m"/> is
    /// raised to it. Higher values build a better graph more slowly.
    /// </param>
    /// <param name="seed">The seed of the generator that draws each node's top layer.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="dimension"/>, <paramref name="m"/> or <paramref name="efConstruction"/> is out of range,
    /// or <paramref name="capacity"/> is negative or more vectors than an index of this shape can hold.
    /// </exception>
    public HnswIndex(
        int dimension,
        int capacity = 0,
        int m = DefaultM,
        int efConstruction = DefaultEfConstruction,
        ulong seed = DefaultSeed)
    {
        if (dimension < 1 || dimension > MaxDimension)
            throw new ArgumentOutOfRangeException(nameof(dimension), dimension,
                $"The dimension must be between 1 and {MaxDimension}.");
        if (m < MinM || m > MaxM)
            throw new ArgumentOutOfRangeException(nameof(m), m, $"M must be between {MinM} and {MaxM}.");
        if (efConstruction < 1)
            throw new ArgumentOutOfRangeException(nameof(efConstruction), efConstruction,
                "The construction search width must be at least 1.");

        _dimension = dimension;
        _m = m;
        _maxM0 = 2 * m;
        _stride0 = _maxM0 + 1;
        _strideUpper = m + 1;
        _efConstruction = Math.Max(efConstruction, m);
        _maxNodes = Math.Min(Array.MaxLength / dimension, Array.MaxLength / _stride0);
        if (capacity < 0 || capacity > _maxNodes)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity,
                $"The capacity must be between 0 and {_maxNodes} for an index of this shape.");

        _levelMultiplier = 1.0 / Math.Log(m);
        _seed = seed;
        _rng = new SplitMix64(seed);
        _efSearch = DefaultEfSearch;
        _entryPoint = -1;
        _topLayer = -1;

        _vectors = Array.Empty<float>();
        _values = Array.Empty<TValue>();
        _links0 = Array.Empty<int>();
        _upper = Array.Empty<int[]?>();
        _visited = Array.Empty<ushort>();
        _parent = Array.Empty<int>();
        _childCount = Array.Empty<int>();
        _candidates = new Candidate[InitialScratchLength];
        _results = new Candidate[InitialScratchLength];
        _drain = new Candidate[InitialScratchLength];
        _prune = new Candidate[_maxM0 + 1];
        _passedOver = new byte[Math.Max(InitialScratchLength, _prune.Length)];
        _reselected = Array.Empty<int>();
        Resize(capacity);
    }

    /// <summary>Gets the number of vectors in the index.</summary>
    public int Count => _count;

    /// <summary>Gets the number of components in every vector.</summary>
    public int Dimension => _dimension;

    /// <summary>Gets the number of links a node keeps on each upper layer; the base layer keeps twice as many.</summary>
    public int M => _m;

    /// <summary>Gets the search width used while adding a vector.</summary>
    public int EfConstruction => _efConstruction;

    /// <summary>
    /// Gets or sets the search width of a query: how many of the nearest nodes found so far a search keeps
    /// while it explores. Defaults to <see cref="DefaultEfSearch"/>.
    /// </summary>
    /// <remarks>
    /// Higher values raise recall at a roughly proportional cost in query time. A search for more than
    /// <see cref="EfSearch"/> results widens itself to the number asked for. Changing it does not change the
    /// graph.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int EfSearch
    {
        get => _efSearch;
        set
        {
            if (value < 1)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The search width must be at least 1.");
            _efSearch = value;
        }
    }

    /// <summary>Gets the value stored with the vector of the given id.</summary>
    /// <param name="index">An id <see cref="Add"/> returned: between 0 and <see cref="Count"/> − 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a stored id.</exception>
    public TValue this[int index]
    {
        get
        {
            ThrowIfNotStored(index, nameof(index));
            return _values[index];
        }
    }

    /// <summary>Returns the vector stored under the given id.</summary>
    /// <param name="id">An id <see cref="Add"/> returned: between 0 and <see cref="Count"/> − 1.</param>
    /// <returns>
    /// A read-only view of the stored components. It reads the index's own storage, so it is valid only until
    /// the next <see cref="Add"/> or <see cref="Clear"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is not a stored id.</exception>
    public ReadOnlySpan<float> GetVector(int id)
    {
        ThrowIfNotStored(id, nameof(id));
        return VectorOf(id);
    }

    /// <summary>Adds a vector and its value to the index.</summary>
    /// <param name="vector">
    /// The vector, of exactly <see cref="Dimension"/> components, each finite and at most
    /// <see cref="MaxMagnitude"/> in magnitude. It is copied.
    /// </param>
    /// <param name="value">The value to store with the vector.</param>
    /// <returns>The vector's id: the number of vectors added before it since the index was created or cleared.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="vector"/> has the wrong length or a component that is not finite or too large.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The index already holds as many vectors as it can, or the distance called this during another add.
    /// </exception>
    /// <remarks>
    /// <para>
    /// An add runs a search of width <see cref="EfConstruction"/> on each layer the new node joins, so it costs
    /// several queries' worth of distance computations.
    /// </para>
    /// <para>
    /// If the distance throws, the exception propagates unchanged and the index is left as it was: the vector is not
    /// added, no link changes, and live enumerators stay valid. Adding the vector again builds the graph that would
    /// have been built without the failure.
    /// </para>
    /// </remarks>
    public int Add(ReadOnlySpan<float> vector, TValue value)
    {
        ThrowIfAdding();
        ValidateVector(vector, nameof(vector));
        if (_count == _capacity)
            Resize(GrowCapacity(_capacity, _maxNodes));

        // The distance is caller code and may throw. So until every distance is known, write only to scratch buffers
        // and to the new node's own slots, which lie past _count where nothing reads them.
        int id = _count;
        vector.CopyTo(_vectors.AsSpan(id * _dimension, _dimension));
        _links0[id * _stride0] = 0;
        _parent[id] = -1;
        _childCount[id] = 0;

        SplitMix64 rng = _rng;
        int level = DrawLevel(ref rng);
        _upper[id] = level > 0 ? new int[level * _strideUpper] : null;
        if (id > 0)
        {
            _adding = true;
            try
            {
                SelectLinks(id, level);
            }
            finally
            {
                _adding = false;
            }

            Link(id, level); // From here on nothing calls the distance or allocates.
        }

        if (level > _topLayer)
        {
            _entryPoint = id;
            _topLayer = level;
        }

        _values[id] = value;
        _rng = rng;
        _count++;
        _version++;
        return id;
    }

    /// <summary>
    /// Finds the stored vectors nearest to <paramref name="query"/> and writes them to
    /// <paramref name="destination"/>, nearest first, one per element.
    /// </summary>
    /// <param name="query">
    /// The query vector, of exactly <see cref="Dimension"/> components, each finite and at most
    /// <see cref="MaxMagnitude"/> in magnitude.
    /// </param>
    /// <param name="destination">
    /// Receives the matches. Its length is the number of neighbours asked for, <c>k</c>.
    /// </param>
    /// <returns>
    /// The number of matches written: <c>k</c>, or fewer when the index holds fewer vectors or the search
    /// reaches fewer.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="query"/> has the wrong length or a component that is not finite or too large.
    /// </exception>
    /// <exception cref="InvalidOperationException">The distance called this during an <see cref="Add"/>.</exception>
    /// <remarks>
    /// The search keeps the <c>max(</c><see cref="EfSearch"/><c>, k)</c> nearest nodes it finds, but its frontier of
    /// nodes still to expand can outgrow that width: a node pushed out of the kept set stays queued until the search
    /// ends. The scratch buffers keep the largest size any search has needed, so a warmed workload allocates
    /// nothing, while a query that explores more of the graph than any before can still grow them. The matches are
    /// approximate; see the type's remarks.
    /// </remarks>
    public int Search(ReadOnlySpan<float> query, Span<HnswMatch<TValue>> destination)
    {
        ThrowIfAdding();
        ValidateVector(query, nameof(query));
        if (destination.IsEmpty || _count == 0)
            return 0;

        int current = _entryPoint;
        float currentDistance = Distance(query, current);
        for (int layer = _topLayer; layer > 0; layer--)
            GreedyDescend(query, ref current, ref currentDistance, layer);

        SearchLayer(query, current, currentDistance, Math.Max(_efSearch, destination.Length), 0);
        Span<Candidate> found = DrainResults();

        int written = Math.Min(found.Length, destination.Length);
        for (int i = 0; i < written; i++)
        {
            int id = found[i].Id;
            destination[i] = new HnswMatch<TValue>(id, found[i].Distance, _values[id]);
        }

        return written;
    }

    /// <summary>Finds the <paramref name="count"/> stored vectors nearest to <paramref name="query"/>.</summary>
    /// <param name="query">
    /// The query vector, of exactly <see cref="Dimension"/> components, each finite and at most
    /// <see cref="MaxMagnitude"/> in magnitude.
    /// </param>
    /// <param name="count">The number of neighbours to find. Must not be negative.</param>
    /// <returns>The matches, nearest first; shorter than <paramref name="count"/> when fewer are found.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="query"/> has the wrong length or a component that is not finite or too large.
    /// </exception>
    /// <exception cref="InvalidOperationException">The distance called this during an <see cref="Add"/>.</exception>
    public HnswMatch<TValue>[] Search(ReadOnlySpan<float> query, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var result = new HnswMatch<TValue>[Math.Min(count, _count)];
        int written = Search(query, result);
        Array.Resize(ref result, written);
        return result;
    }

    /// <summary>Removes every vector. The capacity is kept, and the next <see cref="Add"/> returns id 0.</summary>
    /// <exception cref="InvalidOperationException">The distance called this during an <see cref="Add"/>.</exception>
    /// <remarks>
    /// The level generator is reseeded, so re-adding the same vectors in the same order rebuilds the same graph.
    /// Clearing an empty index changes nothing and leaves live enumerators valid.
    /// </remarks>
    public void Clear()
    {
        ThrowIfAdding();
        if (_count == 0)
            return;

        if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
            Array.Clear(_values, 0, _count);
        Array.Clear(_upper, 0, _count);

        _count = 0;
        _entryPoint = -1;
        _topLayer = -1;
        _rng = new SplitMix64(_seed);
        _version++;
    }

    /// <summary>Returns an enumerator over the stored values, in id order.</summary>
    /// <returns>A struct enumerator over the values.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // ---- graph ---------------------------------------------------------------------------------------

    private void ThrowIfAdding()
    {
        if (_adding)
            throw new InvalidOperationException("The distance called back into the index that is adding a vector.");
    }

    // Chooses the new node's links on each layer it joins, and re-selects the full rows of the neighbours that must
    // link back. This makes every distance call of an add, and writes nothing that the graph can reach.
    private void SelectLinks(int id, int level)
    {
        _reselectedLength = 0;

        ReadOnlySpan<float> query = VectorOf(id);
        int current = _entryPoint;
        float currentDistance = Distance(query, current);
        for (int layer = _topLayer; layer > level; layer--)
            GreedyDescend(query, ref current, ref currentDistance, layer);

        for (int layer = Math.Min(level, _topLayer); layer >= 0; layer--)
        {
            SearchLayer(query, current, currentDistance, _efConstruction, layer);
            Span<Candidate> found = DrainResults();
            current = found[0].Id;
            currentDistance = found[0].Distance;

            Span<int> row = Links(id, layer);
            int linked = SelectNeighbors(found, _m, row[1..], topUpAll: false);

            // On the base layer, hang the new node from the spanning tree, and link to its parent even if the
            // selection passed it over; Link then links the parent back.
            if (layer == 0)
            {
                int parent = ChooseParent(found, id);
                _parent[id] = parent;
                if (!row.Slice(1, linked).Contains(parent))
                    row[++linked] = parent;
            }

            row[0] = linked;

            int maxLinks = layer == 0 ? _maxM0 : _m;
            for (int i = 1; i <= linked; i++)
            {
                if (Links(row[i], layer)[0] == maxLinks)
                    Reselect(row[i], id, layer, maxLinks);
            }
        }
    }

    // Links the neighbours SelectLinks chose back to the new node: appends it where a row has room, and otherwise
    // moves the re-selected row into place. Each neighbour appears once per layer, so a row that was full when it
    // was re-selected is the same row now.
    private void Link(int id, int level)
    {
        int next = 0;
        for (int layer = Math.Min(level, _topLayer); layer >= 0; layer--)
        {
            int maxLinks = layer == 0 ? _maxM0 : _m;
            ReadOnlySpan<int> own = Links(id, layer);
            for (int i = 1; i <= own[0]; i++)
            {
                Span<int> row = Links(own[i], layer);
                int linkCount = row[0];
                if (linkCount == maxLinks)
                {
                    _reselected.AsSpan(next, row.Length).CopyTo(row);
                    next += row.Length;
                }
                else
                {
                    row[linkCount + 1] = id;
                    row[0] = linkCount + 1;
                }
            }
        }

        _childCount[_parent[id]]++;
    }

    // Moves to whichever neighbour is nearer to the query until none is: the descent through the upper layers.
    private void GreedyDescend(ReadOnlySpan<float> query, ref int current, ref float currentDistance, int layer)
    {
        bool moved = true;
        while (moved)
        {
            moved = false;
            Span<int> row = Links(current, layer);
            int linkCount = row[0];
            for (int i = 1; i <= linkCount; i++)
            {
                int neighbor = row[i];
                float distance = Distance(query, neighbor);
                if (distance < currentDistance)
                {
                    current = neighbor;
                    currentDistance = distance;
                    moved = true;
                }
            }
        }
    }

    // Best-first search of one layer from an entry node, keeping the `width` nearest nodes found in the
    // results heap. It stops when the nearest unexpanded node is farther than the farthest kept result and the
    // results are full, since no node reached through it could then be kept either.
    private void SearchLayer(ReadOnlySpan<float> query, int entry, float entryDistance, int width, int layer)
    {
        ushort stamp = NextVisitStamp();
        _candidateCount = 0;
        _resultCount = 0;

        _visited[entry] = stamp;
        PushCandidate(new Candidate(entry, entryDistance));
        PushResult(new Candidate(entry, entryDistance));

        while (_candidateCount > 0)
        {
            Candidate nearest = PopCandidate();
            if (_resultCount == width && nearest.Distance > _results[0].Distance)
                break;

            Span<int> row = Links(nearest.Id, layer);
            int linkCount = row[0];
            for (int i = 1; i <= linkCount; i++)
            {
                int neighbor = row[i];
                if (_visited[neighbor] == stamp)
                    continue;
                _visited[neighbor] = stamp;

                float distance = Distance(query, neighbor);
                if (_resultCount < width || distance < _results[0].Distance)
                {
                    PushCandidate(new Candidate(neighbor, distance));
                    PushResult(new Candidate(neighbor, distance));
                    if (_resultCount > width)
                        PopResult();
                }
            }
        }
    }

    // Re-selects `node`'s full row on `layer` from its links plus `newId`, so a node's links stay diverse as the graph
    // grows. The re-selection tops the row back up, so exactly one of those links is dropped, and the new node may
    // be the one — unless it is a spanning-tree link. The new row is appended to _reselected, for Link to move in.
    private void Reselect(int node, int newId, int layer, int maxLinks)
    {
        ReadOnlySpan<int> links = Links(node, layer).Slice(1, maxLinks);
        ReadOnlySpan<float> origin = VectorOf(node);
        Span<Candidate> pool = _prune.AsSpan(0, maxLinks + 1);
        for (int i = 0; i < links.Length; i++)
            pool[i] = new Candidate(links[i], Distance(origin, links[i]));
        pool[maxLinks] = new Candidate(newId, Distance(origin, newId));
        pool.Sort(ByDistance);

        int end = _reselectedLength + maxLinks + 1;
        if (end > _reselected.Length)
            Array.Resize(ref _reselected, Math.Max(end, _reselected.Length * 2));

        Span<int> row = _reselected.AsSpan(_reselectedLength, maxLinks + 1);
        row[0] = SelectNeighbors(pool, maxLinks, row[1..], topUpAll: true);
        if (layer == 0)
            KeepTreeLink(pool, row, node);
        _reselectedLength = end;
    }

    // The new node's parent in the base layer's spanning tree: the nearest node the search found that has fewer
    // than M children, so a tree link is usually also a short one. If every node found is full, the node added
    // just before this one, which cannot have children yet. Either way the choice is O(EfConstruction), with no
    // walk down a full subtree. Capping children at M keeps a row's tree links (one parent, at most M children)
    // to at most M + 1 of its 2 * M slots, so a re-selection always has a link it may drop instead.
    private int ChooseParent(ReadOnlySpan<Candidate> found, int id)
    {
        for (int i = 0; i < found.Length; i++)
        {
            if (_childCount[found[i].Id] < _m)
                return found[i].Id;
        }

        return id - 1;
    }

    // If the one base-layer link a full-row re-selection dropped is a spanning-tree link, put it back in place
    // of the farthest kept link that is not one. `pool` is the sorted candidate list the selection ran over, so
    // the farthest is found there rather than in the row, which the top-up leaves out of distance order.
    private void KeepTreeLink(ReadOnlySpan<Candidate> pool, Span<int> row, int node)
    {
        // The selection marks what it keeps; of the limit + 1 candidates, exactly one is left unmarked.
        int last = pool.Length - 1;
        while (_passedOver[last] == Kept)
            last--;
        int dropped = pool[last].Id;
        if (!IsTreeLink(node, dropped))
            return;

        // Tree links take at most M + 1 of the 2 * M kept links, so a kept link that is not one exists.
        int evict = pool.Length - 1;
        while (_passedOver[evict] != Kept || IsTreeLink(node, pool[evict].Id))
            evict--;
        row[row.Slice(1, row[0]).IndexOf(pool[evict].Id) + 1] = dropped;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsTreeLink(int node, int target) => _parent[target] == node || _parent[node] == target;

    // The HNSW neighbour-selection heuristic, with a top-up. Walk the candidates nearest first and keep one only
    // if it is nearer to the base node than to every neighbour already kept, which spreads the links in
    // different directions. A candidate at distance zero from a kept neighbour is the same point again: it adds
    // no direction, so it is passed over too, but marked as a duplicate. Only SquaredEuclideanDistance puts an
    // exact copy at zero every time; CosineDistance and DotProductDistance can leave it a rounding error away.
    // Such a copy is then passed over as redundant, unless the base node is itself a copy: its copies sit as far
    // from it as from each other, so neither test fires, and they are all kept and fill its row. Then top the row
    // up to `limit` with the nearest of the passed-over candidates: every one of them when `topUpAll` is set,
    // otherwise only the duplicates. Writes the ids to `output` and returns how many; `sorted` must be in
    // ascending distance from the base node.
    //
    // The top-up keeps rows full: without it, re-selecting a full row can shrink it to its diverse core and drop
    // several links at once, thinning the graph (the spanning tree, not this, is what guarantees reachability);
    // with it, an overflowing row loses exactly one link. A new
    // node's own row is topped up only with duplicates: filling it with candidates the heuristic rejected for
    // pointing the same way costs measurable recall, while leaving a run of identical vectors one link each
    // makes them a long chain for a search to walk.
    private int SelectNeighbors(ReadOnlySpan<Candidate> sorted, int limit, Span<int> output, bool topUpAll)
    {
        if (sorted.Length <= limit)
        {
            for (int i = 0; i < sorted.Length; i++)
                output[i] = sorted[i].Id;
            return sorted.Length;
        }

        Span<byte> passedOver = _passedOver.AsSpan(0, sorted.Length);
        int kept = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            Candidate candidate = sorted[i];
            byte verdict = kept < limit ? Kept : Redundant;
            ReadOnlySpan<float> vector = VectorOf(candidate.Id);
            for (int j = 0; verdict == Kept && j < kept; j++)
            {
                float separation = Distance(vector, output[j]);
                if (separation == 0f)
                    verdict = Duplicate;
                else if (separation < candidate.Distance)
                    verdict = Redundant;
            }

            passedOver[i] = verdict;
            if (verdict == Kept)
                output[kept++] = candidate.Id;
        }

        byte lowest = topUpAll ? Redundant : Duplicate;
        for (int i = 0; kept < limit && i < sorted.Length; i++)
        {
            if (passedOver[i] >= lowest)
            {
                output[kept++] = sorted[i].Id;
                passedOver[i] = Kept;
            }
        }

        return kept;
    }

    // Pops the results heap into _drain in ascending distance and returns that span.
    private Span<Candidate> DrainResults()
    {
        int count = _resultCount;
        if (_drain.Length < count)
        {
            // _passedOver first: _drain's length is what records that both are long enough.
            int length = Math.Max(count, _drain.Length * 2);
            _passedOver = new byte[Math.Max(length, _prune.Length)];
            _drain = new Candidate[length];
        }

        for (int i = count - 1; i >= 0; i--)
            _drain[i] = PopResult();
        return _drain.AsSpan(0, count);
    }

    private int DrawLevel(ref SplitMix64 rng)
    {
        double uniform = 1.0 - rng.NextDouble(); // in (0, 1], so the logarithm is finite
        return Math.Min((int)(-Math.Log(uniform) * _levelMultiplier), MaxLayer);
    }

    private ushort NextVisitStamp()
    {
        if (++_visitStamp == 0)
        {
            // The stamp wrapped: stale stamps could now collide with new ones, so start over from a clean array.
            Array.Clear(_visited);
            _visitStamp = 1;
        }

        return _visitStamp;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<int> Links(int id, int layer) =>
        layer == 0
            ? _links0.AsSpan(id * _stride0, _stride0)
            : _upper[id].AsSpan((layer - 1) * _strideUpper, _strideUpper);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ReadOnlySpan<float> VectorOf(int id) =>
        MemoryMarshal.CreateReadOnlySpan(
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_vectors), (nint)id * _dimension), _dimension);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Distance(ReadOnlySpan<float> query, int id) => default(TDistance).Compute(query, VectorOf(id));

    // ---- heaps ---------------------------------------------------------------------------------------

    // _candidates is a min-heap on distance; _results is a max-heap on distance.
    private void PushCandidate(Candidate item)
    {
        if (_candidateCount == _candidates.Length)
            Array.Resize(ref _candidates, _candidates.Length * 2);

        Candidate[] heap = _candidates;
        int i = _candidateCount++;
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (heap[parent].Distance <= item.Distance)
                break;
            heap[i] = heap[parent];
            i = parent;
        }

        heap[i] = item;
    }

    private Candidate PopCandidate()
    {
        Candidate[] heap = _candidates;
        Candidate top = heap[0];
        Candidate last = heap[--_candidateCount];
        int count = _candidateCount;
        int i = 0;
        while (true)
        {
            int child = (2 * i) + 1;
            if (child >= count)
                break;
            if (child + 1 < count && heap[child + 1].Distance < heap[child].Distance)
                child++;
            if (last.Distance <= heap[child].Distance)
                break;
            heap[i] = heap[child];
            i = child;
        }

        heap[i] = last;
        return top;
    }

    private void PushResult(Candidate item)
    {
        if (_resultCount == _results.Length)
            Array.Resize(ref _results, _results.Length * 2);

        Candidate[] heap = _results;
        int i = _resultCount++;
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (heap[parent].Distance >= item.Distance)
                break;
            heap[i] = heap[parent];
            i = parent;
        }

        heap[i] = item;
    }

    private Candidate PopResult()
    {
        Candidate[] heap = _results;
        Candidate top = heap[0];
        Candidate last = heap[--_resultCount];
        int count = _resultCount;
        int i = 0;
        while (true)
        {
            int child = (2 * i) + 1;
            if (child >= count)
                break;
            if (child + 1 < count && heap[child + 1].Distance > heap[child].Distance)
                child++;
            if (last.Distance >= heap[child].Distance)
                break;
            heap[i] = heap[child];
            i = child;
        }

        heap[i] = last;
        return top;
    }

    // ---- storage -------------------------------------------------------------------------------------

    private void Resize(int capacity)
    {
        Array.Resize(ref _vectors, capacity * _dimension);
        Array.Resize(ref _values, capacity);
        Array.Resize(ref _links0, capacity * _stride0);
        Array.Resize(ref _upper, capacity);
        Array.Resize(ref _visited, capacity);
        Array.Resize(ref _parent, capacity);
        Array.Resize(ref _childCount, capacity);
        _capacity = capacity;
    }

    [ExcludeFromCodeCoverage(Justification =
        "The full branch needs more vectors than an array can index — gigabytes of storage before it is reached.")]
    private static int GrowCapacity(int capacity, int maxNodes)
    {
        if (capacity >= maxNodes)
            throw new InvalidOperationException($"The index cannot hold more than {maxNodes} vectors of this shape.");
        return (int)Math.Min(Math.Max(4L, capacity * 2L), maxNodes);
    }

    private void ValidateVector(ReadOnlySpan<float> vector, string paramName)
    {
        if (vector.Length != _dimension)
            throw new ArgumentException(
                $"The vector has {vector.Length} components; this index holds vectors of {_dimension}.", paramName);

        for (int i = 0; i < vector.Length; i++)
        {
            // Written so that NaN, which fails every comparison, is rejected too.
            if (!(MathF.Abs(vector[i]) <= MaxMagnitude))
                throw new ArgumentException(
                    $"Component {i} is {vector[i]}; every component must be finite and at most {MaxMagnitude} in magnitude.",
                    paramName);
        }
    }

    private void ThrowIfNotStored(int id, string paramName)
    {
        if ((uint)id >= (uint)_count)
            throw new ArgumentOutOfRangeException(paramName, id, "The id is not one this index has handed out.");
    }

    private readonly struct Candidate
    {
        public readonly int Id;
        public readonly float Distance;

        public Candidate(int id, float distance)
        {
            Id = id;
            Distance = distance;
        }
    }

    /// <summary>Enumerates the values of a <see cref="HnswIndex{TValue, TDistance}"/> in id order.</summary>
    public struct Enumerator : IEnumerator<TValue>
    {
        private readonly HnswIndex<TValue, TDistance> _index;
        private readonly int _version;
        private int _next;
        private TValue _current;

        internal Enumerator(HnswIndex<TValue, TDistance> index)
        {
            _index = index;
            _version = index._version;
            _next = 0;
            _current = default!;
        }

        /// <summary>Gets the value at the current position.</summary>
        public readonly TValue Current => _current;

        readonly object? IEnumerator.Current => _current;

        /// <summary>Advances to the next value.</summary>
        /// <returns><see langword="true"/> if there was a next value; otherwise <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">The index was modified after the enumerator was created.</exception>
        public bool MoveNext()
        {
            HnswIndex<TValue, TDistance> index = _index;
            if (_version != index._version)
                ThrowModified();

            if (_next < index._count)
            {
                _current = index._values[_next++];
                return true;
            }

            _current = default!;
            return false;
        }

        /// <summary>Returns the enumerator to its initial position.</summary>
        /// <exception cref="InvalidOperationException">The index was modified after the enumerator was created.</exception>
        public void Reset()
        {
            if (_version != _index._version)
                ThrowModified();
            _next = 0;
            _current = default!;
        }

        /// <summary>Releases nothing; the enumerator holds no resources.</summary>
        public readonly void Dispose()
        {
        }

        [DoesNotReturn]
        private static void ThrowModified() =>
            throw new InvalidOperationException("The index was modified after the enumerator was created.");
    }
}
