using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Celerity.Statistics;

/// <summary>
/// The exact quantile — a rolling median, p95 or any other fraction — of the most recent
/// <see cref="WindowSize"/> values of a stream, updated in <c>O(log WindowSize)</c> per value and read in
/// <c>O(1)</c>.
/// </summary>
/// <typeparam name="T">The type of the values. Ordered by <see cref="Comparer{T}.Default"/>.</typeparam>
/// <remarks>
/// <para>
/// Each <see cref="Add(T)"/> appends a value to a fixed-size sliding window; once the window is full, the
/// oldest value leaves it as the new one arrives. <see cref="Value"/> is then the element of zero-based rank
/// <c>⌊Quantile · (Count − 1)⌋</c> in the sorted window — what NumPy calls the <c>"lower"</c> quantile
/// method. The product is taken in <see cref="double"/>, as NumPy takes it, so a quantile with no exact binary
/// form can land one rank below the exact-arithmetic answer: <c>0.29 · 100</c> is <c>28.999…</c>, rank 28. A <see cref="Quantile"/> of <c>0.5</c> over an even window gives the lower of the two middle
/// values, <c>0</c> gives the window minimum and <c>1</c> its maximum. The answer is exact: it is always
/// one of the values in the window, never an interpolation or an estimate.
/// </para>
/// <para>
/// The BCL has nothing for this. The honest hand-roll keeps the window sorted in a <see cref="List{T}"/>
/// beside a <see cref="Queue{T}"/> of arrival order, and pays a binary search plus an <c>O(WindowSize)</c>
/// memory move for each removal and each insertion. That is fast for a small window and linear in it for a
/// large one. Re-sorting the window on every read is worse again. This type holds the window in two heaps
/// that meet at the quantile — a max-heap of the values at or below it and a min-heap of those above — and
/// remembers where each value sits, so the expiring value is removed in place rather than searched for.
/// Each <see cref="Add(T)"/> costs at most two heap sifts.
/// </para>
/// <para>
/// When the answer can be approximate, or the window is the whole stream, <see cref="DDSketch"/> answers
/// every quantile at once in a fixed footprint. This type answers one quantile exactly over a bounded
/// window, and stores the window to do it. The two heaps share one array of <see cref="WindowSize"/>
/// entries, each a value and the <see cref="int"/> slot it arrived in, beside one more <see cref="int"/> per
/// slot recording where that slot's value currently sits: <c>WindowSize</c> values plus twice as many integers.
/// </para>
/// <para>
/// The type is not thread-safe. There is no enumerator: the window is a stream position, and a caller who
/// needs its contents already has them.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // The median of the last 1,001 latency samples, updated as each one arrives.
/// var median = new RollingQuantile&lt;double&gt;(windowSize: 1_001, quantile: 0.5);
/// foreach (double latency in samples)
/// {
///     median.Add(latency);
///     if (median.IsFull &amp;&amp; latency &gt; 3 * median.Value)
///     {
///         Console.WriteLine($"spike: {latency}");
///     }
/// }
/// </code>
/// </example>
public sealed class RollingQuantile<T> where T : IComparable<T>
{
    // One array, two heaps. The max-heap of the low side ("lower") is stored from the front, its root at
    // index 0; the min-heap of the high side ("upper") is stored from the back, its root at the last index.
    // Their sizes always sum to the window's count, so they can never collide, whatever the quantile.
    private readonly Entry[] _entries;

    // Indexed by window slot: where that slot's value currently sits. A non-negative value is a position in
    // the lower heap; a negative one is the bitwise complement of a position in the upper heap.
    private readonly int[] _where;

    private readonly double _quantile;
    private int _lowerCount;
    private int _upperCount;

    // The slot the next value is written to. While the window fills, that is simply Count, so this stays
    // at 0; once the window is full it is the oldest slot, which the next value evicts and reuses.
    private int _head;

    // Bumped by every Add and Clear, so an Add can tell that a value's CompareTo changed the window under it.
    private int _version;

