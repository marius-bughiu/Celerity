using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// SequenceDiff vs what a caller writes today (issue #767): the BCL cannot say how two sequences differ, so the
// baseline is the longest-common-subsequence table, named Array_* so the dashboard draws it as the reference
// series. It is the careful version: it skips the shared prefix and suffix first, and the table is one flat array.
//
// Trace_* is the better hand-roll, Myers' greedy search with one saved row per difference. Few callers write it, so
// it is not the reference series, but it is the fairer rival when there are few differences. Its operation names
// differ from the others' so the dashboard does not mix it into their charts.
//
// ItemCount is the number of elements a side. EditedLines compares source-like lines with a copy in which about one
// line in 50 (at least two) was replaced, added or removed. UnrelatedLines compares two sets of lines drawn from the
// same names, so some match by chance. Letters compares two random texts over four letters, where nearly every
// element matches something and there is no structure to exploit.
//
// Each invocation compares the next pair of a pool of about 65,000 elements a side, too many for the branch predictor
// to learn.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class SequenceDiffBenchmark
{
    private const int PoolElements = 1 << 16;

    private (string[] First, string[] Second)[] edited = null!;
    private (string[] First, string[] Second)[] unrelated = null!;
    private (char[] First, char[] Second)[] letters = null!;
    private int next;

    [Params(10, 100, 1_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        // A power of two, so the cursor wraps with a mask.
        int pairs = 1 << BitOperations.Log2((uint)(PoolElements / ItemCount));
        var rng = new Random(12345);
        edited = new (string[], string[])[pairs];
        unrelated = new (string[], string[])[pairs];
        letters = new (char[], char[])[pairs];
        for (int i = 0; i < pairs; i++)
        {
            string[] source = Lines(rng);
            edited[i] = (source, EditedCopy(rng, source));
            unrelated[i] = (Lines(rng), Lines(rng));
            letters[i] = (Letters(rng), Letters(rng));
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("EditedLines")]
    public int Array_EditedLines()
    {
        var (first, second) = edited[Next()];
        return Table<string>(first, second).Count;
    }

    [Benchmark]
    [BenchmarkCategory("EditedLines")]
    public int SequenceDiff_EditedLines()
    {
        var (first, second) = edited[Next()];
        return SequenceDiff.Compute<string>(first, second).Length;
    }

    [Benchmark]
    [BenchmarkCategory("EditedLines")]
    public int Trace_TraceEditedLines()
    {
        var (first, second) = edited[Next()];
        return Trace<string>(first, second).Count;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("UnrelatedLines")]
    public int Array_UnrelatedLines()
    {
        var (first, second) = unrelated[Next()];
        return Table<string>(first, second).Count;
    }

    [Benchmark]
    [BenchmarkCategory("UnrelatedLines")]
    public int SequenceDiff_UnrelatedLines()
    {
        var (first, second) = unrelated[Next()];
        return SequenceDiff.Compute<string>(first, second).Length;
    }

    [Benchmark]
    [BenchmarkCategory("UnrelatedLines")]
    public int Trace_TraceUnrelatedLines()
    {
        var (first, second) = unrelated[Next()];
        return Trace<string>(first, second).Count;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Letters")]
    public int Array_Letters()
    {
        var (first, second) = letters[Next()];
        return Table<char>(first, second).Count;
    }

    [Benchmark]
    [BenchmarkCategory("Letters")]
    public int SequenceDiff_Letters()
    {
        var (first, second) = letters[Next()];
        return SequenceDiff.Compute<char>(first, second).Length;
    }

    [Benchmark]
    [BenchmarkCategory("Letters")]
    public int Trace_TraceLetters()
    {
        var (first, second) = letters[Next()];
        return Trace<char>(first, second).Count;
    }

    private int Next() => next = (next + 1) & (edited.Length - 1);

    // About one line in six is a lone brace, as in real source, so equal lines are common.
    private string[] Lines(Random rng)
    {
        var lines = new string[ItemCount];
        for (int i = 0; i < lines.Length; i++)
            lines[i] = Line(rng);

        return lines;
    }

    private string Line(Random rng)
        => rng.Next(6) == 0 ? "    }" : $"        var value{rng.Next(2 * ItemCount)} = Compute(\"text\");";

    // New string objects throughout, since two files read from disk share no references.
    private string[] EditedCopy(Random rng, string[] source)
    {
        var lines = source.Select(line => new string(line.AsSpan())).ToList();
        int edits = Math.Max(2, ItemCount / 50);
        for (int e = 0; e < edits; e++)
        {
            int position = rng.Next(lines.Count);
            switch (rng.Next(3))
            {
                case 0: lines.Insert(position, Line(rng)); break;
                case 1: lines.RemoveAt(position); break;
                default: lines[position] = Line(rng); break;
            }
        }

        return [.. lines];
    }

    private char[] Letters(Random rng)
    {
        var text = new char[ItemCount];
        for (int i = 0; i < text.Length; i++)
            text[i] = "ACGT"[rng.Next(4)];

        return text;
    }

    private static int Trim<T>(ref ReadOnlySpan<T> first, ref ReadOnlySpan<T> second)
    {
        int prefix = first.CommonPrefixLength(second);
        first = first[prefix..];
        second = second[prefix..];
        while (!first.IsEmpty && !second.IsEmpty && EqualityComparer<T>.Default.Equals(first[^1], second[^1]))
        {
            first = first[..^1];
            second = second[..^1];
        }

        return prefix;
    }

    private static List<SequenceChange> Table<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second)
    {
        int offset = Trim(ref first, ref second);
        int n = first.Length;
        int m = second.Length;
        int width = m + 1;
        var table = new int[(n + 1) * width];
        for (int i = n - 1; i >= 0; i--)
        {
            Span<int> row = table.AsSpan(i * width, width);
            ReadOnlySpan<int> below = table.AsSpan((i + 1) * width, width);
            T item = first[i];
            for (int j = m - 1; j >= 0; j--)
            {
                row[j] = EqualityComparer<T>.Default.Equals(item, second[j])
                    ? below[j + 1] + 1
                    : Math.Max(below[j], row[j + 1]);
            }
        }

        var changes = new List<SequenceChange>();
        int x = 0;
        int y = 0;
        while (x < n || y < m)
        {
            int startX = x;
            int startY = y;
            while ((x < n || y < m) && !(x < n && y < m && EqualityComparer<T>.Default.Equals(first[x], second[y])))
            {
                if (y == m || (x < n && table[(x + 1) * width + y] >= table[x * width + y + 1]))
                    x++;
                else
                    y++;
            }

            if (x != startX || y != startY)
                changes.Add(new SequenceChange(startX + offset, x - startX, startY + offset, y - startY));

            while (x < n && y < m && EqualityComparer<T>.Default.Equals(first[x], second[y]))
            {
                x++;
                y++;
            }
        }

        return changes;
    }

    private static List<SequenceChange> Trace<T>(ReadOnlySpan<T> first, ReadOnlySpan<T> second)
    {
        int offset = Trim(ref first, ref second);
        int n = first.Length;
        int m = second.Length;
        int origin = n + m + 1;
        var reached = new int[2 * origin + 1];
        var trace = new List<int[]>();
        var changes = new List<SequenceChange>();
        if (n + m == 0)
            return changes;

        int depth = 0;
        for (bool found = false; !found; depth++)
        {
            // What the previous depth reached, on diagonals -depth - 1 to depth + 1.
            trace.Add(reached.AsSpan(Math.Max(0, origin - depth - 1), Math.Min(2 * depth + 3, reached.Length)).ToArray());
            for (int k = -depth; k <= depth; k += 2)
            {
                int x = k == -depth || (k != depth && reached[origin + k - 1] < reached[origin + k + 1])
                    ? reached[origin + k + 1]
                    : reached[origin + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && EqualityComparer<T>.Default.Equals(first[x], second[y]))
                {
                    x++;
                    y++;
                }

                reached[origin + k] = x;
                if (x >= n && y >= m)
                {
                    found = true;
                    break;
                }
            }
        }

        int endX = n;
        int endY = m;
        int atX = n;
        int atY = m;
        for (int d = depth - 1; d > 0; d--)
        {
            int[] row = trace[d];
            int center = d + 1;
            int k = atX - atY;
            bool down = k == -d || (k != d && row[center + k - 1] < row[center + k + 1]);
            int fromX = down ? row[center + k + 1] : row[center + k - 1];
            int startX = down ? fromX : fromX + 1;
            if (startX != atX)
            {
                changes.Add(new SequenceChange(atX + offset, endX - atX, atY + offset, endY - atY));
                endX = startX;
                endY = startX - k;
            }

            atX = fromX;
            atY = down ? fromX - k - 1 : fromX - k + 1;
        }

        changes.Add(new SequenceChange(atX + offset, endX - atX, atY + offset, endY - atY));
        changes.Reverse();
        return changes;
    }
}
