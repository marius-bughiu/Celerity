using System.Collections;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A priority comparer that throws partway through a call must leave an
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> exactly as it was (#729).
///
/// <para>
/// The queue used to commit first and sift after: <c>Enqueue</c> appended the element, and <c>Dequeue</c> /
/// <c>Remove</c> dropped it from the index and moved the last element into its slot, before the first
/// comparison. A throw then left the new element queued with the heap order broken, or the dequeued element
/// gone with the order broken; a throw while <c>Update</c> sifted broke the order too.
/// </para>
///
/// <para>
/// The driver mirrors <see cref="IndexedPriorityQueueThrowingHasherTests"/>: it attempts each step of a seeded
/// script with the comparer armed to throw on its 1st, 2nd, 3rd, … call until one attempt completes, and after
/// every failed attempt checks the queue against a twin driven only by the calls that completed.
/// </para>
/// </summary>
public class IndexedPriorityQueueThrowingComparerTests
{
    private const int KeySpan = 40;
    private const int Steps = 1500;

    private sealed class ArmedComparerException : Exception
    {
    }

    // Orders ints ascending; when armed, throws on its Nth call from then on.
    private sealed class ArmableComparer : IComparer<int>
    {
        private int _remaining;

        public void Arm(int n) => _remaining = n;

        public void Disarm() => _remaining = 0;

        public int Compare(int x, int y)
        {
            if (_remaining > 0 && --_remaining == 0)
                throw new ArmedComparerException();

            return x.CompareTo(y);
        }
    }

    private static void Completes<TException>(Action call) where TException : Exception
    {
        try
        {
            call();
        }
        catch (TException)
        {
        }
    }

    private static Action<IndexedPriorityQueue<int, int, Int32WangHasher>> PickStep(
        Random random, IndexedPriorityQueue<int, int, Int32WangHasher> twin, out string what)
    {
        int key = random.Next(KeySpan);
        int priority = random.Next(60);
        int roll = random.Next(100);
        int extra = random.Next(1, 8);

        switch (roll)
        {
            case < 14:
                what = $"Enqueue({key}, {priority})";
                return q => Completes<ArgumentException>(() => q.Enqueue(key, priority));
            case < 24:
                what = $"TryEnqueue({key}, {priority})";
                return q => q.TryEnqueue(key, priority);
            case < 36:
                what = $"EnqueueOrUpdate({key}, {priority})";
                return q => q.EnqueueOrUpdate(key, priority);
            case < 44:
                what = $"Update({key}, {priority})";
                return q => Completes<KeyNotFoundException>(() => q.Update(key, priority));
            case < 52:
                what = $"TryUpdate({key}, {priority})";
                return q => q.TryUpdate(key, priority);
            case < 62:
                what = $"Remove({key})";
                return q => q.Remove(key);
            case < 68:
                what = $"Remove({key}, out)";
                return q => q.Remove(key, out _);
            case < 80:
                what = "Dequeue()";
                return q => Completes<InvalidOperationException>(() => q.Dequeue());
            case < 92:
                what = "TryDequeue()";
                return q => q.TryDequeue(out _, out _);
            case < 96:
                int capacity = twin.Capacity + extra;
                what = $"EnsureCapacity({capacity})";
                return q => q.EnsureCapacity(capacity);
            case < 99:
                what = "TrimExcess()";
                return q => q.TrimExcess();
            default:
                what = "Clear()";
                return q => q.Clear();
        }
    }

    private static List<KeyValuePair<int, int>> Heap(IEnumerable enumerable) =>
        enumerable.Cast<KeyValuePair<int, int>>().ToList();

    private static string Show(IEnumerable<KeyValuePair<int, int>> entries) =>
        string.Join(" ", entries.Select(e => $"{e.Key}:{e.Value}"));

    private static void AssertSameAsTwin(
        IndexedPriorityQueue<int, int, Int32WangHasher> queue,
        IndexedPriorityQueue<int, int, Int32WangHasher> twin,
        string context)
    {
        Assert.True(queue.Count == twin.Count, $"{context}: Count {queue.Count}, expected {twin.Count}");
        Assert.True(queue.Capacity == twin.Capacity, $"{context}: Capacity {queue.Capacity}, expected {twin.Capacity}");

        var actual = Heap(queue);
        var expected = Heap(twin);
        Assert.True(expected.SequenceEqual(actual), $"{context}: heap [{Show(actual)}], expected [{Show(expected)}]");

        for (int key = 0; key < KeySpan; key++)
        {
            bool found = queue.TryGetPriority(key, out int priority);
            bool wanted = twin.TryGetPriority(key, out int expectedPriority);
            Assert.True(found == wanted && priority == expectedPriority,
                $"{context}: priority of {key} is {(found ? priority : "absent")}, expected {(wanted ? expectedPriority : "absent")}");
        }
    }

    [Fact]
    public void ThrowingComparer_LeavesTheQueueAsItWas()
    {
        var comparer = new ArmableComparer();
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(comparer);
        var twin = new IndexedPriorityQueue<int, int, Int32WangHasher>();
        var random = new Random(20261219);
        var failuresBy = new Dictionary<string, int>();

        for (int step = 0; step < Steps; step++)
        {
            Action<IndexedPriorityQueue<int, int, Int32WangHasher>> act = PickStep(random, twin, out string what);

            for (int n = 1; ; n++)
            {
                IEnumerator? live = null;
                object? first = null;
                if (queue.Count > 0)
                {
                    live = ((IEnumerable)queue).GetEnumerator();
                    Assert.True(live.MoveNext());
                    first = live.Current;
                }

                comparer.Arm(n);
                bool threw = false;
                try
                {
                    act(queue);
                }
                catch (ArmedComparerException)
                {
                    threw = true;
                }
                finally
                {
                    comparer.Disarm();
                }

                try
                {
                    if (threw)
                    {
                        string name = what[..what.IndexOf('(')];
                        failuresBy[name] = failuresBy.GetValueOrDefault(name) + 1;

                        string context = $"step {step}: {what} threw on comparer call {n}";
                        AssertSameAsTwin(queue, twin, context);

                        // Nothing changed, so a live enumerator carries on over the same heap.
                        var walked = new List<KeyValuePair<int, int>>();
                        if (live is not null)
                        {
                            walked.Add((KeyValuePair<int, int>)first!);
                            while (live.MoveNext())
                                walked.Add((KeyValuePair<int, int>)live.Current);
                        }

                        Assert.True(Heap(twin).SequenceEqual(walked),
                            $"{context}: the live enumerator walked [{Show(walked)}], expected [{Show(Heap(twin))}]");
                        continue;
                    }
                }
                finally
                {
                    (live as IDisposable)?.Dispose();
                }

                act(twin);
                AssertSameAsTwin(queue, twin, $"step {step}: {what} completed after {n - 1} failed attempts");
                break;
            }
        }

        // Every comparing call failed part-way many times over, not only on its first comparison.
        foreach (string name in new[] { "Enqueue", "TryEnqueue", "EnqueueOrUpdate", "Update", "TryUpdate", "Remove", "Dequeue", "TryDequeue" })
            Assert.True(failuresBy.GetValueOrDefault(name) >= 50, $"{name} threw only {failuresBy.GetValueOrDefault(name)} times");

        var drained = new List<KeyValuePair<int, int>>();
        while (queue.TryDequeue(out int element, out int priority))
        {
            Assert.True(twin.TryDequeue(out int expectedElement, out int expectedPriority));
            Assert.Equal(expectedElement, element);
            Assert.Equal(expectedPriority, priority);
            drained.Add(new(element, priority));
        }

        Assert.Equal(0, twin.Count);
        Assert.True(drained.Select(e => e.Value).SequenceEqual(drained.Select(e => e.Value).Order()),
            $"drained out of order: [{Show(drained)}]");
    }

    // a:10, b:20, c:30, d:40, with the comparer that the test arms.
    private static (IndexedPriorityQueue<string, int, DefaultHasher<string>> Queue, ArmableComparer Comparer) IssueQueue()
    {
        var comparer = new ArmableComparer();
        var queue = new IndexedPriorityQueue<string, int, DefaultHasher<string>>(comparer);
        queue.Enqueue("a", 10);
        queue.Enqueue("b", 20);
        queue.Enqueue("c", 30);
        queue.Enqueue("d", 40);
        return (queue, comparer);
    }

    private static List<string> Drain(IndexedPriorityQueue<string, int, DefaultHasher<string>> queue)
    {
        var order = new List<string>();
        while (queue.TryDequeue(out string? element, out _))
            order.Add(element);
        return order;
    }

    [Fact]
    public void Enqueue_ComparerThrows_DoesNotQueueTheElement()
    {
        // The issue's repro: the queue used to hold "x" afterwards, between a and b.
        var (queue, comparer) = IssueQueue();
        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.Enqueue("x", 1));
        comparer.Disarm();

        Assert.Equal(4, queue.Count);
        Assert.False(queue.Contains("x"));
        Assert.Equal(["a", "b", "c", "d"], Drain(queue));
    }

    [Fact]
    public void Dequeue_ComparerThrows_KeepsTheMinimum()
    {
        var (queue, comparer) = IssueQueue();
        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.Dequeue());
        comparer.Disarm();

        Assert.Equal(4, queue.Count);
        Assert.Equal("a", queue.Peek());
        Assert.Equal(10, queue.GetPriority("a"));
        Assert.Equal(["a", "b", "c", "d"], Drain(queue));
    }

    [Fact]
    public void Remove_ComparerThrows_KeepsTheElementIndexed()
    {
        // Removing b moves d into b's slot and compares it with a; the throw must put b back in the index.
        var (queue, comparer) = IssueQueue();
        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.Remove("b"));
        comparer.Disarm();

        Assert.Equal(4, queue.Count);
        Assert.True(queue.TryGetPriority("b", out int priority));
        Assert.Equal(20, priority);
        Assert.True(queue.Remove("b"));
        Assert.Equal(["a", "c", "d"], Drain(queue));
    }

    [Fact]
    public void Update_ComparerThrows_KeepsTheOldPriority()
    {
        var (queue, comparer) = IssueQueue();
        comparer.Arm(2);
        Assert.Throws<ArmedComparerException>(() => queue.Update("d", 1));
        comparer.Disarm();

        Assert.Equal(40, queue.GetPriority("d"));
        Assert.Equal(["a", "b", "c", "d"], Drain(queue));
    }

    [Fact]
    public void DuplicateEnqueue_IsRefusedWithoutAComparison()
    {
        // A duplicate is refused before the comparer is consulted, so an armed comparer is never reached:
        // TryEnqueue returns false and Enqueue throws ArgumentException, with room in the queue or without.
        foreach (int capacity in new[] { 8, 4 })
        {
            var comparer = new ArmableComparer();
            var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(capacity, comparer);
            for (int i = 0; i < 4; i++)
                queue.Enqueue(i, i * 10);

            comparer.Arm(1);
            Assert.False(queue.TryEnqueue(2, -1));
            Assert.Throws<ArgumentException>(() => queue.Enqueue(2, -1));
            comparer.Disarm();

            Assert.Equal(20, queue.GetPriority(2));
            Assert.Equal(4, queue.Count);
        }
    }

    [Fact]
    public void GrowingEnqueue_ComparerThrows_DoesNotGrow()
    {
        // The queue is full, so the enqueue would grow it; the comparer throws before the arrays are replaced,
        // so the capacity stays and a live enumerator is still valid.
        var comparer = new ArmableComparer();
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(4, comparer);
        for (int i = 0; i < 4; i++)
            queue.Enqueue(i, i * 10);
        int capacity = queue.Capacity;
        Assert.Equal(queue.Count, capacity);

        var live = queue.GetEnumerator();
        Assert.True(live.MoveNext());

        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.TryEnqueue(100, -1));
        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.EnqueueOrUpdate(100, -1));
        comparer.Disarm();

        Assert.Equal(capacity, queue.Capacity);
        Assert.False(queue.Contains(100));
        Assert.True(live.MoveNext());
    }
}
