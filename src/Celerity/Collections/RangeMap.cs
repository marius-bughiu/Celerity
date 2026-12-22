using System.Collections;

namespace Celerity.Collections;

/// <summary>
/// A <see cref="RangeMap{TKey, TValue, TComparer}"/> ordered by <see cref="Comparer{T}.Default"/> — the
/// convenience alias that closes over <see cref="DefaultComparer{T}"/>, exactly as
/// <see cref="IntervalTree{TKey, TValue}"/> fronts its comparer-parameterized form.
/// </summary>
/// <typeparam name="TKey">The key type. Must be orderable by <see cref="Comparer{T}.Default"/>.</typeparam>
/// <typeparam name="TValue">The value mapped over each range.</typeparam>
public sealed class RangeMap<TKey, TValue> : RangeMap<TKey, TValue, DefaultComparer<TKey>>
{
    /// <summary>Initializes a new, empty map ordered by <see cref="Comparer{T}.Default"/>.</summary>
    public RangeMap()
    {
    }

    /// <summary>
    /// Initializes a new map ordered by <see cref="Comparer{T}.Default"/> and fills it by assigning each of
    /// <paramref name="source"/>'s intervals in turn, so a later interval overwrites an earlier one where they
    /// overlap.
    /// </summary>
    /// <param name="source">The assignments to apply, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">An interval's end orders before its start.</exception>
    public RangeMap(IEnumerable<Interval<TKey, TValue>> source)
        : base(source)
    {
    }

    /// <summary>
    /// Initializes a new, empty map ordered by <see cref="Comparer{T}.Default"/> that decides which adjacent
    /// ranges merge by <paramref name="valueComparer"/>.
    /// </summary>
    /// <param name="valueComparer">
    /// The equality that decides when two adjacent ranges carry the same value and merge, and when an
    /// assignment is a no-op; <c>null</c> for <see cref="EqualityComparer{T}.Default"/>.
    /// </param>
    /// <remarks>
    /// As with <see cref="Dictionary{TKey, TValue}"/>'s comparer and source constructors, an untyped
    /// <c>null</c> or <c>default</c> argument matches this overload and the <c>source</c> one alike; cast it to
    /// the parameter type you mean. An argument whose static type implements both interfaces is ambiguous too;
    /// cast it to <c>IEnumerable&lt;Interval&lt;TKey, TValue&gt;&gt;</c> to preserve the source-constructor meaning.
    /// </remarks>
    public RangeMap(IEqualityComparer<TValue>? valueComparer)
        : base(default(DefaultComparer<TKey>), valueComparer)
    {
    }

    /// <summary>
    /// Initializes a new map ordered by <see cref="Comparer{T}.Default"/> that decides which adjacent ranges
    /// merge by <paramref name="valueComparer"/>, and fills it by assigning each of <paramref name="source"/>'s
    /// intervals in turn, so a later interval overwrites an earlier one where they overlap.
    /// </summary>
    /// <param name="source">The assignments to apply, in order.</param>
    /// <param name="valueComparer">
    /// The equality that decides when two adjacent ranges carry the same value and merge, and when an
    /// assignment is a no-op; <c>null</c> for <see cref="EqualityComparer{T}.Default"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">An interval's end orders before its start.</exception>
    public RangeMap(IEnumerable<Interval<TKey, TValue>> source, IEqualityComparer<TValue>? valueComparer)
        : base(source, default(DefaultComparer<TKey>), valueComparer)
    {
    }
}

