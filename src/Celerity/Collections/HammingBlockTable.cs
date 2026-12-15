using System.Numerics;
using System.Runtime.CompilerServices;

namespace Celerity.Collections;

/// <summary>
/// One block's table inside a <see cref="HammingIndex{TValue}"/>: a multimap from the block's bits to the entries
/// whose fingerprint carries them, each key's entries kept as one contiguous bucket.
/// </summary>
/// <remarks>
/// <para>
/// A key table (open addressing, linear probing, at most half full) maps a key to its bucket's start, count and
/// capacity. The buckets live in one arena: a <see cref="ulong"/> array of the entries' fingerprints and a parallel
/// <see cref="int"/> array of their dense slots. The key itself is not stored; a key cell is matched by reading the
/// block's bits off the first fingerprint of its bucket, which is the line a query reads next anyway.
/// </para>
/// <para>
/// A full bucket moves to a region of twice its capacity at the end of the arena, and the old region becomes
/// garbage; when the arena runs out, every live bucket is copied into fresh arrays, back to back. So an add is
/// <c>O(1)</c> amortized however many entries share its key, and a removal is <c>O(1)</c>: each slot's position in
/// the arena is kept in <see cref="_positions"/>, and the bucket's last entry moves into the gap. A bucket that
/// falls to a quarter full gives back half its capacity, so churn cannot pin more cells than the live entries
/// need: the arena stays within a constant factor of the peak entry count.
/// </para>
/// <para>
/// Every allocation happens in <see cref="Reserve"/>, before anything observable changes, and only restructures
/// storage without changing what it holds; <see cref="Insert"/>, <see cref="Remove"/> and <see cref="Relabel"/>
/// allocate nothing. An <see cref="OutOfMemoryException"/> therefore leaves the table as it was.
/// </para>
/// </remarks>
internal sealed class HammingBlockTable
{
    private const int MinKeyCapacity = 8;
    private const int MinCellCapacity = 16;

    private readonly int _shift;
    private readonly ulong _mask;

    // The key table. A cell is empty when its count is 0; a bucket is deleted the moment it empties.
    private int[] _starts;
    private int[] _counts;
    private byte[] _capacityLogs;
    private int _keyMask;
    private int _hashShift;
    private int _keyCount;

    // The arena.
    private ulong[] _cellFingerprints;
    private int[] _cellSlots;
    private int _used;
    private int _live;

    // The arena position of each dense slot's entry.
    private int[] _positions;

    internal HammingBlockTable(int shift, int width, int slotCapacity)
    {
        _shift = shift;
        _mask = width == 64 ? ulong.MaxValue : (1UL << width) - 1;

        // A block of w bits has at most 2^w distinct keys, so its key table never needs more than twice that.
        long distinctKeys = width >= 31 ? slotCapacity : Math.Min(slotCapacity, 1L << width);
        int keyCapacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(MinKeyCapacity, distinctKeys * 2));
        _starts = new int[keyCapacity];
        _counts = new int[keyCapacity];
        _capacityLogs = new byte[keyCapacity];
        SetKeyCapacity(keyCapacity);

