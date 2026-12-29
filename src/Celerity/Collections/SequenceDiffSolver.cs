using System.Buffers;
using System.Numerics;

namespace Celerity.Collections;

/// <summary>
/// Finds a longest common subsequence of two sequences of small numbers and marks the elements that belong to it.
/// This is the part of <see cref="SequenceDiff"/> that no longer depends on the element type.
/// </summary>
/// <remarks>
/// The problem is cut into boxes, a range of one side against a range of the other. A small box is solved with a
/// bit matrix. A larger one is split at a point some shortest script passes through, found by Myers' search from
/// both ends or, when that would have to look at too many differences, by a bit-parallel pass over each half.
/// </remarks>
internal sealed class SequenceDiffSolver : IDisposable
{
    private const int WordBits = 64;
    private const int WordShift = 6;
    private const int WordMask = WordBits - 1;

    // A box whose bit matrix has at most this many words goes straight to the matrix: Myers' search would not
    // repay its mispredicted branches there.
    private const int SmallMatrixWords = 256;

    // The largest matrix worth keeping, 512 KB. A bigger box is split first.
    private const int MaxMatrixWords = 1 << 16;

    // Myers' search takes about d² steps to look d differences deep from both ends, and the bit-parallel split
    // about n * m / 64 word operations, so the search gives up at a depth of sqrt(n * m) / SearchDivisor.
    private const int SearchDivisor = 16;

    private const int NoOccurrence = -1;

    private readonly bool[] _firstKept;
    private readonly bool[] _secondKept;

    // The elements still in play, as numbers, and the index each has in the input.
    private readonly int[] _first;
    private readonly int[] _firstIndex;
    private readonly int[] _second;
    private readonly int[] _secondIndex;
    private int _firstCount;
    private int _secondCount;

    // Three arrays with room for one entry per number. While the elements are being numbered they hold the hash
    // table; after that, per number, the head of its list of positions within the current box and how many there
    // are, and per position the next one in its list.
    private readonly int[] _heads;
    private readonly int[] _links;
    private readonly int[] _counts;

    private int[] _forward = [];
    private int[] _backward = [];
    private ulong[] _masks = [];
    private ulong[] _rows = [];

    internal SequenceDiffSolver(int firstLength, int secondLength, bool[] firstKept, bool[] secondKept)
    {
        _firstKept = firstKept;
        _secondKept = secondKept;
        _first = ArrayPool<int>.Shared.Rent(firstLength);
        _firstIndex = ArrayPool<int>.Shared.Rent(firstLength);
        _second = ArrayPool<int>.Shared.Rent(secondLength);
        _secondIndex = ArrayPool<int>.Shared.Rent(secondLength);
        _heads = ArrayPool<int>.Shared.Rent(firstLength);
        _links = ArrayPool<int>.Shared.Rent(firstLength);
        _counts = ArrayPool<int>.Shared.Rent(firstLength);
        _firstCount = firstLength;
    }

    internal Span<int> First => _first;

    internal Span<int> NumberScratch0 => _heads;

    internal Span<int> NumberScratch1 => _links;

    internal Span<int> NumberScratch2 => _counts;

    public void Dispose()
    {
        ArrayPool<int>.Shared.Return(_first);
        ArrayPool<int>.Shared.Return(_firstIndex);
        ArrayPool<int>.Shared.Return(_second);
        ArrayPool<int>.Shared.Return(_secondIndex);
        ArrayPool<int>.Shared.Return(_heads);
        ArrayPool<int>.Shared.Return(_links);
        ArrayPool<int>.Shared.Return(_counts);
        ArrayPool<int>.Shared.Return(_forward);
        ArrayPool<int>.Shared.Return(_backward);
        ArrayPool<ulong>.Shared.Return(_masks);
        ArrayPool<ulong>.Shared.Return(_rows);
    }

    internal void AddSecond(int number, int index)
    {
        _second[_secondCount] = number;
        _secondIndex[_secondCount] = index;
        _secondCount++;
    }

