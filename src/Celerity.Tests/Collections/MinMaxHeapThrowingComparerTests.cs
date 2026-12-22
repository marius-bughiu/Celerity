using System.Reflection;
using System.Runtime.CompilerServices;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A comparer that throws partway through a mutation must leave <see cref="MinMaxHeap{TElement, TPriority, TComparer}"/>
/// exactly as it was (#728).
///
/// <para>
/// <c>Enqueue</c> used to count the new slot before comparing anything, and the sifts moved entries as they
/// compared, so a throw lost an element, counted a phantom <c>default</c> entry or broke heap order. An
/// insertion now compares before it writes, and an interrupted removal is undone.
/// </para>
///
/// <para>
/// The comparer counts its calls and throws on a chosen one. For each heap shape and each mutator the tests
/// first count how many comparisons the mutator makes, then throw at every one of them in turn, and check
/// that the array, the count, the capacity and a live enumerator are untouched — and that the same call, retried with the
/// comparer disarmed, still gives the right answer and a valid heap.
/// </para>
///
/// <para>
/// The elements are strings because a removal clears the slot it vacates only when the entry holds references: with
/// integer entries, clearing it before the comparisons instead of after them goes unnoticed.
/// </para>
/// </summary>
public class MinMaxHeapThrowingComparerTests
{
    private sealed class Counter
    {
        public int Calls;
        public int ThrowAt = int.MaxValue;
    }

    private readonly struct ThrowingComparer : IComparer<int>
    {
        private readonly Counter _counter;

        public ThrowingComparer(Counter counter) => _counter = counter;

        public int Compare(int x, int y)
        {
            if (++_counter.Calls == _counter.ThrowAt)
                throw new InvalidOperationException("comparer failure");

            return x.CompareTo(y);
        }
    }

    // A priority whose own CompareTo throws. The default comparer calls it, and only those of the built-in types are
    // known not to throw. It holds no reference, which must not be mistaken for being one of them, so its countdown is
    // static.
    private readonly record struct ThrowingPriority(int Value) : IComparable<ThrowingPriority>
    {
        [ThreadStatic]
        public static int UntilThrow;

        public int CompareTo(ThrowingPriority other)
        {
            if (UntilThrow > 0 && --UntilThrow == 0)
                throw new NotSupportedException("priority failure");

            return Value.CompareTo(other.Value);
        }
    }

    private delegate string? Mutation(MinMaxHeap<string, int, ThrowingComparer> heap);

    // Each mutator, returning the element it removed (or null when it removes none). New elements are numbered
    // from 1,000 so a lost or duplicated element is visible in the snapshot.
    private static readonly (string Name, Mutation Run)[] Mutations =
    [
        ("Enqueue(low)", h => { h.Enqueue("1000", -5); return null; }),
        ("Enqueue(mid)", h => { h.Enqueue("1001", 50); return null; }),
        ("Enqueue(high)", h => { h.Enqueue("1002", 200); return null; }),
        ("DequeueMin", h => h.DequeueMin()),
        ("DequeueMax", h => h.DequeueMax()),
        ("TryDequeueMin", h => h.TryDequeueMin(out string? e, out _) ? e : null),
        ("TryDequeueMax", h => h.TryDequeueMax(out string? e, out _) ? e : null),
        ("EnqueueDequeueMin(mid)", h => h.EnqueueDequeueMin("1003", 50)),
        ("EnqueueDequeueMin(high)", h => h.EnqueueDequeueMin("1004", 200)),
        ("EnqueueDequeueMax(mid)", h => h.EnqueueDequeueMax("1005", 50)),
        ("EnqueueDequeueMax(low)", h => h.EnqueueDequeueMax("1006", -5)),
    ];

    public static TheoryData<int> Sizes()
    {
        var data = new TheoryData<int>();
        for (int n = 1; n <= 70; n++)
            data.Add(n);

        data.Add(127);
        data.Add(255);
        data.Add(256);
        return data;
    }

