using System.Buffers;
using System.Numerics;

namespace Celerity.Primitives;

/// <summary>
/// The Levenshtein distance between two spans — the fewest insertions, deletions and substitutions that turn one
/// into the other — computed 64 rows of the dynamic-programming table at a time.
/// </summary>
/// <remarks>
/// <para>
/// The BCL has no edit distance, so callers hand-roll the two-row dynamic program, which costs one step per
/// <i>pair</i> of elements. This is Myers' bit-parallel algorithm (in Hyyrö's block form): it keeps the
/// differences between neighbouring cells of a column as bits, so one step of about fifteen integer operations
/// advances 64 cells. A shared prefix and suffix are skipped first.
/// </para>
/// <para>
/// When only near matches matter, use the <c>TryLevenshtein</c> overloads. They take the largest distance of
/// interest, leave out the part of the table no such answer can pass through, and stop as soon as the limit is
/// certain to be exceeded.
/// </para>
/// <para>
/// Elements are compared by value. The <see cref="char"/> overloads count UTF-16 code units, so replacing a
/// character outside the Basic Multilingual Plane can count as two edits, and the <see cref="byte"/> overloads
/// count bytes, so over UTF-8 a non-ASCII character can count as several. Neither folds case nor normalizes.
/// Swapping two adjacent elements counts as two edits. To search a fixed word list rather than compare one pair,
/// see <c>EditDistanceIndex</c> in <c>Celerity.Collections</c>.
/// </para>
/// <para>
/// No call allocates, except that a pair whose shorter side is still longer than 64 elements after the shared
/// ends are skipped rents one byte per element of the longer side from <see cref="ArrayPool{T}.Shared"/>.
/// </para>
/// </remarks>
public static class EditDistance
{
    private const int WordBits = 64;

    // Twice the most distinct elements one strip of the pattern can hold, so a probe always finds an empty slot,
    // and enough that no two ASCII characters share a slot.
    private const int TableSize = 128;

    // How a column's bottom cell differs from its left neighbour's, as carried from one strip to the next.
    private const byte Increase = 1;
    private const byte Decrease = 2;

    private const int Exceeded = -1;

