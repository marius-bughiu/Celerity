using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Celerity.Primitives;
using Xunit;

namespace Celerity.Tests.Utils;

/// <summary>
/// Example-based tests for <see cref="EditDistance"/>. <see cref="EditDistanceDifferentialTests"/> checks random
/// inputs against the textbook table; these pin the documented contract and the edges of the 64-row strips.
/// </summary>
public class EditDistanceTests
{
    [Theory]
    [InlineData("", "", 0)]
    [InlineData("", "abc", 3)]
    [InlineData("same", "same", 0)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("saturday", "sunday", 3)]
    [InlineData("flaw", "lawn", 2)]
    [InlineData("teh", "the", 2)]
    [InlineData("color", "colour", 1)]
    [InlineData("cat", "cut", 1)]
    [InlineData("a", "xyz", 3)]
    [InlineData("y", "xyz", 2)]
    [InlineData("Case", "case", 1)]
    [InlineData("na\u00EFve", "naive", 1)]
    [InlineData("\U0001F600", "\U0001F601", 1)]
    [InlineData("\U0001F600", "x", 2)]
    public void Levenshtein_ShouldReturnTheKnownDistance_InEitherOrder(string first, string second, int expected)
    {
        Assert.Equal(expected, EditDistance.Levenshtein(first, second));
        Assert.Equal(expected, EditDistance.Levenshtein(second, first));
    }

    [Fact]
    public void Levenshtein_ShouldCountBytes_WhenGivenBytes()
    {
        Assert.Equal(3, EditDistance.Levenshtein("kitten"u8, "sitting"u8));
        Assert.Equal(2, EditDistance.Levenshtein("na\u00EFve"u8, "naive"u8));
        Assert.True(EditDistance.TryLevenshtein("GATTACA"u8, "GCATGCT"u8, 4, out int distance));
        Assert.Equal(4, distance);
        Assert.False(EditDistance.TryLevenshtein("GATTACA"u8, "GCATGCT"u8, 3, out distance));
        Assert.Equal(-1, distance);
    }

    [Theory]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("a", "xyz", 3)]
    [InlineData("y", "xyz", 2)]
    [InlineData("abc", "", 3)]
    [InlineData("same", "same", 0)]
    public void TryLevenshtein_ShouldSucceed_ExactlyWhenTheLimitReachesTheDistance(string first, string second, int expected)
    {
        for (int limit = 0; limit < expected; limit++)
        {
            Assert.False(EditDistance.TryLevenshtein(first, second, limit, out int missed));
            Assert.Equal(-1, missed);
        }

        foreach (int limit in new[] { expected, expected + 1, int.MaxValue })
        {
            Assert.True(EditDistance.TryLevenshtein(first, second, limit, out int distance));
            Assert.Equal(expected, distance);
        }
    }

    [Fact]
    public void TryLevenshtein_ShouldThrow_WhenTheLimitIsNegative()
    {
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(
            () => EditDistance.TryLevenshtein("a", "a", -1, out _)).ParamName);
        Assert.Equal("maxDistance", Assert.Throws<ArgumentOutOfRangeException>(
            () => EditDistance.TryLevenshtein("a"u8, "a"u8, -1, out _)).ParamName);
    }

    // Every pair of strings of up to five letters over a two-letter alphabet, at every limit.
    [Fact]
    public void BothForms_ShouldMatchTheTable_ForEveryShortPair()
    {
        var words = new List<string> { "" };
        for (int from = 0, length = 1; length <= 5; length++)
        {
            int to = words.Count;
            for (; from < to; from++)
            {
                words.Add(words[from] + "a");
                words.Add(words[from] + "b");
            }
        }

        foreach (string first in words)
        {
            foreach (string second in words)
                EditDistanceOracle.Check(first, second, 0, 1, 2, 3, 4, 5, 6);
        }
    }

    // The pattern is cut into strips of 64 rows, so the lengths around each multiple matter. The first and last
    // characters differ, or trimming the shared ends would shorten the pattern.
    [Theory]
    [InlineData(2)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(192)]
    [InlineData(300)]
    public void BothForms_ShouldMatchTheTable_AroundStripBoundaries(int length)
    {
        var rng = new Random(length);
        foreach (int extra in new[] { 0, 1, 5, 64, 200 })
        {
            string first = "<" + EditDistanceOracle.Text(rng, length - 2, 4) + ">";
            string unrelated = "[" + EditDistanceOracle.Text(rng, length - 2 + extra, 4) + "]";
            string related = "[" + first[1..^1] + EditDistanceOracle.Text(rng, extra, 4) + "]";

            foreach (string second in new[] { unrelated, related })
            {
                int distance = EditDistanceOracle.Distance(first, second);
                EditDistanceOracle.Check(first, second, 0, 1, extra, distance - 1, distance, distance + 1, distance * 2, int.MaxValue);
            }
        }
    }

    // A rotation needs `shift` deletions at one end and `shift` insertions at the other, so the only path of that
    // cost runs along the very edge of the band a limit of 2 * shift allows.
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(64)]
    [InlineData(90)]
    public void TryLevenshtein_ShouldFindAPathAlongTheEdgeOfTheBand(int shift)
    {
        string body = new string(Enumerable.Range(0, 300).Select(i => (char)(0x4E00 + i)).ToArray());
        string first = new string('<', shift) + body;
        string second = body + new string('>', shift);

        Assert.True(EditDistance.TryLevenshtein(first, second, 2 * shift, out int distance));
        Assert.Equal(2 * shift, distance);
        Assert.False(EditDistance.TryLevenshtein(first, second, 2 * shift - 1, out _));
    }

    // Elements that agree in their low seven bits start probing at the same slot of the pattern's table, and with 64 of them
    // starting at its last slot the probe also wraps.
    [Fact]
    public void Levenshtein_ShouldTellApartElementsThatShareATableSlot()
    {
        string first = new string(Enumerable.Range(0, 64).Select(i => (char)(127 + 128 * i)).ToArray());
        string reversed = new string(first.Reverse().ToArray());
        string absent = new string(Enumerable.Range(64, 64).Select(i => (char)(127 + 128 * i)).ToArray());

        EditDistanceOracle.Check(first, reversed, 10, 63, 64);
        Assert.Equal(64, EditDistance.Levenshtein(first, absent));
        Assert.Equal(2, EditDistance.Levenshtein(new byte[] { 1, 129, 1 }, new byte[] { 129, 1, 129 }));
    }

    // The carries live in a pooled buffer, which comes back with whatever its last renter left in it. Each value a
    // carry can hold is tried, and the lengths make every strip reach columns the one above it did not cover.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(255)]
    public void BothForms_ShouldIgnoreWhatAPooledBufferHeld(byte stale)
    {
        var rng = new Random(stale);
        for (int round = 0; round < 20; round++)
        {
            string first = "<" + EditDistanceOracle.Text(rng, 300, 4) + ">";
            string second = "[" + EditDistanceOracle.Text(rng, 300 + round, 4) + "]";
            int expected = EditDistanceOracle.Distance(first, second);

            Dirty(second.Length);
            Assert.Equal(expected, EditDistance.Levenshtein(first, second));

            foreach (int limit in new[] { expected - 1, expected })
            {
                Dirty(second.Length);
                Assert.Equal(limit == expected, EditDistance.TryLevenshtein(first, second, limit, out int distance));
                Assert.Equal(limit == expected ? expected : -1, distance);
            }
        }

        // The pool hands a thread back the buffer it returned last, so the next rental of this size is this one.
        void Dirty(int length)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
            Array.Fill(buffer, stale);
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [Fact]
    public void BothForms_ShouldNotAllocate()
    {
        string first = "<" + EditDistanceOracle.Text(new Random(1), 500, 4) + ">";
        string second = "[" + EditDistanceOracle.Text(new Random(2), 500, 4) + "]";
        Run(first, second);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            Run(first, second);

        // The strips rent from the shared pool, which may have been trimmed since: allow for one new array.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2048);

        static void Run(string first, string second)
        {
            EditDistance.Levenshtein(first, second);
            EditDistance.Levenshtein("kitten", "sitting");
            EditDistance.TryLevenshtein(first, second, 50, out _);
        }
    }
}