/// <summary>
/// A <b>range map</b>: a mutable map from <b>disjoint half-open ranges</b> <c>[start, end)</c> of keys to
/// values. Assigning a value to a range overwrites whatever that range held — splitting any stored range that
/// straddles either edge — and ranges that end up adjacent with equal values merge into one. A point lookup
/// is a single <c>O(log n)</c> descent, and an assignment costs <c>O((k + 1) log n)</c> for the <c>k</c>
/// stored ranges it overwrites.
/// </summary>
/// <typeparam name="TKey">The key type, ordered by <typeparamref name="TComparer"/>.</typeparam>
/// <typeparam name="TValue">The value mapped over each range.</typeparam>
/// <typeparam name="TComparer">
/// The comparer that orders the keys. Must be a value type implementing <see cref="IComparer{T}"/> so the JIT
/// can devirtualize and inline it. Use <see cref="DefaultComparer{T}"/> (or the two-parameter
/// <see cref="RangeMap{TKey, TValue}"/> alias) for the natural order.
/// </typeparam>
/// <remarks>
/// <para>
/// .NET ships nothing for this. The idiomatic hand-roll is a <see cref="List{T}"/> of ranges kept sorted by
/// start: binary search answers a lookup well, but every assignment in the middle memmoves the tail, so an
/// edit is <c>O(n)</c>. <see cref="SortedDictionary{TKey, TValue}"/> cannot even answer the lookup, because it
/// has no floor query. This is Guava's <c>TreeRangeMap</c> and boost's <c>interval_map</c>: an IP-range or
/// keyspace ownership table edited as shards move, an allocator's used-versus-free map, effective-dated
/// configuration edited in place, a text editor's style runs, a calendar's availability.
/// </para>
/// <para>
/// It is not <see cref="IntervalTree{TKey, TValue, TComparer}"/>. That type is build-once and keeps
/// overlapping ranges as distinct entries, answering <i>which ranges cover this point</i>. This one is mutable
/// and never holds two ranges over the same key, so a point maps to at most one value.
/// </para>
/// <para>
/// <b>Canonical form.</b> Stored ranges are non-empty, pairwise disjoint and in ascending order, and no two
/// adjacent ranges — one ending exactly where the next begins — carry equal values; those are always merged.
/// Equality is the value comparer's, <see cref="EqualityComparer{T}.Default"/> unless one is supplied. So the
/// same sequence of point-to-value facts always produces the same ranges, whatever order it was assigned in,
/// and <see cref="Count"/> is the number of maximal runs rather than the number of assignments made. A merged
/// range carries the value most recently stored in it.
/// </para>
/// <para>
/// <b>A write that changes nothing is a no-op.</b> Assigning a value to a range that one stored range already
/// covers with an equal value, removing a range that holds nothing, assigning or removing an empty range, and
/// clearing an empty map all leave the map untouched — including which of two equal values it holds — and do
/// not invalidate active enumerators, matching the library's family-wide rule.
/// </para>
/// <para>
/// <b>Layout.</b> The ranges live in a <see cref="BTreeDictionary{TKey, TValue, TComparer}"/> keyed by each
/// range's <i>end</i>. Because the ranges are disjoint, ordering them by end is ordering them by start, and the
/// range that covers a key <c>x</c>, if any, is simply the first one ending after <c>x</c> — one upper-bound
/// descent through nodes of up to 31 keys. The map allocates only as that tree grows; lookups, the enumerators
/// and <see cref="EnumerateOverlapping"/> allocate nothing.
/// </para>
/// <para>
/// <b>What it wins and what it does not.</b> The write is the reason to use it: at 100,000 ranges an assignment
/// measures 8.6–8.8x a sorted <see cref="List{T}"/> patched in place in warmed Apple M4 / .NET 10 runs.
/// The gap grows with the map, since the list's assignment is an <c>O(n)</c> memmove. Every read loses to
/// that list's binary search — a lookup by
/// 1.5x, a window walk by about 3x — and at 1,000 ranges the list wins the write too. A map built once and then
/// only read belongs in a sorted array.
/// </para>
/// <para>
/// A <c>null</c> key is legal wherever <typeparamref name="TComparer"/> orders it, as in
/// <see cref="BTreeDictionary{TKey, TValue, TComparer}"/>. Neither the key comparer nor the value comparer may
/// use the map it serves. This type is not thread-safe; concurrent callers must synchronize externally.
/// </para>
/// </remarks>
public class RangeMap<TKey, TValue, TComparer> : IReadOnlyCollection<Interval<TKey, TValue>>
    where TComparer : struct, IComparer<TKey>
{
    // One stored range: its inclusive start and its value. The exclusive end is the tree key.
    private readonly struct Segment
    {
        internal readonly TKey Start;
        internal readonly TValue? Value;

        internal Segment(TKey start, TValue? value)
        {
            Start = start;
            Value = value;
        }
    }

    private readonly BTreeDictionary<TKey, Segment, TComparer> _segments;
    private readonly IEqualityComparer<TValue> _valueComparer;

    // Not readonly: a readonly field of a struct type is defensively copied on every member call, which would
    // put a copy on every comparison. Matches BTreeDictionary's comparer field.
    private TComparer _comparer;

    // Bumped by every write that changes what the map holds, and by one that a comparer cuts short once it has started
    // to apply, whether or not it had changed anything yet. The tree has a version of its own, but checking this one
    // first is what lets an enumerator report the map, not its storage.
    private int _version;

    /// <summary>Initializes a new, empty map ordered by <c>default(TComparer)</c>.</summary>
    public RangeMap()
        : this(default(TComparer), null)
    {
    }

    /// <summary>
    /// Initializes a new, empty map ordered by <paramref name="comparer"/>. Use this overload when
    /// <typeparamref name="TComparer"/> carries state.
    /// </summary>
    /// <param name="comparer">The comparer instance defining the key order.</param>
    public RangeMap(TComparer comparer)
        : this(comparer, null)
    {
    }

    /// <summary>
    /// Initializes a new, empty map ordered by <paramref name="comparer"/> that decides which adjacent ranges
    /// merge by <paramref name="valueComparer"/>.
    /// </summary>
    /// <param name="comparer">The comparer instance defining the key order.</param>
    /// <param name="valueComparer">
    /// The equality that decides when two adjacent ranges carry the same value and merge, and when an
    /// assignment is a no-op; <c>null</c> for <see cref="EqualityComparer{T}.Default"/>.
    /// </param>
    public RangeMap(TComparer comparer, IEqualityComparer<TValue>? valueComparer)
    {
        _comparer = comparer;
        _segments = new BTreeDictionary<TKey, Segment, TComparer>(comparer);
        _valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
    }

    /// <summary>
    /// Initializes a new map ordered by <c>default(TComparer)</c> and fills it by assigning each of
    /// <paramref name="source"/>'s intervals in turn, so a later interval overwrites an earlier one where they
    /// overlap.
    /// </summary>
    /// <param name="source">The assignments to apply, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">An interval's end orders before its start.</exception>
    public RangeMap(IEnumerable<Interval<TKey, TValue>> source)
        : this(source, default)
    {
    }

    /// <summary>
    /// Initializes a new map ordered by <paramref name="comparer"/> and fills it by assigning each of
    /// <paramref name="source"/>'s intervals in turn, so a later interval overwrites an earlier one where they
    /// overlap.
    /// </summary>
    /// <param name="source">The assignments to apply, in order.</param>
    /// <param name="comparer">The comparer instance defining the key order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">An interval's end orders before its start.</exception>
    public RangeMap(IEnumerable<Interval<TKey, TValue>> source, TComparer comparer)
        : this(source, comparer, null)
    {
    }

    /// <summary>
    /// Initializes a new map ordered by <paramref name="comparer"/> that decides which adjacent ranges merge
    /// by <paramref name="valueComparer"/>, and fills it by assigning each of <paramref name="source"/>'s
    /// intervals in turn, so a later interval overwrites an earlier one where they overlap. Seeding goes
    /// through the value comparer too, so equal neighbours in <paramref name="source"/> merge as they would
    /// under <see cref="Set"/>.
    /// </summary>
    /// <param name="source">The assignments to apply, in order.</param>
    /// <param name="comparer">The comparer instance defining the key order.</param>
    /// <param name="valueComparer">
    /// The equality that decides when two adjacent ranges carry the same value and merge, and when an
    /// assignment is a no-op; <c>null</c> for <see cref="EqualityComparer{T}.Default"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">An interval's end orders before its start.</exception>
    public RangeMap(
        IEnumerable<Interval<TKey, TValue>> source, TComparer comparer, IEqualityComparer<TValue>? valueComparer)
        : this(comparer, valueComparer)
    {
        ArgumentNullException.ThrowIfNull(source);

        foreach (Interval<TKey, TValue> interval in source)
        {
            if (_comparer.Compare(interval.Start, interval.End) > 0)
                throw new ArgumentException("An interval's end must not order before its start.", nameof(source));

            Set(interval.Start, interval.End, interval.Value);
        }
    }

    /// <summary>Gets the comparer that defines this map's key order.</summary>
    public TComparer Comparer => _comparer;

    /// <summary>
    /// Gets the number of stored ranges — maximal runs of keys mapped to one value, which is fewer than the
    /// assignments made whenever adjacent equal values merged.
    /// </summary>
    public int Count => _segments.Count;

    /// <summary>Gets the value mapped at <paramref name="key"/>, in <c>O(log n)</c>.</summary>
    /// <param name="key">The key to look up.</param>
    /// <returns>The value of the range containing <paramref name="key"/>.</returns>
    /// <exception cref="KeyNotFoundException">No stored range contains <paramref name="key"/>.</exception>
    public TValue this[TKey key]
    {
        get
        {
            if (!TryGetValue(key, out TValue? value))
                throw new KeyNotFoundException($"No range in the map contains the key '{key}'.");

            return value!;
        }
    }

    /// <summary>Looks up the value mapped at <paramref name="key"/>, in <c>O(log n)</c>.</summary>
    /// <param name="key">The key to look up.</param>
    /// <param name="value">The value of the range containing the key, or <c>default</c> when none does.</param>
    /// <returns><c>true</c> if a stored range contains <paramref name="key"/>.</returns>
    public bool TryGetValue(TKey key, out TValue? value)
    {
        if (TryFindContaining(key, out KeyValuePair<TKey, Segment> entry))
        {
            value = entry.Value.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Determines whether any stored range contains <paramref name="key"/>, in <c>O(log n)</c>.</summary>
    /// <param name="key">The key to look for.</param>
    /// <returns><c>true</c> if <paramref name="key"/> is mapped.</returns>
    public bool ContainsKey(TKey key) => TryFindContaining(key, out _);

    /// <summary>
    /// Gets the whole stored range that contains <paramref name="key"/> — its bounds and its value — in
    /// <c>O(log n)</c>. Because adjacent equal values are always merged, it is the maximal run of keys that
    /// map to that value.
    /// </summary>
    /// <param name="key">The key to look up.</param>
    /// <param name="range">The containing range, or <c>default</c> when no range contains the key.</param>
    /// <returns><c>true</c> if a stored range contains <paramref name="key"/>.</returns>
    public bool TryGetRange(TKey key, out Interval<TKey, TValue> range)
    {
        if (TryFindContaining(key, out KeyValuePair<TKey, Segment> entry))
        {
            range = new Interval<TKey, TValue>(entry.Value.Start, entry.Key, entry.Value.Value);
            return true;
        }

        range = default;
        return false;
    }

    /// <summary>
    /// Maps every key in <c>[start, end)</c> to <paramref name="value"/>, overwriting whatever that range
    /// held. A stored range that straddles either edge is split and keeps its value outside the assignment,
    /// and the result is merged with an adjacent range carrying an equal value. Costs
    /// <c>O((k + 1) log n)</c> for the <c>k</c> stored ranges overwritten.
    /// </summary>
    /// <param name="start">The inclusive lower bound of the range.</param>
    /// <param name="end">The exclusive upper bound of the range.</param>
    /// <param name="value">The value to map over the range.</param>
    /// <remarks>
    /// An empty range (<paramref name="start"/> equal to <paramref name="end"/>) covers no key, so assigning
    /// it changes nothing. Neither does assigning a value to a range one stored range already covers with an
    /// equal value; in both cases the map, and every active enumerator, is left untouched.
    /// <para>
    /// If <typeparamref name="TComparer"/> or the value comparer throws, keys outside <c>[start, end)</c> keep
    /// their values, and each key inside keeps its old value or is unmapped. A value comparer that throws
    /// leaves the map unchanged. Active enumerators are invalidated once anything may have changed.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="end"/> orders before <paramref name="start"/>.</exception>
    public void Set(TKey start, TKey end, TValue? value)
    {
        if (IsEmptyRange(start, end))
            return;

        // Plan first: how every neighbour orders against start and end, and every call to the value comparer, is
        // settled before the first write, so a throw up to there leaves the map untouched. Applying the plan still
        // searches the tree, but a key comparer that throws then costs only keys inside [start, end) their values.
        bool haveFirst = _segments.TryGetUpperBound(start, out KeyValuePair<TKey, Segment> first);
        bool firstStraddlesStart = haveFirst && _comparer.Compare(first.Value.Start, start) < 0;
        int firstEndOrder = haveFirst ? _comparer.Compare(first.Key, end) : -1;

        // The only no-op a non-empty assignment can be: in canonical form, a range already mapped to an equal
        // value throughout is necessarily a single stored range, since two adjacent equal ones would have been
        // merged. It is the first range ending after start, starting at or before start and ending at or after
        // end.
        bool firstCovers = haveFirst
            && firstEndOrder >= 0
            && (firstStraddlesStart || _comparer.Compare(first.Value.Start, start) == 0);
        if (firstCovers && _valueComparer.Equals(first.Value.Value, value))
            return;

        if (firstStraddlesStart && firstEndOrder > 0)
        {
            // One stored range runs past both edges: split it around the assignment, then fill the hole.
            _version++;
            SplitAround(first.Key, first.Value, start, end);
            _segments.Add(end, new Segment(start, value));
            return;
        }

        // The left neighbour X: the range straddling start, or else the one ending exactly at start (keyed by
        // start). Either merges with the assignment when its value is equal.
        bool haveLeft = firstStraddlesStart;
        KeyValuePair<TKey, Segment> left = first;
        if (!haveLeft && _segments.TryGetValue(start, out Segment adjacentLeft))
        {
            haveLeft = true;
            left = new KeyValuePair<TKey, Segment>(start, adjacentLeft);
        }

        // The right neighbour Y: the first range ending after end, when it starts at or before end — straddling
        // end, or beginning exactly there. Ranges keyed after end are untouched by the clearing below.
        KeyValuePair<TKey, Segment> right = first;
        int rightStartOrder = haveFirst && (firstEndOrder > 0 || _segments.TryGetUpperBound(end, out right))
            ? _comparer.Compare(right.Value.Start, end)
            : 1;
        bool haveRight = rightStartOrder <= 0;

        bool mergeLeft = haveLeft && _valueComparer.Equals(left.Value.Value, value);
        bool mergeRight = haveRight && _valueComparer.Equals(right.Value.Value, value);

        // Apply. Each removal below is all-or-nothing on its own, and the writes after it change keys and
        // values in place, so a throw part-way can only leave keys inside [start, end) unmapped.
        _version++;
        if (haveFirst && firstEndOrder <= 0)
            RemoveInside(first.Key, firstStraddlesStart, firstEndOrder, start, end, out _);

        if (mergeLeft && mergeRight)
        {
            // Both neighbours carry the value: the right one grows to cover the left one, which goes. The
            // removal searches before it changes anything, so a throw there can be undone exactly.
            BTreeDictionary<TKey, Segment, TComparer>.EntryRef y = _segments.GetEntryRef(right.Key);
            Segment oldRight = y.Value;
            y.Value = new Segment(left.Value.Start, value);
            try
            {
                _segments.RemovePresent(left.Key);
            }
            catch
            {
                y.Value = oldRight;
                throw;
            }

            return;
        }

        // Look both neighbours up before writing to either: the references stay valid until the tree changes
        // shape, and nothing below changes its shape until the final Add.
        // A neighbour that only touches the assignment and does not merge with it is outside it: leave it alone.
        BTreeDictionary<TKey, Segment, TComparer>.EntryRef x =
            firstStraddlesStart || mergeLeft ? _segments.GetEntryRef(left.Key) : default;
        BTreeDictionary<TKey, Segment, TComparer>.EntryRef r =
            rightStartOrder < 0 || mergeRight ? _segments.GetEntryRef(right.Key) : default;

        if (mergeLeft)
        {
            // Nothing is keyed in (left.Key, end] any more, so moving the left range's key to end keeps the
            // order. It takes the new value: a merged range carries the value most recently stored in it.
            x.Key = end;
            x.Value = new Segment(left.Value.Start, value);
        }
        else if (firstStraddlesStart)
        {
            x.Key = start;
        }

        // Merging both ways returned above, so a right merge here starts at start.
        if (mergeRight)
            r.Value = new Segment(start, value);
        else if (rightStartOrder < 0)
            r.Value = new Segment(end, right.Value.Value);

        if (!mergeLeft && !mergeRight)
            _segments.Add(end, new Segment(start, value));
    }

    /// <summary>
    /// Unmaps every key in <c>[start, end)</c>. A stored range that straddles either edge is split and keeps
    /// its value outside the removed range. Costs <c>O((k + 1) log n)</c> for the <c>k</c> stored ranges it
    /// touches.
    /// </summary>
    /// <param name="start">The inclusive lower bound of the range.</param>
    /// <param name="end">The exclusive upper bound of the range.</param>
    /// <returns>
    /// <c>true</c> if any key in the range was mapped; <c>false</c> if the range held nothing, in which case
    /// the map and every active enumerator are left untouched.
    /// </returns>
    /// <remarks>
    /// If <typeparamref name="TComparer"/> throws, keys outside <c>[start, end)</c> keep their values, and
    /// each key inside keeps its value or is unmapped. Active enumerators are invalidated once anything may
    /// have changed.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="end"/> orders before <paramref name="start"/>.</exception>
    public bool Remove(TKey start, TKey end)
    {
        if (IsEmptyRange(start, end)
            || !_segments.TryGetUpperBound(start, out KeyValuePair<TKey, Segment> first)
            || _comparer.Compare(first.Value.Start, end) >= 0)
        {
            return false;
        }

        bool firstStraddlesStart = _comparer.Compare(first.Value.Start, start) < 0;
        int firstEndOrder = _comparer.Compare(first.Key, end);

        if (firstStraddlesStart && firstEndOrder > 0)
        {
            _version++;
            SplitAround(first.Key, first.Value, start, end);
            return true;
        }

        // The first range ending after end keeps only what lies past end. Unless that is the first range itself, it is
        // the one where the removals stop, so it takes no search of its own.
        _version++;
        KeyValuePair<TKey, Segment> right = first;
        bool trimRight = firstEndOrder > 0
            || (RemoveInside(first.Key, firstStraddlesStart, firstEndOrder, start, end, out right)
                && _comparer.Compare(right.Value.Start, end) < 0);

        BTreeDictionary<TKey, Segment, TComparer>.EntryRef x =
            firstStraddlesStart ? _segments.GetEntryRef(first.Key) : default;
        BTreeDictionary<TKey, Segment, TComparer>.EntryRef r = trimRight ? _segments.GetEntryRef(right.Key) : default;

        // A range straddling start ends there now; nothing is keyed in [start, its old end), so the order holds.
        if (firstStraddlesStart)
            x.Key = start;

        if (trimRight)
            r.Value = new Segment(end, right.Value.Value);

        return true;
    }

    /// <summary>
    /// Determines whether any key in <c>[start, end)</c> is mapped, in <c>O(log n)</c>. An empty range
    /// overlaps nothing.
    /// </summary>
    /// <param name="start">The inclusive lower bound of the range.</param>
    /// <param name="end">The exclusive upper bound of the range.</param>
    /// <returns><c>true</c> if at least one stored range overlaps <c>[start, end)</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="end"/> orders before <paramref name="start"/>.</exception>
    public bool Overlaps(TKey start, TKey end)
    {
        if (IsEmptyRange(start, end))
            return false;

        // The first range ending after start is the only candidate: every later one begins later still.
        return _segments.TryGetUpperBound(start, out KeyValuePair<TKey, Segment> first)
            && _comparer.Compare(first.Value.Start, end) < 0;
    }

    /// <summary>
    /// Enumerates, in ascending order, every stored range that overlaps <c>[start, end)</c>. The ranges are
    /// reported whole — a range straddling either edge is not clipped to the window — so the first may begin
    /// before <paramref name="start"/> and the last may end after <paramref name="end"/>. The scan seeks in
    /// <c>O(log n)</c> and then walks in order, so it costs <c>O(log n + k)</c> for <c>k</c> results.
    /// </summary>
    /// <param name="start">The inclusive lower bound of the window.</param>
    /// <param name="end">The exclusive upper bound of the window.</param>
    /// <returns>An allocation-free enumerable over the overlapping ranges.</returns>
    /// <exception cref="ArgumentException"><paramref name="end"/> orders before <paramref name="start"/>.</exception>
    public OverlapEnumerable EnumerateOverlapping(TKey start, TKey end)
    {
        ValidateRange(start, end);
        return new OverlapEnumerable(this, start, end);
    }

    /// <summary>Removes every range. Clearing an empty map is a no-op.</summary>
    public void Clear()
    {
        if (_segments.Count == 0)
            return;

        _segments.Clear();
        _version++;
    }

    /// <summary>
    /// Returns a struct enumerator over the stored ranges in ascending order. Iterating it via <c>foreach</c>
    /// allocates nothing.
    /// </summary>
    /// <returns>A struct enumerator over this map.</returns>
    public Enumerator GetEnumerator() => new Enumerator(this);

    IEnumerator<Interval<TKey, TValue>> IEnumerable<Interval<TKey, TValue>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // The range containing key is the first one ending after it, provided it also starts at or before it.
    private bool TryFindContaining(TKey key, out KeyValuePair<TKey, Segment> entry) =>
        _segments.TryGetUpperBound(key, out entry) && _comparer.Compare(entry.Value.Start, key) <= 0;

    private bool IsEmptyRange(TKey start, TKey end)
    {
        int order = _comparer.Compare(start, end);
        if (order > 0)
            ThrowEndBeforeStart();

        return order == 0;
    }

    private void ValidateRange(TKey start, TKey end)
    {
        if (_comparer.Compare(start, end) > 0)
            ThrowEndBeforeStart();
    }

    private static void ThrowEndBeforeStart() =>
        throw new ArgumentException("end must not order before start.", "end");

    // Removes every stored range lying wholly inside [start, end): the ranges a write overwrites outright. The caller
    // passes what it knows about the first range ending after start: its key, whether it straddles start (and so
    // stays), and how that key orders against end, which is never after it. Each removal is all-or-nothing, so a
    // comparer that throws part-way leaves only some of them removed. Returns whether a range ending after end stopped
    // the search, and hands that range back; when the last one removed ends exactly at end there is nothing to look for.
    private bool RemoveInside(
        TKey firstKey, bool firstStraddlesStart, int endOrder, TKey start, TKey end, out KeyValuePair<TKey, Segment> next)
    {
        if (!firstStraddlesStart)
            _segments.Remove(firstKey);

        // A range ending exactly at end is the last one that can lie inside.
        TKey after = firstStraddlesStart ? firstKey : start;
        next = default;
        while (endOrder < 0 && _segments.TryGetUpperBound(after, out next))
        {
            endOrder = _comparer.Compare(next.Key, end);
            if (endOrder > 0)
                return true;

            _segments.Remove(next.Key);
        }

        return false;
    }

    // Cuts [start, end) out of the stored range keyed `key`, which runs past both edges, leaving its parts
    // before start and after end. The range is re-keyed to start in place — no key orders between them — and
    // its tail is added back. Add searches before it changes the tree, so if the comparer throws there, undoing the
    // re-key restores the range exactly.
    private void SplitAround(TKey key, Segment segment, TKey start, TKey end)
    {
        BTreeDictionary<TKey, Segment, TComparer>.EntryRef slot = _segments.GetEntryRef(key);
        slot.Key = start;
        try
        {
            _segments.Add(key, new Segment(end, segment.Value));
        }
        catch
        {
            slot.Key = key;
            throw;
        }
    }

    /// <summary>
    /// A struct enumerator over a <see cref="RangeMap{TKey, TValue, TComparer}"/>'s stored ranges in ascending
    /// order. Iterating it via <c>foreach</c> allocates nothing.
    /// </summary>
    public struct Enumerator : IEnumerator<Interval<TKey, TValue>>
    {
        private readonly RangeMap<TKey, TValue, TComparer> _map;
        private readonly int _version;
        private BTreeDictionary<TKey, Segment, TComparer>.Enumerator _inner;
        private Interval<TKey, TValue> _current;

        internal Enumerator(RangeMap<TKey, TValue, TComparer> map)
        {
            _map = map;
            _version = map._version;
            _inner = map._segments.GetEnumerator();
            _current = default;
        }

        /// <summary>Gets the range at the current position of the enumerator.</summary>
        public readonly Interval<TKey, TValue> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Advances the enumerator to the next range.</summary>
        /// <returns><c>true</c> if there is a next range; otherwise <c>false</c>.</returns>
        /// <exception cref="InvalidOperationException">The map was modified during enumeration.</exception>
        public bool MoveNext()
        {
            if (_version != _map._version)
                ThrowModified();

            if (!_inner.MoveNext())
            {
                _current = default;
                return false;
            }

            KeyValuePair<TKey, Segment> entry = _inner.Current;
            _current = new Interval<TKey, TValue>(entry.Value.Start, entry.Key, entry.Value.Value);
            return true;
        }

        /// <summary>Resets the enumerator to before the first range.</summary>
        /// <exception cref="InvalidOperationException">The map was modified during enumeration.</exception>
        public void Reset()
        {
            if (_version != _map._version)
                ThrowModified();

            _inner.Reset();
            _current = default;
        }

        /// <summary>Releases resources used by the enumerator. This is a no-op.</summary>
        public readonly void Dispose()
        {
        }
    }

    /// <summary>
    /// The result of <see cref="EnumerateOverlapping"/>: an allocation-free view over the stored ranges that
    /// overlap one window, in ascending order.
    /// </summary>
    public readonly struct OverlapEnumerable : IEnumerable<Interval<TKey, TValue>>
    {
        private readonly RangeMap<TKey, TValue, TComparer> _map;
        private readonly TKey _start;
        private readonly TKey _end;

        internal OverlapEnumerable(RangeMap<TKey, TValue, TComparer> map, TKey start, TKey end)
        {
            _map = map;
            _start = start;
            _end = end;
        }

        /// <summary>Returns a struct enumerator over the overlapping ranges.</summary>
        /// <returns>A struct enumerator over the ranges that overlap the window.</returns>
        public OverlapEnumerator GetEnumerator() => new OverlapEnumerator(_map, _start, _end);

        IEnumerator<Interval<TKey, TValue>> IEnumerable<Interval<TKey, TValue>>.GetEnumerator() => GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// A struct enumerator over the stored ranges of a <see cref="RangeMap{TKey, TValue, TComparer}"/> that
    /// overlap one window, in ascending order.
    /// </summary>
    public struct OverlapEnumerator : IEnumerator<Interval<TKey, TValue>>
    {
        // The ranges overlapping [start, end) are exactly those ending after start and beginning before end. One
        // seek to the first end key at or past start, then an in-order walk that skips a range ending exactly at
        // start (it stops where the window begins) and closes at the first range beginning at or past end —
        // ascending by end means ascending by start, so every later range begins later still.
        private readonly RangeMap<TKey, TValue, TComparer> _map;
        private readonly TKey _start;
        private readonly TKey _end;
        private readonly int _version;

        // An empty window overlaps nothing — without this the walk would report the range straddling the
        // window's single point, which Overlaps denies.
        private readonly bool _emptyWindow;
        private BTreeDictionary<TKey, Segment, TComparer>.RangeEnumerator _inner;
        private bool _done;
        private Interval<TKey, TValue> _current;

        internal OverlapEnumerator(RangeMap<TKey, TValue, TComparer> map, TKey start, TKey end)
        {
            _map = map;
            _start = start;
            _end = end;
            _version = map._version;
            _emptyWindow = map._comparer.Compare(start, end) == 0;
            _inner = map._segments.EnumerateFrom(start);
            _done = _emptyWindow;
            _current = default;
        }

        /// <summary>Gets the range at the current position of the enumerator.</summary>
        public readonly Interval<TKey, TValue> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Advances the enumerator to the next overlapping range.</summary>
        /// <returns><c>true</c> if there is a next range; otherwise <c>false</c>.</returns>
        /// <exception cref="InvalidOperationException">The map was modified during enumeration.</exception>
        public bool MoveNext()
        {
            if (_version != _map._version)
                ThrowModified();

            while (!_done && _inner.MoveNext())
            {
                KeyValuePair<TKey, Segment> entry = _inner.Current;
                if (_map._comparer.Compare(entry.Value.Start, _end) >= 0)
                    break;

                if (_map._comparer.Compare(entry.Key, _start) == 0)
                    continue;

                _current = new Interval<TKey, TValue>(entry.Value.Start, entry.Key, entry.Value.Value);
                return true;
            }

            _done = true;
            _current = default;
            return false;
        }

        /// <summary>Resets the enumerator to before the first overlapping range.</summary>
        /// <exception cref="InvalidOperationException">The map was modified during enumeration.</exception>
        public void Reset()
        {
            if (_version != _map._version)
                ThrowModified();

            _inner.Reset();
            _done = _emptyWindow;
            _current = default;
        }

        /// <summary>Releases resources used by the enumerator. This is a no-op.</summary>
        public readonly void Dispose()
        {
        }
    }

    private static void ThrowModified() =>
        throw new InvalidOperationException("The map was modified during enumeration.");
}
