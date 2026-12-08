using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Celerity.Collections;

/// <summary>
/// An <em>invertible Bloom filter</em> over 64-bit keys for <strong>set reconciliation</strong>: two
/// parties each summarize their set in a table sized for how much the sets <em>differ</em>, not for how
/// large they are, and subtracting one table from the other lists every key that only one side holds.
/// </summary>
/// <remarks>
/// <para>
/// Two replicas holding a million IDs each that differ by a hundred can find those hundred without either
/// one sending its million. <see cref="HashSet{T}.SymmetricExceptWith"/> computes the same answer only
/// once both sets are in one place, so one side ships <c>8&#160;·&#160;n</c> bytes; this table ships
/// about <c>30&#160;·&#160;d&#160;+&#160;660</c> bytes for a difference of <c>d</c> keys, whatever <c>n</c> is (20 bytes a cell, and
/// <see cref="RecommendedCellCount"/> asks for about <c>1.5·d&#160;+&#160;32</c> cells at the default four hashes).
/// Each side builds a filter with the same <see cref="CellCount"/>, <see cref="HashCount"/> and
/// <see cref="Seed"/>, one side sends its filter (<see cref="WriteTo"/> / <see cref="ReadFrom"/>), the
/// receiver calls <see cref="Subtract"/> and then <see cref="TryDecode"/>.
/// </para>
/// <para>
/// This is the structure of Eppstein, Goodrich, Uyeda &amp; Varghese, <em>"What's the Difference?
/// Efficient Set Reconciliation without Prior Context"</em> (SIGCOMM&#160;2011), a specialization of
/// Goodrich &amp; Mitzenmacher's invertible Bloom lookup table. The table is split into
/// <see cref="HashCount"/> equal partitions, and every key touches one cell in each. A cell holds a
/// count, the XOR of the keys in it, and a check-hash sum: each key's 64-bit check hash times its count,
/// summed modulo <c>2^64</c>. A key present on both sides cancels out of every cell it touches when the
/// filters are subtracted, so only the difference remains. Decoding <em>peels</em> it: a cell whose
/// count is <c>±1</c>, whose check-hash sum is its key's check hash times that count, and whose key
/// routes to that cell holds exactly one key, which is reported and removed from its other cells,
/// exposing more such cells.
/// </para>
/// <para>
/// Decoding either lists the whole difference (every key at a net count of <c>+1</c> or <c>−1</c>) or
/// returns <c>false</c>; it does not return a partial or wrong list. A wrong answer needs a cell holding
/// several keys to pass the 64-bit check-hash test, about a <c>2^-64</c> event a cell while every key's
/// net count is <c>−1</c>, <c>0</c> or <c>+1</c>. It fails when the difference has outgrown the table:
/// size the table with <see cref="RecommendedCellCount"/>, and on failure rebuild both sides at a larger
/// size. The keys themselves are not stored anywhere, so the filter cannot answer membership or
/// enumerate its contents.
/// </para>
/// <para>
/// Keys are <see cref="ulong"/> because a cell XORs them together, which only a fixed-width key survives.
/// Reconcile richer items by their 64-bit IDs or hashes. The filter models a <em>set</em> but stores net counts,
/// so add each key at most once per side and remove only keys that side holds: the net counts after
/// <see cref="Subtract"/> are then exactly the set difference. Breaking the rule can leave a key at a net count
/// of <c>±2</c> (added twice to one side and not to the other, or removed from a side that does not hold it while
/// the other side holds it), which makes <see cref="TryDecode"/> return <c>false</c> and <see cref="IsEmpty"/>
/// return <c>false</c>, except with a probability of about <c>2^-63</c> a cell: the check-hash sum weighs the key
/// by its count, so it cannot pass for a single key or cancel another doubled key. The sums are modulo
/// <c>2^64</c>, so counts divisible by a higher power of two weaken that bound. In general, when a cell's count
/// and key sum fit a wrong reading (empty, or one key at <c>±1</c>), the check-hash sum lets it through with a
/// probability of about <c>2^(r−64)</c>, where <c>2^r</c> is the largest power of two dividing every key's gap
/// between its count in that cell when it is checked (its net count, unless a wrong peel has already changed it)
/// and the count that reading gives it. Keys at <c>+n</c> and <c>−n</c> that share every cell therefore cancel,
/// for even <c>n</c>, with <c>2^r</c> the largest power of two dividing <c>n</c> (keys at <c>±6</c> no more often
/// than keys at <c>±2</c>); at odd <c>n</c> their key sum is never zero, so they never cancel. A key at <c>+9</c>
/// beside one at <c>−8</c> reads as the first key at <c>+1</c>, with gaps of <c>8</c>, about <c>2^-61</c> of the
/// time. What no check can see is a misuse that leaves a key at <c>±1</c>: added twice on one side and once on the
/// other, a key decodes as held only by the first side, and removed from a side that does not hold it (never added
/// there, or removed once more than it was added) while the other side does not hold it either, as held only by
/// the other side. Every key, <c>0</c> included, is an ordinary key. Counts wrap on overflow, which is harmless
/// under the rule: the subtraction and the <c>±1</c> test are both exact modulo <c>2^32</c>, as the check-hash
/// sums are modulo <c>2^64</c>.
/// </para>
/// <para>
/// Cell positions and check hashes come from a SplitMix64-style mix keyed by <see cref="Seed"/>. The
/// default seed is a fixed constant, so anyone who can choose the keys can also choose keys that collide
/// in every partition (two such keys in the difference stall decoding). If an adversary picks the keys,
/// agree on a random seed per reconciliation.
/// </para>
/// </remarks>
public sealed class InvertibleBloomFilter
{
    /// <summary>
    /// The default number of cells each key touches: 4, which needs the fewest cells for any
    /// difference above 1 (see <see cref="RecommendedCellCount"/>).
    /// </summary>
    public const int DefaultHashCount = 4;