    /// <summary>
    /// Computes the Levenshtein distance between two character spans, in UTF-16 code units.
    /// </summary>
    /// <param name="first">The first span.</param>
    /// <param name="second">The second span. The distance is the same in either order.</param>
    /// <returns>The fewest single-character insertions, deletions and substitutions that turn one span into the other.</returns>
    public static int Levenshtein(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
        => Compute(first, second, int.MaxValue);

    /// <summary>
    /// Computes the Levenshtein distance between two byte spans.
    /// </summary>
    /// <param name="first">The first span.</param>
    /// <param name="second">The second span. The distance is the same in either order.</param>
    /// <returns>The fewest single-byte insertions, deletions and substitutions that turn one span into the other.</returns>
    public static int Levenshtein(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        => Compute(first, second, int.MaxValue);

    /// <summary>
    /// Computes the Levenshtein distance between two character spans if it is at most
    /// <paramref name="maxDistance"/>, giving up early when it is not.
    /// </summary>
    /// <param name="first">The first span.</param>
    /// <param name="second">The second span. The distance is the same in either order.</param>
    /// <param name="maxDistance">The largest distance of interest.</param>
    /// <param name="distance">The exact distance when this returns <c>true</c>; otherwise <c>-1</c>.</param>
    /// <returns><c>true</c> if the distance is at most <paramref name="maxDistance"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is negative.</exception>
    public static bool TryLevenshtein(ReadOnlySpan<char> first, ReadOnlySpan<char> second, int maxDistance, out int distance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        distance = Compute(first, second, maxDistance);
        return distance >= 0;
    }

    /// <summary>
    /// Computes the Levenshtein distance between two byte spans if it is at most
    /// <paramref name="maxDistance"/>, giving up early when it is not.
    /// </summary>
    /// <param name="first">The first span.</param>
    /// <param name="second">The second span. The distance is the same in either order.</param>
    /// <param name="maxDistance">The largest distance of interest.</param>
    /// <param name="distance">The exact distance when this returns <c>true</c>; otherwise <c>-1</c>.</param>
    /// <returns><c>true</c> if the distance is at most <paramref name="maxDistance"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is negative.</exception>
    public static bool TryLevenshtein(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, int maxDistance, out int distance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        distance = Compute(first, second, maxDistance);
        return distance >= 0;
    }

    // The distance, or Exceeded when it is above maxDistance.
    private static int Compute<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second, int maxDistance)
        where T : unmanaged, IBinaryInteger<T>
    {
        // The length gap is a lower bound, and trimming the shared ends does not change it.
        if (Math.Abs(first.Length - second.Length) > maxDistance)
            return Exceeded;

        int prefix = first.CommonPrefixLength(second);
        first = first[prefix..];
        second = second[prefix..];

        while (!first.IsEmpty && !second.IsEmpty && first[^1] == second[^1])
        {
            first = first[..^1];
            second = second[..^1];
        }

        ReadOnlySpan<T> pattern = first.Length <= second.Length ? first : second;
        ReadOnlySpan<T> text = first.Length <= second.Length ? second : first;

        if (pattern.IsEmpty)
            return text.Length;

        // The distance never exceeds the longer length, so a larger limit is no limit.
        maxDistance = Math.Min(maxDistance, text.Length);

        // One element against many: the commonest typo, and not worth building a table for. At best it matches once.
        if (pattern.Length == 1)
        {
            int distance = text.Contains(pattern[0]) ? text.Length - 1 : text.Length;
            return distance <= maxDistance ? distance : Exceeded;
        }

        return pattern.Length <= WordBits
            ? ComputeOneStrip(pattern, text, maxDistance)
            : ComputeStrips(pattern, text, maxDistance);
    }

    // The pattern fits one word, so its whole column of the table advances in one step per text element.
    //
    // Bit i of `up` (`down`) says the cell in row i + 1 is one more (less) than the cell above it. `score` is the
    // bottom cell of the current column.
    private static int ComputeOneStrip<T>(ReadOnlySpan<T> pattern, ReadOnlySpan<T> text, int maxDistance)
        where T : unmanaged, IBinaryInteger<T>
    {
        Span<ulong> masks = stackalloc ulong[TableSize];
        Span<T> keys = stackalloc T[TableSize];
        BuildMasks(pattern, masks, keys);

        ulong up = ulong.MaxValue;
        ulong down = 0;
        int score = pattern.Length;
        int bottom = pattern.Length - 1;

        // The final score is at least score minus the columns left, so once that passes the limit it stays past it.
        int columnsLeft = text.Length;

        foreach (T element in text)
        {
            ulong equal = FindMask(element, masks, keys);
            ulong vertical = equal | down;
            ulong diagonal = (((equal & up) + up) ^ up) | equal;
            ulong right = down | ~(diagonal | up);
            ulong left = up & diagonal;

            score += (int)((right >> bottom) & 1) - (int)((left >> bottom) & 1);
            columnsLeft--;
            if (score - columnsLeft > maxDistance)
                return Exceeded;

            // The table's top row counts up by one a column.
            right = (right << 1) | 1;
            left <<= 1;
            up = left | ~(vertical | right);
            down = right & vertical;
        }

        return score;
    }

    // Takes the table in horizontal strips of 64 pattern rows, passing each strip's bottom row to the next as one
    // carry per text element. A path of cost maxDistance or less stays between two diagonals, so each strip covers
    // only the columns between them. Outside, the table is taken to grow by one per cell, which is the cost of a
    // real path, so the cells computed are never too low, and are exact wherever the limit is met.
    private static int ComputeStrips<T>(ReadOnlySpan<T> pattern, ReadOnlySpan<T> text, int maxDistance)
        where T : unmanaged, IBinaryInteger<T>
    {
        // With d = column - row, reaching diagonal d and then the final one costs |d| + |gap - d|.
        int gap = text.Length - pattern.Length;
        int slack = (maxDistance - gap) / 2;

        byte[] rented = ArrayPool<byte>.Shared.Rent(text.Length);
        Span<byte> carries = rented.AsSpan(0, text.Length);

        Span<ulong> masks = stackalloc ulong[TableSize];
        Span<T> keys = stackalloc T[TableSize];

        int result;
        int top = 0;
        int start = 0;

        // Columns before this one hold a carry; the rest hold whatever the buffer was returned with. Filled as the
        // strips reach them, so a call that gives up early does not write to the whole buffer.
        int filled = 0;

        // The cell above the strip and left of its first column.
        int corner = 0;

        while (true)
        {
            int rows = Math.Min(WordBits, pattern.Length - top);
            bool last = top + rows == pattern.Length;
            int end = (int)Math.Min(text.Length, (long)top + rows + gap + slack);

            // A column the strip above did not cover grows by one per cell, as does the table's top row.
            carries[filled..end].Fill(Increase);
            filled = end;

            BuildMasks(pattern.Slice(top, rows), masks, keys);

            if (last)
            {
                result = FinishStrip(text[start..], carries[start..], masks, keys, corner + rows, rows - 1, maxDistance);
                break;
            }

            AdvanceStrip(text[start..end], carries[start..end], masks, keys);

            masks.Clear();
            top += rows;
            int score = corner + rows;
            int nextStart = Math.Max(0, top - slack);
            for (int column = start; column < nextStart; column++)
                score += Delta(carries[column]);

            start = nextStart;
            corner = score;

            if (maxDistance < text.Length && !CanFinish(carries[start..end], score, (gap + top) - start, maxDistance))
            {
                result = Exceeded;
                break;
            }
        }

        ArrayPool<byte>.Shared.Return(rented);
        return result;
    }

    // Whether any cell of a strip's bottom row can still lead to a final distance within the limit. `offset` is how
    // many diagonals the first cell is from the final one, which is the least it costs to finish from there.
    private static bool CanFinish(ReadOnlySpan<byte> carries, int score, int offset, int maxDistance)
    {
        if (score + Math.Abs(offset) <= maxDistance)
            return true;

        foreach (byte carry in carries)
        {
            score += Delta(carry);
            offset--;
            if (score + Math.Abs(offset) <= maxDistance)
                return true;
        }

        return false;
    }

    private static int Delta(byte carry) => (carry & Increase) - (carry >> 1);

    // One full strip: reads the carry into each column from above and replaces it with the carry out below.
    private static void AdvanceStrip<T>(
        ReadOnlySpan<T> text, Span<byte> carries, ReadOnlySpan<ulong> masks, ReadOnlySpan<T> keys)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong up = ulong.MaxValue;
        ulong down = 0;
        carries = carries[..text.Length];

        for (int column = 0; column < text.Length; column++)
        {
            ulong equal = FindMask(text[column], masks, keys);
            ulong increase = carries[column] & (ulong)Increase;
            ulong decrease = (ulong)carries[column] >> 1;

            ulong vertical = equal | down;
            equal |= decrease;
            ulong diagonal = (((equal & up) + up) ^ up) | equal;
            ulong right = down | ~(diagonal | up);
            ulong left = up & diagonal;

            carries[column] = (byte)((right >> (WordBits - 1)) | ((left >> (WordBits - 1)) << 1));

            right = (right << 1) | increase;
            left = (left << 1) | decrease;
            up = left | ~(vertical | right);
            down = right & vertical;
        }
    }

