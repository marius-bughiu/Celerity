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

    private delegate int Mutation(MinMaxHeap<int, int, ThrowingComparer> heap);

    // Each mutator, returning the element it removed (or -1 when it removes none). New elements are numbered
    // from 1,000 so a lost or duplicated element is visible in the snapshot.
    private static readonly (string Name, Mutation Run)[] Mutations =
    [
        ("Enqueue(low)", h => { h.Enqueue(1000, -5); return -1; }),
        ("Enqueue(mid)", h => { h.Enqueue(1001, 50); return -1; }),
        ("Enqueue(high)", h => { h.Enqueue(1002, 200); return -1; }),
        ("DequeueMin", h => h.DequeueMin()),
        ("DequeueMax", h => h.DequeueMax()),
        ("TryDequeueMin", h => h.TryDequeueMin(out int e, out _) ? e : -1),
        ("TryDequeueMax", h => h.TryDequeueMax(out int e, out _) ? e : -1),
        ("EnqueueDequeueMin(mid)", h => h.EnqueueDequeueMin(1003, 50)),
        ("EnqueueDequeueMin(high)", h => h.EnqueueDequeueMin(1004, 200)),
        ("EnqueueDequeueMax(mid)", h => h.EnqueueDequeueMax(1005, 50)),
        ("EnqueueDequeueMax(low)", h => h.EnqueueDequeueMax(1006, -5)),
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

    private static MinMaxHeap<int, int, ThrowingComparer> Build(int[] priorities, Counter counter, bool heapify)
    {
        var comparer = new ThrowingComparer(counter);
        if (heapify)
            return new MinMaxHeap<int, int, ThrowingComparer>(priorities.Select((p, i) => (i, p)), comparer);

        var heap = new MinMaxHeap<int, int, ThrowingComparer>(comparer);
        for (int i = 0; i < priorities.Length; i++)
            heap.Enqueue(i, priorities[i]);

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
                int expected = run(reference);
                int comparisons = counter.Calls;
                (int, int)[] expectedAfter = reference.ToArray();

                for (int throwAt = 1; throwAt <= comparisons; throwAt++)
                {
                    counter = new Counter();
                    var heap = Build(priorities, counter, heapify);
                    (int, int)[] before = heap.ToArray();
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

    [Fact]
    public void RandomChurn_WithOccasionalThrows_MatchesASortedOracle()
    {
        var random = new Random(20_261_218);
        var counter = new Counter();
        var heap = new MinMaxHeap<int, int, ThrowingComparer>(new ThrowingComparer(counter));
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
                        heap.Enqueue(nextElement, priority);
                        oracle.Add((nextElement++, priority));
                        break;
                    case 3:
                        if (heap.TryDequeueMin(out int min, out int minPriority))
                        {
                            Assert.Equal(oracle.Min(e => e.Priority), minPriority);
                            RemoveElement(oracle, min);
                        }

                        break;
                    case 4:
                        if (heap.TryDequeueMax(out int max, out int maxPriority))
                        {
                            Assert.Equal(oracle.Max(e => e.Priority), maxPriority);
                            RemoveElement(oracle, max);
                        }

                        break;
                    case 5:
                    {
                        int element = nextElement++;
                        int removed = heap.EnqueueDequeueMin(element, priority);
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
                        int removed = heap.EnqueueDequeueMax(element, priority);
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
        Assert.Equal(oracle.Select(e => e.Element).Order().ToArray(), heap.Select(e => e.Element).Order().ToArray());
    }

    // Removes the entry the heap handed back; every element is unique.
    private static void RemoveElement(List<(int Element, int Priority)> oracle, int element)
        => oracle.RemoveAt(oracle.FindIndex(e => e.Element == element));

    // Every min-level node is no greater than its children and grandchildren, every max-level node no
    // smaller; by transitivity that orders each node against all of its descendants.
    private static void AssertValidHeap(MinMaxHeap<int, int, ThrowingComparer> heap, string where)
    {
        (int Element, int Priority)[] nodes = heap.ToArray();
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