    /// <summary>The smallest supported hash count: 3.</summary>
    public const int MinHashCount = 3;

    /// <summary>The largest supported hash count: 5. More hashes raise the peeling threshold and so the cell count.</summary>
    public const int MaxHashCount = 5;

    /// <summary>
    /// The largest supported cell count: 67,108,860, the largest multiple of 60 (and so of every
    /// supported <see cref="HashCount"/>) below <c>2^26</c>. Its serialized form stays under 2&#160;GB.
    /// </summary>
    public const int MaxCellCount = 67_108_860;

    /// <summary>The seed used when a constructor does not specify one.</summary>
    public const ulong DefaultSeed = 0x2545F4914F6CDD1DUL;

    /// <summary>The size, in bytes, of the serialized header that precedes the cells.</summary>
    public const int HeaderSize = 20;

    /// <summary>The size, in bytes, of one serialized cell.</summary>
    public const int SerializedCellSize = 20;

    // "IBF" + format version 1.
    private const uint Magic = 0x01464249;

    private readonly Cell[] _cells;
    private readonly int _partitionLength;
    private readonly int _hashCount;
    private readonly ulong _seed;
    private readonly ulong _checkSeed;

    /// <summary>
    /// Initializes a new, empty filter with at least <paramref name="cellCount"/> cells.
    /// </summary>
    /// <param name="cellCount">
    /// The number of cells. It is rounded up to a multiple of <paramref name="hashCount"/>, so
    /// <see cref="CellCount"/> can be up to <c>hashCount − 1</c> larger. Use
    /// <see cref="RecommendedCellCount"/> to size it from the expected difference. Must be between
    /// <paramref name="hashCount"/> and <see cref="MaxCellCount"/> inclusive.
    /// </param>
    /// <param name="hashCount">
    /// How many cells each key touches, one per partition. Must be between <see cref="MinHashCount"/>
    /// and <see cref="MaxHashCount"/> inclusive.
    /// </param>
    /// <param name="seed">
    /// The seed for the cell positions and check hashes. Filters can be subtracted only when their
    /// seeds match.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="hashCount"/> or <paramref name="cellCount"/> is outside its supported range.
    /// </exception>
    public InvertibleBloomFilter(int cellCount, int hashCount = DefaultHashCount, ulong seed = DefaultSeed)
    {
        ValidateShape(cellCount, hashCount);

        _hashCount = hashCount;
        _partitionLength = (cellCount + hashCount - 1) / hashCount;
        _cells = new Cell[_partitionLength * hashCount];
        _seed = seed;
        _checkSeed = DeriveCheckSeed(seed);
    }