/// <summary>The textbook full table, and checks of every <see cref="EditDistance"/> overload against it.</summary>
internal static class EditDistanceOracle
{
    public static int Distance(string first, string second)
    {
        var table = new int[first.Length + 1, second.Length + 1];
        for (int i = 0; i <= first.Length; i++)
            table[i, 0] = i;
        for (int j = 0; j <= second.Length; j++)
            table[0, j] = j;

        for (int i = 1; i <= first.Length; i++)
        {
            for (int j = 1; j <= second.Length; j++)
            {
                int replaced = table[i - 1, j - 1] + (first[i - 1] == second[j - 1] ? 0 : 1);
                table[i, j] = Math.Min(replaced, 1 + Math.Min(table[i - 1, j], table[i, j - 1]));
            }
        }

        return table[first.Length, second.Length];
    }

    public static void Check(string first, string second, params int[] limits)
    {
        int expected = Distance(first, second);
        Assert.Equal(expected, EditDistance.Levenshtein(first, second));
        Assert.Equal(expected, EditDistance.Levenshtein(second, first));

        // Latin-1 maps each of these characters to one byte, so the distance carries over.
        bool narrow = first.Concat(second).All(c => c < 256);
        byte[] firstBytes = Encoding.Latin1.GetBytes(first);
        byte[] secondBytes = Encoding.Latin1.GetBytes(second);
        if (narrow)
            Assert.Equal(expected, EditDistance.Levenshtein(firstBytes, secondBytes));

        foreach (int limit in limits.Where(limit => limit >= 0))
        {
            int bounded = expected <= limit ? expected : -1;
            Assert.Equal(bounded >= 0, EditDistance.TryLevenshtein(first, second, limit, out int distance));
            Assert.Equal(bounded, distance);
            Assert.Equal(bounded >= 0, EditDistance.TryLevenshtein(second, first, limit, out distance));
            Assert.Equal(bounded, distance);
            if (narrow)
            {
                Assert.Equal(bounded >= 0, EditDistance.TryLevenshtein(firstBytes, secondBytes, limit, out distance));
                Assert.Equal(bounded, distance);
            }
        }
    }

    public static string Text(Random rng, int length, int alphabet)
        => new(Enumerable.Range(0, length).Select(_ => (char)('a' + rng.Next(alphabet))).ToArray());
}
