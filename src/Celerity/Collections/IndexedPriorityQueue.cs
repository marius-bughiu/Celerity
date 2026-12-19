using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// An <b>addressable (indexed) priority queue</b>: a binary min-heap that maps each element to its position
/// in the heap, so — unlike the BCL <see cref="PriorityQueue{TElement, TPriority}"/> — it can
/// <b>change an element's priority</b> (<see cref="Update"/> / decrease-key / increase-key) and
/// <b>remove an arbitrary element</b> (<see cref="Remove(TElement)"/>) in <c>O(log n)</c>, and answer
/// <see cref="Contains"/> / <see cref="TryGetPriority"/> in <c>O(1)</c>. Parameterized on a custom
/// <see cref="IHashProvider{T}"/> so the element hashing behind the index devirtualizes and inlines.
/// </summary>
/// <typeparam name="TElement">
/// The type of the queued elements. Each element is a key: it appears in the queue at most once, and equality
/// uses <see cref="EqualityComparer{T}.Default"/> (through the supplied <typeparamref name="THasher"/>).
/// </typeparam>
/// <typeparam name="TPriority">The type of the priorities ordered by <see cref="Comparer"/>.</typeparam>
/// <typeparam name="THasher">
/// The hasher used to compute element hashes for the internal element&#8594;handle index. Must be a value type
/// implementing <see cref="IHashProvider{T}"/> so the JIT can devirtualize and inline it.
/// </typeparam>
/// <remarks>
/// <para>
/// The BCL <see cref="PriorityQueue{TElement, TPriority}"/> is a plain binary heap with no handle to an
/// element already inside it: it exposes neither a priority update nor an arbitrary remove. The idiomatic
/// workaround is <b>lazy deletion</b> — re-enqueue the element with its new priority and skip stale copies
/// when they surface at the top — which lets the heap grow to <c>O(operations)</c> rather than
/// <c>O(distinct elements)</c> (a real cost on dense graphs) and still cannot answer "what is this element's
/// current priority?". <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> instead gives each
/// queued element a <b>handle</b>, a small integer that stays put while the element moves: a dogfooded
/// <see cref="CelerityDictionary{TKey, TValue, THasher}"/> maps the element to its handle, and a
/// handle&#8594;heap-slot table beside the parallel element / priority heap arrays says where it sits now. A
/// sift repoints that table, not the dictionary, so an element is located in <c>O(1)</c> and re-heapified in
/// place without being hashed again. The heap therefore holds exactly the live elements.
/// </para>
/// <para>
/// The documented BCL-beating workload is the <b>priority-relaxation loop at the heart of Dijkstra's
/// shortest paths, Prim's minimum spanning tree, A*, and discrete-event simulation</b>: seed the frontier,
/// then repeatedly <see cref="Update"/> (decrease-key) an element's priority and <see cref="Dequeue"/> the
/// current minimum. The addressable heap keeps its size at <c>O(distinct elements)</c> and updates a
/// priority in <c>O(log n)</c>, where the lazy-deletion substitute over a BCL
/// <see cref="PriorityQueue{TElement, TPriority}"/> grows the heap by one entry per relaxation and pays to
/// skip the stale ones. It pairs with <see cref="DisjointSet{T}"/> (union-find / Kruskal's MST) to cover the
/// graph-algorithm primitives the BCL omits.
/// </para>
/// <para>
/// It is a <b>min-heap</b> by default (<see cref="Comparer{T}.Default"/>): <see cref="Peek"/> and
/// <see cref="Dequeue"/> return the element with the smallest priority. Pass a custom
/// <see cref="IComparer{TPriority}"/> to invert the order (a max-heap) or to order by any other key. Because
/// each element is a key, <see cref="Enqueue"/> throws on a duplicate element; use <see cref="TryEnqueue"/>
/// or <see cref="EnqueueOrUpdate"/> when the element may already be queued. The out-of-band
/// <c>default(TElement)</c> / <c>null</c> element is handled by the dogfooded index exactly as in the rest of
/// the family. Only the dictionary calls the hasher, and every call makes all of its hasher calls before it
/// changes any element, priority or <see cref="Count"/>, so a hasher that throws leaves every element and
/// priority where it was. Likewise every call works out where each moving element comes to rest using the
/// priority comparer alone, before it moves any, so a comparer that throws leaves the queue as it was too.
/// This type is not thread-safe; concurrent callers must synchronize externally.
/// </para>
/// </remarks>
public sealed class IndexedPriorityQueue<TElement, TPriority, THasher>
    : IReadOnlyCollection<KeyValuePair<TElement, TPriority>>
    where THasher : struct, IHashProvider<TElement>
{
    private const int DefaultCapacity = 4;

    // Parallel heap arrays indexed by slot in [0, _count): _elements[i] is the element, _priorities[i] its
    // priority and _handles[i] its handle. The binary heap is 0-based: node i's children are 2i+1 and 2i+2,
    // its parent (i-1)/2.
    private TElement[] _elements;
    private TPriority[] _priorities;
    private int[] _handles;

    // Indexed by handle: a queued element's heap slot. A free handle's entry links the free list instead,
    // holding the next free handle or -1. All four arrays have the same length, the capacity.
    private int[] _positions;

    // Element -> its handle. Dogfoods CelerityDictionary so the element hash devirtualizes and the out-of-band
    // default(TElement)/null element is handled for free. A sift never touches it: the handle stays put while
    // the element moves, and _positions follows the move. Only TrimExcess replaces it, when it must renumber
    // the handles.
    private CelerityDictionary<TElement, int, THasher> _index;

    // The most recently freed handle, or -1. A new element reuses a freed handle before it takes a new one, so
    // with none free every handle below _count is in use and the next new one is _count.
    private int _freeHandle = -1;

    private readonly IComparer<TPriority> _comparer;
    private int _count;

    // Bumped on every observable mutation (enqueue, dequeue, update, remove, clear, and any capacity change
    // that reallocates the heap arrays) so active enumerators detect concurrent modification. An update bumps
    // it even when the element does not move, since its priority — observable via GetPriority — has changed.
    private int _version;

    /// <summary>Initializes a new, empty priority queue ordered by <see cref="Comparer{T}.Default"/>.</summary>
    public IndexedPriorityQueue()
        : this(0, null)
    {
    }

    /// <summary>
    /// Initializes a new, empty priority queue whose backing storage is pre-sized to hold at least
    /// <paramref name="capacity"/> elements before the first growth, ordered by <see cref="Comparer{T}.Default"/>.
    /// </summary>
    /// <param name="capacity">The initial capacity. Must be non-negative.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public IndexedPriorityQueue(int capacity)
        : this(capacity, null)
    {
    }

    /// <summary>
    /// Initializes a new, empty priority queue ordered by <paramref name="comparer"/>.
    /// </summary>
    /// <param name="comparer">
    /// The comparer used to order priorities, or <c>null</c> to use <see cref="Comparer{T}.Default"/>. Invert
    /// it (or supply any custom order) to build a max-heap.
    /// </param>
    public IndexedPriorityQueue(IComparer<TPriority>? comparer)
        : this(0, comparer)
    {
    }

    /// <summary>
    /// Initializes a new, empty priority queue pre-sized to hold at least <paramref name="capacity"/>
    /// elements and ordered by <paramref name="comparer"/>.
    /// </summary>
    /// <param name="capacity">The initial capacity. Must be non-negative.</param>
    /// <param name="comparer">
    /// The comparer used to order priorities, or <c>null</c> to use <see cref="Comparer{T}.Default"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is negative, or more than the element index's largest table
    /// (2<sup>30</sup> slots) can hold.
    /// </exception>
    public IndexedPriorityQueue(int capacity, IComparer<TPriority>? comparer)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be non-negative.");

        // Size the index for `capacity` entries in a single allocation. Passing `capacity` to the ctor would
        // size the table by NextPowerOfTwo(capacity), which is too small to hold that many entries under the
        // load factor — EnsureCapacity would then reallocate and rehash. Building it empty and sizing once via
        // EnsureCapacity does the entry-count-with-headroom math a single time. It runs first so a capacity
        // the index cannot hold (#570) throws before the heap arrays are allocated.
        _index = new CelerityDictionary<TElement, int, THasher>();
        if (capacity > 0)
            _index.EnsureCapacity(capacity);

        int initial = capacity == 0 ? 0 : Math.Max(capacity, DefaultCapacity);
        _elements = initial == 0 ? Array.Empty<TElement>() : new TElement[initial];
        _priorities = initial == 0 ? Array.Empty<TPriority>() : new TPriority[initial];
        _handles = initial == 0 ? Array.Empty<int>() : new int[initial];
        _positions = initial == 0 ? Array.Empty<int>() : new int[initial];
        _comparer = comparer ?? Comparer<TPriority>.Default;
    }

    /// <summary>
    /// Initializes a new priority queue seeded with the given element/priority pairs, ordered by
    /// <see cref="Comparer{T}.Default"/>. A duplicate element keeps its last-seen priority (the seeding is an
    /// upsert, matching <see cref="EnqueueOrUpdate"/>).
    /// </summary>
    /// <param name="items">The element/priority pairs to seed the queue with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <c>null</c>.</exception>
    public IndexedPriorityQueue(IEnumerable<KeyValuePair<TElement, TPriority>> items)
        : this(items, null)
    {
    }

    /// <summary>
    /// Initializes a new priority queue seeded with the given element/priority pairs, ordered by
    /// <paramref name="comparer"/>. A duplicate element keeps its last-seen priority.
    /// </summary>
    /// <param name="items">The element/priority pairs to seed the queue with.</param>
    /// <param name="comparer">
    /// The comparer used to order priorities, or <c>null</c> to use <see cref="Comparer{T}.Default"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <c>null</c>.</exception>
    public IndexedPriorityQueue(IEnumerable<KeyValuePair<TElement, TPriority>> items, IComparer<TPriority>? comparer)
        : this(items is ICollection<KeyValuePair<TElement, TPriority>> c ? c.Count : 0, comparer)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (KeyValuePair<TElement, TPriority> pair in items)
            EnqueueOrUpdate(pair.Key, pair.Value);
    }

    /// <summary>Gets the number of elements currently in the queue.</summary>
    public int Count => _count;

    /// <summary>Gets the number of elements the queue can hold before its backing storage must grow.</summary>
    public int Capacity => _elements.Length;

    /// <summary>Gets the comparer used to order priorities.</summary>
    public IComparer<TPriority> Comparer => _comparer;

    /// <summary>
    /// Adds <paramref name="element"/> with the given <paramref name="priority"/>.
    /// </summary>
    /// <param name="element">The element to enqueue. Must not already be present.</param>
    /// <param name="priority">The priority to associate with <paramref name="element"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="element"/> is already in the queue.</exception>
    public void Enqueue(TElement element, TPriority priority)
    {
        if (!TryEnqueue(element, priority))
            throw new ArgumentException("An element with the same value is already in the queue.", nameof(element));
    }

    /// <summary>
    /// Attempts to add <paramref name="element"/> with the given <paramref name="priority"/>.
    /// </summary>
    /// <param name="element">The element to enqueue.</param>
    /// <param name="priority">The priority to associate with <paramref name="element"/>.</param>
    /// <returns>
    /// <c>true</c> if the element was added; <c>false</c> if it was already present (the queue is unchanged).
    /// </returns>
    public bool TryEnqueue(TElement element, TPriority priority)
    {
        int handle;
        int target;
        if (_count == _elements.Length)
        {
            // Grow before the index learns the element, so a failed allocation cannot leave it indexed but not
            // queued; look for a duplicate first, so refusing one does not grow the queue; and find the new
            // leaf's resting slot before growing, so a comparer that throws does not grow it either.
            if (_index.ContainsKey(element))
                return false;

            target = PlanClimb(_count, priority);
            Grow();
            handle = NextHandle();
            _index.Add(element, handle);
        }
        else
        {
            // Refuse a duplicate before any comparison, then plan; a comparer that throws makes the index
            // forget the element again.
            handle = NextHandle();
            if (!_index.TryAdd(element, handle))
                return false;

            target = PlanClimbOrForget(element, priority);
        }

        Append(handle, element, priority, target);
        return true;
    }

    /// <summary>
    /// Adds <paramref name="element"/> with the given <paramref name="priority"/> if it is absent, or changes
    /// its priority if it is already present. The element's queue position is restored either way.
    /// </summary>
    /// <param name="element">The element to enqueue or update.</param>
    /// <param name="priority">The priority to associate with <paramref name="element"/>.</param>
    /// <returns>
    /// <c>true</c> if the element was newly added; <c>false</c> if an existing element's priority was updated.
    /// </returns>
    public bool EnqueueOrUpdate(TElement element, TPriority priority)
    {
        if (_index.TryGetValue(element, out int handle))
        {
            UpdateAt(_positions[handle], priority);
            return false;
        }

        // Known absent: find its resting slot, grow, as TryEnqueue does, then file it under a handle.
        int target = PlanClimb(_count, priority);
        if (_count == _elements.Length)
            Grow();

        handle = NextHandle();
        _index.Add(element, handle);
        Append(handle, element, priority, target);
        return true;
    }

    /// <summary>Returns the element with the minimum priority without removing it.</summary>
    /// <returns>The minimum-priority element.</returns>
    /// <exception cref="InvalidOperationException">The queue is empty.</exception>
    public TElement Peek()
    {
        if (_count == 0)
            throw new InvalidOperationException("The priority queue is empty.");

        return _elements[0];
    }

    /// <summary>
    /// Attempts to read the element with the minimum priority without removing it.
    /// </summary>
    /// <param name="element">When this method returns <c>true</c>, the minimum-priority element; otherwise <c>default</c>.</param>
    /// <param name="priority">When this method returns <c>true</c>, that element's priority; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if the queue was non-empty; otherwise <c>false</c>.</returns>
    public bool TryPeek(out TElement element, out TPriority priority)
    {
        if (_count == 0)
        {
            element = default!;
            priority = default!;
            return false;
        }

        element = _elements[0];
        priority = _priorities[0];
        return true;
    }

    /// <summary>Removes and returns the element with the minimum priority.</summary>
    /// <returns>The minimum-priority element.</returns>
    /// <exception cref="InvalidOperationException">The queue is empty.</exception>
    public TElement Dequeue()
    {
        if (_count == 0)
            throw new InvalidOperationException("The priority queue is empty.");

        TElement element = _elements[0];
        RemoveRoot(element);
        return element;
    }

    /// <summary>
    /// Attempts to remove and return the element with the minimum priority.
    /// </summary>
    /// <param name="element">When this method returns <c>true</c>, the removed minimum-priority element; otherwise <c>default</c>.</param>
    /// <param name="priority">When this method returns <c>true</c>, that element's priority; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if an element was dequeued; <c>false</c> if the queue was empty.</returns>
    public bool TryDequeue(out TElement element, out TPriority priority)
    {
        if (_count == 0)
        {
            element = default!;
            priority = default!;
            return false;
        }

        element = _elements[0];
        priority = _priorities[0];
        RemoveRoot(element);
        return true;
    }

    /// <summary>Determines whether <paramref name="element"/> is currently in the queue.</summary>
    /// <param name="element">The element to locate.</param>
    /// <returns><c>true</c> if the element is present; otherwise <c>false</c>.</returns>
    public bool Contains(TElement element) => _index.ContainsKey(element);

    /// <summary>Returns the current priority of <paramref name="element"/>.</summary>
    /// <param name="element">The element whose priority to return.</param>
    /// <returns>The priority currently associated with <paramref name="element"/>.</returns>
    /// <exception cref="KeyNotFoundException"><paramref name="element"/> is not present.</exception>
    public TPriority GetPriority(TElement element)
    {
        if (!_index.TryGetValue(element, out int handle))
            throw new KeyNotFoundException("The element is not present in the priority queue.");

        return _priorities[_positions[handle]];
    }

    /// <summary>
    /// Attempts to read the current priority of <paramref name="element"/> without removing it.
    /// </summary>
    /// <param name="element">The element whose priority to read.</param>
    /// <param name="priority">When this method returns <c>true</c>, the element's priority; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if the element is present; otherwise <c>false</c>.</returns>
    public bool TryGetPriority(TElement element, out TPriority priority)
    {
        if (!_index.TryGetValue(element, out int handle))
        {
            priority = default!;
            return false;
        }

        priority = _priorities[_positions[handle]];
        return true;
    }

    /// <summary>
    /// Changes the priority of <paramref name="element"/> and restores its position in the queue. Handles
    /// both a decrease-key and an increase-key in <c>O(log n)</c>.
    /// </summary>
    /// <param name="element">The element whose priority to change. Must be present.</param>
    /// <param name="priority">The new priority.</param>
    /// <exception cref="KeyNotFoundException"><paramref name="element"/> is not present.</exception>
    public void Update(TElement element, TPriority priority)
    {
        if (!_index.TryGetValue(element, out int handle))
            throw new KeyNotFoundException("The element is not present in the priority queue.");

        UpdateAt(_positions[handle], priority);
    }

    /// <summary>
    /// Attempts to change the priority of <paramref name="element"/> and restore its position in the queue.
    /// </summary>
    /// <param name="element">The element whose priority to change.</param>
    /// <param name="priority">The new priority.</param>
    /// <returns><c>true</c> if the element was present and updated; otherwise <c>false</c>.</returns>
    public bool TryUpdate(TElement element, TPriority priority)
    {
        if (!_index.TryGetValue(element, out int handle))
            return false;

        UpdateAt(_positions[handle], priority);
        return true;
    }

    /// <summary>Removes <paramref name="element"/> from the queue, wherever it sits in the heap.</summary>
    /// <param name="element">The element to remove.</param>
    /// <returns><c>true</c> if the element was present and removed; otherwise <c>false</c>.</returns>
    public bool Remove(TElement element) => Remove(element, out _);

    /// <summary>
    /// Removes <paramref name="element"/> from the queue and returns its priority.
    /// </summary>
    /// <param name="element">The element to remove.</param>
    /// <param name="priority">
    /// When this method returns <c>true</c>, the priority the element had before removal; otherwise <c>default</c>.
    /// </param>
    /// <returns><c>true</c> if the element was present and removed; otherwise <c>false</c>.</returns>
    public bool Remove(TElement element, out TPriority priority)
    {
        if (!_index.TryFindForRemoval(element, out int entry, out int handle))
        {
            priority = default!;
            return false;
        }

        int slot = _positions[handle];
        priority = _priorities[slot];

        // Plan before the index forgets the element, so a comparer that throws leaves both as they were; the
        // removal then reuses the lookup above instead of hashing the element again.
        Placement placement = PlanRemoval(slot);
        _index.RemoveFound(entry);
        RemoveAt(slot, placement);
        _version++;
        return true;
    }

    /// <summary>Removes all elements. The backing storage is retained.</summary>
    public void Clear()
    {
        // Once the queue is empty every handle is free, so new elements can number theirs from 0 again. Forget the
        // free list even when there is nothing to remove: it is never observable, so this needs no version bump.
        _freeHandle = -1;
        if (_count == 0)
            return;

        if (System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            Array.Clear(_elements, 0, _count);
        if (System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<TPriority>())
            Array.Clear(_priorities, 0, _count);

        _index.Clear();
        _count = 0;
        _version++;
    }

    /// <summary>
    /// Ensures the queue can hold at least <paramref name="capacity"/> elements without growing, and returns
    /// the resulting capacity.
    /// </summary>
    /// <param name="capacity">The minimum capacity to ensure. Must be non-negative.</param>
    /// <returns>The queue's capacity after the call (at least <paramref name="capacity"/>).</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is negative, or more than the element index's largest table
    /// (2<sup>30</sup> slots) can hold. The queue is left unchanged.
    /// </exception>
    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be non-negative.");

        if (_elements.Length < capacity)
        {
            // The index first: if it rejects the capacity (#570), or the hasher throws while it rehashes, the
            // heap arrays are still untouched.
            _index.EnsureCapacity(capacity);
            Resize(capacity);
            _version++;
        }

        return _elements.Length;
    }

    /// <summary>
    /// Shrinks the backing storage to fit the current element count, releasing unused capacity.
    /// </summary>
    /// <remarks>
    /// If the queue has held more elements than it does now since it was last cleared or trimmed, the trim
    /// renumbers the elements' handles, which rebuilds the element index and hashes every element once.
    /// Otherwise it keeps the handles, and hashes the elements again only if the element index shrinks.
    /// </remarks>
    public void TrimExcess()
    {
        if (_elements.Length == _count)
            return;

        if (_freeHandle < 0)
        {
            // No handle is free, so the queued elements hold exactly the handles 0.._count-1 and every array
            // can be cut to _count as it stands. The index trims first: it rehashes, if it needs to at all,
            // into a table it builds off to the side, so a hasher that throws there leaves the queue as it was.
            _index.TrimExcess();
            Resize(_count);
            _version++;
            return;
        }

        // Some handle is free, so an element may hold one at _count or above: renumber every element's handle
        // to its heap slot, so the handles fit the shorter arrays. The new index and arrays are all built
        // before any old one is replaced: if the hasher throws while the index fills, or an allocation fails,
        // the queue keeps what it had.
        var index = new CelerityDictionary<TElement, int, THasher>(0);
        index.TrimExcess(_count);
        for (int slot = 0; slot < _count; slot++)
            index.Add(_elements[slot], slot);

        TElement[] elements = _elements.AsSpan(0, _count).ToArray();
        TPriority[] priorities = _priorities.AsSpan(0, _count).ToArray();
        int[] handles = new int[_count];
        int[] positions = new int[_count];
        for (int slot = 0; slot < _count; slot++)
        {
            handles[slot] = slot;
            positions[slot] = slot;
        }

        _elements = elements;
        _priorities = priorities;
        _handles = handles;
        _positions = positions;
        _index = index;
        _freeHandle = -1;
        _version++;
    }

    /// <summary>
    /// Returns an allocation-free struct enumerator over the queue's element/priority pairs in <b>heap
    /// order</b>, which is <b>not</b> priority order. To visit elements by priority, dequeue them (which
    /// empties the queue) or copy the pairs out and sort them.
    /// </summary>
    /// <returns>A struct enumerator over the element/priority pairs.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<TElement, TPriority>> IEnumerable<KeyValuePair<TElement, TPriority>>.GetEnumerator()
        => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // ---- internals ---------------------------------------------------------------------------------
    //
    // Only RemoveRoot below calls the hasher. Each public call makes all of its hasher calls, through the
    // index, before it changes any element, priority or _count; and an index add or remove that throws leaves
    // the index's contents as they were (#720). So a hasher that throws cannot leave the two out of step (#718).
    //
    // The comparer is called only by the Plan* methods, which write nothing: every sift is planned in full
    // first and then carried out by Place, which calls neither. So a comparer that throws leaves the heap as
    // it was too (#729). Each call plans before it tells the index to forget an element. TryEnqueue on a queue
    // with room is the one call that plans after the index learns its element, so that a duplicate is refused
    // without a comparison; if the comparer throws there, the index forgets the element again.

    // The handle the next new element takes: the most recently freed one, else the next never-used one.
    private int NextHandle() => _freeHandle < 0 ? _count : _freeHandle;

    // Files an element the index has just accepted under `handle` (NextHandle's answer) as a fresh leaf and
    // moves it up to `target`, the slot PlanClimb chose for it. The caller has already grown the arrays if they
    // were full.
    private void Append(int handle, TElement element, TPriority priority, int target)
    {
        if (handle == _freeHandle)
            _freeHandle = _positions[handle];

        int slot = _count;
        _count = slot + 1;
        Place(slot, new Placement(target, 0, 0), element, priority, handle);
        _version++;
    }

    // Changes the priority at a known slot and re-heapifies from there. Setting a priority is an observable
    // mutation (even when the element does not move), so this always bumps _version to invalidate enumerators.
    private void UpdateAt(int slot, TPriority priority)
    {
        Placement placement = PlanSift(slot, _count, priority);
        Place(slot, placement, _elements[slot], priority, _handles[slot]);
        _version++;
    }

    // Removes the root, the element Dequeue is returning: plan where the last element lands when it takes the
    // root's place, then drop the root from the index (the only hasher call), then move. A comparer or a hasher
    // that throws leaves the queue as it was.
    private void RemoveRoot(TElement element)
    {
        Placement placement = PlanRemoval(0);
        _index.Remove(element);
        RemoveAt(0, placement);
        _version++;
    }

    // Plans the removal of the element at slot: where the last heap element, which takes its place, comes to
    // rest. Calls only the comparer and changes nothing.
    private Placement PlanRemoval(int slot)
    {
        int last = _count - 1;
        return slot == last ? new Placement(slot, 0, 0) : PlanSift(slot, last, _priorities[last]);
    }

    // Removes the element occupying slot, which the caller has already dropped from the index, carrying out the
    // plan PlanRemoval made for it: free its handle, move the last heap element into the gap along the planned
    // path, and drop the tail. Calls neither the comparer nor the hasher. Caller bumps _version.
    private void RemoveAt(int slot, Placement placement)
    {
        int handle = _handles[slot];
        _positions[handle] = _freeHandle;
        _freeHandle = handle;

        int last = --_count;
        if (slot != last)
            Place(slot, placement, _elements[last], _priorities[last], _handles[last]);

        ClearSlot(last);
    }

    // Where an entry comes to rest after a sift that starts at slot: up to Target, or, when it does not climb,
    // down Depth levels taking the right child at level i when bit i of Path is set. A heap holds fewer than
    // 2^31 entries, so it is at most 31 levels deep and the path fits in 32 bits.
    private readonly struct Placement(int target, int depth, uint path)
    {
        public readonly int Target = target;
        public readonly int Depth = depth;
        public readonly uint Path = path;
    }

    // Plans the sift of `priority` from slot in a heap of `count` entries, slot's own entry aside: up while it
    // orders before its parent, otherwise down while a child orders before it. Calls only the comparer, with
    // the same arguments in the same order the old in-place sift did, and writes nothing; so a comparer that
    // throws leaves the heap as it was.
    private Placement PlanSift(int slot, int count, TPriority priority)
    {
        int target = PlanClimb(slot, priority);
        if (target != slot)
            return new Placement(target, 0, 0);

        int depth = 0;
        uint path = 0;
        while (true)
        {
            int left = (slot << 1) + 1;
            if (left >= count)
                break;

            int child = left;
            int right = left + 1;
            if (right < count && Less(right, left))
                child = right;

            if (_comparer.Compare(_priorities[child], priority) >= 0)
                break;

            path |= (uint)(child - left) << depth;
            depth++;
            slot = child;
        }

        return new Placement(target, depth, path);
    }

    // PlanClimb for a new element the index has just accepted: if the comparer throws, the index forgets the
    // element again, so the queue is as it was. The try lives here rather than in TryEnqueue.
    private int PlanClimbOrForget(TElement element, TPriority priority)
    {
        try
        {
            return PlanClimb(_count, priority);
        }
        catch
        {
            _index.Remove(element);
            throw;
        }
    }

    // The slot an entry with `priority` placed at slot climbs to: the highest ancestor position it orders
    // before, or slot itself. Calls only the comparer.
    private int PlanClimb(int slot, TPriority priority)
    {
        while (slot > 0)
        {
            int parent = Parent(slot);
            if (_comparer.Compare(priority, _priorities[parent]) >= 0)
                break;

            slot = parent;
        }

        return slot;
    }

    // Carries out a plan: shifts each entry on the path from slot to the resting place one step toward slot,
    // then writes the given entry at the resting place. Overwrites slot's entry; calls nothing outside the
    // queue, so it cannot fail part-way.
    private void Place(int slot, Placement placement, TElement element, TPriority priority, int handle)
    {
        int target = placement.Target;
        while (slot > target)
        {
            int parent = Parent(slot);
            MoveInto(slot, parent);
            slot = parent;
        }

        uint path = placement.Path;
        for (int level = placement.Depth; level > 0; level--)
        {
            int child = (slot << 1) + 1 + (int)(path & 1);
            MoveInto(slot, child);
            slot = child;
            path >>= 1;
        }

        _elements[slot] = element;
        _priorities[slot] = priority;
        _handles[slot] = handle;
        _positions[handle] = slot;
    }

    private static int Parent(int slot) => (slot - 1) >> 1;

    // True when the priority at slot a orders before the priority at slot b under the comparer.
    private bool Less(int a, int b) => _comparer.Compare(_priorities[a], _priorities[b]) < 0;

    // Copies the element at slot `from` into slot `to` and repoints its handle. Does not touch `from`.
    private void MoveInto(int to, int from)
    {
        _elements[to] = _elements[from];
        _priorities[to] = _priorities[from];
        int handle = _handles[from];
        _handles[to] = handle;
        _positions[handle] = to;
    }

    // Clears reference-bearing storage in a slot so a removed element/priority is not pinned by the array.
    private void ClearSlot(int slot)
    {
        if (System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            _elements[slot] = default!;
        if (System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<TPriority>())
            _priorities[slot] = default!;
    }

    private void Grow()
    {
        // Double the capacity, but clamp to Array.MaxLength and guard the int overflow that a naive `* 2`
        // would hit once the queue passes ~1 billion elements (the doubled value wraps negative). Throw
        // rather than silently corrupt if the queue is already at the array ceiling.
        int current = _elements.Length;
        int newCapacity = current == 0 ? DefaultCapacity : current * 2;
        newCapacity = ClampGrowth(newCapacity, current);

        // The enqueue that grows the queue can still be refused after this, by a hasher that throws inside the
        // index's add, so the reallocation bumps _version itself rather than leaving it to the enqueue.
        Resize(newCapacity);
        _version++;
    }

    // The growth ceiling, split out because neither arm is reachable from the public API. Grow() runs only
    // from an enqueue of an element absent from _index, and only when _count == _elements.Length, so the clamp
    // needs 2^30 *live* entries; EnsureCapacity() calls Resize() directly and cannot pre-inflate the array into
    // it. Duplicates cannot pad the count either: TElement must supply 2^30 distinct values, forcing _elements
    // past the 2 GiB single-object array limit. The throw needs _elements.Length == _count == Array.MaxLength,
    // which is strictly harder still. No test runner can reach either, at any memory size. Both are kept
    // because they are the only thing between a saturated queue and a silently negative capacity.
    [ExcludeFromCodeCoverage(Justification = "Unreachable: needs 2^30 live entries with distinct elements, " +
        "which exceeds the 2 GiB single-object array limit regardless of available memory.")]
    private static int ClampGrowth(int newCapacity, int current)
    {
        if ((uint)newCapacity > (uint)Array.MaxLength)
            newCapacity = Array.MaxLength;
        if (newCapacity <= current)
            throw new InvalidOperationException("The priority queue has reached its maximum capacity.");

        return newCapacity;
    }

    // Reallocates all four arrays at newCapacity. Every new array is allocated before any old one is replaced,
    // so a failed allocation leaves the queue as it was. Every handle in use, queued or free, must be below
    // newCapacity: growing keeps them all, and TrimExcess shrinks here only when none is free, when the
    // queued elements hold exactly the handles below _count.
    private void Resize(int newCapacity)
    {
        var elements = new TElement[newCapacity];
        var priorities = new TPriority[newCapacity];
        var handles = new int[newCapacity];
        var positions = new int[newCapacity];

        _elements.AsSpan(0, _count).CopyTo(elements);
        _priorities.AsSpan(0, _count).CopyTo(priorities);
        _handles.AsSpan(0, _count).CopyTo(handles);
        _positions.AsSpan(0, Math.Min(_positions.Length, newCapacity)).CopyTo(positions);

        _elements = elements;
        _priorities = priorities;
        _handles = handles;
        _positions = positions;
    }

    /// <summary>
    /// A struct enumerator over an <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/>'s
    /// element/priority pairs in heap order (not priority order). Because it is a struct, iterating it via
    /// <c>foreach</c> avoids the allocation a compiler-generated <c>IEnumerator&lt;T&gt;</c> would incur.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<TElement, TPriority>>
    {
        private readonly IndexedPriorityQueue<TElement, TPriority, THasher> _queue;
        private readonly int _version;
        private int _index;
        private KeyValuePair<TElement, TPriority> _current;

        internal Enumerator(IndexedPriorityQueue<TElement, TPriority, THasher> queue)
        {
            _queue = queue;
            _version = queue._version;
            _index = 0;
            _current = default;
        }

        /// <summary>Gets the element/priority pair at the current position of the enumerator.</summary>
        public readonly KeyValuePair<TElement, TPriority> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Advances the enumerator to the next element/priority pair.</summary>
        /// <returns><c>true</c> if there is a next pair; otherwise <c>false</c>.</returns>
        /// <exception cref="InvalidOperationException">The queue was modified during enumeration.</exception>
        public bool MoveNext()
        {
            if (_version != _queue._version)
                throw new InvalidOperationException("The priority queue was modified during enumeration.");

            if (_index < _queue._count)
            {
                _current = new KeyValuePair<TElement, TPriority>(_queue._elements[_index], _queue._priorities[_index]);
                _index++;
                return true;
            }

            _current = default;
            return false;
        }

        /// <summary>Resets the enumerator to before the first pair.</summary>
        /// <exception cref="InvalidOperationException">The queue was modified during enumeration.</exception>
        public void Reset()
        {
            if (_version != _queue._version)
                throw new InvalidOperationException("The priority queue was modified during enumeration.");

            _index = 0;
            _current = default;
        }

        /// <summary>Releases resources used by the enumerator. This is a no-op.</summary>
        public readonly void Dispose()
        {
        }
    }
}
