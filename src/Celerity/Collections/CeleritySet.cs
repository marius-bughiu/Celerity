using System.Collections;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// A high-performance generic hash set, parameterized on a custom
/// <see cref="IHashProvider{T}"/> implementation.
/// </summary>
/// <typeparam name="T">The type of elements in the set.</typeparam>
/// <typeparam name="THasher">
/// The hasher used to compute element hashes. Must be a value type implementing
/// <see cref="IHashProvider{T}"/> so the JIT can devirtualize and inline it.
/// </typeparam>
public class CeleritySet<T, THasher> : ISet<T>, IReadOnlySet<T> where THasher : struct, IHashProvider<T>
{
    /// <summary>
    /// The default initial capacity of the set if no capacity is specified.
    /// </summary>
    protected const int DefaultCapacity = 16;

    /// <summary>
    /// The default load factor of the set if no load factor is specified.
    /// </summary>
    protected const float DefaultLoadFactor = 0.75f;

    private int _count = 0;
    private T?[] _slots;
    private readonly float _loadFactor;
    private int _threshold;
    private readonly THasher _hasher;

    // The value default(T) (null for reference types, 0 for primitives,
    // Guid.Empty for Guid, etc.) collides with the "empty slot" sentinel used
    // during probing, so it's stored out-of-band. _count includes this entry
    // when _hasDefaultValue is true.
    private bool _hasDefaultValue;

    // Bumped on every entry-point structural mutation (Add / TryAdd / Remove /
    // Clear). The struct enumerator captures this on construction and re-checks
    // it from MoveNext / Reset, so any concurrent modification fast-fails with
    // InvalidOperationException — matching BCL HashSet<T> semantics.
    private int _version;

    /// <summary>
    /// Initializes a new instance of the <see cref="CeleritySet{T,THasher}"/> class
    /// using the specified capacity and load factor.
    /// </summary>
    /// <param name="capacity">
    /// The initial capacity, automatically rounded to the next power of two.
    /// </param>
    /// <param name="loadFactor">
    /// The fraction of the set's size that can be filled before resizing.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is negative, or <paramref name="loadFactor"/>
    /// is not in the open interval (0, 1).
    /// </exception>
    public CeleritySet(
        int capacity = DefaultCapacity,
        float loadFactor = DefaultLoadFactor)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be non-negative.");
        if (!(loadFactor > 0f && loadFactor < 1f))
            throw new ArgumentOutOfRangeException(nameof(loadFactor), loadFactor, "Load factor must be between 0 (exclusive) and 1 (exclusive).");

        int size = FastUtils.NextPowerOfTwo(capacity);

        _slots = new T?[size];
        _loadFactor = loadFactor;
        _threshold = (int)(size * _loadFactor);
        _hasher = default;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CeleritySet{T,THasher}"/>
    /// class containing the elements copied from the specified
    /// <paramref name="source"/>.
    /// </summary>
    /// <param name="source">
    /// The collection whose elements are copied into the new set. If
    /// <paramref name="source"/> implements <see cref="ICollection{T}"/>, its
    /// <c>Count</c> is used to size the backing storage so the initial fill
    /// avoids resize work. Duplicate elements (including duplicate
    /// <c>default(T)</c> entries) are silently deduplicated, matching BCL
    /// <see cref="HashSet{T}"/> semantics.
    /// </param>
    /// <param name="capacity">
    /// The minimum initial capacity, rounded up to the next power of two. When
    /// the source's count is larger, the backing store is sized — including
    /// load-factor headroom — to hold the whole source without resizing.
    /// </param>
    /// <param name="loadFactor">
    /// Determines the maximum ratio of count to capacity before resizing.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="source"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is negative, or <paramref name="loadFactor"/>
    /// is not in the open interval (0, 1).
    /// </exception>
    public CeleritySet(
        IEnumerable<T> source,
        int capacity = DefaultCapacity,
        float loadFactor = DefaultLoadFactor)
        : this(InitialCapacityForSource(source, capacity, loadFactor), loadFactor)
    {
        foreach (T item in source)
        {
            TryAdd(item);
        }
    }

