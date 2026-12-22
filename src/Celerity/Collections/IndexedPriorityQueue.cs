using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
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
/// The built-in numeric types, dates and enums in their default order cannot throw, so those queues compare and move
/// in one pass.
/// Neither the comparer, the hasher nor an element's <c>Equals</c> may modify the queue that is calling it: if one
/// does, the call throws <see cref="InvalidOperationException"/> and makes no change of its own.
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

    // Null stands for Comparer<TPriority>.Default where that comparer can neither throw nor change the queue. Such a
    // queue needs no plan before it moves entries: it sifts in one pass.
    private readonly IComparer<TPriority>? _comparer;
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
        comparer ??= Comparer<TPriority>.Default;
        _comparer = DefaultComparerCannotThrow && ReferenceEquals(comparer, Comparer<TPriority>.Default) ? null : comparer;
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
    public IComparer<TPriority> Comparer => _comparer ?? Comparer<TPriority>.Default;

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
        // A duplicate is refused before any comparison.
        if (!TryFindForInsertion(element, out int entry, out _))
            return false;

        Append(entry, element, priority);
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
        if (!TryFindForInsertion(element, out int entry, out int handle))
        {
            UpdateAt(_positions[handle], priority);
            return false;
        }

        Append(entry, element, priority);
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
    public bool Contains(TElement element)
    {
        // TryFind without the entry, which nobody needs here. ContainsKey does not check that the index stayed the same,
        // and a removal that the hasher breaks off moves entries without changing the queue's version. Hence the stamp.
        long stamp = Stamp();
        bool found = _index.ContainsKey(element);
        if (stamp != Stamp())
            ThrowModified();

        return found;
    }

    /// <summary>Returns the current priority of <paramref name="element"/>.</summary>
    /// <param name="element">The element whose priority to return.</param>
    /// <returns>The priority currently associated with <paramref name="element"/>.</returns>
    /// <exception cref="KeyNotFoundException"><paramref name="element"/> is not present.</exception>
    public TPriority GetPriority(TElement element)
    {
        if (!TryFind(element, out _, out int handle))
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
        if (!TryFind(element, out _, out int handle))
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
        if (!TryFind(element, out _, out int handle))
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
        if (!TryFind(element, out _, out int handle))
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
        if (!TryFind(element, out int entry, out int handle))
        {
            priority = default!;
            return false;
        }

        int slot = _positions[handle];
        priority = _priorities[slot];
        RemoveAt(slot, isIndexed: true, entry);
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

        if (RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            Array.Clear(_elements, 0, _count);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TPriority>())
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
            int version = _version;
            _index.EnsureCapacity(capacity);
            if (version != _version)
                ThrowModified();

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
        int version = _version;
        if (_freeHandle < 0)
        {
            // No handle is free, so the queued elements hold exactly the handles 0.._count-1 and every array
            // can be cut to _count as it stands. The index trims first: it rehashes, if it needs to at all,
            // into a table it builds off to the side, so a hasher that throws there leaves the queue as it was.
            // It trims even if the arrays fit: a small queue has a larger index than it needs from the start, and
            // an enqueue that the comparer refused may have grown it.
            _index.TrimExcess();
            if (version != _version)
                ThrowModified();

            if (_elements.Length != _count)
            {
                Resize(_count);
                _version++;
            }

            return;
        }

        // Some handle is free, so an element may hold one at _count or above: renumber every element's handle
        // to its heap slot, so the handles fit the shorter arrays. The new index and arrays are all built
        // before any old one is replaced: if the hasher throws while the index fills, or an allocation fails,
        // the queue keeps what it had.
        int count = _count;
        var index = new CelerityDictionary<TElement, int, THasher>(0);
        index.TrimExcess(count);
        for (int slot = 0; slot < count && version == _version; slot++)
            index.Add(_elements[slot], slot);

        if (version != _version)
            ThrowModified();

        TElement[] elements = _elements.AsSpan(0, count).ToArray();
        TPriority[] priorities = _priorities.AsSpan(0, count).ToArray();
        int[] handles = new int[count];
        int[] positions = new int[count];
        for (int slot = 0; slot < count; slot++)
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
    // Each public call runs all of its user code before it changes any element, priority or _count: the hasher and
    // the elements' Equals inside the index (TryFind, TryFindForInsertion, and PrepareRemoval, which hashes a removed
    // element's neighbours), and the comparer inside Plan, which writes nothing. The rest only copies: Grow, the
    // index's InsertFound and RemoveFound, and Place. So a hasher (#718) or a comparer (#729) that throws leaves the
    // queue as it was, and the heap and the index in step. Without a comparer that could throw there is nothing to
    // plan: Sift then compares while it copies.
    //
    // User code can also change this queue instead of throwing. What a call has worked out does not fit the queue any
    // more then, and an index entry it found may lie outside the index's arrays, which are used unchecked. So every
    // step that runs user code makes sure afterwards that nothing changed, and throws otherwise.

    // Finds a queued element's index entry and its handle.
    private bool TryFind(TElement element, out int entry, out int handle)
    {
        int version = _version;
        bool found = _index.TryFind(element, out entry, out handle);
        if (version != _version)
            ThrowModified();

        return found;
    }

    // Finds the vacant index entry for a new element, or returns false with the handle of a queued one.
    private bool TryFindForInsertion(TElement element, out int entry, out int handle)
    {
        int version = _version;
        bool isNew = _index.TryFindForInsertion(element, out entry, out handle);
        if (version != _version)
            ThrowModified();

        return isNew;
    }

    // Adds an element the index does not hold, given the vacant index entry found for it. Finds the new leaf's resting
    // slot first, so a comparer that throws changes nothing; then grows, before the index learns the element, so a
    // failed allocation cannot leave it indexed but not queued.
    private void Append(int entry, TElement element, TPriority priority)
    {
        int slot = _count;
        int target = Plan(slot, priority, slot);
        if (slot == _elements.Length)
            Grow();

        // Take the most recently freed handle, else the next never-used one.
        int handle = _freeHandle;
        if (handle < 0)
            handle = slot;
        else
            _freeHandle = _positions[handle];

        _index.InsertFound(entry, element, handle);
        _count = slot + 1;
        Settle(slot, target, element, priority, handle);
        _version++;
    }

    // Changes the priority at a slot and re-heapifies from there. Setting a priority is an observable mutation (even
    // when the element does not move), so this always bumps _version to invalidate enumerators.
    private void UpdateAt(int slot, TPriority priority)
    {
        int target = Plan(slot, priority, _count);
        Settle(slot, target, _elements[slot], priority, _handles[slot]);
        _version++;
    }

    // Removes the root, the element Dequeue is returning. An element whose hash changed while it was queued has no
    // index entry to find; it is still the root, so it is dequeued all the same.
    private void RemoveRoot(TElement element)
    {
        bool isIndexed = TryFind(element, out int entry, out _);
        RemoveAt(0, isIndexed, entry);
    }

    // Removes the element at slot, given the index entry just found for it, if it has one. Plans where the last heap
    // entry lands when it takes the slot over, then lets the index close the gap the element will leave there. Only
    // then drops the element from both and frees its handle.
    private void RemoveAt(int slot, bool isIndexed, int entry)
    {
        int last = _count - 1;
        int target = slot == last ? slot : Plan(slot, _priorities[last], last);
        if (isIndexed)
        {
            int version = _version;
            entry = _index.PrepareRemoval(entry);
            if (version != _version)
                ThrowModified();

            _index.RemoveFound(entry);
        }

        int handle = _handles[slot];
        _positions[handle] = _freeHandle;
        _freeHandle = handle;
        _count = last;
        if (slot != last)
            Settle(slot, target, _elements[last], _priorities[last], _handles[last]);

        ClearSlot(last);
        _version++;
    }

    // Changes whenever the queue or its index does. The index counts separately because an enqueue the comparer
    // refuses can have grown the index and changed nothing else.
    private long Stamp() => ((long)_version << 32) | (uint)_index.Version;

    // Where an entry with this priority comes to rest when it is put at slot in a heap of `count` entries: up while it
    // orders before its parent, otherwise down while a child orders before it. A queue that needs no plan gets slot.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Plan(int slot, TPriority priority, int count) =>
        _comparer is null ? slot : Plan(_comparer, slot, priority, count);

    // Calls only the comparer and changes nothing. Reads the array it started with, so it stays in bounds even if the
    // comparer makes the queue replace it. Out of line, like Grow, so that callers which never plan do not pay for it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Plan(IComparer<TPriority> comparer, int slot, TPriority priority, int count)
    {
        long stamp = Stamp();
        TPriority[] priorities = _priorities;
        int target = slot;
        while (target > 0)
        {
            int parent = Parent(target);
            if (Compare(comparer, priority, priorities[parent], stamp) >= 0)
                break;

            target = parent;
        }

        if (target == slot)
        {
            while (true)
            {
                int left = (target << 1) + 1;
                if (left >= count)
                    break;

                int right = left + 1;
                int child = right < count && Compare(comparer, priorities[right], priorities[left], stamp) < 0
                    ? right
                    : left;
                if (Compare(comparer, priorities[child], priority, stamp) >= 0)
                    break;

                target = child;
            }
        }

        if (stamp != Stamp())
            ThrowModified();

        return target;
    }

    // Compares two priorities for Plan. Removing an element releases its priority, so a comparer that does so leaves a
    // null in the array Plan is reading. Stops at once then, before the comparer is given that null to compare.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Compare(IComparer<TPriority> comparer, TPriority x, TPriority y, long stamp)
    {
        int order = comparer.Compare(x, y);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TPriority>() && stamp != Stamp())
            ThrowModified();

        return order;
    }

    // Puts an entry at slot, whose storage it overwrites, and restores the heap order from there: by the plan, or in one
    // pass for a queue that needs none. Calls nothing that could fail part-way.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Settle(int slot, int target, TElement element, TPriority priority, int handle)
    {
        if (_comparer is null)
            Sift(slot, element, priority, handle);
        else
            Place(slot, target, element, priority, handle);
    }

    // Plan and Place at once, with the same comparisons: each entry passed moves one level towards slot straight away.
    private void Sift(int slot, TElement element, TPriority priority, int handle)
    {
        int start = slot;
        while (slot > 0)
        {
            int parent = Parent(slot);
            if (Comparer<TPriority>.Default.Compare(priority, _priorities[parent]) >= 0)
                break;

            Move(parent, slot);
            slot = parent;
        }

        if (slot == start)
        {
            int count = _count;
            while (true)
            {
                int child = (slot << 1) + 1;
                if (child >= count)
                    break;

                int right = child + 1;
                if (right < count && Comparer<TPriority>.Default.Compare(_priorities[right], _priorities[child]) < 0)
                    child = right;
                if (Comparer<TPriority>.Default.Compare(_priorities[child], priority) >= 0)
                    break;

                Move(child, slot);
                slot = child;
            }
        }

        Write(slot, element, priority, handle);
    }

    // Carries out a plan: writes the given entry at target, an ancestor or a descendant of slot, and moves each entry on
    // the way one level towards slot.
    private void Place(int slot, int target, TElement element, TPriority priority, int handle)
    {
        // Upwards: each ancestor passed moves down into the gap.
        while (slot > target)
        {
            int parent = Parent(slot);
            Move(parent, slot);
            slot = parent;
        }

        // Downwards, from the far end: the entry takes target's place, the one it displaces takes its parent's,
        // and so on up to slot.
        while (target > slot)
        {
            TElement displacedElement = _elements[target];
            TPriority displacedPriority = _priorities[target];
            int displacedHandle = _handles[target];
            Write(target, element, priority, handle);
            element = displacedElement;
            priority = displacedPriority;
            handle = displacedHandle;
            target = Parent(target);
        }

        Write(slot, element, priority, handle);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Move(int from, int to)
    {
        _elements[to] = _elements[from];
        _priorities[to] = _priorities[from];
        int handle = _handles[from];
        _handles[to] = handle;
        _positions[handle] = to;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Write(int slot, TElement element, TPriority priority, int handle)
    {
        _elements[slot] = element;
        _priorities[slot] = priority;
        _handles[slot] = handle;
        _positions[handle] = slot;
    }

    [DoesNotReturn]
    private static void ThrowModified() => throw new InvalidOperationException(
        "The priority queue was modified by its own comparer or hasher, or by an element's Equals.");

    private static int Parent(int slot) => (slot - 1) >> 1;

    // Whether TPriority's default comparer runs only the runtime's own code, which cannot throw or reach this queue.
    private static bool DefaultComparerCannotThrow => typeof(TPriority).IsPrimitive || typeof(TPriority).IsEnum
        || typeof(TPriority) == typeof(decimal) || typeof(TPriority) == typeof(Half)
        || typeof(TPriority) == typeof(Int128) || typeof(TPriority) == typeof(UInt128)
        || typeof(TPriority) == typeof(TimeSpan) || typeof(TPriority) == typeof(DateTime)
        || typeof(TPriority) == typeof(DateTimeOffset) || typeof(TPriority) == typeof(DateOnly)
        || typeof(TPriority) == typeof(TimeOnly);

    // Clears reference-bearing storage in a slot so a removed element/priority is not pinned by the array.
    private void ClearSlot(int slot)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TElement>())
            _elements[slot] = default!;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TPriority>())
            _priorities[slot] = default!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow()
    {
        // Double the capacity, but clamp to Array.MaxLength and guard the int overflow that a naive `* 2`
        // would hit once the queue passes ~1 billion elements (the doubled value wraps negative). Throw
        // rather than silently corrupt if the queue is already at the array ceiling.
        int current = _elements.Length;
        int newCapacity = current == 0 ? DefaultCapacity : current * 2;
        newCapacity = ClampGrowth(newCapacity, current);

        // Nothing can refuse the enqueue any more, so the version bump is left to it.
        Resize(newCapacity);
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