    // The last strip, whose bottom row ends in the answer: as AdvanceStrip, but keeps the score as ComputeOneStrip does.
    private static int FinishStrip<T>(
        ReadOnlySpan<T> text, ReadOnlySpan<byte> carries, ReadOnlySpan<ulong> masks, ReadOnlySpan<T> keys,
        int score, int bottom, int maxDistance)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong up = ulong.MaxValue;
        ulong down = 0;
        carries = carries[..text.Length];

        for (int column = 0; column < text.Length; column++)
        {
            ulong equal = FindMask(text[column], masks, keys);
            ulong increase = carries[column] & (ulong)Increase;
            ulong decrease = (ulong)carries[column] >> 1;

            ulong vertical = equal | down;
            equal |= decrease;
            ulong diagonal = (((equal & up) + up) ^ up) | equal;
            ulong right = down | ~(diagonal | up);
            ulong left = up & diagonal;

            score += (int)((right >> bottom) & 1) - (int)((left >> bottom) & 1);
            if (score - (text.Length - 1 - column) > maxDistance)
                return Exceeded;

            right = (right << 1) | increase;
            left = (left << 1) | decrease;
            up = left | ~(vertical | right);
            down = right & vertical;
        }

        return score;
    }

    // Fills an open-addressed table from pattern element to the rows it occurs in. The masks must start all zero: a
    // zero mask marks an empty slot, so stale keys from an earlier strip do not matter.
    private static void BuildMasks<T>(ReadOnlySpan<T> pattern, Span<ulong> masks, Span<T> keys)
        where T : unmanaged, IBinaryInteger<T>
    {
        for (int row = 0; row < pattern.Length; row++)
        {
            int slot = FindSlot(pattern[row], masks, keys);
            keys[slot] = pattern[row];
            masks[slot] |= 1UL << row;
        }
    }

    // The rows of the pattern equal to an element: zero when there are none, because the slot found is then empty.
    private static ulong FindMask<T>(T element, ReadOnlySpan<ulong> masks, ReadOnlySpan<T> keys)
        where T : unmanaged, IBinaryInteger<T>
        => masks[FindSlot(element, masks, keys)];

    private static int FindSlot<T>(T element, ReadOnlySpan<ulong> masks, ReadOnlySpan<T> keys)
        where T : unmanaged, IBinaryInteger<T>
    {
        int slot = int.CreateTruncating(element) & (TableSize - 1);
        while (masks[slot] != 0 && keys[slot] != element)
            slot = (slot + 1) & (TableSize - 1);

        return slot;
    }
}