    // Runs as part of the chained-ctor argument expression so the null check
    // beats the primary ctor's capacity / loadFactor validation: a null source
    // must surface as ArgumentNullException, not ArgumentOutOfRangeException
    // when the user also passed an invalid loadFactor.
    private static int InitialCapacityForSource(IEnumerable<T> source, int capacity, float loadFactor)
    {
        ArgumentNullException.ThrowIfNull(source);
        int count = (source as ICollection<T>)?.Count ?? 0;

        // Size for the source count *including* load-factor headroom: the resize
        // threshold is size*loadFactor, so a table sized to the raw count would
        // still rehash on the last inserts of the bulk fill. Scaling the count up
        // by 1/loadFactor makes the "Count is used to size the backing storage so
        // the initial fill avoids resize work" contract actually hold (issue #27).
        // A non-collection source (count 0) or an out-of-range loadFactor — left
        // for the primary ctor to reject, so null-source-beats-bad-loadFactor
        // ordering is preserved — falls through to the plain capacity.
        if (count > 0 && loadFactor > 0f && loadFactor < 1f)
        {
            int withHeadroom = (int)Math.Ceiling(count / (double)loadFactor);
            if (withHeadroom > count)
                count = withHeadroom;
        }

        // A negative capacity passes through untouched so the primary ctor rejects it,
        // exactly as the capacity-only overload does (issue #460).
        return capacity < 0 ? capacity : Math.Max(capacity, count);
    }

    /// <summary>
    /// Gets the number of elements contained in the set.
    /// </summary>
    public int Count => _count;

    /// <summary>
    /// Adds the specified element to the set.
    /// Throws <see cref="ArgumentException"/> if the element already exists.
    /// </summary>
    /// <param name="item">The element to add.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="item"/> already exists in the set.
    /// </exception>
    public void Add(T item)
    {
        if (!TryAdd(item))
            throw new ArgumentException($"The element {item} already exists in the set.", nameof(item));
    }

    /// <summary>
    /// Attempts to add the specified element to the set.
    /// </summary>
    /// <param name="item">The element to add.</param>
    /// <returns>
    /// <c>true</c> if the element was added successfully;
    /// <c>false</c> if the element already exists (the set is unchanged).
    /// </returns>
    public bool TryAdd(T item)
    {
        if (IsDefaultValue(item))
        {
            if (_hasDefaultValue)
                return false;
            _hasDefaultValue = true;
            _count++;
            _version++;
            return true;
        }

        // Probe the current table first: if the item already exists, we
        // return without touching anything — no Resize, no _version bump,
        // no array swap. The threshold check is deferred to after the
        // duplicate check so a duplicate-at-threshold call cannot silently
        // swap out the backing array under an active enumerator (see
        // issue #92).
        var comparer = EqualityComparer<T>.Default;
        int hash = _hasher.Hash(item);
        T?[] slots = _slots;
        int version = _version;
        ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
        int mask = slots.Length - 1;
        int index = hash & mask;

        while (true)
        {
            T? slot = Unsafe.Add(ref slotsRef, (nint)(uint)index);
            if (EmptySlot.Is(slot)) break;
            if (comparer.Equals(slot, item))
            {
                if (version != _version)
                    CallbackGuard.ThrowModified();
                return false;
            }

            if (version != _version)
                CallbackGuard.ThrowModified();
            index = (index + 1) & mask;
        }

        if (typeof(T).IsValueType && version != _version)
            CallbackGuard.ThrowModified();

        if (_count >= _threshold)
        {
            // Hashed before Resize, and placed without a compare, so that nothing that can throw runs once
            // the entries have moved: a failed add leaves the table, and live enumerators, as they were.
            index = ResizeAndFindSlot(hash);
            slotsRef = ref MemoryMarshal.GetArrayDataReference(_slots);
        }

        Unsafe.Add(ref slotsRef, (nint)(uint)index) = item;
        _count++;
        _version++;
        return true;
    }

    /// <summary>
    /// Determines whether the set contains the specified element.
    /// </summary>
    /// <param name="item">The element to locate.</param>
    /// <returns><c>true</c> if the element is found; otherwise, <c>false</c>.</returns>
    public bool Contains(T item)
    {
        if (IsDefaultValue(item))
            return _hasDefaultValue;

        return ProbeForItem(item) >= 0;
    }

    /// <summary>
    /// Removes the specified element from the set.
    /// </summary>
    /// <param name="item">The element to remove.</param>
    /// <returns>
    /// <c>true</c> if the element was successfully removed; otherwise, <c>false</c>.
    /// Also returns <c>false</c> if the element was not found.
    /// </returns>
    public bool Remove(T item)
    {
        if (IsDefaultValue(item))
        {
            if (!_hasDefaultValue)
                return false;
            _hasDefaultValue = false;
            _count--;
            _version++;
            return true;
        }

        int index = ProbeForItem(item);
        if (index < 0)
            return false;

        // Bump the version before the shift and count the removal after it: if the
        // hasher throws mid-shift the entry is still present, but entries may have moved.
        _version++;
        BackwardShiftRemove(index);
        _count--;
        return true;
    }

