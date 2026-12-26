using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Primitives;

// EditDistance vs what a caller writes today (issue #765): the BCL has no edit distance, so the baseline is a
// hand-rolled dynamic program over an int row, named Array_* so the dashboard draws it as the reference series.
//
// The baselines are the careful versions, not strawmen. Both skip the shared prefix and suffix as EditDistance
// does, keep one row on the stack (a pooled one past 256 characters), and put the shorter string on the row. The
// bounded one also computes only the cells within the limit of the diagonal and stops once a whole row exceeds it.
//
// ItemCount is the length of the strings. Distance compares two unrelated strings, the most work a pair of that
// length can be. Similar compares a string with a copy that has one random edit per 16 characters. Within is
// Similar with a limit of an eighth of the length (at least 2), which it meets. Reject is unrelated strings under
// the same limit, which they almost never meet, so it measures how fast each side gives up.
//
// Each invocation compares one pair, the next of a pool too large for the branch predictor to learn.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class EditDistanceBenchmark
{
    private const int PoolCharacters = 1 << 20;
    private const int StackLimit = 256;

    private string[] first = null!;
    private string[] unrelated = null!;
    private string[] similar = null!;
    private int limit;
    private int next;

    [Params(8, 64, 1024)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        // A power of two, so the cursor wraps with a mask.
        int pairs = Math.Min(1 << 16, PoolCharacters / ItemCount);
        var rng = new Random(12345);
        first = new string[pairs];
        unrelated = new string[pairs];
        similar = new string[pairs];
        limit = Math.Max(2, ItemCount / 8);

        for (int i = 0; i < pairs; i++)
        {
            first[i] = RandomText(rng);
            unrelated[i] = RandomText(rng);

            var edited = new List<char>(first[i]);
            for (int edit = 0; edit < Math.Max(1, ItemCount / 16); edit++)
            {
                int position = rng.Next(edited.Count);
                switch (rng.Next(3))
                {
                    case 0: edited.Insert(position, RandomLetter(rng)); break;
                    case 1: edited.RemoveAt(position); break;
                    default: edited[position] = RandomLetter(rng); break;
                }
            }

            similar[i] = new string(edited.ToArray());
        }
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Distance")]
    public int Array_Distance()
    {
        int i = Next();
        return Distance(first[i], unrelated[i]);
    }

    [Benchmark]
    [BenchmarkCategory("Distance")]
    public int EditDistance_Distance()
    {
        int i = Next();
        return EditDistance.Levenshtein(first[i], unrelated[i]);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Similar")]
    public int Array_Similar()
    {
        int i = Next();
        return Distance(first[i], similar[i]);
    }

    [Benchmark]
    [BenchmarkCategory("Similar")]
    public int EditDistance_Similar()
    {
        int i = Next();
        return EditDistance.Levenshtein(first[i], similar[i]);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Within")]
    public int Array_Within()
    {
        int i = Next();
        return DistanceWithin(first[i], similar[i], limit);
    }

    [Benchmark]
    [BenchmarkCategory("Within")]
    public int EditDistance_Within()
    {
        int i = Next();
        EditDistance.TryLevenshtein(first[i], similar[i], limit, out int distance);
        return distance;
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Reject")]
    public int Array_Reject()
    {
        int i = Next();
        return DistanceWithin(first[i], unrelated[i], limit);
    }

    [Benchmark]
    [BenchmarkCategory("Reject")]
    public int EditDistance_Reject()
    {
        int i = Next();
        EditDistance.TryLevenshtein(first[i], unrelated[i], limit, out int distance);
        return distance;
    }

    private int Next() => next = (next + 1) & (first.Length - 1);

    private string RandomText(Random rng)
    {
        var text = new char[ItemCount];
        for (int i = 0; i < text.Length; i++)
            text[i] = RandomLetter(rng);
        return new string(text);
    }

    private static char RandomLetter(Random rng) => (char)('a' + rng.Next(26));

    // Skips the shared ends and orders the pair so that the first is the shorter.
    private static void Trim(ref ReadOnlySpan<char> a, ref ReadOnlySpan<char> b)
    {
        int prefix = a.CommonPrefixLength(b);
        a = a[prefix..];
        b = b[prefix..];
        while (!a.IsEmpty && !b.IsEmpty && a[^1] == b[^1])
        {
            a = a[..^1];
            b = b[..^1];
        }

        if (a.Length > b.Length)
        {
            ReadOnlySpan<char> swap = a;
            a = b;
            b = swap;
        }
    }

    private static int Distance(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        Trim(ref a, ref b);
        if (a.IsEmpty)
            return b.Length;

        int[]? rented = null;
        Span<int> row = a.Length <= StackLimit
            ? stackalloc int[StackLimit]
            : (rented = System.Buffers.ArrayPool<int>.Shared.Rent(a.Length));
        row = row[..a.Length];
        for (int i = 0; i < row.Length; i++)
            row[i] = i + 1;

        for (int j = 0; j < b.Length; j++)
        {
            char c = b[j];
            int diagonal = j;
            int left = j + 1;
            for (int i = 0; i < row.Length; i++)
            {
                int above = row[i];
                left = a[i] == c ? diagonal : 1 + Math.Min(diagonal, Math.Min(left, above));
                diagonal = above;
                row[i] = left;
            }
        }

        int result = row[^1];
        if (rented is not null)
            System.Buffers.ArrayPool<int>.Shared.Return(rented);
        return result;
    }

    private static int DistanceWithin(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
            return -1;

        Trim(ref a, ref b);
        if (a.IsEmpty)
            return b.Length;

        int[]? rented = null;
        Span<int> row = a.Length < StackLimit
            ? stackalloc int[StackLimit]
            : (rented = System.Buffers.ArrayPool<int>.Shared.Rent(a.Length + 1));
        row = row[..(a.Length + 1)];
        int over = limit + 1;
        for (int i = 0; i < row.Length; i++)
            row[i] = Math.Min(i, over);

        int result = 0;
        for (int j = 1; j <= b.Length; j++)
        {
            char c = b[j - 1];
            int from = Math.Max(1, j - limit);
            int to = Math.Min(a.Length, j + limit);
            int diagonal = row[from - 1];
            int left = from == 1 ? Math.Min(j, over) : over;
            int best = left;
            row[from - 1] = left;
            for (int i = from; i <= to; i++)
            {
                int above = row[i];
                left = a[i - 1] == c ? diagonal : Math.Min(over, 1 + Math.Min(diagonal, Math.Min(left, above)));
                diagonal = above;
                row[i] = left;
                best = Math.Min(best, left);
            }

            if (best > limit)
            {
                result = -1;
                break;
            }
        }

        if (result == 0)
            result = row[^1] <= limit ? row[^1] : -1;
        if (rented is not null)
            System.Buffers.ArrayPool<int>.Shared.Return(rented);
        return result;
    }
}