    /// <summary>
    /// Initializes a new filter with at least <paramref name="cellCount"/> cells and adds every key of
    /// <paramref name="keys"/>.
    /// </summary>
    /// <param name="keys">The keys to add. Each key should appear once; see <see cref="Add"/>.</param>
    /// <param name="cellCount">The number of cells; see the primary constructor.</param>
    /// <param name="hashCount">How many cells each key touches; see the primary constructor.</param>
    /// <param name="seed">The seed; see the primary constructor.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="hashCount"/> or <paramref name="cellCount"/> is outside its supported range.
    /// </exception>
    public InvertibleBloomFilter(IEnumerable<ulong> keys, int cellCount, int hashCount = DefaultHashCount, ulong seed = DefaultSeed)
        : this(NullCheckedCellCount(keys, cellCount), hashCount, seed)
    {
        foreach (ulong key in keys)
            Add(key);
    }

    // Runs inside the chained-ctor argument so a null source surfaces as ArgumentNullException even
    // when the shape is also invalid.
    private static int NullCheckedCellCount(IEnumerable<ulong> keys, int cellCount)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return cellCount;
    }

    /// <summary>Gets the number of cells in the table: a multiple of <see cref="HashCount"/>.</summary>
    public int CellCount => _cells.Length;

    /// <summary>Gets how many cells each key touches.</summary>
    public int HashCount => _hashCount;

    /// <summary>Gets the seed for the cell positions and check hashes.</summary>
    public ulong Seed => _seed;

    /// <summary>
    /// Gets the number of bytes <see cref="WriteTo"/> writes:
    /// <c><see cref="HeaderSize"/> + <see cref="SerializedCellSize"/> · <see cref="CellCount"/></c>.
    /// </summary>
    public int SerializedSize => HeaderSize + SerializedCellSize * _cells.Length;

    /// <summary>
    /// Gets a value indicating whether every cell is empty: nothing was added, or everything added was
    /// removed or subtracted away. After <see cref="Subtract"/>, <c>true</c> means every key's net
    /// count is zero, so the two sets were equal if each side added each key at most once and removed
    /// only keys it held (barring a check-hash collision, about <c>2^-64</c> a cell). Keys left at
    /// <c>+2</c> and <c>−2</c> by breaking that rule (colliding keys added twice on opposite sides, for
    /// example) do not cancel into an empty filter, except with a probability of about <c>2^-63</c> a
    /// cell. Counts divisible by a higher power of two cancel more often: keys at <c>+4</c> and
    /// <c>−4</c> that share every cell, about <c>2^-62</c> of the time. The remarks on
    /// <see cref="InvertibleBloomFilter"/> give the general rule.
    /// </summary>
    /// <remarks>This is an <c>O(CellCount)</c> scan.</remarks>
    public bool IsEmpty
    {
        get
        {
            foreach (ref readonly Cell cell in _cells.AsSpan())
            {
                if (!cell.IsZero)
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Returns a cell count at which a difference of <paramref name="expectedDifference"/> keys decodes
    /// with a measured success rate of at least 99% for the given <paramref name="hashCount"/>.
    /// </summary>
    /// <param name="expectedDifference">
    /// The number of keys expected to be in exactly one of the two sets. Must be non-negative.
    /// </param>
    /// <param name="hashCount">The hash count the filter will use.</param>
    /// <returns>
    /// A cell count, at least <paramref name="hashCount"/>, to pass to a constructor. Overestimating the
    /// difference costs bytes; underestimating it costs a failed decode and a rebuild.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="expectedDifference"/> is negative, <paramref name="hashCount"/> is outside its
    /// supported range, or the result would exceed <see cref="MaxCellCount"/>.
    /// </exception>
    /// <remarks>
    /// <para>
    /// A large difference decodes almost surely once the table passes the peeling threshold of its hash
    /// count, about <c>1.22·d</c> cells for 3 hashes, <c>1.30·d</c> for 4 and <c>1.43·d</c> for 5. Small
    /// differences need a larger relative margin, most of all with 3 hashes, where two keys sharing all
    /// three cells is likeliest. The rule is <c>ceil(2.5·d) + 64</c> cells for 3 hashes,
    /// <c>ceil(1.5·d) + 32</c> for 4 and <c>ceil(1.7·d) + 32</c> for 5.
    /// </para>
    /// <para>
    /// Measured over 10,000 seeded trials a size (1,000 for <c>d</c> of 2,000 and up), at every <c>d</c>
    /// in {1, 2, 3, 5, 8, 10, 16, 20, 32, 50, 64, 100, 128, 200, 300, 500, 1,000, 2,000, 5,000, 10,000},
    /// the worst failure rate was 0.65% for 3 hashes, 0.37% for 4 and 0.08% for 5. Four hashes, the
    /// default, needs the fewest cells for every difference above 1: 182 for a difference of 100, against 314 for 3 and 202 for 5.
    /// </para>
    /// </remarks>
    public static int RecommendedCellCount(int expectedDifference, int hashCount = DefaultHashCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedDifference);
        ValidateHashCount(hashCount);

        (double factor, int slack) = hashCount switch
        {
            3 => (2.5, 64),
            4 => (1.5, 32),
            _ => (1.7, 32),
        };
        double cells = Math.Ceiling(factor * expectedDifference) + slack;
        if (cells > MaxCellCount)
            throw new ArgumentOutOfRangeException(nameof(expectedDifference), expectedDifference,
                $"A difference that large needs more than {MaxCellCount} cells.");

        return (int)cells;
    }

    /// <summary>Adds a key to the filter.</summary>
    /// <param name="key">The key to add. It should not already be in the filter.</param>
    /// <remarks>
    /// The filter cannot tell whether <paramref name="key"/> is already present. Adding it a second time
    /// leaves its cells holding it twice, and after <see cref="Subtract"/> only the net count is left. If
    /// the other side added it once, it nets <c>+1</c> and decodes as a key the other side lacks; if not,
    /// it sits at <c>+2</c>, which makes <see cref="TryDecode"/> return <c>false</c> and
    /// <see cref="IsEmpty"/> return <c>false</c> rather than hide one of the other side's keys, except
    /// with a probability of about <c>2^-63</c> a cell. Deduplicate each side's keys before adding them.
    /// </remarks>
    public void Add(ulong key) => Apply(key, 1);

    /// <summary>Removes a key that was previously added.</summary>
    /// <param name="key">The key to remove.</param>
    /// <remarks>
    /// The filter cannot check that <paramref name="key"/> was added. Removing a key that was never
    /// added records it as a <em>negative</em> key, which <see cref="TryDecode"/> later reports among the
    /// keys only the other side holds. If the other side holds it, the key's net count after
    /// <see cref="Subtract"/> is <c>±2</c>, which makes <see cref="TryDecode"/> return <c>false</c> and
    /// <see cref="IsEmpty"/> return <c>false</c>, as a key added twice does (see <see cref="Add"/>).
    /// Removing a key more times than it was added does the same.
    /// </remarks>
    public void Remove(ulong key) => Apply(key, -1);

    /// <summary>
    /// Subtracts <paramref name="other"/> from this filter in place, so this filter afterwards holds the
    /// difference between the two sets: keys only this side added count <c>+1</c>, keys only
    /// <paramref name="other"/> added count <c>−1</c>, and shared keys cancel.
    /// </summary>
    /// <param name="other">
    /// The filter to subtract. It must have the same <see cref="CellCount"/>, <see cref="HashCount"/> and
    /// <see cref="Seed"/>. Left unmodified unless it is this filter, which empties it.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="other"/> differs in cell count, hash count or seed.
    /// </exception>
    public void Subtract(InvertibleBloomFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other._cells.Length != _cells.Length || other._hashCount != _hashCount || other._seed != _seed)
            throw new ArgumentException(
                "The two filters must have the same cell count, hash count and seed to be subtracted.",
                nameof(other));

        Span<Cell> cells = _cells;
        ReadOnlySpan<Cell> otherCells = other._cells.AsSpan(0, cells.Length);
        for (int i = 0; i < cells.Length; i++)
        {
            ref Cell cell = ref cells[i];
            Cell theirs = otherCells[i];
            cell.Count = unchecked(cell.Count - theirs.Count);
            cell.KeySum ^= theirs.KeySum;
            cell.HashSum = unchecked(cell.HashSum - theirs.HashSum);
        }
    }

    /// <summary>
    /// Lists every key the filter holds a net count of <c>+1</c> or <c>−1</c> for — after
    /// <see cref="Subtract"/>, the symmetric difference of the two sets — or reports that the table is
    /// too small to list them.
    /// </summary>
    /// <param name="onlyInThis">
    /// Receives the keys with a count of <c>+1</c>: after <c>a.Subtract(b)</c>, the keys in A and not B.
    /// </param>
    /// <param name="onlyInOther">
    /// Receives the keys with a count of <c>−1</c>: after <c>a.Subtract(b)</c>, the keys in B and not A.
    /// May be the same collection as <paramref name="onlyInThis"/>.
    /// </param>
    /// <returns>
    /// <c>true</c> if the whole content was listed; <c>false</c> if decoding stalled, in which case
    /// neither collection is modified. A failure usually means the difference is too large for
    /// <see cref="CellCount"/>; it also happens at the recommended size well under 1% of the time, when
    /// the filter was tampered with, and when a key's net count is not −1, 0 or +1 (added twice to one
    /// filter and not to the other, for example). Because the check-hash sum weighs each key by its
    /// count, decoding such a filter succeeds only on a check-hash collision: about <c>2^-63</c> a cell
    /// for a key at <c>±2</c>; about <c>2^(r−64)</c> for keys at <c>+n</c> and <c>−n</c> that share
    /// every cell, for even <c>n</c>, where <c>2^r</c> is the largest power of two dividing <c>n</c>
    /// (at odd <c>n</c> their key sum rules it out); and about <c>2^-61</c> for a key at <c>+9</c>
    /// beside one at <c>−8</c>, which is then listed at <c>+1</c>. The remarks on
    /// <see cref="InvertibleBloomFilter"/> give the general rule.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="onlyInThis"/> or <paramref name="onlyInOther"/> is <c>null</c>.
    /// </exception>
    /// <remarks>
    /// The filter itself is left unchanged: decoding peels a copy, rented from
    /// <see cref="ArrayPool{T}"/>. It costs <c>O(CellCount + d · HashCount)</c> for a difference of
    /// <c>d</c> keys. The keys are added in the order they were peeled, which is unspecified.
    /// </remarks>
    public bool TryDecode(ICollection<ulong> onlyInThis, ICollection<ulong> onlyInOther)
    {
        ArgumentNullException.ThrowIfNull(onlyInThis);
        ArgumentNullException.ThrowIfNull(onlyInOther);

        int cellCount = _cells.Length;
        Cell[] cellsArray = ArrayPool<Cell>.Shared.Rent(cellCount);
        int[] stackArray = ArrayPool<int>.Shared.Rent(cellCount);
        bool[] queuedArray = ArrayPool<bool>.Shared.Rent(cellCount);
        ulong[] peeledArray = ArrayPool<ulong>.Shared.Rent(cellCount);
        bool[] negativeArray = ArrayPool<bool>.Shared.Rent(cellCount);
        try
        {
            Span<Cell> cells = cellsArray.AsSpan(0, cellCount);
            _cells.CopyTo(cells);
            Span<bool> queued = queuedArray.AsSpan(0, cellCount);
            queued.Clear();

            int peeledCount = Peel(cells, stackArray.AsSpan(0, cellCount), queued,
                peeledArray.AsSpan(0, cellCount), negativeArray.AsSpan(0, cellCount));
            if (peeledCount < 0)
                return false;

            for (int i = 0; i < peeledCount; i++)
            {
                if (negativeArray[i])
                    onlyInOther.Add(peeledArray[i]);
                else
                    onlyInThis.Add(peeledArray[i]);
            }

            return true;
        }
        finally
        {
            ArrayPool<Cell>.Shared.Return(cellsArray);
            ArrayPool<int>.Shared.Return(stackArray);
            ArrayPool<bool>.Shared.Return(queuedArray);
            ArrayPool<ulong>.Shared.Return(peeledArray);
            ArrayPool<bool>.Shared.Return(negativeArray);
        }
    }

    /// <summary>
    /// Empties every cell. The cell count, hash count and seed are preserved.
    /// </summary>
    public void Clear() => Array.Clear(_cells);

    /// <summary>
    /// Writes the filter to <paramref name="destination"/> in a little-endian format that
    /// <see cref="ReadFrom"/> reads back on any platform.
    /// </summary>
    /// <param name="destination">
    /// The buffer to write to. Must be at least <see cref="SerializedSize"/> bytes long.
    /// </param>
    /// <returns>The number of bytes written: <see cref="SerializedSize"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than <see cref="SerializedSize"/>.
    /// </exception>
    /// <remarks>
    /// The format is a 20-byte header (a magic number and format version, the hash count, the cell
    /// count and the seed) followed by 20 bytes a cell: the count, the key XOR and the check-hash sum
    /// (each key's check hash times its count, modulo <c>2^64</c>).
    /// </remarks>
    public int WriteTo(Span<byte> destination)
    {
        int size = SerializedSize;
        if (destination.Length < size)
            throw new ArgumentException(
                $"The destination must be at least {size} bytes long.", nameof(destination));

        BinaryPrimitives.WriteUInt32LittleEndian(destination, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(destination[4..], _hashCount);
        BinaryPrimitives.WriteInt32LittleEndian(destination[8..], _cells.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[12..], _seed);

        Span<byte> body = destination[HeaderSize..size];
        foreach (ref readonly Cell cell in _cells.AsSpan())
        {
            BinaryPrimitives.WriteInt32LittleEndian(body, cell.Count);
            BinaryPrimitives.WriteUInt64LittleEndian(body[4..], cell.KeySum);
            BinaryPrimitives.WriteUInt64LittleEndian(body[12..], cell.HashSum);
            body = body[SerializedCellSize..];
        }

        return size;
    }

    /// <summary>
    /// Writes the filter to a new array in the format <see cref="WriteTo"/> describes.
    /// </summary>
    /// <returns>An array of <see cref="SerializedSize"/> bytes.</returns>
    public byte[] ToArray()
    {
        byte[] bytes = new byte[SerializedSize];
        WriteTo(bytes);
        return bytes;
    }

    /// <summary>
    /// Reads a filter written by <see cref="WriteTo"/> or <see cref="ToArray"/>.
    /// </summary>
    /// <param name="source">
    /// The serialized filter: exactly <see cref="HeaderSize"/> +
    /// <see cref="SerializedCellSize"/> · <c>cellCount</c> bytes.
    /// </param>
    /// <returns>A new filter with the cell count, hash count, seed and cells that were written.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="source"/> is not a filter in this format: it is too short, its magic number or
    /// version is unknown, its hash count or cell count is out of range or not a multiple of the hash
    /// count, or its length does not match the cell count.
    /// </exception>
    /// <remarks>
    /// The reader validates the shape, not the cells: a tampered or corrupted body reads back as a
    /// filter that fails to decode (or, with crafted cells, decodes to keys that were never added).
    /// Treat a filter from an untrusted peer as untrusted input.
    /// </remarks>
    public static InvertibleBloomFilter ReadFrom(ReadOnlySpan<byte> source)
    {
        if (source.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(source) != Magic)
            throw new ArgumentException("The data is not a serialized InvertibleBloomFilter.", nameof(source));

        int hashCount = BinaryPrimitives.ReadInt32LittleEndian(source[4..]);
        int cellCount = BinaryPrimitives.ReadInt32LittleEndian(source[8..]);
        ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(source[12..]);

        if (hashCount < MinHashCount || hashCount > MaxHashCount
            || cellCount < hashCount || cellCount > MaxCellCount || cellCount % hashCount != 0)
            throw new ArgumentException("The serialized filter's hash count or cell count is invalid.", nameof(source));

        if (source.Length != HeaderSize + (long)SerializedCellSize * cellCount)
            throw new ArgumentException(
                $"A serialized filter of {cellCount} cells is {HeaderSize + (long)SerializedCellSize * cellCount} bytes, not {source.Length}.",
                nameof(source));

        var filter = new InvertibleBloomFilter(cellCount, hashCount, seed);
        ReadOnlySpan<byte> body = source[HeaderSize..];
        foreach (ref Cell cell in filter._cells.AsSpan())
        {
            cell.Count = BinaryPrimitives.ReadInt32LittleEndian(body);
            cell.KeySum = BinaryPrimitives.ReadUInt64LittleEndian(body[4..]);
            cell.HashSum = BinaryPrimitives.ReadUInt64LittleEndian(body[12..]);
            body = body[SerializedCellSize..];
        }

        return filter;
    }

    // Peels `cells` in place. Returns the number of keys peeled into `peeled` / `negative`, or -1 when
    // decoding stalls with a non-empty cell left, or when the peel count exceeds the cell count. A
    // well-formed table never peels more keys than it has cells: each peel empties the cell it was
    // found in, and a cell is only re-filled by a key that never routed there. A crafted table can
    // cycle (a key peeled +1 from one cell re-appears as -1 in another and back), and the bound turns
    // that into a failure rather than a hang.
    private int Peel(Span<Cell> cells, Span<int> stack, Span<bool> queued, Span<ulong> peeled, Span<bool> negative)
    {
        int top = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if (IsPure(cells[i], i))
            {
                stack[top++] = i;
                queued[i] = true;
            }
        }

        int peeledCount = 0;
        while (top > 0)
        {
            int index = stack[--top];
            queued[index] = false;

            Cell cell = cells[index];
            if (!IsPure(cell, index))
                continue;

            if (peeledCount == peeled.Length)
                return -1;

            ulong key = cell.KeySum;
            int sign = cell.Count;
            peeled[peeledCount] = key;
            negative[peeledCount] = sign < 0;
            peeledCount++;

            ulong hash = RouteHash(key);
            ulong weighted = Weighted(CheckHash(key), sign);
            for (int j = 0; j < _hashCount; j++)
            {
                int target = CellIndex(hash, j);
                ref Cell touched = ref cells[target];
                touched.Count = unchecked(touched.Count - sign);
                touched.KeySum ^= key;
                touched.HashSum = unchecked(touched.HashSum - weighted);

                if (!queued[target] && IsPure(touched, target))
                {
                    stack[top++] = target;
                    queued[target] = true;
                }
            }
        }

        foreach (ref readonly Cell cell in cells)
        {
            if (!cell.IsZero)
                return -1;
        }

        return peeledCount;
    }

    // A cell holds exactly one key when its count is ±1, its check-hash sum is that key's check hash
    // times that count, and that key routes to this cell in this cell's partition. The routing test
    // rejects a tampered cell holding a key that belongs elsewhere, and divides the false-pure rate by
    // the partition length.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsPure(in Cell cell, int index)
    {
        if (cell.Count != 1 && cell.Count != -1)
            return false;

        ulong key = cell.KeySum;
        return cell.HashSum == Weighted(CheckHash(key), cell.Count)
            && CellIndex(RouteHash(key), index / _partitionLength) == index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Apply(ulong key, int delta)
    {
        ulong hash = RouteHash(key);
        ulong weighted = Weighted(CheckHash(key), delta);
        Cell[] cells = _cells;
        for (int j = 0; j < _hashCount; j++)
        {
            ref Cell cell = ref cells[CellIndex(hash, j)];
            cell.Count = unchecked(cell.Count + delta);
            cell.KeySum ^= key;
            cell.HashSum = unchecked(cell.HashSum + weighted);
        }
    }

    // A key's check hash weighted by a count of +1 or -1, modulo 2^64. A cell's check-hash sum is the sum
    // of its keys' weighted check hashes, so a key at a net count of n contributes n times its check hash.
    // An XOR would keep only n's parity: a key x at +2 would vanish from the sum, so beside a key y at -1
    // the cell would read exactly like y alone at +1, and keys at +2 and -2 would cancel. Summed, x and y
    // leave 2·c(x) − c(y), which equals c(y) only when c(x) ≡ c(y) (mod 2^63).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Weighted(ulong check, int sign) => sign > 0 ? check : unchecked(0 - check);

    // The cell of `hash` in partition `partition`: the top 32 bits of `hash` times a per-partition odd
    // constant (mod 2^64), reduced onto the partition by Lemire's multiply-shift. Each partition needs its own
    // multiplier rather than double hashing (lo + j·hi): double hashing is linear in the two 32-bit
    // halves, so two keys that collide in the first two partitions collide in all of them, and decoding
    // failed about 0.7% of the time even in tables thirteen times the recommended size.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int CellIndex(ulong hash, int partition)
    {
        ulong mixed = unchecked(hash * PartitionMultipliers[partition]) >> 32;
        return partition * _partitionLength + (int)((mixed * (uint)_partitionLength) >> 32);
    }

    // One arbitrary odd 64-bit multiplier a partition.
    private static ReadOnlySpan<ulong> PartitionMultipliers =>
    [
        0x910A2DEC89025CC1UL, 0xBEEB8DA1658EEC67UL, 0xF893A2EEFB32555FUL, 0x71C18690EE42C90BUL,
        0x71BB54D8D101B5B9UL,
    ];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong RouteHash(ulong key) => Mix64(key ^ _seed);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong CheckHash(ulong key) => Mix64(key ^ _checkSeed);

    private static ulong DeriveCheckSeed(ulong seed) => Mix64(seed + 0x9E3779B97F4A7C15UL);

    // The SplitMix64 finalizer applied after a golden-ratio increment: a bijection on 64 bits whose
    // multiplications and shifts make it non-linear over both XOR (the key sum) and addition (the
    // check-hash sum), which the check-hash test depends on.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Mix64(ulong x)
    {
        ulong z = unchecked(x + 0x9E3779B97F4A7C15UL);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        return z ^ (z >> 31);
    }

    private static void ValidateShape(int cellCount, int hashCount)
    {
        ValidateHashCount(hashCount);
        if (cellCount < hashCount || cellCount > MaxCellCount)
            throw new ArgumentOutOfRangeException(nameof(cellCount), cellCount,
                $"The cell count must be between the hash count ({hashCount}) and {MaxCellCount} inclusive.");
    }

    private static void ValidateHashCount(int hashCount)
    {
        if (hashCount < MinHashCount || hashCount > MaxHashCount)
            throw new ArgumentOutOfRangeException(nameof(hashCount), hashCount,
                $"The hash count must be between {MinHashCount} and {MaxHashCount} inclusive.");
    }

    internal struct Cell
    {
        public ulong KeySum;
        public ulong HashSum;
        public int Count;

        public readonly bool IsZero => Count == 0 && KeySum == 0 && HashSum == 0;
    }
}
