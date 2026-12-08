using System;
using System.Buffers;
using System.Collections.Generic;
using Celerity.Primitives;
using Xunit;

namespace Celerity.Tests.Utils;

/// <summary>
/// Correctness coverage for <see cref="ValueListBuilder{T}"/>: where elements live (caller scratch first,
/// then pool rentals), growth from every starting state, each mutator's argument validation and edge
/// positions, the slot clearing that keeps the shared pool from rooting caller objects, the aliasing case
/// where <c>AddRange</c> reads from the builder's own storage while it grows, disposal and reuse, and the
/// steady-state "allocates nothing" claim.
/// </summary>
public class ValueListBuilderTests
{
    // ── Construction ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void ScratchConstructor_StartsEmpty_WithTheScratchAsCapacity()
    {
        Span<int> scratch = stackalloc int[8];
        var builder = new ValueListBuilder<int>(scratch);

        Assert.Equal(0, builder.Count);
        Assert.Equal(8, builder.Capacity);
        Assert.True(builder.AsSpan().IsEmpty);
    }

    [Fact]
    public void CapacityConstructor_RentsAtLeastTheRequestedCapacity()
    {
        var builder = new ValueListBuilder<int>(10);

        Assert.Equal(0, builder.Count);
        Assert.True(builder.Capacity >= 10);
        builder.Dispose();
    }

    [Fact]
    public void CapacityConstructor_Zero_RentsNothing()
    {
        var builder = new ValueListBuilder<int>(0);

        Assert.Equal(0, builder.Capacity);
        builder.Add(1);
        Assert.Equal(1, builder.Count);
        Assert.True(builder.Capacity >= 4);
        builder.Dispose();
    }

