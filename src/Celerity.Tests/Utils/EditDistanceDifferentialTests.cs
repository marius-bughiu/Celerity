using System;
using System.Text;
using Celerity.Primitives;
using CsCheck;
using Xunit;

namespace Celerity.Tests.Utils;

/// <summary>
/// Property-based differential coverage for <see cref="EditDistance"/> against the textbook table
/// (<see cref="EditDistanceOracle"/>). CsCheck generates the shape of a pair: lengths on both sides of the 64-row
/// strips, an alphabet size, a spacing between the letters that decides how many share a table slot, and whether
/// the second text is unrelated to the first or an edited copy of it. Each pair is checked at a random limit and
/// at the limits just below, at and above its distance.
/// </summary>
public class EditDistanceDifferentialTests
{
    private static readonly Gen<(int First, int Second, int Alphabet, int Spacing, int Edits, uint Seed)> GenCase =
        Gen.Select(Gen.Int[0, 260], Gen.Int[0, 260], Gen.Int[1, 40], Gen.OneOfConst(1, 128, 131), Gen.Int[-20, 40], Gen.UInt);

    [Fact]
    public void BothForms_ShouldMatchTheTable()
    {
        GenCase.Sample(c =>
        {
            var rng = new Random((int)c.Seed);
            char Letter() => (char)('0' + rng.Next(c.Alphabet) * c.Spacing);

            var first = new StringBuilder();
            for (int i = 0; i < c.First; i++)
                first.Append(Letter());

            var second = new StringBuilder();
            if (c.Edits < 0)
            {
                for (int i = 0; i < c.Second; i++)
                    second.Append(Letter());
            }
            else
            {
                second.Append(first);
                for (int i = 0; i < c.Edits; i++)
                {
                    int position = rng.Next(second.Length + 1);
                    int kind = rng.Next(3);
                    if (kind == 0 || position == second.Length)
                        second.Insert(position, Letter());
                    else if (kind == 1)
                        second.Remove(position, 1);
                    else
                        second[position] = Letter();
                }
            }

            string a = first.ToString();
            string b = second.ToString();
            int distance = EditDistanceOracle.Distance(a, b);
            EditDistanceOracle.Check(a, b, rng.Next(300), distance - 1, distance, distance + 1);
        });
    }
}
