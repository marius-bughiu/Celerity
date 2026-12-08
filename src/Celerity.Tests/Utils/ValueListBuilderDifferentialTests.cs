using System;
using System.Collections.Generic;
using Celerity.Primitives;
using CsCheck;

namespace Celerity.Tests.Utils;

/// <summary>
/// Property-based differential coverage for <see cref="ValueListBuilder{T}"/> against a
/// <see cref="List{T}"/> oracle. CsCheck generates a scratch length and a seed; a seeded stream of
/// operations (add, add-range including the builder's own contents, append-span, insert, remove, pop,
/// clear, ensure-capacity) is applied to both, and the two are reconciled after every step.
///
/// <para>
/// The element type is <see cref="string"/> so the reference-type paths run: every slot is cleared on its
/// way out, and the old rental is cleared before it returns to the pool, which is what would corrupt a
/// self-referencing <c>AddRange</c> if the copy came second. Scratch lengths from zero up mean the first
/// growth starts from every state: no storage, a full scratch, and a rental.
/// </para>
/// </summary>
public class ValueListBuilderDifferentialTests
{
    private static readonly Gen<(int ScratchLength, int Steps, uint Seed)> GenShape =
        Gen.Select(Gen.Int[0, 9], Gen.Int[0, 400], Gen.UInt);

    [Fact]
    public void EveryOperation_ShouldMatchTheListOracle()
    {
        GenShape.Sample(shape => Run(shape.ScratchLength, shape.Steps, shape.Seed));
    }

    private static void Run(int scratchLength, int steps, uint seed)
    {
        var rand = new Random((int)seed);
        var oracle = new List<string>();
        var builder = new ValueListBuilder<string>(new string[scratchLength]);
        int next = 0;

        try
        {
            for (int step = 0; step < steps; step++)
            {
                switch (rand.Next(9))
                {
                    case 0:
                    case 1:
                    {
                        string item = "v" + next++;
                        builder.Add(item);
                        oracle.Add(item);
                        break;
                    }
                    case 2:
                    {
                        var items = new string[rand.Next(0, 12)];
                        for (int i = 0; i < items.Length; i++)
                            items[i] = "r" + next++;

                        builder.AddRange(items);
                        oracle.AddRange(items);
                        break;
                    }
                    case 3:
                    {
                        // The aliasing case: append the builder's own contents, which may force a grow. It
                        // doubles the list, so it only runs while the list is short.
                        if (oracle.Count > 64)
                            break;

                        string[] self = oracle.ToArray();
                        builder.AddRange(builder.AsSpan());
                        oracle.AddRange(self);
                        break;
                    }
                    case 4:
                    {
                        Span<string> slots = builder.AppendSpan(rand.Next(0, 6));
                        for (int i = 0; i < slots.Length; i++)
                        {
                            slots[i] = "a" + next++;
                            oracle.Add(slots[i]);
                        }

                        break;
                    }
                    case 5:
                    {
                        int index = rand.Next(0, oracle.Count + 1);
                        string item = "i" + next++;
                        builder.Insert(index, item);
                        oracle.Insert(index, item);
                        break;
                    }
                    case 6:
                    {
                        if (oracle.Count > 0)
                        {
                            int index = rand.Next(0, oracle.Count);
                            builder.RemoveAt(index);
                            oracle.RemoveAt(index);
                        }

                        bool popped = builder.TryPop(out string? item);
                        Assert.Equal(oracle.Count > 0, popped);
                        if (popped)
                        {
                            Assert.Equal(oracle[^1], item);
                            oracle.RemoveAt(oracle.Count - 1);
                        }

                        break;
                    }
                    case 7:
                    {
                        if (rand.Next(8) == 0)
                        {
                            builder.Clear();
                            oracle.Clear();
                        }
                        else
                        {
                            int capacity = builder.EnsureCapacity(rand.Next(0, 80));
                            Assert.Equal(builder.Capacity, capacity);
                        }

                        break;
                    }
                    default:
                    {
                        if (rand.Next(16) == 0)
                        {
                            // Dispose mid-stream: the builder must come back empty and keep working.
                            builder.Dispose();
                            oracle.Clear();
                        }

                        break;
                    }
                }

                Assert.Equal(oracle.Count, builder.Count);
                Assert.True(builder.Capacity >= builder.Count);
                Assert.Equal(oracle.ToArray(), builder.ToArray());
            }
        }
        finally
        {
            builder.Dispose();
        }
    }
}