    [Fact]
    public void CapacityConstructor_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(-1);
            builder.Dispose();
        });
    }

    [Fact]
    public void Default_IsAnEmptyUsableBuilder()
    {
        ValueListBuilder<int> builder = default;

        Assert.Equal(0, builder.Count);
        Assert.Equal(0, builder.Capacity);
        builder.Add(7);
        Assert.Equal(7, builder[0]);
        builder.Dispose();
    }

    // ── Add and growth ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Add_WithinScratch_WritesIntoTheScratch()
    {
        Span<int> scratch = stackalloc int[4];
        var builder = new ValueListBuilder<int>(scratch);

        builder.Add(10);
        builder.Add(20);

        Assert.Equal(2, builder.Count);
        Assert.Equal(4, builder.Capacity);
        Assert.Equal(10, scratch[0]);
        Assert.Equal(20, scratch[1]);
        builder.Dispose();
    }

    [Fact]
    public void Add_PastTheScratch_MovesToARentalAndKeepsEveryElement()
    {
        Span<int> scratch = stackalloc int[4];
        var builder = new ValueListBuilder<int>(scratch);
        for (int i = 0; i < 5; i++)
            builder.Add(i * 3);

        Assert.Equal(5, builder.Count);
        Assert.True(builder.Capacity >= 8);
        Assert.Equal(new[] { 0, 3, 6, 9, 12 }, builder.ToArray());

        // The element past the scratch went to the rental, not the scratch.
        builder[0] = 99;
        Assert.Equal(0, scratch[0]);
        builder.Dispose();
    }

    [Fact]
    public void Add_FromEmptyScratch_RentsTheMinimumGrowCapacity()
    {
        var builder = new ValueListBuilder<int>(Span<int>.Empty);

        builder.Add(1);

        Assert.True(builder.Capacity >= 4);
        builder.Dispose();
    }

    [Fact]
    public void Add_ManyElements_GrowsRentalToRentalAndMatchesAList()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        var oracle = new List<int>();
        for (int i = 0; i < 5000; i++)
        {
            builder.Add(i ^ 0x5A5A);
            oracle.Add(i ^ 0x5A5A);
        }

        Assert.Equal(oracle.Count, builder.Count);
        Assert.Equal(oracle.ToArray(), builder.ToArray());
        builder.Dispose();
    }

    // ── Indexer ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Indexer_ReturnsAWritableReference()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[4]);
        builder.Add(1);
        builder.Add(2);

        builder[1] = 5;
        ref int first = ref builder[0];
        first += 10;

        Assert.Equal(new[] { 11, 5 }, builder.ToArray());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Indexer_OutOfRange_Throws(int index)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[4]);
            builder.Add(1);
            builder.Add(2);
            _ = builder[index];
        });
    }

    // ── AddRange ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AddRange_Empty_IsANoOp()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(1);

        builder.AddRange(ReadOnlySpan<int>.Empty);

        Assert.Equal(1, builder.Count);
        Assert.Equal(2, builder.Capacity);
    }

    [Fact]
    public void AddRange_ThatFits_StaysInTheScratch()
    {
        Span<int> scratch = stackalloc int[8];
        var builder = new ValueListBuilder<int>(scratch);
        builder.Add(1);

        builder.AddRange(new[] { 2, 3, 4 });

        Assert.Equal(new[] { 1, 2, 3, 4 }, builder.ToArray());
        Assert.Equal(8, builder.Capacity);
        Assert.Equal(4, scratch[3]);
    }

    [Fact]
    public void AddRange_PastTheScratch_Grows()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(1);

        builder.AddRange(new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10 });

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, builder.ToArray());
        Assert.True(builder.Capacity >= 10);
        builder.Dispose();
    }

    [Fact]
    public void AddRange_PastARental_GrowsAgain()
    {
        var builder = new ValueListBuilder<int>(4);
        int firstCapacity = builder.Capacity;
        var items = new int[firstCapacity + 3];
        for (int i = 0; i < items.Length; i++)
            items[i] = i;

        builder.Add(-1);
        builder.AddRange(items);

        Assert.Equal(items.Length + 1, builder.Count);
        Assert.Equal(-1, builder[0]);
        Assert.Equal(items, builder.AsSpan().Slice(1).ToArray());
        builder.Dispose();
    }

    [Fact]
    public void AddRange_OfItsOwnRentedStorage_CopiesBeforeReturningTheOldArray()
    {
        // A reference type, so the old rental is cleared on its way back to the pool: reading from it after
        // the return would copy nulls.
        var builder = new ValueListBuilder<string>(2);
        int capacity = builder.Capacity;
        for (int i = 0; i < capacity; i++)
            builder.Add("s" + i);

        builder.AddRange(builder.AsSpan());

        Assert.Equal(capacity * 2, builder.Count);
        for (int i = 0; i < capacity; i++)
        {
            Assert.Equal("s" + i, builder[i]);
            Assert.Equal("s" + i, builder[capacity + i]);
        }

        builder.Dispose();
    }

    [Fact]
    public void AddRange_OfItsOwnScratch_WhileGrowing_CopiesEveryElement()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[3]);
        builder.Add(1);
        builder.Add(2);
        builder.Add(3);

        builder.AddRange(builder.AsSpan());

        Assert.Equal(new[] { 1, 2, 3, 1, 2, 3 }, builder.ToArray());
        builder.Dispose();
    }

    // ── AppendSpan ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void AppendSpan_ReturnsCountedSlotsAtTheEnd()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[8]);
        builder.Add(1);

        Span<int> slots = builder.AppendSpan(3);
        slots[0] = 2;
        slots[1] = 3;
        slots[2] = 4;

        Assert.Equal(4, builder.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, builder.ToArray());
    }

    [Fact]
    public void AppendSpan_Zero_ReturnsAnEmptySpan()
    {
        var builder = new ValueListBuilder<int>(Span<int>.Empty);

        Span<int> slots = builder.AppendSpan(0);

        Assert.True(slots.IsEmpty);
        Assert.Equal(0, builder.Count);
        Assert.Equal(0, builder.Capacity);
    }

    [Fact]
    public void AppendSpan_PastTheCapacity_Grows()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(7);

        Span<int> slots = builder.AppendSpan(20);
        for (int i = 0; i < slots.Length; i++)
            slots[i] = i;

        Assert.Equal(21, builder.Count);
        Assert.Equal(7, builder[0]);
        Assert.Equal(19, builder[20]);
        builder.Dispose();
    }

    [Fact]
    public void AppendSpan_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[2]);
            builder.AppendSpan(-1);
        });
    }

    [Fact]
    public void AppendSpan_PastArrayMaxLength_ThrowsAndLeavesTheBuilderUnchanged()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(5);

        bool threw = false;
        try
        {
            builder.AppendSpan(int.MaxValue);
        }
        catch (OutOfMemoryException)
        {
            threw = true;
        }

        Assert.True(threw);
        Assert.Equal(1, builder.Count);
        Assert.Equal(2, builder.Capacity);
        Assert.Equal(5, builder[0]);
    }

    // ── Insert / RemoveAt ────────────────────────────────────────────────────────────────

    [Fact]
    public void Insert_AtStartMiddleAndEnd_ShiftsTheTail()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[8]);
        builder.Add(2);
        builder.Add(4);

        builder.Insert(0, 1);
        builder.Insert(2, 3);
        builder.Insert(4, 5);

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, builder.ToArray());
    }

    [Fact]
    public void Insert_WhenFull_Grows()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(1);
        builder.Add(3);

        builder.Insert(1, 2);

        Assert.Equal(new[] { 1, 2, 3 }, builder.ToArray());
        Assert.True(builder.Capacity >= 4);
        builder.Dispose();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void Insert_OutOfRange_Throws(int index)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[4]);
            builder.Add(1);
            builder.Add(2);
            builder.Insert(index, 0);
        });
    }

    [Fact]
    public void RemoveAt_FirstMiddleAndLast_ShiftsTheTail()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[8]);
        builder.AddRange(new[] { 1, 2, 3, 4, 5 });

        builder.RemoveAt(0);
        builder.RemoveAt(1);
        builder.RemoveAt(2);

        Assert.Equal(new[] { 2, 4 }, builder.ToArray());
    }

    [Fact]
    public void RemoveAt_ReferenceType_ClearsTheVacatedSlot()
    {
        var scratch = new string[4];
        var builder = new ValueListBuilder<string>(scratch);
        builder.Add("a");
        builder.Add("b");
        builder.Add("c");

        builder.RemoveAt(0);

        Assert.Equal(new[] { "b", "c" }, builder.ToArray());
        Assert.Null(scratch[2]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void RemoveAt_OutOfRange_Throws(int index)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[4]);
            builder.Add(1);
            builder.Add(2);
            builder.RemoveAt(index);
        });
    }

    // ── TryPop / Clear ───────────────────────────────────────────────────────────────────

    [Fact]
    public void TryPop_Empty_ReturnsFalseAndDefault()
    {
        var builder = new ValueListBuilder<string>(new string[2]);

        Assert.False(builder.TryPop(out string? item));
        Assert.Null(item);
    }

    [Fact]
    public void TryPop_ReturnsElementsLastInFirstOut()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[4]);
        builder.Add(1);
        builder.Add(2);

        Assert.True(builder.TryPop(out int second));
        Assert.True(builder.TryPop(out int first));
        Assert.False(builder.TryPop(out _));
        Assert.Equal(2, second);
        Assert.Equal(1, first);
        Assert.Equal(0, builder.Count);
    }

    [Fact]
    public void TryPop_ReferenceType_ClearsTheVacatedSlot()
    {
        var scratch = new string[2];
        var builder = new ValueListBuilder<string>(scratch);
        builder.Add("a");
        builder.Add("b");

        Assert.True(builder.TryPop(out string? item));

        Assert.Equal("b", item);
        Assert.Null(scratch[1]);
        Assert.Equal("a", scratch[0]);
    }

    [Fact]
    public void TryPop_IntoTheSlotItVacates_KeepsThePoppedValue()
    {
        // The out parameter aliases the slot TryPop clears; the popped value must survive the clearing.
        var scratch = new string?[1];
        var builder = new ValueListBuilder<string?>(scratch);
        builder.Add("only");

        Assert.True(builder.TryPop(out scratch[0]));

        Assert.Equal("only", scratch[0]);
        Assert.Equal(0, builder.Count);
    }

    [Fact]
    public void Clear_KeepsTheCapacity()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.AddRange(new[] { 1, 2, 3 });
        int capacity = builder.Capacity;

        builder.Clear();

        Assert.Equal(0, builder.Count);
        Assert.Equal(capacity, builder.Capacity);
        builder.Add(4);
        Assert.Equal(new[] { 4 }, builder.ToArray());
        builder.Dispose();
    }

    [Fact]
    public void Clear_ReferenceType_ClearsTheUsedSlots()
    {
        var scratch = new string[3];
        var builder = new ValueListBuilder<string>(scratch);
        builder.Add("a");
        builder.Add("b");

        builder.Clear();

        Assert.Equal(new string?[] { null, null, null }, scratch);
    }

    // ── EnsureCapacity ───────────────────────────────────────────────────────────────────

    [Fact]
    public void EnsureCapacity_AtOrBelowTheCapacity_KeepsTheStorage()
    {
        Span<int> scratch = stackalloc int[8];
        var builder = new ValueListBuilder<int>(scratch);
        builder.Add(1);

        Assert.Equal(8, builder.EnsureCapacity(8));
        Assert.Equal(8, builder.EnsureCapacity(0));
        builder[0] = 2;
        Assert.Equal(2, scratch[0]);
    }

    [Fact]
    public void EnsureCapacity_AboveTheCapacity_GrowsAndKeepsTheElements()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.Add(1);
        builder.Add(2);

        int capacity = builder.EnsureCapacity(100);

        Assert.True(capacity >= 100);
        Assert.Equal(capacity, builder.Capacity);
        Assert.Equal(new[] { 1, 2 }, builder.ToArray());
        builder.Dispose();
    }

    [Fact]
    public void EnsureCapacity_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[2]);
            builder.EnsureCapacity(-1);
        });
    }

    [Fact]
    public void EnsureCapacity_PastArrayMaxLength_Throws()
    {
        Assert.Throws<OutOfMemoryException>(() =>
        {
            var builder = new ValueListBuilder<int>(stackalloc int[2]);
            builder.EnsureCapacity(Array.MaxLength + 1);
        });
    }

    // ── Views: AsSpan, ToArray, enumeration ──────────────────────────────────────────────

    [Fact]
    public void AsSpan_WritesThrough_SoTheElementsCanBeSortedInPlace()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[8]);
        builder.AddRange(new[] { 5, 1, 4, 2, 3 });

        builder.AsSpan().Sort();

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, builder.ToArray());
    }

    [Fact]
    public void ToArray_Empty_ReturnsTheSharedEmptyArray()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);

        Assert.Same(Array.Empty<int>(), builder.ToArray());
    }

    [Fact]
    public void ToArray_ReturnsAnIndependentCopy()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[4]);
        builder.Add(1);
        builder.Add(2);

        int[] copy = builder.ToArray();
        builder[0] = 9;

        Assert.Equal(new[] { 1, 2 }, copy);
        Assert.Equal(2, builder.Count);
    }

    [Fact]
    public void Foreach_VisitsEveryElementInOrder_AndRefIterationWritesThrough()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[4]);
        builder.AddRange(new[] { 1, 2, 3 });

        foreach (ref int value in builder)
            value *= 10;

        var seen = new List<int>();
        foreach (int value in builder)
            seen.Add(value);

        Assert.Equal(new[] { 10, 20, 30 }, seen);
    }

    // ── Dispose ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Dispose_ResetsToEmpty_AndTheBuilderCanBeReused()
    {
        var builder = new ValueListBuilder<int>(stackalloc int[2]);
        builder.AddRange(new[] { 1, 2, 3 });

        builder.Dispose();

        Assert.Equal(0, builder.Count);
        Assert.Equal(0, builder.Capacity);

        builder.Add(4);
        Assert.Equal(new[] { 4 }, builder.ToArray());
        builder.Dispose();
        builder.Dispose();
        Assert.Equal(0, builder.Count);
    }

    [Fact]
    public void Dispose_OfAScratchOnlyBuilder_LeavesTheScratchAlone()
    {
        Span<int> scratch = stackalloc int[4];
        var builder = new ValueListBuilder<int>(scratch);
        builder.Add(8);

        builder.Dispose();

        Assert.Equal(8, scratch[0]);
        Assert.Equal(0, builder.Count);
    }

    // ── Pool hygiene ─────────────────────────────────────────────────────────────────────

    // Each test uses its own private element type, so the shared pool for that type holds only the arrays
    // this test returned and the next Rent of the same size on this thread hands one of them back.
    private sealed class DisposeMarker;

    private sealed class GrowMarker;

    private sealed class StaleViewMarker;

    [Fact]
    public void Dispose_ReferenceType_ClearsTheRentalBeforeReturningIt()
    {
        var builder = new ValueListBuilder<DisposeMarker>(16);
        int capacity = builder.Capacity;
        for (int i = 0; i < capacity; i++)
            builder.Add(new DisposeMarker());

        builder.Dispose();

        DisposeMarker[] next = ArrayPool<DisposeMarker>.Shared.Rent(capacity);
        try
        {
            Assert.All(next, Assert.Null);
        }
        finally
        {
            ArrayPool<DisposeMarker>.Shared.Return(next);
        }
    }

    [Fact]
    public void Grow_ReferenceType_ClearsTheOldRentalBeforeReturningIt()
    {
        var builder = new ValueListBuilder<GrowMarker>(16);
        int capacity = builder.Capacity;
        for (int i = 0; i <= capacity; i++)
            builder.Add(new GrowMarker());

        // The old rental of `capacity` went back to the pool when the builder grew past it.
        GrowMarker[] previous = ArrayPool<GrowMarker>.Shared.Rent(capacity);
        try
        {
            Assert.All(previous, Assert.Null);
        }
        finally
        {
            ArrayPool<GrowMarker>.Shared.Return(previous);
            builder.Dispose();
        }
    }

    // ── The docs/api/utilities.md usage example ──────────────────────────────────────────

    private static int MedianOfPositives(ReadOnlySpan<int> values)
    {
        var positives = new ValueListBuilder<int>(stackalloc int[64]);
        try
        {
            foreach (int v in values)
                if (v > 0)
                    positives.Add(v);

            if (positives.Count == 0)
                return 0;

            Span<int> sorted = positives.AsSpan();
            sorted.Sort();
            return sorted[sorted.Length / 2];
        }
        finally
        {
            positives.Dispose();
        }
    }

    [Fact]
    public void DocumentationExample_MedianOfPositives()
    {
        Assert.Equal(0, MedianOfPositives(new[] { -1, 0, -5 }));
        Assert.Equal(3, MedianOfPositives(new[] { 5, -2, 1, 3, 4, 2 }));

        var many = new int[1000];
        for (int i = 0; i < many.Length; i++)
            many[i] = (i % 2 == 0) ? i : -i;   // 499 positives (2, 4, …, 998), well past the 64-element scratch

        Assert.Equal(500, MedianOfPositives(many));
    }

    [Fact]
    public void Dispose_ReferenceType_ClearsSlotsAStaleViewWrotePastTheCount()
    {
        // A span taken before Clear still reaches the rental's first slots. An object written through it sits
        // past Count, and must not stay rooted in the shared pool once the builder is disposed.
        var builder = new ValueListBuilder<StaleViewMarker>(16);
        int capacity = builder.Capacity;
        builder.Add(new StaleViewMarker());
        builder.Add(new StaleViewMarker());
        Span<StaleViewMarker> stale = builder.AsSpan();

        builder.Clear();
        stale[1] = new StaleViewMarker();
        builder.Dispose();

        StaleViewMarker[] next = ArrayPool<StaleViewMarker>.Shared.Rent(capacity);
        try
        {
            Assert.All(next, Assert.Null);
        }
        finally
        {
            ArrayPool<StaleViewMarker>.Shared.Return(next);
        }
    }

    // ── Allocation ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void BuildReadDispose_OnceWarm_AllocatesNothing()
    {
        static long BuildAndSum(int count)
        {
            var builder = new ValueListBuilder<int>(stackalloc int[16]);
            for (int i = 0; i < count; i++)
                builder.Add(i);

            long sum = 0;
            foreach (int value in builder)
                sum += value;

            builder.Dispose();
            return sum;
        }

        long total = 0;
        Action run = () =>
        {
            total += BuildAndSum(10);    // stays in the scratch
            total += BuildAndSum(1000);  // spills into pool rentals, all returned
        };

        run();
        run();

        Assert.Equal(0, AllocationProbe.Quietest(run));
        Assert.True(total > 0);
    }
}
