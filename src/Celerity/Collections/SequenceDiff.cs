using System.Buffers;
using System.Numerics;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// Finds the smallest set of deletions and insertions that turns one sequence into another: a diff of lines,
/// tokens, characters or records.
/// </summary>
/// <remarks>
/// <para>
/// The BCL can say <i>whether</i> two sequences are equal and not <i>how</i> they differ. The usual hand-roll is
/// the longest-common-subsequence table, which compares every element of one side with every element of the other
/// and keeps one <see cref="int"/> per pair: 400 MB for two files of 10,000 lines.
/// </para>
/// <para>
/// <b>How it works.</b> A shared prefix and suffix are skipped, and Myers' algorithm, whose cost grows with the
/// number of <i>differences</i> rather than with the product of the lengths, compares the rest directly. If there
/// turn out to be more than a few differences, every remaining element is hashed once and replaced by a small
/// number, so comparing two elements compares two integers, and an element that only one side has is known to be a
/// change and drops out. Where the two sides have little in common, a bit-parallel table that advances 64 pairs per
/// step takes over, so unrelated inputs do not run into Myers' quadratic worst case.
/// </para>
/// <para>
/// <b>The result is always minimal</b>: no script with fewer deleted plus inserted elements exists. Several
/// scripts can be equally short, and which of them is returned is not specified and may change between versions.
/// </para>
/// <para>
/// Working memory is proportional to the combined length of the two inputs plus a fixed 512 KB at most, and is
/// rented from <see cref="ArrayPool{T}.Shared"/>. The returned array, and one small object when
/// elements are hashed, are all that is allocated.
/// </para>
/// <para>
/// Elements are equal when <see cref="EqualityComparer{T}.Default"/> says so; <c>null</c> elements are allowed and
/// equal each other. To compare lines without regard to case or trailing white space, normalize them first. For the
/// <i>number</i> of edits between two strings, substitutions included, see <c>EditDistance</c> in
/// <c>Celerity.Primitives</c>.
/// </para>
/// <example>
/// <code>
/// string[] before = ["a", "b", "c", "d"];
/// string[] after = ["a", "x", "c", "d", "e"];
///
/// foreach (SequenceChange change in SequenceDiff.Compute&lt;string&gt;(before, after))
/// {
///     foreach (string line in before.AsSpan(change.FirstStart, change.FirstLength))
///         Console.WriteLine($"- {line}");
///     foreach (string line in after.AsSpan(change.SecondStart, change.SecondLength))
///         Console.WriteLine($"+ {line}");
/// }
/// // - b
/// // + x
/// // + e
/// </code>
/// </example>
/// </remarks>
public static class SequenceDiff
{
    // The direct search takes about d² / 2 steps to look d differences deep. This bound keeps that, and the trace it
    // records, in proportion to the input, so giving up costs less than the hashing that follows.
    private const int DirectDepthPerRoot = 2;

    // Whatever the lengths, the search may go this deep, so inputs of up to this many elements in all always finish
    // directly. Its trace is the deepest that fits on the stack.
    private const int MinDirectDepth = 21;
    private const int StackTrace = 256;

    // At most this deep, which keeps the trace to about 32 MB and its indices well inside an int.
    private const int MaxDirectDepth = 4096;

    private const int MinBuckets = 16;
    private const int MaxBuckets = 1 << 30;

    // 2^32 divided by the golden ratio. Multiplying by it moves a weak hash's low-bit differences into the top
    // bits, which are the ones that pick a bucket.
    private const uint BucketMultiplier = 0x9E3779B9;