        int cells = Math.Max(MinCellCapacity, slotCapacity + slotCapacity / 2);
        _cellFingerprints = new ulong[cells];
        _cellSlots = new int[cells];
        _positions = new int[slotCapacity];
    }

    /// <summary>The bits of this block, in place.</summary>
    internal ulong MaskInPlace => _mask << _shift;

    internal ulong[] CellFingerprints => _cellFingerprints;

    internal int[] CellSlots => _cellSlots;

    /// <summary>Finds the bucket of the entries that agree with <paramref name="fingerprint"/> on this block.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetBucket(ulong fingerprint, out int start, out int count)
    {
        int cell = Find(Key(fingerprint));
        if (cell < 0)
        {
            start = 0;
            count = 0;
            return false;
        }

        start = _starts[cell];
        count = _counts[cell];
        return true;
    }

    /// <summary>
    /// Makes room for one more entry carrying <paramref name="fingerprint"/>'s key, so that the
    /// <see cref="Insert"/> that follows allocates nothing. Changes how the entries are stored, never which.
    /// </summary>
    internal void Reserve(ulong fingerprint)
    {
        int cell = Find(Key(fingerprint));
        if (cell < 0)
        {
            if ((_keyCount + 1) * 2 > _counts.Length)
                GrowKeys();
            EnsureCells(1);
        }
        else if (_counts[cell] == 1 << _capacityLogs[cell])
        {
            Relocate(cell);
        }
    }

    /// <summary>Adds the entry at dense <paramref name="slot"/>. Must follow a <see cref="Reserve"/> for it.</summary>
    internal void Insert(ulong fingerprint, int slot)
    {
        int cell = Find(Key(fingerprint));
        if (cell < 0)
        {
            cell = ~cell;
            _starts[cell] = _used;
            _capacityLogs[cell] = 0;
            _used++;
            _live++;
            _keyCount++;
        }

        int position = _starts[cell] + _counts[cell]++;
        _cellFingerprints[position] = fingerprint;
        _cellSlots[position] = slot;
        _positions[slot] = position;
    }

    /// <summary>Removes the entry at dense <paramref name="slot"/>, whose fingerprint is <paramref name="fingerprint"/>.</summary>
    internal void Remove(ulong fingerprint, int slot)
    {
        int cell = Find(Key(fingerprint));
        int position = _positions[slot];
        int last = _starts[cell] + --_counts[cell];
        if (position != last)
        {
            int moved = _cellSlots[last];
            _cellFingerprints[position] = _cellFingerprints[last];
            _cellSlots[position] = moved;
            _positions[moved] = position;
        }

        int count = _counts[cell];
        int capacityLog = _capacityLogs[cell];
        if (count == 0)
        {
            _live -= 1 << capacityLog;
            DeleteKey(cell);
        }
        else if (count <= (1 << capacityLog) >> 2)
        {
            // A quarter full: give back the upper half, which the next compaction reclaims. Halving at a quarter
            // rather than at a half keeps a bucket from shrinking and regrowing on alternate operations.
            _capacityLogs[cell] = (byte)(capacityLog - 1);
            _live -= 1 << (capacityLog - 1);
        }
    }

    /// <summary>Records that the entry at dense slot <paramref name="from"/> now lives at <paramref name="to"/>.</summary>
    internal void Relabel(int from, int to)
    {
        int position = _positions[from];
        _cellSlots[position] = to;
        _positions[to] = position;
    }

    /// <summary>Replaces the slot-position array with a larger one, copying the live part. Allocation-free.</summary>
    internal void AdoptPositions(int[] positions, int count)
    {
        Array.Copy(_positions, positions, count);
        _positions = positions;
    }

    internal void Clear()
    {
        Array.Clear(_counts);
        _keyCount = 0;
        _used = 0;
        _live = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong Key(ulong fingerprint) => (fingerprint >> _shift) & _mask;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Home(ulong key) => (int)(((key ^ (key >> 29)) * 0x9E3779B97F4A7C15UL) >> _hashShift);

    // The key cell holding `key`, or the complement of the empty cell where it would go.
    private int Find(ulong key)
    {
        int cell = Home(key);
        while (_counts[cell] != 0)
        {
            if (Key(_cellFingerprints[_starts[cell]]) == key)
                return cell;
            cell = (cell + 1) & _keyMask;
        }

        return ~cell;
    }

    // Moves a full bucket to a region of twice its capacity at the end of the arena.
    private void Relocate(int cell)
    {
        int capacityLog = _capacityLogs[cell];
        int capacity = 1 << capacityLog;
        EnsureCells(capacity * 2);

        int from = _starts[cell];
        int to = _used;
        int count = _counts[cell];
        Array.Copy(_cellFingerprints, from, _cellFingerprints, to, count);
        Array.Copy(_cellSlots, from, _cellSlots, to, count);
        for (int i = 0; i < count; i++)
            _positions[_cellSlots[to + i]] = to + i;

        _starts[cell] = to;
        _capacityLogs[cell] = (byte)(capacityLog + 1);
        _used = to + capacity * 2;
        _live += capacity;
    }

    // Guarantees `needed` free cells at the end of the arena, compacting the live buckets into fresh arrays —
    // larger ones when they are more than half full afterwards — if there are not.
    private void EnsureCells(int needed)
    {
        if (_used + needed <= _cellFingerprints.Length)
            return;

        int required = _live + needed;
        int length = required <= _cellFingerprints.Length / 2 ? _cellFingerprints.Length : required * 2;
        var fingerprints = new ulong[length];
        var slots = new int[length];

        int next = 0;
        for (int cell = 0; cell < _counts.Length; cell++)
        {
            int count = _counts[cell];
            if (count == 0)
                continue;

            int from = _starts[cell];
            Array.Copy(_cellFingerprints, from, fingerprints, next, count);
            Array.Copy(_cellSlots, from, slots, next, count);
            for (int i = 0; i < count; i++)
                _positions[slots[next + i]] = next + i;
            _starts[cell] = next;
            next += 1 << _capacityLogs[cell];
        }

        _cellFingerprints = fingerprints;
        _cellSlots = slots;
        _used = next;
    }

    private void GrowKeys()
    {
        int capacity = _counts.Length * 2;
        var starts = new int[capacity];
        var counts = new int[capacity];
        var capacityLogs = new byte[capacity];

        int[] oldStarts = _starts;
        int[] oldCounts = _counts;
        byte[] oldCapacityLogs = _capacityLogs;
        _starts = starts;
        _counts = counts;
        _capacityLogs = capacityLogs;
        SetKeyCapacity(capacity);

        for (int old = 0; old < oldCounts.Length; old++)
        {
            if (oldCounts[old] == 0)
                continue;

            int cell = ~Find(Key(_cellFingerprints[oldStarts[old]]));
            starts[cell] = oldStarts[old];
            counts[cell] = oldCounts[old];
            capacityLogs[cell] = oldCapacityLogs[old];
        }
    }

    // Linear-probing deletion by backward shift: no tombstones, so a probe still ends at the first empty cell.
    // Each later cell of the run moves back into the hole unless its home lies cyclically within (hole, cell].
    private void DeleteKey(int hole)
    {
        _keyCount--;
        int cell = hole;
        while (true)
        {
            cell = (cell + 1) & _keyMask;
            int count = _counts[cell];
            if (count == 0)
                break;

            int home = Home(Key(_cellFingerprints[_starts[cell]]));
            if (((cell - home) & _keyMask) >= ((cell - hole) & _keyMask))
            {
                _starts[hole] = _starts[cell];
                _counts[hole] = count;
                _capacityLogs[hole] = _capacityLogs[cell];
                hole = cell;
            }
        }

        _counts[hole] = 0;
    }

    private void SetKeyCapacity(int capacity)
    {
        _keyMask = capacity - 1;
        _hashShift = 64 - BitOperations.Log2((uint)capacity);
    }
}