    /// <summary>Drops the elements of the first side whose number the second side does not have.</summary>
    internal void KeepSharedOfFirst(int numberCount)
    {
        Span<int> shared = _counts.AsSpan(0, numberCount);
        shared.Clear();
        foreach (int number in _second.AsSpan(0, _secondCount))
            shared[number] = 1;

        int kept = 0;
        for (int i = 0; i < _firstCount; i++)
        {
            int number = _first[i];
            _first[kept] = number;
            _firstIndex[kept] = i;
            kept += shared[number];
        }

        _firstCount = kept;
    }

    internal void Solve() => Solve(0, _firstCount, 0, _secondCount);

    // Every split halves either the differences or the second side, so the recursion is logarithmically deep.
    private void Solve(int firstStart, int firstEnd, int secondStart, int secondEnd)
    {
        while (firstStart < firstEnd && secondStart < secondEnd && _first[firstStart] == _second[secondStart])
            Keep(firstStart++, secondStart++);

        while (firstStart < firstEnd && secondStart < secondEnd && _first[firstEnd - 1] == _second[secondEnd - 1])
            Keep(--firstEnd, --secondEnd);

        int n = firstEnd - firstStart;
        int m = secondEnd - secondStart;
        if (n == 0 || m == 0)
            return;

        int words = WordsFor(n);
        long matrixWords = (long)words * m;
        if (matrixWords <= SmallMatrixWords)
        {
            SolveWithMatrix(firstStart, n, secondStart, m);
            return;
        }

        if (!TrySearch(firstStart, n, secondStart, m, out int splitFirst, out int splitSecond))
        {
            // One row takes a bit per element and is always affordable, so a one-element second side, which could
            // not be split, never reaches the split.
            if (matrixWords <= Math.Max(MaxMatrixWords, words))
            {
                SolveWithMatrix(firstStart, n, secondStart, m);
                return;
            }

            splitSecond = m / 2;
            splitFirst = SplitFirst(firstStart, n, secondStart, m, splitSecond);
        }

        Solve(firstStart, firstStart + splitFirst, secondStart, secondStart + splitSecond);
        Solve(firstStart + splitFirst, firstEnd, secondStart + splitSecond, secondEnd);
    }

    private void Keep(int first, int second)
    {
        _firstKept[_firstIndex[first]] = true;
        _secondKept[_secondIndex[second]] = true;
    }

    // Myers' search. From the top-left corner it finds, for d = 1, 2, …, how far a path with d differences can
    // get on each diagonal x - y, and the same backwards from the bottom-right corner, until the two meet. The
    // meeting point lies on a shortest path. Neither end has a match to follow at depth 0, since the caller has
    // skipped the shared prefix and suffix, and for the same reason at least two differences remain, so the point
    // is never a corner.
    private bool TrySearch(int firstStart, int n, int secondStart, int m, out int splitFirst, out int splitSecond)
    {
        splitFirst = 0;
        splitSecond = 0;
        int delta = n - m;
        int maxDepth = (int)(Math.Sqrt((double)n * m) / SearchDivisor) + 1;

        // The lengths alone already need more differences than both searches may use.
        if (Math.Abs((long)delta) > 2L * maxDepth)
            return false;

        ReadOnlySpan<int> first = _first.AsSpan(firstStart, n);
        ReadOnlySpan<int> second = _second.AsSpan(secondStart, m);

        int origin = maxDepth + 1;
        EnsureLength(ref _forward, 2 * origin + 1);
        EnsureLength(ref _backward, 2 * origin + 1);
        Span<int> forward = _forward;
        Span<int> backward = _backward;
        forward[origin] = 0;
        backward[origin] = 0;
        bool odd = (delta & 1) != 0;

        // The backward diagonals reached at the previous depth, which are the ones the forward pass can meet.
        int backwardLow = 0;
        int backwardHigh = 0;
        for (int depth = 1; depth <= maxDepth; depth++)
        {
            int low = LowestDiagonal(depth, m);
            int high = HighestDiagonal(depth, n);
            for (int k = low; k <= high; k += 2)
            {
                int x = Advance(forward, origin, k, depth);
                int y = x - k;
                while (x < n && y < m && first[x] == second[y])
                {
                    x++;
                    y++;
                }

                forward[origin + k] = x;
                int opposite = delta - k;
                if (odd && opposite >= backwardLow && opposite <= backwardHigh && x + backward[origin + opposite] >= n)
                {
                    splitFirst = x;
                    splitSecond = y;
                    return true;
                }
            }

            for (int k = low; k <= high; k += 2)
            {
                int x = Advance(backward, origin, k, depth);
                int y = x - k;
                while (x < n && y < m && first[n - 1 - x] == second[m - 1 - y])
                {
                    x++;
                    y++;
                }

                backward[origin + k] = x;
                int opposite = delta - k;
                if (!odd && opposite >= low && opposite <= high && x + forward[origin + opposite] >= n)
                {
                    splitFirst = n - x;
                    splitSecond = m - y;
                    return true;
                }
            }

            backwardLow = low;
            backwardHigh = high;
        }

        return false;
    }