    /// <summary>
    /// Initializes an empty rolling quantile over a window of <paramref name="windowSize"/> values.
    /// </summary>
    /// <param name="windowSize">The number of most recent values the quantile is taken over. Must be at least <c>1</c>.</param>
    /// <param name="quantile">
    /// The fraction of the window at or below the reported value, from <c>0</c> (the minimum) to <c>1</c>
    /// (the maximum); <c>0.5</c> is the median.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="windowSize"/> is less than <c>1</c>, or <paramref name="quantile"/> is outside
    /// <c>[0, 1]</c> or is <see cref="double.NaN"/>.
    /// </exception>
    public RollingQuantile(int windowSize, double quantile)
    {
        if (windowSize < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowSize),
                windowSize,
                "Window size must be at least 1.");
        }

        // Written as a negated range test so that NaN, which fails every comparison, is rejected too.
        if (!(quantile >= 0d && quantile <= 1d))
        {
            throw new ArgumentOutOfRangeException(
                nameof(quantile),
                quantile,
                "Quantile must be between 0 and 1 inclusive.");
        }

        _entries = new Entry[windowSize];
        _where = new int[windowSize];
        _quantile = quantile;
    }

    /// <summary>Gets the number of most recent values the quantile is taken over.</summary>
    public int WindowSize => _entries.Length;

    /// <summary>Gets the fraction of the window at or below <see cref="Value"/>, from <c>0</c> to <c>1</c>.</summary>
    public double Quantile => _quantile;

    /// <summary>
    /// Gets the number of values currently in the window — <see cref="WindowSize"/> once that many have been
    /// added, and the number added before that.
    /// </summary>
    public int Count => _lowerCount + _upperCount;

    /// <summary>Gets a value indicating whether the window is full, so each new value evicts the oldest.</summary>
    public bool IsFull => _lowerCount + _upperCount == _entries.Length;

    /// <summary>
    /// Gets the window's element of zero-based rank <c>⌊Quantile · (Count − 1)⌋</c> in sorted order.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window is empty.</exception>
    /// <remarks>
    /// While the window is still filling, the rank is taken over the values seen so far. Check
    /// <see cref="IsFull"/> first when a partial window should not be read as a full one.
    /// </remarks>
    public T Value
    {
        get
        {
            if (_lowerCount == 0)
            {
                throw new InvalidOperationException("The window is empty.");
            }

            return _entries[0].Value;
        }
    }

    /// <summary>Gets the current quantile, unless the window is empty.</summary>
    /// <param name="value">
    /// When this method returns <c>true</c>, the same value <see cref="Value"/> returns; otherwise the default
    /// value of <typeparamref name="T"/>.
    /// </param>
    /// <returns><c>true</c> if the window holds at least one value; otherwise <c>false</c>.</returns>
    public bool TryGetValue(out T value)
    {
        if (_lowerCount == 0)
        {
            value = default!;
            return false;
        }

        value = _entries[0].Value;
        return true;
    }

    /// <summary>
    /// Appends a value to the window, evicting the oldest value first when the window is full.
    /// </summary>
    /// <param name="value">The value to add.</param>
    /// <remarks>
    /// If a value's <see cref="IComparable{T}.CompareTo"/> throws, <paramref name="value"/> is not added and
    /// the window stays as it was.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A value's <see cref="IComparable{T}.CompareTo"/> changed this window during the call. The window keeps
    /// that change, and <paramref name="value"/> is not added.
    /// </exception>
    public void Add(T value)
    {
        int count = _lowerCount + _upperCount;
        if (count == _entries.Length)
        {
            // The new value takes the oldest value's slot, and the place it leaves in its heap. Both heaps keep their
            // sizes, so the quantile's rank does not move.
            int slot = _head;
            Put(value, slot, _where[slot]);
            _head = slot + 1 == _entries.Length ? 0 : slot + 1;
            return;
        }

        // While filling, the value takes slot `count`. The low side must hold rank ⌊q · count⌋ of the
        // grown window at its root, so its target size is that rank plus one. The rank rises by at most one
        // per value, and the clamp keeps it to that even where rounding of q · count could suggest otherwise,
        // so exactly one side grows by exactly one: that side has a new leaf free.
        int target = Math.Clamp((int)(_quantile * count) + 1, _lowerCount, _lowerCount + 1);
        if (target > _lowerCount)
        {
            Put(value, count, _lowerCount);
            _lowerCount++;
        }
        else
        {
            Put(value, count, ~_upperCount);
            _upperCount++;
        }
    }

    // Puts a value into the window, given its slot and the place that is free for it in one of the heaps, encoded as
    // in _where. When the value belongs in the other heap, that heap's root goes to the free place and the value takes
    // the root's.
    private void Put(T value, int slot, int place)
    {
        int version = _version;
        if (place >= 0)
        {
            if (_upperCount == 0 || Compare(value, UpperRoot.Value, version) <= 0)
            {
                int rest = RiseLower(place, value, version);
                if (rest == place)
                {
                    rest = SinkLower(place, value, version);
                }

                PlaceLower(place, rest, new Entry(value, slot));
            }
            else
            {
                // The high side's minimum is at least every low value, so its place is the low side's root.
                Entry moved = UpperRoot;
                int rest = SinkUpper(0, value, version);
                PlaceUpper(0, rest, new Entry(value, slot));
                PlaceLowerRoot(place, moved);
            }
        }
        else
        {
            place = ~place;
            if (Compare(value, _entries[0].Value, version) >= 0)
            {
                int rest = RiseUpper(place, value, version);
                if (rest == place)
                {
                    rest = SinkUpper(place, value, version);
                }

                PlaceUpper(place, rest, new Entry(value, slot));
            }
            else
            {
                // The low side's maximum is at most every high value, so its place is the high side's root.
                Entry moved = _entries[0];
                int rest = SinkLower(0, value, version);
                PlaceLower(0, rest, new Entry(value, slot));
                PlaceUpperRoot(place, moved);
            }
        }

        _version = version + 1;
    }

    /// <summary>Appends every value in a span to the window, in order.</summary>
    /// <param name="values">The values to add.</param>
    /// <remarks>
    /// <para>
    /// This is the same as calling <see cref="Add(T)"/> once per value, so if a comparison throws, the values
    /// before the one being added stay in the window.
    /// </para>
    /// <para>
    /// There is no <see cref="IEnumerable{T}"/> overload: an overload set holding both a span and a sequence
    /// makes an array argument ambiguous under C# 12, and a sequence is a one-line <c>foreach</c> over
    /// <see cref="Add(T)"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A value's <see cref="IComparable{T}.CompareTo"/> changed this window during the call.
    /// </exception>
    public void Add(ReadOnlySpan<T> values)
    {
        foreach (T value in values)
        {
            Add(value);
        }
    }

    /// <summary>Empties the window. The window size and quantile are kept.</summary>
    /// <remarks>Runs in <c>O(Count)</c>, releasing the references the window held.</remarks>
    public void Clear()
    {
        Array.Clear(_entries, 0, _lowerCount);
        Array.Clear(_entries, _entries.Length - _upperCount, _upperCount);
        _lowerCount = 0;
        _upperCount = 0;
        _head = 0;
        _version++;
    }

    // Compares two values during an Add. CompareTo is the caller's code: if it changed the window, the places and
    // values that the Add has read no longer hold, and the next one it compares with might be an emptied slot.
    private int Compare(T x, T y, int version)
    {
        int order = Comparer<T>.Default.Compare(x, y);
        if (!CompareCannotThrow && version != _version)
        {
            ThrowModified();
        }

        return order;
    }

    private static void ThrowModified() =>
        throw new InvalidOperationException("The window was modified by the CompareTo of one of its values.");

    private ref Entry UpperRoot => ref _entries[_entries.Length - 1];

    private ref Entry Upper(int index) => ref _entries[_entries.Length - 1 - index];

    // The next four find where a value comes to rest when it is put at index: up while it orders beyond its parent, or
    // down while a child orders beyond it. They move the entries they pass only if no comparison can throw.
    private int RiseLower(int index, T value, int version)
    {
        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            Entry above = _entries[parent];
            if (Compare(value, above.Value, version) <= 0)
            {
                break;
            }

            if (CompareCannotThrow)
            {
                _entries[index] = above;
                _where[above.Slot] = index;
            }

            index = parent;
        }

        return index;
    }

    private int SinkLower(int index, T value, int version)
    {
        int count = _lowerCount;

        // `index < count / 2` is "has a left child", tested before 2 · index + 1 is formed, so a window past
        // 2^30 entries cannot overflow the child index.
        while (index < count / 2)
        {
            int child = (2 * index) + 1;
            Entry below = _entries[child];
            if (child + 1 < count)
            {
                // Both children are read before they are compared, so the check after the next comparison is enough.
                Entry sibling = _entries[child + 1];
                if (Comparer<T>.Default.Compare(sibling.Value, below.Value) > 0)
                {
                    below = sibling;
                    child++;
                }
            }

            if (Compare(below.Value, value, version) <= 0)
            {
                break;
            }

            if (CompareCannotThrow)
            {
                _entries[index] = below;
                _where[below.Slot] = index;
            }

            index = child;
        }

        return index;
    }

    private int RiseUpper(int index, T value, int version)
    {
        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            Entry above = Upper(parent);
            if (Compare(value, above.Value, version) >= 0)
            {
                break;
            }

            if (CompareCannotThrow)
            {
                Upper(index) = above;
                _where[above.Slot] = ~index;
            }

            index = parent;
        }

        return index;
    }

    private int SinkUpper(int index, T value, int version)
    {
        int count = _upperCount;

        // As in SinkLower, the test cannot overflow.
        while (index < count / 2)
        {
            int child = (2 * index) + 1;
            Entry below = Upper(child);
            if (child + 1 < count)
            {
                Entry sibling = Upper(child + 1);
                if (Comparer<T>.Default.Compare(sibling.Value, below.Value) < 0)
                {
                    below = sibling;
                    child++;
                }
            }

            if (Compare(below.Value, value, version) >= 0)
            {
                break;
            }

            if (CompareCannotThrow)
            {
                Upper(index) = below;
                _where[below.Slot] = ~index;
            }

            index = child;
        }

        return index;
    }

    // Puts an entry at rest, an ancestor or a descendant of index, and moves each entry on the way one level towards
    // index, whose own entry is overwritten, unless the search already did. Records the final position of every entry
    // it moves, so _where stays exact for the eviction that will eventually come for each slot. Nothing here can fail.
    private void PlaceLower(int index, int rest, Entry entry)
    {
        if (!CompareCannotThrow)
        {
            while (index > rest)
            {
                int parent = (index - 1) >> 1;
                Entry above = _entries[parent];
                _entries[index] = above;
                _where[above.Slot] = index;
                index = parent;
            }

            // Downwards from the far end: the entry takes the place at rest, the one it displaces takes its parent's,
            // and so on up to index.
            while (rest > index)
            {
                Entry displaced = _entries[rest];
                _entries[rest] = entry;
                _where[entry.Slot] = rest;
                entry = displaced;
                rest = (rest - 1) >> 1;
            }
        }

        _entries[rest] = entry;
        _where[entry.Slot] = rest;
    }

    private void PlaceUpper(int index, int rest, Entry entry)
    {
        if (!CompareCannotThrow)
        {
            while (index > rest)
            {
                int parent = (index - 1) >> 1;
                Entry above = Upper(parent);
                Upper(index) = above;
                _where[above.Slot] = ~index;
                index = parent;
            }

            while (rest > index)
            {
                Entry displaced = Upper(rest);
                Upper(rest) = entry;
                _where[entry.Slot] = ~rest;
                entry = displaced;
                rest = (rest - 1) >> 1;
            }
        }

        Upper(rest) = entry;
        _where[entry.Slot] = ~rest;
    }

    // Puts an entry at the root, and moves each entry between it and index, whose own entry is overwritten, one level
    // down. Only for an entry that belongs at the root whatever else the heap holds, so nothing has to be compared.
    private void PlaceLowerRoot(int index, Entry entry)
    {
        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            Entry above = _entries[parent];
            _entries[index] = above;
            _where[above.Slot] = index;
            index = parent;
        }

        _entries[0] = entry;
        _where[entry.Slot] = 0;
    }

    private void PlaceUpperRoot(int index, Entry entry)
    {
        while (index > 0)
        {
            int parent = (index - 1) >> 1;
            Entry above = Upper(parent);
            Upper(index) = above;
            _where[above.Slot] = ~index;
            index = parent;
        }

        UpperRoot = entry;
        _where[entry.Slot] = ~0;
    }

    // Whether comparing two values only runs framework code that cannot throw or reach this window, so that the
    // entries can move while their resting places are still being looked for. Vector128 supports exactly the primitive
    // integers, float and double. Every runtime folds these tests to a constant.
    private static bool CompareCannotThrow
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Vector128<T>.IsSupported
            || typeof(T) == typeof(char) || typeof(T) == typeof(bool)
            || typeof(T) == typeof(decimal) || typeof(T) == typeof(Half)
            || typeof(T) == typeof(Int128) || typeof(T) == typeof(UInt128)
            || typeof(T) == typeof(TimeSpan) || typeof(T) == typeof(DateTime)
            || typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(DateOnly)
            || typeof(T) == typeof(TimeOnly);
    }

    // A window value and the slot it arrived in. The value is stored inline so a sift compares without a
    // second load; the slot lets the sift keep _where current.
    private readonly struct Entry
    {
        public readonly T Value;
        public readonly int Slot;

        public Entry(T value, int slot)
        {
            Value = value;
            Slot = slot;
        }
    }
}