    // Priorities 0..99 with repeats, so ties and the trickle's trade step both occur.
    private static int[] Priorities(int size, int seed)
    {
        var random = new Random(seed);
        var priorities = new int[size];
        for (int i = 0; i < size; i++)
            priorities[i] = random.Next(100);

        return priorities;
    }

    private static MinMaxHeap<string, int, ThrowingComparer> Build(int[] priorities, Counter counter, bool heapify)
    {
        var comparer = new ThrowingComparer(counter);
        if (heapify)
            return new MinMaxHeap<string, int, ThrowingComparer>(priorities.Select((p, i) => (i.ToString(), p)), comparer);

        var heap = new MinMaxHeap<string, int, ThrowingComparer>(comparer);
        for (int i = 0; i < priorities.Length; i++)
            heap.Enqueue(i.ToString(), priorities[i]);

        return heap;
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void EveryMutator_ThrowingAtAnyComparison_LeavesTheHeapUnchanged(int size)
    {
        foreach (bool heapify in new[] { false, true })
        {
            int[] priorities = Priorities(size, 7_281 + size);
            foreach ((string name, Mutation run) in Mutations)
            {
                // The comparisons this mutator makes on this heap, and its result, with the comparer disarmed.
                var counter = new Counter();
                var reference = Build(priorities, counter, heapify);
                counter.Calls = 0;
                string? expected = run(reference);
                int comparisons = counter.Calls;
                (string, int)[] expectedAfter = reference.ToArray();

                for (int throwAt = 1; throwAt <= comparisons; throwAt++)
                {
                    counter = new Counter();
                    var heap = Build(priorities, counter, heapify);
                    (string, int)[] before = heap.ToArray();
                    int capacity = heap.Capacity;
                    var enumerator = heap.GetEnumerator();

                    counter.Calls = 0;
                    counter.ThrowAt = throwAt;
                    var ex = Assert.Throws<InvalidOperationException>(() => run(heap));
                    Assert.Equal("comparer failure", ex.Message);
                    counter.ThrowAt = int.MaxValue;

                    string where = $"{name}, size {size}, heapify {heapify}, throw at {throwAt}/{comparisons}";
                    Assert.True(before.AsSpan().SequenceEqual(heap.ToArray()), where);
                    Assert.Equal(capacity, heap.Capacity);
                    Assert.True(enumerator.MoveNext(), where);

                    // The retry behaves exactly like the call that never threw.
                    Assert.Equal(expected, run(heap));
                    Assert.True(expectedAfter.AsSpan().SequenceEqual(heap.ToArray()), where);
                    AssertValidHeap(heap, where);
                }
            }
        }
    }

    // The default comparer runs the CompareTo of a caller's priority type, so those heaps need the undo too. The larger
    // size takes the walks past the levels that fit in a byte's worth of bits.
    [Theory]
    [InlineData(40)]
    [InlineData(2_047)]
    public void EveryMutator_WithTheDefaultComparer_LeavesEverySlotUnchanged_WhenThePriorityThrows(int size)
    {
        (string, ThrowingPriority)[] items = Priorities(size, seed: 728)
            .Select((p, i) => (i.ToString(), new ThrowingPriority(p))).ToArray();
        var mutations = new (string Name, Action<MinMaxHeap<string, ThrowingPriority>> Run)[]
        {
            ("Enqueue(low)", h => h.Enqueue("new", new(-5))),
            ("Enqueue(high)", h => h.Enqueue("new", new(200))),
            ("DequeueMin", h => h.DequeueMin()),
            ("DequeueMax", h => h.DequeueMax()),
            ("TryDequeueMin", h => h.TryDequeueMin(out _, out _)),
            ("TryDequeueMax", h => h.TryDequeueMax(out _, out _)),
            ("EnqueueDequeueMin(high)", h => h.EnqueueDequeueMin("new", new(200))),
            ("EnqueueDequeueMax(low)", h => h.EnqueueDequeueMax("new", new(-5))),
        };
        foreach ((string name, var run) in mutations)
        {
            int throwAt = 1;
            for (; ; throwAt++)
            {
                var heap = new MinMaxHeap<string, ThrowingPriority>(items);
                (string, ThrowingPriority)[] before = Slots(heap).ToArray();
                ThrowingPriority.UntilThrow = throwAt;
                try
                {
                    run(heap);
                    break;
                }
                catch (NotSupportedException)
                {
                }
                finally
                {
                    ThrowingPriority.UntilThrow = 0;
                }

                Assert.Equal(size, heap.Count);
                Assert.True(before.AsSpan().SequenceEqual(Slots(heap)), $"{name}, throw at {throwAt}");
            }

            Assert.True(throwAt > 3, $"{name} made only {throwAt - 1} comparisons");
        }
    }

    [Fact]
    public void Undo_IsLeftOut_OnlyForBuiltInPrioritiesInDefaultOrder()
    {
        AssertLeftOut<byte>();
        AssertLeftOut<sbyte>();
        AssertLeftOut<short>();
        AssertLeftOut<ushort>();
        AssertLeftOut<int>();
        AssertLeftOut<uint>();
        AssertLeftOut<long>();
        AssertLeftOut<ulong>();
        AssertLeftOut<nint>();
        AssertLeftOut<nuint>();
        AssertLeftOut<float>();
        AssertLeftOut<double>();
        AssertLeftOut<char>();
        AssertLeftOut<bool>();
        AssertLeftOut<decimal>();
        AssertLeftOut<Half>();
        AssertLeftOut<Int128>();
        AssertLeftOut<UInt128>();
        AssertLeftOut<TimeSpan>();
        AssertLeftOut<DateTime>();
        AssertLeftOut<DateTimeOffset>();
        AssertLeftOut<DateOnly>();
        AssertLeftOut<TimeOnly>();
        AssertLeftOut<DayOfWeek>();

        Assert.False(LeavesOutTheUndo<int, ThrowingComparer>());
        Assert.False(LeavesOutTheUndo<string, DefaultComparer<string>>());
        Assert.False(LeavesOutTheUndo<ThrowingPriority, DefaultComparer<ThrowingPriority>>());
        Assert.False(LeavesOutTheUndo<ThrowingPriority?, DefaultComparer<ThrowingPriority?>>());

        static void AssertLeftOut<T>() => Assert.True(LeavesOutTheUndo<T, DefaultComparer<T>>(), typeof(T).Name);

        static bool LeavesOutTheUndo<T, TComparer>() where TComparer : struct, IComparer<T> =>
            (bool)typeof(MinMaxHeap<string, T, TComparer>)
                .GetProperty("ComparerCannotThrow", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
    }

    // The backing array, with the slots past Count that no public member shows.
    private static (TElement, TPriority)[] Slots<TElement, TPriority>(MinMaxHeap<TElement, TPriority> heap)
    {
        FieldInfo? field = typeof(MinMaxHeap<TElement, TPriority, DefaultComparer<TPriority>>)
            .GetField("_nodes", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return Assert.IsType<(TElement, TPriority)[]>(field.GetValue(heap));
    }

    [Fact]
    public void Enqueue_ThatThrows_DoesNotKeepTheNewEntryAlive()
    {
        var counter = new Counter();
        var heap = new MinMaxHeap<object, int, ThrowingComparer>(16, new ThrowingComparer(counter));
        for (int i = 0; i < 5; i++)
            heap.Enqueue(i, i);

        WeakReference rejected = EnqueueAndFail();
        GC.Collect();
        Assert.False(rejected.IsAlive);
        Assert.Equal(5, heap.Count);

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference EnqueueAndFail()
        {
            var element = new object();
            counter.ThrowAt = counter.Calls + 1;
            Assert.Throws<InvalidOperationException>(() => heap.Enqueue(element, 3));
            return new WeakReference(element);
        }
    }

    [Fact]
    public void Enqueue_WithACallersComparer_FillsAPreSizedArrayBeforeGrowing()
    {
        var heap = new MinMaxHeap<int, int, ThrowingComparer>(10, new ThrowingComparer(new Counter()));
        for (int i = 0; i < 10; i++)
            heap.Enqueue(i, i);
        Assert.Equal(10, heap.Capacity);

        heap.Enqueue(10, 10);
        Assert.Equal(20, heap.Capacity);
    }

    [Fact]
    public void RandomChurn_WithOccasionalThrows_MatchesASortedOracle()
    {
        var random = new Random(20_261_218);
        var counter = new Counter();
        var heap = new MinMaxHeap<string, int, ThrowingComparer>(new ThrowingComparer(counter));
        var oracle = new List<(int Element, int Priority)>();
        int nextElement = 0;

        for (int op = 0; op < 20_000; op++)
        {
            counter.Calls = 0;
            bool armed = random.Next(4) == 0;
            counter.ThrowAt = armed ? 1 + random.Next(12) : int.MaxValue;
            int priority = random.Next(500);
            int kind = oracle.Count < 40 ? random.Next(3) : random.Next(7);

            try
            {
                switch (kind)
                {
                    case 0:
                    case 1:
                    case 2:
                        heap.Enqueue(nextElement.ToString(), priority);
                        oracle.Add((nextElement++, priority));
                        break;
                    case 3:
                        if (heap.TryDequeueMin(out string? min, out int minPriority))
                        {
                            Assert.Equal(oracle.Min(e => e.Priority), minPriority);
                            RemoveElement(oracle, int.Parse(min));
                        }

                        break;
                    case 4:
                        if (heap.TryDequeueMax(out string? max, out int maxPriority))
                        {
                            Assert.Equal(oracle.Max(e => e.Priority), maxPriority);
                            RemoveElement(oracle, int.Parse(max));
                        }

                        break;
                    case 5:
                    {
                        int element = nextElement++;
                        int removed = int.Parse(heap.EnqueueDequeueMin(element.ToString(), priority));
                        if (removed != element)
                        {
                            oracle.Add((element, priority));
                            Assert.Equal(oracle.Min(e => e.Priority), oracle.Single(e => e.Element == removed).Priority);
                            RemoveElement(oracle, removed);
                        }

                        break;
                    }
                    default:
                    {
                        int element = nextElement++;
                        int removed = int.Parse(heap.EnqueueDequeueMax(element.ToString(), priority));
                        if (removed != element)
                        {
                            oracle.Add((element, priority));
                            Assert.Equal(oracle.Max(e => e.Priority), oracle.Single(e => e.Element == removed).Priority);
                            RemoveElement(oracle, removed);
                        }

                        break;
                    }
                }
            }
            catch (InvalidOperationException ex) when (ex.Message == "comparer failure")
            {
                // The heap is unchanged, so the oracle is too.
            }

            counter.ThrowAt = int.MaxValue;
            Assert.Equal(oracle.Count, heap.Count);
        }

        AssertValidHeap(heap, "after churn");
        var priorities = heap.Select(e => e.Priority).Order().ToArray();
        Assert.Equal(oracle.Select(e => e.Priority).Order().ToArray(), priorities);
        Assert.Equal(oracle.Select(e => e.Element).Order().ToArray(), heap.Select(e => int.Parse(e.Element)).Order().ToArray());
    }

    // Removes the entry the heap handed back; every element is unique.
    private static void RemoveElement(List<(int Element, int Priority)> oracle, int element)
        => oracle.RemoveAt(oracle.FindIndex(e => e.Element == element));

    // Every min-level node is no greater than its children and grandchildren, every max-level node no
    // smaller; by transitivity that orders each node against all of its descendants.
    private static void AssertValidHeap(MinMaxHeap<string, int, ThrowingComparer> heap, string where)
    {
        (string Element, int Priority)[] nodes = heap.ToArray();
        for (int i = 0; i < nodes.Length; i++)
        {
            bool minLevel = (System.Numerics.BitOperations.Log2((uint)i + 1) & 1) == 0;
            foreach (long d in new[] { 2L * i + 1, 2L * i + 2, 4L * i + 3, 4L * i + 4, 4L * i + 5, 4L * i + 6 })
            {
                if (d >= nodes.Length)
                    continue;

                int order = nodes[i].Priority.CompareTo(nodes[d].Priority);
                Assert.True(minLevel ? order <= 0 : order >= 0, $"{where}: node {i} vs {d}");
            }
        }
    }
}
