using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Celerity.Collections;

/// <summary>
/// A <b>mutable, exact near-duplicate index</b> over 64-bit fingerprints: finds every stored fingerprint within a
/// Hamming distance of a query — the number of bits in which the two differ — without comparing the query against
/// every fingerprint.
/// </summary>
/// <typeparam name="TValue">The type of the value stored with each fingerprint.</typeparam>
/// <remarks>
/// <para>
/// <b>The workload.</b> Near-duplicate detection hashes each item to a short fingerprint built so that similar
/// items get fingerprints differing in few bits: SimHash for text (the scheme Google's web crawler used to drop
/// near-duplicate pages, at a distance of 3), aHash / dHash / pHash for images (a distance of up to about 10),
/// or a binary code from a learned hash. Detection then asks which stored fingerprints lie within distance
/// <c>k</c> of a new one. .NET has no index for it: the caller's option is a linear scan, one
/// <see cref="BitOperations.PopCount(ulong)"/> of <c>stored ^ query</c> per stored fingerprint, which is cheap per
/// item but grows with the collection. <see cref="EditDistanceIndex"/> answers the same question for strings
/// under Levenshtein distance, and <see cref="MinHashLshIndex{TKey, T, THasher}"/> for sets under Jaccard similarity,
/// approximately; neither takes a fingerprint.
/// </para>
/// <para>
/// <b>How it works.</b> The 64 bits are cut into <see cref="MaxDistance"/> <c>+ 1</c> contiguous blocks. Two
/// fingerprints that differ in at most <c>k</c> bits cannot differ in every one of <c>k + 1</c> blocks, so they
/// agree exactly on at least one block — the pigeonhole principle, and the block-table scheme of Manku, Jain and
/// Das Sarma (WWW 2007). Each block keeps a hash table keyed by that block's bits, so a query makes
/// <c>k + 1</c> lookups and computes a distance only for the fingerprints that agree with it on some block. The
/// results are <b>exact</b>: every fingerprint within the distance is reported, once, with its true distance. A
/// fingerprint is reported only from the first block it agrees on, so no result is repeated and no seen-set is
/// kept. Each table stores the fingerprint inline beside its entry, so a query reads contiguous memory and
/// touches the entries themselves only for the fingerprints it reports.
/// </para>
/// <para>
/// <b>What it costs.</b> Every fingerprint is stored once per block, so memory grows with
/// <see cref="MaxDistance"/>: about <c>24 (k + 1)</c> to <c>48 (k + 1)</c> bytes a fingerprint for the block
/// tables (load factor 0.25 to 0.5), plus 8 bytes and one <typeparamref name="TValue"/> in the dense entry arrays.
/// And blocks narrow as <c>k</c> grows: a block of <c>w</c> bits has at most <c>2^w</c> values, so for uniformly
/// random fingerprints each value is shared by about <c>Count / 2^w</c> others, and every one of those is a
/// candidate the query checks. At <c>k = 3</c> (16-bit blocks) that is about 60 candidates a query even at a
/// million fingerprints; past <c>k ≈ 10</c> (5-bit blocks) the candidates approach the whole collection, and the
/// linear scan is the better choice. Fingerprints whose bits are far from uniform — a block that is constant
/// across the collection — inflate the candidates the same way; correctness is unaffected.
/// </para>
/// <para>
/// <b>Duplicates.</b> The index is a multimap: the same fingerprint may be added any number of times, with the
/// same or different values, and each addition is a separate entry. <see cref="Remove"/> removes one entry that
/// matches both the fingerprint and the value.
/// </para>
/// <para>
/// Not thread-safe. Enumeration order is unspecified, and a removal can move another entry; enumerators are
/// invalidated by any change.
/// </para>
/// </remarks>
public sealed class HammingIndex<TValue> : IReadOnlyCollection<KeyValuePair<ulong, TValue>>
{
    /// <summary>
    /// The largest supported <see cref="MaxDistance"/>. At 15 the 64 bits are cut into sixteen 4-bit blocks;
    /// beyond it the blocks would be so narrow that a query checks more candidates than a linear scan would.
    /// </summary>
    public const int MaxSupportedDistance = 15;