    /// <summary>
    /// Removes all elements from the set. The underlying capacity is preserved.
    /// </summary>
    public void Clear()
    {
        if (_count == 0)
            return;

        Array.Clear(_slots, 0, _slots.Length);
        _hasDefaultValue = false;
        _count = 0;
        _version++;
    }

    /// <summary>
    /// Ensures that the set can hold at least <paramref name="capacity"/> elements without resizing,
    /// growing the backing table in a single rehash if it is currently smaller. Pre-sizing before a
    /// bulk insert of a known size avoids the incremental rehashes an unsized set would otherwise pay
    /// as it grows. The set is never shrunk by this call.
    /// </summary>
    /// <param name="capacity">The minimum number of elements the set must hold without resizing.</param>
    /// <returns>The number of elements the set can now hold before the next resize.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is negative, or more than the largest table (2<sup>30</sup> slots) can hold at
    /// this load factor.
    /// </exception>
    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be non-negative.");

        if (_threshold < capacity)
        {
            int newSize = TableSizeGuard.MinTableSizeFor(capacity, _loadFactor);
            if (newSize > _slots.Length)
            {
                Resize(newSize);
                _version++;
            }
        }

        return _threshold;
    }

    /// <summary>
    /// Reduces the backing table to the smallest power-of-two size that still holds the current
    /// <see cref="Count"/> without resizing, reclaiming memory after the set has shrunk. The
    /// out-of-band default-value entry is preserved.
    /// </summary>
    public void TrimExcess() => TrimExcess(_count);

    /// <summary>
    /// Reduces (or grows) the backing table to the smallest power-of-two size that holds at least
    /// <paramref name="capacity"/> elements without resizing.
    /// </summary>
    /// <param name="capacity">
    /// The number of elements to size the table for. Must be at least the current <see cref="Count"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than the current <see cref="Count"/>, or more than
    /// the largest table (2<sup>30</sup> slots) can hold at this load factor.
    /// </exception>
    public void TrimExcess(int capacity)
    {
        if (capacity < _count)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be at least the current Count.");

        int newSize = TableSizeGuard.MinTableSizeFor(capacity, _loadFactor);
        if (newSize != _slots.Length)
        {
            Resize(newSize);
            _version++;
        }
    }

    /// <summary>
    /// Returns an allocation-free enumerator that yields each element stored in
    /// the set. The enumeration order is unspecified and may change across
    /// versions; do not rely on it. The out-of-band <c>default(T)</c> entry (if
    /// present) is yielded first — for reference-type elements that includes
    /// <c>null</c>. If the set is modified during enumeration,
    /// <see cref="Enumerator.MoveNext"/> throws
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <returns>A struct enumerator over this set.</returns>
    public Enumerator GetEnumerator() => new Enumerator(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // ── ISet<T> / ICollection<T> set-algebra surface ──────────────────────────
    // The set-algebra logic is shared across the mutable set family via
    // SetOperations, written once against the ISet<T> primitives every set
    // exposes; the semantics match BCL HashSet<T> (bar ExceptWith over a lazy self-view).

    /// <summary>
    /// Modifies the set to contain all elements that are present in itself, in
    /// <paramref name="other"/>, or in both.
    /// </summary>
    /// <param name="other">The collection to union into this set.</param>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public void UnionWith(IEnumerable<T> other) => SetOperations.UnionWith(this, other);

    /// <summary>
    /// Modifies the set to contain only elements that are also present in
    /// <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The collection to intersect with this set.</param>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public void IntersectWith(IEnumerable<T> other) => SetOperations.IntersectWith(this, other);

    /// <summary>
    /// Removes every element in <paramref name="other"/> from the set.
    /// </summary>
    /// <param name="other">The collection of elements to remove.</param>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public void ExceptWith(IEnumerable<T> other) => SetOperations.ExceptWith(this, other);

    /// <summary>
    /// Modifies the set to contain only elements that are present either in itself
    /// or in <paramref name="other"/>, but not both.
    /// </summary>
    /// <param name="other">The collection to apply the symmetric difference with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public void SymmetricExceptWith(IEnumerable<T> other) => SetOperations.SymmetricExceptWith(this, other);

    /// <summary>
    /// Determines whether the set is a subset of <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns><c>true</c> if every element of this set is in <paramref name="other"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool IsSubsetOf(IEnumerable<T> other) => SetOperations.IsSubsetOf(this, other);

    /// <summary>
    /// Determines whether the set is a proper (strict) subset of <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns>
    /// <c>true</c> if every element of this set is in <paramref name="other"/> and
    /// <paramref name="other"/> has at least one element this set does not.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool IsProperSubsetOf(IEnumerable<T> other) => SetOperations.IsProperSubsetOf(this, other);

    /// <summary>
    /// Determines whether the set is a superset of <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns><c>true</c> if every element of <paramref name="other"/> is in this set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool IsSupersetOf(IEnumerable<T> other) => SetOperations.IsSupersetOf(this, other);

    /// <summary>
    /// Determines whether the set is a proper (strict) superset of <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns>
    /// <c>true</c> if every element of <paramref name="other"/> is in this set and
    /// this set has at least one element <paramref name="other"/> does not.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool IsProperSupersetOf(IEnumerable<T> other) => SetOperations.IsProperSupersetOf(this, other);

    /// <summary>
    /// Determines whether the set and <paramref name="other"/> share at least one element.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns><c>true</c> if the two share any element.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool Overlaps(IEnumerable<T> other) => SetOperations.Overlaps(this, other);

    /// <summary>
    /// Determines whether the set and <paramref name="other"/> contain the same distinct elements.
    /// </summary>
    /// <param name="other">The collection to compare against.</param>
    /// <returns><c>true</c> if the two contain exactly the same elements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    public bool SetEquals(IEnumerable<T> other) => SetOperations.SetEquals(this, other);

    /// <summary>
    /// Copies the elements of the set to the specified <paramref name="array"/>, starting at
    /// <paramref name="arrayIndex"/>. The out-of-band <c>default(T)</c> element (if present) is
    /// copied first.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="arrayIndex">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="arrayIndex"/> is negative or past the end of <paramref name="array"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="array"/> has insufficient space.</exception>
    public void CopyTo(T[] array, int arrayIndex) => SetOperations.CopyTo(this, _count, array, arrayIndex);

    // Adds the element, returning whether it was newly added (ISet<T> semantics) —
    // the non-throwing counterpart of the public throw-on-duplicate Add(T).
    bool ISet<T>.Add(T item) => TryAdd(item);

    // ICollection<T>.Add must not throw on a duplicate (unlike the public Add(T)),
    // so it maps to the non-throwing TryAdd.
    void ICollection<T>.Add(T item) => TryAdd(item);

    bool ICollection<T>.IsReadOnly => false;

    /// <summary>
    /// A struct enumerator over a <see cref="CeleritySet{T,THasher}"/>. Because
    /// it is a struct, iterating it via <c>foreach</c> avoids the allocation
    /// that a compiler-generated <c>IEnumerator&lt;T&gt;</c> would incur. The
    /// out-of-band <c>default(T)</c> entry (if present) is yielded first.
    /// </summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly CeleritySet<T, THasher> _set;
        private readonly int _version;
        private int _index;
        private T? _current;
        private State _state;

        private enum State : byte
        {
            BeforeDefault,
            InArray,
            Done
        }

        internal Enumerator(CeleritySet<T, THasher> set)
        {
            _set = set;
            _version = set._version;
            _index = -1;
            _current = default;
            _state = State.BeforeDefault;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public T Current => _current!;

        object? IEnumerator.Current => _current;

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns>
        /// <c>true</c> if the enumerator advanced to a new entry; <c>false</c>
        /// if it has passed the end of the set.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// Thrown if the set was modified since the enumerator was created.
        /// </exception>
        public bool MoveNext()
        {
            if (_version != _set._version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

            if (_state == State.BeforeDefault)
            {
                _state = State.InArray;
                if (_set._hasDefaultValue)
                {
                    _current = default;
                    return true;
                }
            }

            if (_state == State.InArray)
            {
                T?[] slots = _set._slots;
                int length = slots.Length;
                ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
                while (++_index < length)
                {
                    // Read from the slot's bits: a value type's Equals could change the table before the entry is read.
                    if (!EmptySlot.IsZeroed(ref Unsafe.Add(ref slotsRef, (nint)(uint)_index)))
                    {
                        _current = Unsafe.Add(ref slotsRef, (nint)(uint)_index);
                        return true;
                    }
                }
                _state = State.Done;
            }

            _current = default;
            return false;
        }

        /// <summary>
        /// Resets the enumerator to its initial position, before the first entry.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown if the set was modified since the enumerator was created.
        /// </exception>
        public void Reset()
        {
            if (_version != _set._version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");

            _index = -1;
            _current = default;
            _state = State.BeforeDefault;
        }

        /// <summary>
        /// Releases any resources held by the enumerator. No-op for this type.
        /// </summary>
        public void Dispose() { }
    }

    private static bool IsDefaultValue(T item) =>
        EmptySlot.Is(item);

    // The hasher instance the span-lookup extension methods hand back to the probe below.
    // The field is private and the extension methods live outside the type, so they need a
    // way to reach it without the class itself carrying an ISpanHashProvider constraint —
    // which could not be added to THasher without breaking every existing instantiation.
    internal THasher Hasher => _hasher;

    // The span twin of ProbeForItem. Generic in its own hasher type parameter (rather than
    // reusing THasher) so the ISpanHashProvider constraint lives on the method: the class
    // constraint stays exactly what it has always been, and the JIT still devirtualizes the
    // hash call because TSpanHasher is a struct type parameter.
    //
    // Only reachable from SpanLookupExtensions, whose signatures pin T to string — which is
    // what makes the reinterpretation of the slot below sound.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int ProbeForItem<TSpanHasher>(ReadOnlySpan<char> item, TSpanHasher hasher)
        where TSpanHasher : struct, ISpanHashProvider
    {
        // The slot reinterpretation below is a no-op only while T really is string. Nothing in the
        // type system says so — the extension methods' signatures do — so assert it. Debug.Assert is
        // [Conditional("DEBUG")], so this costs nothing in a release build and the hot path is
        // unchanged; it exists to catch a future in-assembly caller that forgets the precondition.
        Debug.Assert(typeof(T) == typeof(string),
            "The span probe reinterprets each slot as a string; it is only valid for T == string.");

        int hash = hasher.Hash(item);
        T?[] slots = _slots;
        ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
        int mask = slots.Length - 1;
        int index = hash & mask;

        while (true)
        {
            ref T? slot = ref Unsafe.Add(ref slotsRef, (nint)(uint)index);
            if (EmptySlot.Is(slot))
                return -1;

            // T is string at every call site (see above), so this is a no-op
            // reinterpretation rather than a cast. Comparing the spans is ordinal, matching
            // the EqualityComparer<string>.Default the string-keyed probe uses.
            if (item.SequenceEqual(Unsafe.As<T?, string?>(ref slot).AsSpan()))
                return index;

            index = (index + 1) & mask;
        }
    }

    // Doubles the table and returns the slot for an element that is not in it: the first vacant one on the probe path
    // of the element's hash. Nothing that can throw runs once the entries have moved: no element is compared, since
    // none can match, and the vacancy test reads the slot's bits, where EmptySlot.Is would call a value-type
    // element's Equals. Only an add that grows the table gets here, so this stays a call: inlined, it would take from
    // the JIT's budget for the code every add runs.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int ResizeAndFindSlot(int hash)
    {
        Resize(FastUtils.DoubleCapacity(_slots.Length));
        T?[] slots = _slots;
        ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
        int mask = slots.Length - 1;
        int index = hash & mask;
        while (!EmptySlot.IsZeroed(ref Unsafe.Add(ref slotsRef, (nint)(uint)index)))
            index = (index + 1) & mask;
        return index;
    }

    // Hashes the item itself, before it reads the array, and writes its version checks out, as TryAdd does: see
    // CallbackGuard.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ProbeForItem(T item)
    {
        var comparer = EqualityComparer<T>.Default;
        int hash = _hasher.Hash(item);
        T?[] slots = _slots;
        int version = _version;
        ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
        int mask = slots.Length - 1;
        int index = hash & mask;

        while (true)
        {
            T? slot = Unsafe.Add(ref slotsRef, (nint)(uint)index);
            if (EmptySlot.Is(slot))
            {
                if (typeof(T).IsValueType && version != _version)
                    CallbackGuard.ThrowModified();
                return -1;
            }
            if (comparer.Equals(slot, item))
            {
                if (version != _version)
                    CallbackGuard.ThrowModified();
                return index;
            }

            if (version != _version)
                CallbackGuard.ThrowModified();
            index = (index + 1) & mask;
        }
    }

    // Rehashes every live element into a freshly allocated table of the given power-of-two size.
    // Shared by the doubling growth path and the EnsureCapacity / TrimExcess re-sizers, which pass
    // an explicit target. The caller guarantees newSize is a power of two strictly greater than the
    // in-table live count (so the probe loop always finds a vacant slot).
    //
    // Never inlined: the hasher needs the JIT's inlining budget of a whole method to itself.
    // Optimized from its first call on: otherwise a program that starts by filling many small tables would spend
    // most of that time in the unoptimized version of this loop.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private void Resize(int newSize)
    {
        int version = _version;
        int mask = newSize - 1;
        T?[] oldSlots = _slots;

        // Build into a fresh local array then swap it in at the end. The loop
        // inlines a probe-for-empty-slot walk on purpose: every reinserted item
        // is known to be unique in the new table (it came from the previous
        // array which was itself a valid set), and _count / _version are
        // conserved across a resize, so the equality check inside a general
        // insert helper, the threshold check, and the per-call _count / _version
        // bumps are all dead weight. The default-value entry lives out-of-band
        // and is not touched here.
        //
        // Reads from the old array and probe/writes on the new array both go
        // through Unsafe.Add against a base reference grabbed at the top of the
        // method, so every per-iteration bounds check disappears. The bounds
        // are structural: `i < oldSlots.Length` is the for-loop condition, and
        // `index = ... & mask` keeps `index ∈ [0, newSize)`.
        T?[] newSlots = new T?[newSize];
        ref T? oldSlotsRef = ref MemoryMarshal.GetArrayDataReference(oldSlots);
        ref T? newSlotsRef = ref MemoryMarshal.GetArrayDataReference(newSlots);

        for (int i = 0; i < oldSlots.Length; i++)
        {
            // Vacancy is read from the slots' bits here, so the hasher is the only callback, and it is checked at once.
            ref T? item = ref Unsafe.Add(ref oldSlotsRef, (nint)(uint)i);
            if (EmptySlot.IsZeroed(ref item))
                continue;

            int index = _hasher.Hash(item!) & mask;
            if (version != _version)
                CallbackGuard.ThrowModified();

            while (!EmptySlot.IsZeroed(ref Unsafe.Add(ref newSlotsRef, (nint)(uint)index)))
                index = (index + 1) & mask;

            Unsafe.Add(ref newSlotsRef, (nint)(uint)index) = item;
        }

        _slots = newSlots;
        _threshold = (int)(newSize * _loadFactor);
    }

    // Backward-shift deletion (Knuth TAOCP Vol 3, §6.4 Algorithm R). The
    // caller has located the slot but has NOT cleared it; this helper
    // writes the final empty entry itself once the gap settles. Compared
    // to the previous rehash-and-reinsert pass, each surviving cluster
    // entry is visited exactly once and most are not moved at all — the
    // work-per-cluster collapses from quadratic to linear, which is the
    // bulk of the Remove speedup.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void BackwardShiftRemove(int startIndex)
    {
        int version = _version;
        T?[] slots = _slots;
        ref T? slotsRef = ref MemoryMarshal.GetArrayDataReference(slots);
        int mask = slots.Length - 1;
        int i = startIndex;
        int j = i;

        while (true)
        {
            j = (j + 1) & mask;
            T? candidate = Unsafe.Add(ref slotsRef, (nint)(uint)j);
            if (EmptySlot.Is(candidate))
                break;

            int k = _hasher.Hash(candidate!) & mask;
            if (version != _version)
                CallbackGuard.ThrowModified();

            // Shift slots[j] into the gap at i iff the probe chain from
            // its natural slot k to its current slot j passes through i
            // (so leaving i empty would orphan the entry). When the scan
            // has not wrapped (i <= j), that means k is outside the open
            // interval (i, j]; when it has wrapped (i > j), the test
            // mirrors across the array boundary.
            bool bypassesGap = (i <= j)
                ? (i < k && k <= j)
                : (i < k || k <= j);
            if (bypassesGap)
                continue;

            // Swap rather than copy: the removed entry, which always sits in the gap, moves
            // into the vacated slot instead of leaving a stale copy there. The table is then
            // valid at every hasher call (the cluster stays contiguous and the removed entry
            // stays reachable), so a hasher that throws mid-shift leaves it intact.
            ref T? gap = ref Unsafe.Add(ref slotsRef, (nint)(uint)i);
            Unsafe.Add(ref slotsRef, (nint)(uint)j) = gap;
            gap = candidate;
            i = j;
        }

        // For a value type, the last thing called was a stored item's Equals, on the vacant slot that ended the loop.
        if (typeof(T).IsValueType)
            CallbackGuard.ThrowIfModified<T>(version, _version);

        Unsafe.Add(ref slotsRef, (nint)(uint)i) = default;
    }
}