    // Diagonals run from -m to n. Past the box's corner the range shrinks again by one a step, which keeps its
    // parity and keeps every neighbour it reads one that the previous depth wrote.
    internal static int LowestDiagonal(int depth, int m) => depth <= m ? -depth : depth - 2 * m;

    internal static int HighestDiagonal(int depth, int n) => depth <= n ? depth : 2 * n - depth;

    // One more difference: down from the diagonal above or right from the one below, whichever ends further along.
    private static int Advance(ReadOnlySpan<int> reached, int origin, int k, int depth)
    {
        if (k == -depth)
            return reached[origin + k + 1];

        int right = reached[origin + k - 1] + 1;
        return k == depth ? right : Math.Max(right, reached[origin + k + 1]);
    }

    // Solves a box outright. Row j of the matrix has one bit per element of the first side, clear where the common
    // subsequence of the prefixes grows by one (Hyyrö's bit-vector form of the table), so walking back from the
    // last cell reads off which elements it uses.
    private void SolveWithMatrix(int firstStart, int n, int secondStart, int m)
    {
        int words = WordsFor(n);
        EnsureLength(ref _rows, words * m);
        PrepareMasks(firstStart, n, secondStart, m, reversed: false);

        Span<ulong> row = _rows.AsSpan(0, words);
        row.Fill(ulong.MaxValue);
        for (int j = 0; j < m; j++)
        {
            Span<ulong> target = _rows.AsSpan(j * words, words);
            if (j > 0)
                row.CopyTo(target);

            row = target;
            Step(row, _second[secondStart + j]);
        }

        int x = n - 1;
        int y = m - 1;
        while (x >= 0 && y >= 0)
        {
            if (IsSet(y, x))
            {
                x--;
            }
            else
            {
                if (y == 0 || IsSet(y - 1, x))
                    Keep(firstStart + x--, secondStart + y);

                y--;
            }
        }

        bool IsSet(int rowIndex, int bit) => (_rows[rowIndex * words + (bit >> WordShift)] >> bit & 1) != 0;
    }

    // Hirschberg's split: the longest common subsequence of the whole box is, for the right cut of the first side,
    // the best of the top half plus the best of the bottom half, and one pass over each half gives the length for
    // every cut at once.
    private int SplitFirst(int firstStart, int n, int secondStart, int m, int splitSecond)
    {
        int words = WordsFor(n);
        EnsureLength(ref _rows, 2 * words);
        Span<ulong> top = _rows.AsSpan(0, words);
        Span<ulong> bottom = _rows.AsSpan(words, words);
        top.Fill(ulong.MaxValue);
        bottom.Fill(ulong.MaxValue);

        PrepareMasks(firstStart, n, secondStart, m, reversed: false);
        for (int j = 0; j < splitSecond; j++)
            Step(top, _second[secondStart + j]);

        PrepareMasks(firstStart, n, secondStart, m, reversed: true);
        for (int j = m - 1; j >= splitSecond; j--)
            Step(bottom, _second[secondStart + j]);

        // Moving the cut right by one can only gain from the top half and lose from the bottom half, so only the
        // difference to a cut at 0 has to be tracked.
        int best = 0;
        int bestCut = 0;
        int gain = 0;
        for (int i = 0; i < n; i++)
        {
            int fromEnd = n - 1 - i;
            gain += (int)(bottom[fromEnd >> WordShift] >> fromEnd & 1) - (int)(top[i >> WordShift] >> i & 1);
            if (gain > best)
            {
                best = gain;
                bestCut = i + 1;
            }
        }

        return bestCut;
    }