    // The most entries an index can hold. The block tables are kept at twice the dense capacity, a power of
    // two, so this keeps every table at 2^30 cells — the largest power of two an array can hold.
    private const int MaxCount = 1 << 29;

    private const int MinDenseCapacity = 4;

    private readonly int _maxDistance;
    private readonly int _blockCount;

    // Per block: the bit offset of the block and the mask of its bits in place.
    private readonly int[] _blockShifts;
    private readonly ulong[] _blockMasks;

    // Per block, an open-addressed (linear-probing) multimap keyed by the block's bits. _cellSlots holds the
    // entry's dense slot plus one (0 marks an empty cell); _cellFingerprints holds the entry's whole fingerprint,
    // so the probe loop never leaves the table.
    private ulong[][] _cellFingerprints;
    private int[][] _cellSlots;
    private int _tableMask;
    private int _hashShift;

    // Dense entries.
    private ulong[] _fingerprints;
    private TValue[] _values;
    private int _count;
    private int _version;

    /// <summary>Initializes an empty index that answers queries up to <paramref name="maxDistance"/> bits.</summary>
    /// <param name="maxDistance">
    /// The largest Hamming distance any query may ask for, in <c>[0, </c><see cref="MaxSupportedDistance"/><c>]</c>.
    /// It is fixed for the index's lifetime because it decides how the fingerprints are partitioned: pick the
    /// threshold the workload uses (3 is the usual SimHash threshold) rather than a generous upper bound, since a
    /// larger value costs memory and query time.
    /// </param>
    /// <param name="capacity">The number of entries to size for up front. Must not be negative.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxSupportedDistance"/><c>]</c>, or
    /// <paramref name="capacity"/> is negative or larger than the index can hold.
    /// </exception>
    public HammingIndex(int maxDistance, int capacity = 0)
    {
        if ((uint)maxDistance > MaxSupportedDistance)
            throw new ArgumentOutOfRangeException(nameof(maxDistance), maxDistance,
                $"The distance must be between 0 and {MaxSupportedDistance}.");
        if ((uint)capacity > MaxCount)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity,
                $"The capacity must be between 0 and {MaxCount}.");

        _maxDistance = maxDistance;
        _blockCount = maxDistance + 1;
        _blockShifts = new int[_blockCount];
        _blockMasks = new ulong[_blockCount];

        // Spread the 64 bits as evenly as possible: the first (64 % blocks) blocks take one extra bit.
        int baseWidth = 64 / _blockCount;
        int wider = 64 % _blockCount;
        int shift = 0;
        for (int j = 0; j < _blockCount; j++)
        {
            int width = baseWidth + (j < wider ? 1 : 0);
            _blockShifts[j] = shift;
            _blockMasks[j] = (width == 64 ? ulong.MaxValue : (1UL << width) - 1) << shift;
            shift += width;
        }

