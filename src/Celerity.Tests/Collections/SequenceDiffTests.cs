using System.Buffers;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Behaviour of <see cref="SequenceDiff"/>: the shape of the result, element equality, the hasher, and inputs
/// sized to reach each of its algorithms (the direct search, the bit matrix, Myers' split and the bit-parallel
/// split).
/// </summary>
public class SequenceDiffTests
{
    [Fact]
    public void Compute_ShouldReturnNothing_WhenTheSequencesAreEqual()
    {
        Assert.Empty(SequenceDiff.Compute<int>([], []));
        Assert.Empty(SequenceDiff.Compute<int>([1, 2, 3], [1, 2, 3]));
        Assert.Empty(SequenceDiff.Compute<string?>(["a", null], ["a", null]));
    }

    [Fact]
    public void Compute_ShouldReturnOneInsertion_WhenOnlyTheSecondHasElements()
    {
        Assert.Equal([new SequenceChange(0, 0, 0, 3)], SequenceDiff.Compute<int>([], [1, 2, 3]));
        Assert.Equal([new SequenceChange(2, 0, 2, 1)], SequenceDiff.Compute<int>([1, 3], [1, 3, 4]));
        Assert.Equal([new SequenceChange(1, 0, 1, 2)], SequenceDiff.Compute<int>([1, 4], [1, 2, 3, 4]));
    }

    [Fact]
    public void Compute_ShouldReturnOneDeletion_WhenOnlyTheFirstHasElements()
    {
        Assert.Equal([new SequenceChange(0, 3, 0, 0)], SequenceDiff.Compute<int>([1, 2, 3], []));
        Assert.Equal([new SequenceChange(1, 2, 1, 0)], SequenceDiff.Compute<int>([1, 2, 3, 4], [1, 4]));
    }

    [Fact]
    public void Compute_ShouldReportAReplacementAsOneChange()
        => Assert.Equal([new SequenceChange(1, 2, 1, 1)], SequenceDiff.Compute<int>([1, 2, 3, 4], [1, 9, 4]));

    [Fact]
    public void Compute_ShouldReportSeparateChanges_WhenAnElementBetweenThemIsUnchanged()
        => Assert.Equal(
            [new SequenceChange(1, 1, 1, 1), new SequenceChange(3, 0, 3, 1), new SequenceChange(4, 1, 5, 0)],
            SequenceDiff.Compute<char>("abcdef", "aXcYdf"));

    [Fact]
    public void Compute_ShouldRunTheDocumentedExample()
    {
        string[] before = ["a", "b", "c", "d"];
        string[] after = ["a", "x", "c", "d", "e"];

        List<string> printed = [];
        foreach (SequenceChange change in SequenceDiff.Compute<string>(before, after))
        {
            foreach (string line in before.AsSpan(change.FirstStart, change.FirstLength))
                printed.Add($"- {line}");
            foreach (string line in after.AsSpan(change.SecondStart, change.SecondLength))
                printed.Add($"+ {line}");
        }

        Assert.Equal(["- b", "+ x", "+ e"], printed);
    }

    [Fact]
    public void Compute_ShouldBeMinimal_ForEveryShortPair()
    {
        // Every pair of sequences of up to 5 elements over 3 letters.
        List<int[]> all = [[]];
        for (int start = 0, length = 1; length <= 5; length++)
        {
            int end = all.Count;
            for (; start < end; start++)
            {
                for (int letter = 0; letter < 3; letter++)
                    all.Add([.. all[start], letter]);
            }
        }

        foreach (int[] first in all)
        {
            foreach (int[] second in all)
                SequenceDiffOracle.Check(first, second);
        }
    }

    [Theory]
    [InlineData(30, 30, 3)]        // direct search gives up, one small matrix
    [InlineData(700, 650, 4)]      // Myers' split gives up, bit matrix; numbers frequent enough for ready-made rows
    [InlineData(700, 650, 200)]    // the same with every number rare, so rows are filled from position lists
    [InlineData(2_300, 2_200, 4)]  // too big for one matrix: bit-parallel split
    [InlineData(2_300, 2_200, 300)]
    [InlineData(4_000, 1_200, 120)] // each number just rare enough for a list, in a mask buffer with no slack
    [InlineData(3_000, 40, 4)]     // the lengths alone rule out both searches
    [InlineData(40, 3_000, 4)]
    public void Compute_ShouldBeMinimal_OnUnrelatedInputs(int firstLength, int secondLength, int alphabet)
    {
        var rng = new Random(767);
        SequenceDiffOracle.Check(
            RandomSequence(rng, firstLength, alphabet), RandomSequence(rng, secondLength, alphabet));
    }