    /// <summary>
    /// Computes the fewest deletions and insertions that turn <paramref name="first"/> into
    /// <paramref name="second"/>, hashing elements with <see cref="DefaultHasher{T}"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="first">The original sequence.</param>
    /// <param name="second">The sequence to turn it into.</param>
    /// <returns>
    /// The changes in ascending order, with at least one unchanged element between any two of them. Empty when the
    /// sequences are equal.
    /// </returns>
    public static SequenceChange[] Compute<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second)
        => Compute(first, second, default(DefaultHasher<T>));

    /// <summary>
    /// Computes the fewest deletions and insertions that turn <paramref name="first"/> into
    /// <paramref name="second"/>, hashing elements with <typeparamref name="THasher"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="THasher">The hasher. It is called only when there are more than a few differences, and never for <c>null</c> elements.</typeparam>
    /// <param name="first">The original sequence.</param>
    /// <param name="second">The sequence to turn it into.</param>
    /// <param name="hasher">The hasher to use. It must give equal elements equal hashes.</param>
    /// <returns>
    /// The changes in ascending order, with at least one unchanged element between any two of them. Empty when the
    /// sequences are equal.
    /// </returns>
    public static SequenceChange[] Compute<T, THasher>(ReadOnlySpan<T> first, ReadOnlySpan<T> second, THasher hasher)
        where THasher : struct, IHashProvider<T>
    {
        int prefix = first.CommonPrefixLength(second);
        first = first[prefix..];
        second = second[prefix..];

        int suffix = CommonSuffixLength(first, second);
        first = first[..^suffix];
        second = second[..^suffix];

        if (first.IsEmpty || second.IsEmpty)
        {
            return first.Length == second.Length
                ? []
                : [new SequenceChange(prefix, first.Length, prefix, second.Length)];
        }

        return ComputeDirectly(first, second, prefix) ?? ComputeNumbered(first, second, prefix, hasher);
    }

    private static int CommonSuffixLength<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second)
    {
        int limit = Math.Min(first.Length, second.Length);
        int length = 0;
        while (length < limit && EqualityComparer<T>.Default.Equals(first[^(length + 1)], second[^(length + 1)]))
            length++;

        return length;
    }

    // Myers' greedy search on the elements themselves, for inputs with few differences: it compares about as many
    // pairs as there are elements, where the numbered path would hash every one. For d = 0, 1, 2, … it finds how
    // far a path with d differences can get on each diagonal x - y. Row d of the trace holds the d + 1 diagonals
    // -d, -d + 2, …, d, and its first d rows hold d * (d + 1) / 2 entries. Returns null when the sequences differ
    // in too many places.
    private static SequenceChange[]? ComputeDirectly<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second, int offset)
    {
        int n = first.Length;
        int m = second.Length;
        int maxDepth = (int)Math.Clamp(DirectDepthPerRoot * Math.Sqrt((double)n + m), MinDirectDepth, MaxDirectDepth);
        if (Math.Abs((long)n - m) > maxDepth)
            return null;

        int traceLength = TraceRow(maxDepth + 1);
        int[]? rented = null;
        Span<int> trace = traceLength <= StackTrace
            ? stackalloc int[StackTrace]
            : (rented = ArrayPool<int>.Shared.Rent(traceLength));
        try
        {
            // The shared prefix has been skipped, so there is nothing to follow at depth 0.
            trace[0] = 0;
            for (int depth = 1; depth <= maxDepth; depth++)
            {
                ReadOnlySpan<int> previous = trace.Slice(TraceRow(depth - 1), depth);
                Span<int> current = trace.Slice(TraceRow(depth), depth + 1);
                int high = SequenceDiffSolver.HighestDiagonal(depth, n);
                for (int k = SequenceDiffSolver.LowestDiagonal(depth, m); k <= high; k += 2)
                {
                    int slot = (k + depth) >> 1;
                    int x = Advance(previous, slot, out _);
                    int y = x - k;
                    while (x < n && y < m && EqualityComparer<T>.Default.Equals(first[x], second[y]))
                    {
                        x++;
                        y++;
                    }

                    current[slot] = x;
                    if (x == n && y == m)
                    {
                        var changes = new SequenceChange[ReadTrace(trace, depth, n, m, offset, [])];
                        ReadTrace(trace, depth, n, m, offset, changes);
                        return changes;
                    }
                }
            }

            return null;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<int>.Shared.Return(rented);
        }
    }

    private static int TraceRow(int depth) => depth * (depth + 1) / 2;

    // One more difference: an insertion from the diagonal above or a deletion from the one below, whichever ends
    // further along. Those are entries `slot` and `slot - 1` of the previous row.
    private static int Advance(ReadOnlySpan<int> previous, int slot, out bool deletion)
    {
        int deleted = slot > 0 ? previous[slot - 1] + 1 : 0;
        int inserted = slot < previous.Length ? previous[slot] : 0;
        deletion = slot > 0 && deleted >= inserted;
        return deletion ? deleted : inserted;
    }

    // Walks a finished search back from its end and returns how many changes it made. Fills `changes`, from the
    // back, unless it is empty.
    private static int ReadTrace(
        ReadOnlySpan<int> trace, int depth, int n, int m, int offset, Span<SequenceChange> changes)
    {
        int count = 0;
        int x = n;
        int y = m;
        int changeEndX = n;
        int changeEndY = m;
        for (int d = depth; d > 0; d--)
        {
            int k = x - y;
            int startX = Advance(trace.Slice(TraceRow(d - 1), d), (k + d) >> 1, out bool deletion);
            if (startX != x)
            {
                // Matching elements separate this difference from the ones after it.
                Add(changes, x, y);
                changeEndX = startX;
                changeEndY = startX - k;
            }

            x = deletion ? startX - 1 : startX;
            y = deletion ? startX - k : startX - k - 1;
        }

        Add(changes, x, y);
        return count;

        void Add(Span<SequenceChange> target, int startX, int startY)
        {
            count++;
            if (!target.IsEmpty)
            {
                target[^count] = new SequenceChange(
                    startX + offset, changeEndX - startX, startY + offset, changeEndY - startY);
            }
        }
    }

    private static SequenceChange[] ComputeNumbered<T, THasher>(
        ReadOnlySpan<T> first, ReadOnlySpan<T> second, int offset, THasher hasher)
        where THasher : struct, IHashProvider<T>
    {
        bool[] firstKept = ArrayPool<bool>.Shared.Rent(first.Length);
        bool[] secondKept = ArrayPool<bool>.Shared.Rent(second.Length);
        try
        {
            Span<bool> keptInFirst = firstKept.AsSpan(0, first.Length);
            Span<bool> keptInSecond = secondKept.AsSpan(0, second.Length);
            keptInFirst.Clear();
            keptInSecond.Clear();

            using (var solver = new SequenceDiffSolver(first.Length, second.Length, firstKept, secondKept))
            {
                Number(first, second, hasher, solver);
                solver.Solve();
            }

            return Collect(keptInFirst, keptInSecond, offset);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(firstKept);
            ArrayPool<bool>.Shared.Return(secondKept);
        }
    }

    // Gives every distinct element of `first` a number, then hands the solver both sides as numbers, leaving out
    // the elements only one side has. This is the last place that reads the inputs, and the only one that hashes.
    private static void Number<T, THasher>(
        ReadOnlySpan<T> first, ReadOnlySpan<T> second, THasher hasher, SequenceDiffSolver solver)
        where THasher : struct, IHashProvider<T>
    {
        int bucketCount = (int)Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)first.Length), MinBuckets, MaxBuckets);
        int shift = 32 - BitOperations.Log2((uint)bucketCount);

        int[] bucketArray = ArrayPool<int>.Shared.Rent(bucketCount);
        try
        {
            Span<int> buckets = bucketArray.AsSpan(0, bucketCount);
            buckets.Fill(-1);

            // Per number: the next number in the same bucket, the element's hash and where it first occurs.
            Span<int> next = solver.NumberScratch0;
            Span<int> hashes = solver.NumberScratch1;
            Span<int> samples = solver.NumberScratch2;
            int count = 0;

            Span<int> firstNumbers = solver.First;
            for (int i = 0; i < first.Length; i++)
            {
                T item = first[i];
                int hash = item is null ? 0 : hasher.Hash(item);
                ref int bucket = ref buckets[(int)((uint)hash * BucketMultiplier >> shift)];
                int number = bucket;
                while (number >= 0 && !(hashes[number] == hash && EqualityComparer<T>.Default.Equals(first[samples[number]], item)))
                    number = next[number];

                if (number < 0)
                {
                    number = count++;
                    next[number] = bucket;
                    hashes[number] = hash;
                    samples[number] = i;
                    bucket = number;
                }

                firstNumbers[i] = number;
            }

            for (int i = 0; i < second.Length; i++)
            {
                T item = second[i];
                int hash = item is null ? 0 : hasher.Hash(item);
                int number = buckets[(int)((uint)hash * BucketMultiplier >> shift)];
                while (number >= 0 && !(hashes[number] == hash && EqualityComparer<T>.Default.Equals(first[samples[number]], item)))
                    number = next[number];

                if (number >= 0)
                    solver.AddSecond(number, i);
            }

            solver.KeepSharedOfFirst(count);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(bucketArray);
        }
    }

    // The k-th kept element of one side is the k-th kept element of the other, so every maximal stretch without a
    // kept pair is one change.
    private static SequenceChange[] Collect(ReadOnlySpan<bool> firstKept, ReadOnlySpan<bool> secondKept, int offset)
    {
        int count = 0;
        int i = 0;
        int j = 0;
        while (NextChange(firstKept, secondKept, ref i, ref j, out _))
            count++;

        var changes = new SequenceChange[count];
        i = 0;
        j = 0;
        for (int c = 0; c < changes.Length; c++)
        {
            NextChange(firstKept, secondKept, ref i, ref j, out SequenceChange change);
            changes[c] = change with
            {
                FirstStart = change.FirstStart + offset,
                SecondStart = change.SecondStart + offset,
            };
        }

        return changes;
    }

    private static bool NextChange(
        ReadOnlySpan<bool> firstKept, ReadOnlySpan<bool> secondKept, ref int i, ref int j, out SequenceChange change)
    {
        while (i < firstKept.Length && j < secondKept.Length && firstKept[i] && secondKept[j])
        {
            i++;
            j++;
        }

        int firstStart = i;
        int secondStart = j;
        while (i < firstKept.Length && !firstKept[i])
            i++;
        while (j < secondKept.Length && !secondKept[j])
            j++;

        change = new SequenceChange(firstStart, i - firstStart, secondStart, j - secondStart);
        return i != firstStart || j != secondStart;
    }
}