        int dense = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, MinDenseCapacity));
        _fingerprints = new ulong[dense];
        _values = new TValue[dense];
        _cellFingerprints = new ulong[_blockCount][];
        _cellSlots = new int[_blockCount][];
        AllocateTables(dense * 2);
    }

    /// <summary>
    /// The largest Hamming distance a query may ask for, fixed at construction.
    /// </summary>
    public int MaxDistance => _maxDistance;

    /// <summary>The number of entries in the index.</summary>
    public int Count => _count;

    // ---- mutation -----------------------------------------------------------------------------------

    /// <summary>Adds a fingerprint and its value. A fingerprint already present is added again, as a new entry.</summary>
    /// <param name="fingerprint">The 64-bit fingerprint.</param>
    /// <param name="value">The value to store with it.</param>
    /// <exception cref="InvalidOperationException">The index already holds the most entries it can.</exception>
    public void Add(ulong fingerprint, TValue value)
    {
        if (_count == _fingerprints.Length)
            Grow();

        int slot = _count;
        _version++;
        _fingerprints[slot] = fingerprint;
        _values[slot] = value;
        for (int j = 0; j < _blockCount; j++)
            Insert(j, fingerprint, slot);
        _count = slot + 1;
    }

    /// <summary>
    /// Removes one entry whose fingerprint is <paramref name="fingerprint"/> and whose value equals
    /// <paramref name="value"/> under <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    /// <param name="fingerprint">The fingerprint of the entry to remove.</param>
    /// <param name="value">The value of the entry to remove.</param>
    /// <returns><c>true</c> if an entry was removed; <c>false</c> if no entry matched both.</returns>
    /// <remarks>
    /// When several entries match, which one is removed is unspecified; they are indistinguishable. Removal
    /// moves the most recently stored entry into the freed position, which is why enumeration order is
    /// unspecified.
    /// </remarks>
    public bool Remove(ulong fingerprint, TValue value)
    {
        int slot = FindSlot(fingerprint, value);
        if (slot < 0)
            return false;

        _version++;
        for (int j = 0; j < _blockCount; j++)
            Delete(j, fingerprint, slot);

        int last = _count - 1;
        if (slot != last)
        {
            ulong moved = _fingerprints[last];
            for (int j = 0; j < _blockCount; j++)
                Relabel(j, moved, last, slot);
            _fingerprints[slot] = moved;
            _values[slot] = _values[last];
        }

        if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
            _values[last] = default!;
        _count = last;
        return true;
    }

    /// <summary>Removes every entry, keeping the allocated capacity.</summary>
    /// <remarks>Clearing an index that is already empty changes nothing and leaves enumerators valid.</remarks>
    public void Clear()
    {
        if (_count == 0)
            return;

        for (int j = 0; j < _blockCount; j++)
            Array.Clear(_cellSlots[j]);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
            Array.Clear(_values, 0, _count);
        _count = 0;
        _version++;
    }

    // ---- queries ------------------------------------------------------------------------------------

    /// <summary>
    /// Determines whether any stored fingerprint lies within <paramref name="maxDistance"/> bits of
    /// <paramref name="query"/>. Stops at the first match, which makes this the member for an "is this a
    /// near-duplicate?" check.
    /// </summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="maxDistance">The inclusive Hamming distance, in <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</param>
    /// <returns><c>true</c> if at least one stored fingerprint is within the distance; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</exception>
    public bool ContainsWithin(ulong query, int maxDistance)
    {
        ValidateDistance(maxDistance);
        AnyVisitor visitor = default;
        Search(query, maxDistance, ref visitor);
        return visitor.Found;
    }

    /// <summary>Counts the entries whose fingerprint lies within <paramref name="maxDistance"/> bits of <paramref name="query"/>.</summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="maxDistance">The inclusive Hamming distance, in <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</param>
    /// <returns>The number of matching entries.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</exception>
    public int CountWithin(ulong query, int maxDistance)
    {
        ValidateDistance(maxDistance);
        CountVisitor visitor = default;
        Search(query, maxDistance, ref visitor);
        return visitor.Count;
    }

    /// <summary>
    /// Writes the entries whose fingerprint lies within <paramref name="maxDistance"/> bits of
    /// <paramref name="query"/> into <paramref name="destination"/>, allocating nothing.
    /// </summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="maxDistance">The inclusive Hamming distance, in <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</param>
    /// <param name="destination">The buffer to fill.</param>
    /// <param name="destinationIndex">The position in <paramref name="destination"/> to start writing at.</param>
    /// <returns>The number of matches written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxDistance"/><c>]</c>, or
    /// <paramref name="destinationIndex"/> is outside <c>[0, destination.Length]</c>.
    /// </exception>
    /// <remarks>
    /// Writing stops when the buffer is full, so a return value equal to the remaining room may mean the matches
    /// were truncated. Size the buffer with <see cref="CountWithin"/> when every match is needed. Matches are
    /// reported in an unspecified order.
    /// </remarks>
    public int CopyWithin(ulong query, int maxDistance, HammingMatch<TValue>[] destination, int destinationIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if ((uint)destinationIndex > (uint)destination.Length)
            throw new ArgumentOutOfRangeException(nameof(destinationIndex), destinationIndex,
                "The index must be within the destination array.");
        ValidateDistance(maxDistance);
        if (destinationIndex == destination.Length)
            return 0;

        var visitor = new CopyVisitor(this, destination, destinationIndex);
        Search(query, maxDistance, ref visitor);
        return visitor.Written;
    }

    /// <summary>Returns the entries whose fingerprint lies within <paramref name="maxDistance"/> bits of <paramref name="query"/>.</summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="maxDistance">The inclusive Hamming distance, in <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</param>
    /// <returns>The matches in an unspecified order, or an empty array when none match.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</exception>
    /// <remarks>
    /// The convenience tier: it allocates the result and searches twice, once to size the array exactly and once
    /// to fill it. Use <see cref="CopyWithin"/> on a hot path.
    /// </remarks>
    public HammingMatch<TValue>[] GetWithin(ulong query, int maxDistance)
    {
        int count = CountWithin(query, maxDistance);
        if (count == 0)
            return Array.Empty<HammingMatch<TValue>>();

        var result = new HammingMatch<TValue>[count];
        CopyWithin(query, maxDistance, result);
        return result;
    }

    /// <summary>
    /// Finds the entry whose fingerprint is nearest to <paramref name="query"/>, among those within
    /// <see cref="MaxDistance"/> bits of it.
    /// </summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="nearest">The nearest entry, when one is found; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if some entry lies within <see cref="MaxDistance"/>; otherwise <c>false</c>.</returns>
    /// <remarks>When several entries are equally near, which one is returned is unspecified.</remarks>
    public bool TryFindNearest(ulong query, out HammingMatch<TValue> nearest) =>
        TryFindNearest(query, _maxDistance, out nearest);

    /// <summary>
    /// Finds the entry whose fingerprint is nearest to <paramref name="query"/>, among those within
    /// <paramref name="maxDistance"/> bits of it.
    /// </summary>
    /// <param name="query">The fingerprint to search around.</param>
    /// <param name="maxDistance">The inclusive Hamming distance, in <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</param>
    /// <param name="nearest">The nearest entry, when one is found; otherwise <c>default</c>.</param>
    /// <returns><c>true</c> if some entry lies within <paramref name="maxDistance"/>; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is outside <c>[0, </c><see cref="MaxDistance"/><c>]</c>.</exception>
    /// <remarks>When several entries are equally near, which one is returned is unspecified.</remarks>
    public bool TryFindNearest(ulong query, int maxDistance, out HammingMatch<TValue> nearest)
    {
        ValidateDistance(maxDistance);
        NearestVisitor visitor = new() { Slot = -1, Distance = int.MaxValue };
        Search(query, maxDistance, ref visitor);
        if (visitor.Slot < 0)
        {
            nearest = default;
            return false;
        }

        nearest = new HammingMatch<TValue>(_fingerprints[visitor.Slot], visitor.Distance, _values[visitor.Slot]);
        return true;
    }

    // ---- enumeration --------------------------------------------------------------------------------

    /// <summary>Returns an enumerator over the stored entries, in an unspecified order.</summary>
    /// <returns>A struct enumerator yielding each entry's fingerprint and value.</returns>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<ulong, TValue>> IEnumerable<KeyValuePair<ulong, TValue>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // ---- block tables -------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Home(int block, ulong fingerprint)
    {
        ulong key = (fingerprint & _blockMasks[block]) >> _blockShifts[block];
        return (int)(((key ^ (key >> 29)) * 0x9E3779B97F4A7C15UL) >> _hashShift);
    }

    private void Search<TVisitor>(ulong query, int maxDistance, ref TVisitor visitor)
        where TVisitor : struct, IMatchVisitor
    {
        int mask = _tableMask;
        for (int j = 0; j < _blockCount; j++)
        {
            ulong blockMask = _blockMasks[j];
            ulong[] cellFingerprints = _cellFingerprints[j];
            int[] cellSlots = _cellSlots[j];
            int i = Home(j, query);
            int stored;
            while ((stored = cellSlots[i]) != 0)
            {
                ulong difference = cellFingerprints[i] ^ query;
                if ((difference & blockMask) == 0)
                {
                    int distance = BitOperations.PopCount(difference);
                    if (distance <= maxDistance && !AgreesOnEarlierBlock(difference, j) &&
                        !visitor.Visit(stored - 1, distance))
                    {
                        return;
                    }
                }

                i = (i + 1) & mask;
            }
        }
    }

    // True when the two fingerprints (whose XOR is `difference`) agree on a block before `block`: the search
    // already met this entry there, so reporting it again would duplicate it.
    private bool AgreesOnEarlierBlock(ulong difference, int block)
    {
        for (int j = 0; j < block; j++)
        {
            if ((difference & _blockMasks[j]) == 0)
                return true;
        }

        return false;
    }

    private int FindSlot(ulong fingerprint, TValue value)
    {
        ulong[] cellFingerprints = _cellFingerprints[0];
        int[] cellSlots = _cellSlots[0];
        int i = Home(0, fingerprint);
        int stored;
        while ((stored = cellSlots[i]) != 0)
        {
            if (cellFingerprints[i] == fingerprint && EqualityComparer<TValue>.Default.Equals(_values[stored - 1], value))
                return stored - 1;
            i = (i + 1) & _tableMask;
        }

        return -1;
    }

    private void Insert(int block, ulong fingerprint, int slot)
    {
        int[] cellSlots = _cellSlots[block];
        int i = Home(block, fingerprint);
        while (cellSlots[i] != 0)
            i = (i + 1) & _tableMask;
        cellSlots[i] = slot + 1;
        _cellFingerprints[block][i] = fingerprint;
    }

    // Finds the cell holding `slot` in `block`'s table. The entry is known to be present, so the probe ends.
    private int Locate(int block, ulong fingerprint, int slot)
    {
        int[] cellSlots = _cellSlots[block];
        int i = Home(block, fingerprint);
        while (cellSlots[i] != slot + 1)
            i = (i + 1) & _tableMask;
        return i;
    }

    private void Relabel(int block, ulong fingerprint, int from, int to) =>
        _cellSlots[block][Locate(block, fingerprint, from)] = to + 1;

    // Linear-probing deletion by backward shift: no tombstones, so a probe still ends at the first empty cell.
    // After emptying cell `hole`, each later cell of the run moves back into the hole unless its home lies
    // cyclically within (hole, cell] — in which case moving it would put it before its home.
    private void Delete(int block, ulong fingerprint, int slot)
    {
        ulong[] cellFingerprints = _cellFingerprints[block];
        int[] cellSlots = _cellSlots[block];
        int mask = _tableMask;
        int hole = Locate(block, fingerprint, slot);
        int i = hole;
        while (true)
        {
            i = (i + 1) & mask;
            int stored = cellSlots[i];
            if (stored == 0)
                break;

            ulong candidate = cellFingerprints[i];
            int home = Home(block, candidate);
            if (((i - home) & mask) >= ((i - hole) & mask))
            {
                cellSlots[hole] = stored;
                cellFingerprints[hole] = candidate;
                hole = i;
            }
        }

        cellSlots[hole] = 0;
    }

    private void AllocateTables(int tableSize)
    {
        for (int j = 0; j < _blockCount; j++)
        {
            _cellFingerprints[j] = new ulong[tableSize];
            _cellSlots[j] = new int[tableSize];
        }

        _tableMask = tableSize - 1;
        _hashShift = 64 - BitOperations.Log2((uint)tableSize);
    }

    private void Grow()
    {
        int capacity = GrowCapacity(_fingerprints.Length);
        Array.Resize(ref _fingerprints, capacity);
        Array.Resize(ref _values, capacity);
        AllocateTables(capacity * 2);
        for (int slot = 0; slot < _count; slot++)
        {
            ulong fingerprint = _fingerprints[slot];
            for (int j = 0; j < _blockCount; j++)
                Insert(j, fingerprint, slot);
        }
    }

    [ExcludeFromCodeCoverage(Justification =
        "The full branch needs 2^29 entries and over 10 GB of block tables before it is reached.")]
    private static int GrowCapacity(int capacity)
    {
        if (capacity >= MaxCount)
            throw new InvalidOperationException($"The index cannot hold more than {MaxCount} entries.");
        return capacity * 2;
    }

    private void ValidateDistance(int maxDistance)
    {
        if ((uint)maxDistance > (uint)_maxDistance)
            throw new ArgumentOutOfRangeException(nameof(maxDistance), maxDistance,
                $"The distance must be between 0 and this index's MaxDistance, {_maxDistance}.");
    }

    // ---- visitors -----------------------------------------------------------------------------------

    private interface IMatchVisitor
    {
        // Returns false to stop the search.
        bool Visit(int slot, int distance);
    }

    private struct AnyVisitor : IMatchVisitor
    {
        public bool Found;

        public bool Visit(int slot, int distance)
        {
            Found = true;
            return false;
        }
    }

    private struct CountVisitor : IMatchVisitor
    {
        public int Count;

        public bool Visit(int slot, int distance)
        {
            Count++;
            return true;
        }
    }

    private struct NearestVisitor : IMatchVisitor
    {
        public int Slot;
        public int Distance;

        public bool Visit(int slot, int distance)
        {
            if (distance < Distance)
            {
                Slot = slot;
                Distance = distance;
            }

            // An exact match cannot be beaten.
            return distance != 0;
        }
    }

    private struct CopyVisitor : IMatchVisitor
    {
        private readonly HammingIndex<TValue> _index;
        private readonly HammingMatch<TValue>[] _destination;
        private readonly int _start;
        private int _next;

        public CopyVisitor(HammingIndex<TValue> index, HammingMatch<TValue>[] destination, int start)
        {
            _index = index;
            _destination = destination;
            _start = start;
            _next = start;
        }

        public readonly int Written => _next - _start;

        public bool Visit(int slot, int distance)
        {
            _destination[_next++] = new HammingMatch<TValue>(_index._fingerprints[slot], distance, _index._values[slot]);
            return _next < _destination.Length;
        }
    }

    /// <summary>Enumerates the entries of a <see cref="HammingIndex{TValue}"/>.</summary>
    public struct Enumerator : IEnumerator<KeyValuePair<ulong, TValue>>
    {
        private readonly HammingIndex<TValue> _index;
        private readonly int _version;
        private int _next;
        private KeyValuePair<ulong, TValue> _current;

        internal Enumerator(HammingIndex<TValue> index)
        {
            _index = index;
            _version = index._version;
            _next = 0;
            _current = default;
        }

        /// <summary>Gets the entry at the current position: its fingerprint as the key and its value.</summary>
        public readonly KeyValuePair<ulong, TValue> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Advances to the next entry.</summary>
        /// <returns><see langword="true"/> if there was a next entry; otherwise <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">The index was modified after the enumerator was created.</exception>
        public bool MoveNext()
        {
            HammingIndex<TValue> index = _index;
            if (_version != index._version)
                ThrowModified();

            if (_next < index._count)
            {
                _current = new KeyValuePair<ulong, TValue>(index._fingerprints[_next], index._values[_next]);
                _next++;
                return true;
            }

            _current = default;
            return false;
        }

        /// <summary>Returns the enumerator to its initial position.</summary>
        /// <exception cref="InvalidOperationException">The index was modified after the enumerator was created.</exception>
        public void Reset()
        {
            if (_version != _index._version)
                ThrowModified();
            _next = 0;
            _current = default;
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