    [Theory]
    [InlineData(2_000, 60, 2_000)]  // direct
    [InlineData(2_500, 200, 4)]     // Myers' split
    [InlineData(2_500, 201, 4)]
    [InlineData(2_500, 200, 100)]
    [InlineData(2_500, 900, 100)]
    public void Compute_ShouldBeMinimal_OnEditedCopies(int length, int edits, int alphabet)
    {
        var rng = new Random(length + edits);
        int[] first = RandomSequence(rng, length, alphabet);
        SequenceDiffOracle.Check(first, Edit(rng, first, edits, alphabet));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    public void Compute_ShouldBeMinimal_WhenOneSideIsTheOtherWithElementsRemoved(int removed)
    {
        // Too many differences for the direct search and few enough for Myers' split, all in one direction, so the
        // two ends of the search start on diagonals that are far apart.
        var rng = new Random(removed);
        int[] longer = RandomSequence(rng, 2_500, 50);
        var shorter = new List<int>(longer);
        for (int i = 0; i < removed; i++)
            shorter.RemoveAt(rng.Next(shorter.Count));

        SequenceDiffOracle.Check(longer, shorter.ToArray());
        SequenceDiffOracle.Check(shorter.ToArray(), longer);
    }

    [Fact]
    public void Compute_ShouldBeMinimal_WhenTheDifferencesAreAllAtOneEnd()
    {
        // From the end with the swapped pair the search runs through everything the sides share and into the edge of
        // the table, long before it meets the search coming from the other end.
        var rng = new Random(17);
        int[] shared = RandomSequence(rng, 2_500, 50);
        int[] plain = [.. shared, 7, 8];
        int[] extended = [.. Enumerable.Repeat(3, 85), .. Enumerable.Repeat(4, 85), .. shared, 8, 7];

        SequenceDiffOracle.Check(plain, extended);
        SequenceDiffOracle.Check(extended, plain);
        Array.Reverse(plain);
        Array.Reverse(extended);
        SequenceDiffOracle.Check(plain, extended);
        SequenceDiffOracle.Check(extended, plain);
    }

    [Fact]
    public void Compute_ShouldReportWholeSequences_WhenNothingIsShared()
    {
        int[] first = Enumerable.Range(0, 1_000).ToArray();
        int[] second = Enumerable.Range(5_000, 1_200).ToArray();

        Assert.Equal([new SequenceChange(0, 1_000, 0, 1_200)], SequenceDiff.Compute<int>(first, second));
    }

    [Fact]
    public void Compute_ShouldOffsetPositionsByTheSharedPrefix_OnBothPaths()
    {
        var rng = new Random(9);
        int[] prefix = Enumerable.Range(1_000, 50).ToArray();
        int[] left = [.. prefix, .. RandomSequence(rng, 200, 5), .. prefix];
        int[] right = [.. prefix, .. RandomSequence(rng, 200, 5), .. prefix];
        SequenceDiffOracle.Check(left, right);
        SequenceDiffOracle.Check<int>([.. prefix, 1, 2, .. prefix], [.. prefix, 3, 2, 4, .. prefix]);
    }

    [Fact]
    public void Compute_ShouldTreatNullsAsEqualElements_WithoutHashingThem()
    {
        var rng = new Random(4);
        string?[] first = RandomSequence(rng, 300, 6).Select(v => v == 0 ? null : "line " + v).ToArray();
        string?[] second = RandomSequence(rng, 300, 6).Select(v => v == 0 ? null : "line " + v).ToArray();

        SequenceDiffOracle.Check(first, second);
        SequenceDiffOracle.Check(
            first, second, SequenceDiff.Compute<string?, NullRejectingHasher>(first, second, default));
    }

    [Fact]
    public void Compute_ShouldBeMinimal_WhenEveryHashCollides()
    {
        var rng = new Random(11);
        int[] first = RandomSequence(rng, 300, 20);
        int[] second = RandomSequence(rng, 300, 20);

        SequenceDiffOracle.Check(first, second, SequenceDiff.Compute(first, second, default(ConstantHasher)));
    }

    [Fact]
    public void Compute_ShouldUseTheHasherItIsGiven()
    {
        var rng = new Random(12);
        int[] first = RandomSequence(rng, 300, 20);
        int[] second = RandomSequence(rng, 300, 20);
        var calls = new List<int>();

        SequenceDiff.Compute(first, second, new RecordingHasher(calls));

        Assert.NotEmpty(calls);
    }

    [Fact]
    public void Compute_ShouldNotReadStalePooledMemory()
    {
        // The pool hands a thread back the array it returned last, so these rentals are what the call gets. The
        // sizes cover its working arrays; 1 and -1 also pass for plausible numbers and flags.
        var rng = new Random(13);
        int[] first = RandomSequence(rng, 2_300, 40);
        int[] second = RandomSequence(rng, 2_200, 40);
        foreach (int filler in new[] { -1, 1, int.MaxValue })
        {
            for (int size = 16; size <= 1 << 17; size *= 2)
            {
                Dirty(size, filler);
                Dirty(size, filler);
                Dirty(size, unchecked((ulong)filler));
                Dirty(size, true);
            }

            SequenceDiffOracle.Check(first, second);
        }

        static void Dirty<T>(int size, T value)
        {
            T[][] rented = Enumerable.Range(0, 8).Select(_ => ArrayPool<T>.Shared.Rent(size)).ToArray();
            foreach (T[] array in rented)
            {
                Array.Fill(array, value);
                ArrayPool<T>.Shared.Return(array);
            }
        }
    }

    [Fact]
    public void Compute_ShouldLetAThrowingHasherThrough_AndKeepWorking()
    {
        var rng = new Random(14);
        int[] first = RandomSequence(rng, 300, 20);
        int[] second = RandomSequence(rng, 300, 20);

        Assert.Throws<InvalidOperationException>(
            () => SequenceDiff.Compute(first, second, default(ThrowingHasher)));
        SequenceDiffOracle.Check(first, second);
    }

    [Fact]
    public void Compute_ShouldLetAThrowingEqualsThrough_AndKeepWorking()
    {
        Assert.Throws<InvalidOperationException>(() => SequenceDiff.Compute<ThrowingEquals>(
            Enumerable.Range(0, 400).Select(i => new ThrowingEquals(i)).ToArray(),
            Enumerable.Range(1, 400).Select(i => new ThrowingEquals(i)).ToArray()));

        var rng = new Random(15);
        SequenceDiffOracle.Check(RandomSequence(rng, 300, 20), RandomSequence(rng, 300, 20));
    }

    internal static int[] RandomSequence(Random rng, int length, int alphabet)
    {
        var items = new int[length];
        for (int i = 0; i < length; i++)
            items[i] = rng.Next(alphabet);

        return items;
    }

    internal static int[] Edit(Random rng, int[] source, int edits, int alphabet)
    {
        var items = new List<int>(source);
        for (int e = 0; e < edits; e++)
        {
            int position = rng.Next(items.Count + 1);
            int kind = rng.Next(3);
            if (kind == 0 || position == items.Count)
                items.Insert(position, rng.Next(alphabet));
            else if (kind == 1)
                items.RemoveAt(position);
            else
                items[position] = rng.Next(alphabet);
        }

        return [.. items];
    }

    private struct ConstantHasher : IHashProvider<int>
    {
        public int Hash(int key) => 42;
    }

    private struct ThrowingHasher : IHashProvider<int>
    {
        public int Hash(int key) => key == 7 ? throw new InvalidOperationException() : key;
    }

    private readonly struct RecordingHasher(List<int> calls) : IHashProvider<int>
    {
        public int Hash(int key)
        {
            calls.Add(key);
            return key;
        }
    }

    private struct NullRejectingHasher : IHashProvider<string?>
    {
        public int Hash(string? key)
        {
            ArgumentNullException.ThrowIfNull(key);
            return key.Length;
        }
    }

    private sealed class ThrowingEquals(int value) : IEquatable<ThrowingEquals>
    {
        private readonly int _value = value;

        public bool Equals(ThrowingEquals? other)
            => _value == 200 ? throw new InvalidOperationException() : other is not null && other._value == _value;

        public override bool Equals(object? obj) => Equals(obj as ThrowingEquals);

        public override int GetHashCode() => _value;
    }
}