    // Records where each number occurs in the box's first side. A number that occurs more often than a row has
    // words gets a ready-made row of bits, and there are too few such numbers for those rows to need more memory
    // than the side itself. Any other number gets a list of its positions, which is no longer than a row. The
    // ready-made rows start one row into _masks; the row before them is scratch space, left clear.
    private void PrepareMasks(int firstStart, int n, int secondStart, int m, bool reversed)
    {
        ReadOnlySpan<int> first = _first.AsSpan(firstStart, n);
        int words = WordsFor(n);

        // The second side can name numbers this box's first side does not have, and their entries are stale.
        foreach (int number in _second.AsSpan(secondStart, m))
            _heads[number] = NoOccurrence;

        foreach (int number in first)
        {
            _heads[number] = NoOccurrence;
            _counts[number] = 0;
        }

        foreach (int number in first)
            _counts[number]++;

        EnsureLength(ref _masks, words + n);
        _masks.AsSpan(0, words).Clear();
        int rowCount = 0;
        for (int i = 0; i < n; i++)
        {
            int number = first[i];
            int position = reversed ? n - 1 - i : i;
            if (_counts[number] <= words)
            {
                _links[position] = _heads[number];
                _heads[number] = position;
                continue;
            }

            if (_heads[number] == NoOccurrence)
            {
                rowCount++;
                _masks.AsSpan(rowCount * words, words).Clear();
                _heads[number] = NoOccurrence - rowCount;
            }

            int row = NoOccurrence - _heads[number];
            _masks[row * words + (position >> WordShift)] |= 1UL << position;
        }
    }

    // Advances a row of the table past one element of the second side, 64 cells at a time.
    private void Step(Span<ulong> row, int number)
    {
        int head = _heads[number];
        if (head == NoOccurrence)
            return;

        if (head < NoOccurrence)
        {
            Step(row, _masks.AsSpan((NoOccurrence - head) * row.Length, row.Length));
            return;
        }

        Span<ulong> mask = _masks.AsSpan(0, row.Length);
        for (int position = head; position >= 0; position = _links[position])
            mask[position >> WordShift] |= 1UL << position;

        Step(row, mask);

        for (int position = head; position >= 0; position = _links[position])
            mask[position >> WordShift] = 0;
    }

    private static void Step(Span<ulong> row, ReadOnlySpan<ulong> mask)
    {
        ulong carry = 0;
        for (int w = 0; w < mask.Length; w++)
        {
            ulong cells = row[w];
            ulong matches = cells & mask[w];
            ulong partial = cells + matches;
            ulong sum = partial + carry;
            carry = (partial < cells ? 1UL : 0UL) | (sum < partial ? 1UL : 0UL);
            row[w] = sum | (cells - matches);
        }
    }

    private static int WordsFor(int bits) => (int)(((uint)bits + WordMask) >> WordShift);

    // The contents are not carried over. The old array goes back only once the new one is in hand, so a failed
    // rental cannot leave a returned array in the field.
    private static void EnsureLength<TItem>(ref TItem[] array, int length)
    {
        if (array.Length >= length)
            return;

        TItem[] old = array;
        array = ArrayPool<TItem>.Shared.Rent(length);
        ArrayPool<TItem>.Shared.Return(old);
    }
}
