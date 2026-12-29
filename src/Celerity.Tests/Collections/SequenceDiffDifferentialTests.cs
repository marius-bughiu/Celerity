using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="SequenceDiff"/> against the textbook table
/// (<see cref="SequenceDiffOracle"/>). CsCheck generates the shape of a pair: both lengths, the number of distinct
/// elements, and whether the second sequence is unrelated to the first or an edited copy of it.
/// </summary>
public class SequenceDiffDifferentialTests
{
    private static readonly Gen<(int First, int Second, int Alphabet, int Edits, uint Seed)> GenSmall =
        Gen.Select(Gen.Int[0, 40], Gen.Int[0, 40], Gen.Int[1, 12], Gen.Int[-8, 16], Gen.UInt);

    // Long enough to pass the direct search and the small-matrix limit, so the splits run.
    private static readonly Gen<(int First, int Second, int Alphabet, int Edits, uint Seed)> GenLarge =
        Gen.Select(Gen.Int[0, 900], Gen.Int[0, 900], Gen.OneOfConst(2, 4, 30, 300), Gen.Int[-150, 300], Gen.UInt);

    [Fact]
    public void Compute_ShouldBeAMinimalScript_OnSmallInputs()
        => GenSmall.Sample(c => Run(c.First, c.Second, c.Alphabet, c.Edits, c.Seed), iter: 5_000);

    [Fact]
    public void Compute_ShouldBeAMinimalScript_OnLargerInputs()
        => GenLarge.Sample(c => Run(c.First, c.Second, c.Alphabet, c.Edits, c.Seed), iter: 200);

    private static void Run(int firstLength, int secondLength, int alphabet, int edits, uint seed)
    {
        var rng = new Random((int)seed);
        int[] first = SequenceDiffTests.RandomSequence(rng, firstLength, alphabet);
        int[] second = edits < 0
            ? SequenceDiffTests.RandomSequence(rng, secondLength, alphabet)
            : SequenceDiffTests.Edit(rng, first, edits, alphabet);

        SequenceDiffOracle.Check(first, second);
    }
}

/// <summary>
/// Checks a <see cref="SequenceDiff"/> result against its contract: well-formed changes that turn the first
/// sequence into the second, and no more of them than the textbook longest-common-subsequence table allows. Which
/// of several equally short scripts comes back is unspecified, so the changes themselves are never compared.
/// </summary>
internal static class SequenceDiffOracle
{
    public static SequenceChange[] Check<T>(T[] first, T[] second)
        => Check(first, second, SequenceDiff.Compute<T>(first, second));

    public static SequenceChange[] Check<T>(T[] first, T[] second, SequenceChange[] changes)
    {
        Assert.Equal(first.Length + second.Length - 2 * CommonLength(first, second), Apply(first, second, changes));
        return changes;
    }

    /// <summary>Asserts that the changes turn one sequence into the other, and returns how many elements they touch.</summary>
    public static int Apply<T>(T[] first, T[] second, SequenceChange[] changes)
    {
        int edits = 0;
        int x = 0;
        int y = 0;
        for (int c = 0; c < changes.Length; c++)
        {
            SequenceChange change = changes[c];
            Assert.True(change.FirstLength >= 0 && change.SecondLength >= 0);
            Assert.True(change.FirstLength + change.SecondLength > 0);

            // An unchanged stretch has the same length on both sides, and separates every two changes.
            int unchanged = change.FirstStart - x;
            Assert.True(unchanged >= (c == 0 ? 0 : 1));
            Assert.Equal(unchanged, change.SecondStart - y);
            Assert.True(first.AsSpan(x, unchanged).SequenceEqual(second.AsSpan(y, unchanged)));

            x = change.FirstStart + change.FirstLength;
            y = change.SecondStart + change.SecondLength;
            edits += change.FirstLength + change.SecondLength;
        }

        Assert.True(first.AsSpan(x).SequenceEqual(second.AsSpan(y)));
        return edits;
    }

    private static int CommonLength<T>(T[] first, T[] second)
    {
        var row = new int[second.Length + 1];
        foreach (T item in first)
        {
            int diagonal = 0;
            for (int j = 0; j < second.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = EqualityComparer<T>.Default.Equals(item, second[j])
                    ? diagonal + 1
                    : Math.Max(above, row[j]);
                diagonal = above;
            }
        }

        return row[second.Length];
    }
}
