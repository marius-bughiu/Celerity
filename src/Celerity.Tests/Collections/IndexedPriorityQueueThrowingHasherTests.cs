using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// A hasher that throws partway through a call must leave an <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/>
/// exactly as it was (#718's class).
///
/// <para>
/// The queue used to write its heap arrays first and repoint its element index after, hashing each moved
/// element again: per swap of a sift, and when the last element moved into a removed one's slot. A throw on
/// either left one element in the heap twice and another gone, <c>TryGetPriority</c> reading another
/// element's priority, and the heap order broken, so later dequeues came out of order. <c>Enqueue</c>,
/// <c>Dequeue</c>, <c>Remove</c> and <c>Update</c> could all do it.
/// </para>
///
/// <para>
/// The driver runs a seeded script over every public call. It attempts each call with the hasher armed to
/// throw on its 1st, 2nd, 3rd, … call until one attempt completes. A twin queue driven only by the calls that
/// completed, with the hasher disarmed, is the model. After a failed attempt the queue must equal it: the
/// heap in slot order, <c>Count</c>, and every element's priority; and the heap property must hold. A live
/// enumerator taken before the attempt must either be invalidated or go on to yield exactly the twin's heap.
/// The hash maps elements in runs of six to one value, so the element index has long clusters and its own
/// removals and resizes call the hasher many times: the attempts fail inside those too, not only on the first
/// lookup. Draining both queues at the end checks the dequeue order.
/// </para>
/// </summary>
public class IndexedPriorityQueueThrowingHasherTests
{
    private const int KeySpan = 40;
    private const int Steps = 1200;

    private static IndexedPriorityQueue<int, int, ArmableIntHasher> NewQueue() => new();

    // Calls that throw by contract (a duplicate Enqueue, an Update of a missing element, a Dequeue of an empty
    // queue) complete like any other.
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

    private static Action<IndexedPriorityQueue<int, int, ArmableIntHasher>> PickStep(
        Random random, IndexedPriorityQueue<int, int, ArmableIntHasher> twin, out string what)
    {
        int key = random.Next(KeySpan);
        int priority = random.Next(60);
        int roll = random.Next(100);
        int extra = random.Next(1, 8);

        switch (roll)
        {
            case < 12:
                what = $"Enqueue({key}, {priority})";
                return q => Completes<ArgumentException>(() => q.Enqueue(key, priority));
            case < 22:
                what = $"TryEnqueue({key}, {priority})";
                return q => q.TryEnqueue(key, priority);
            case < 34:
                what = $"EnqueueOrUpdate({key}, {priority})";
                return q => q.EnqueueOrUpdate(key, priority);
            case < 42:
                what = $"Update({key}, {priority})";
                return q => Completes<KeyNotFoundException>(() => q.Update(key, priority));
            case < 50:
                what = $"TryUpdate({key}, {priority})";
                return q => q.TryUpdate(key, priority);
            case < 58:
                what = $"Remove({key})";
                return q => q.Remove(key);
            case < 64:
                what = $"Remove({key}, out)";
                return q => q.Remove(key, out _);
            case < 74:
                what = "Dequeue()";
                return q => Completes<InvalidOperationException>(() => q.Dequeue());
            case < 84:
                what = "TryDequeue()";
                return q => q.TryDequeue(out _, out _);
            case < 88:
                what = $"Contains({key})";
                return q => q.Contains(key);
            case < 92:
                what = $"GetPriority({key})";
                return q => Completes<KeyNotFoundException>(() => q.GetPriority(key));
            case < 95:
                // Twin and queue have the same Capacity whenever a call starts, so the argument is the same.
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

    // Runs with the hasher disarmed: the lookups below call it too.
    private static void AssertSameAsTwin(
        IndexedPriorityQueue<int, int, ArmableIntHasher> queue,
        IndexedPriorityQueue<int, int, ArmableIntHasher> twin,
        string context)
    {
        Assert.True(queue.Count == twin.Count, $"{context}: Count {queue.Count}, expected {twin.Count}");

        var actual = Heap(queue);
        var expected = Heap(twin);
        Assert.True(expected.SequenceEqual(actual), $"{context}: heap [{Show(actual)}], expected [{Show(expected)}]");

        for (int slot = 1; slot < actual.Count; slot++)
        {
            int parent = (slot - 1) / 2;
            Assert.True(actual[parent].Value <= actual[slot].Value,
                $"{context}: slot {slot} ({actual[slot].Value}) orders before its parent ({actual[parent].Value})");
        }

        for (int key = 0; key < KeySpan; key++)
        {
            bool found = queue.TryGetPriority(key, out int priority);
            bool wanted = twin.TryGetPriority(key, out int expectedPriority);
            Assert.True(found == wanted && priority == expectedPriority,
                $"{context}: priority of {key} is {(found ? priority : "absent")}, expected {(wanted ? expectedPriority : "absent")}");
            Assert.True(queue.Contains(key) == wanted, $"{context}: Contains({key}) disagrees");
        }
    }

    [Fact]
    public void ThrowingHasher_LeavesTheQueueAsItWas()
    {
        var queue = NewQueue();
        var twin = NewQueue();
        var random = new Random(20261215);
        int deepFailures = 0;

        for (int step = 0; step < Steps; step++)
        {
            Action<IndexedPriorityQueue<int, int, ArmableIntHasher>> act = PickStep(random, twin, out string what);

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

                HasherCountdown.Arm(n);
                bool threw = false;
                try
                {
                    act(queue);
                }
                catch (ArmedHasherException)
                {
                    threw = true;
                }
                finally
                {
                    HasherCountdown.Disarm();
                }

                try
                {
                    if (threw)
                    {
                        if (n >= 2)
                            deepFailures++;

                        string context = $"step {step}: {what} threw on hasher call {n}";
                        AssertSameAsTwin(queue, twin, context);

                        if (live is not null)
                        {
                            var walked = new List<KeyValuePair<int, int>> { (KeyValuePair<int, int>)first! };
                            bool invalidated = false;
                            try
                            {
                                while (live.MoveNext())
                                    walked.Add((KeyValuePair<int, int>)live.Current);
                            }
                            catch (InvalidOperationException)
                            {
                                invalidated = true;
                            }

                            var expected = Heap(twin);
                            Assert.True(invalidated || expected.SequenceEqual(walked),
                                $"{context}: the live enumerator walked [{Show(walked)}], expected [{Show(expected)}]");
                        }

                        continue;
                    }
                }
                finally
                {
                    (live as IDisposable)?.Dispose();
                }

                act(twin);
                string done = $"step {step}: {what} completed after {n - 1} failed attempts";
                AssertSameAsTwin(queue, twin, done);
                Assert.True(queue.Capacity == twin.Capacity, $"{done}: Capacity {queue.Capacity}, expected {twin.Capacity}");
                break;
            }
        }

        // The attempts failed inside the index's own removals and resizes too, not only on the first lookup.
        Assert.True(deepFailures >= Steps / 10, $"only {deepFailures} attempts threw after the first hasher call");

        // Both queues hold the same heap, so they drain in the same order: ascending priority.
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

    // A queue sized for 64 holding 20 elements, so its element index is bigger than 20 need and a trim rehashes
    // it. With `withFreeHandle`, one more element was queued and removed, leaving a handle free, so the trim
    // must renumber the handles and build a new index; without, it keeps the handles and trims the index.
    // Either way it hashes each element once. None is 0, which the index would keep out of its table unhashed.
    private static IndexedPriorityQueue<int, int, ArmableIntHasher> QueueToTrim(bool withFreeHandle)
    {
        var queue = new IndexedPriorityQueue<int, int, ArmableIntHasher>(64);
        for (int i = 0; i < 20; i++)
            queue.Enqueue(i * 5 + 1, (i * 37) % 23);
        if (withFreeHandle)
        {
            queue.Enqueue(1000, -1);
            Assert.Equal(1000, queue.Dequeue());
        }

        return queue;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrimExcess_ThrowingHasher_LeavesTheQueueAsItWas(bool withFreeHandle)
    {
        var queue = QueueToTrim(withFreeHandle);
        var twin = QueueToTrim(withFreeHandle);

        for (int n = 1; ; n++)
        {
            var live = ((IEnumerable)queue).GetEnumerator();
            Assert.True(live.MoveNext());
            var walked = new List<KeyValuePair<int, int>> { (KeyValuePair<int, int>)live.Current };

            HasherCountdown.Arm(n);
            bool threw = false;
            try
            {
                queue.TrimExcess();
            }
            catch (ArmedHasherException)
            {
                threw = true;
            }
            finally
            {
                HasherCountdown.Disarm();
            }

            if (!threw)
            {
                // Every one of the 20 elements was hashed again before the trim could complete.
                Assert.True(n > 20, $"the trim completed after only {n - 1} failed attempts");
                break;
            }

            string context = $"TrimExcess threw on hasher call {n}";
            Assert.True(queue.Capacity == 64, $"{context}: Capacity {queue.Capacity}, expected 64");
            AssertSameAsTwin(queue, twin, context);

            bool invalidated = false;
            try
            {
                while (live.MoveNext())
                    walked.Add((KeyValuePair<int, int>)live.Current);
            }
            catch (InvalidOperationException)
            {
                invalidated = true;
            }

            Assert.True(invalidated || Heap(twin).SequenceEqual(walked),
                $"{context}: the live enumerator walked [{Show(walked)}], expected [{Show(Heap(twin))}]");
        }

        twin.TrimExcess();
        Assert.Equal(20, queue.Capacity);
        AssertSameAsTwin(queue, twin, "after the trim");
        queue.Enqueue(7, -5);
        Assert.Equal(7, queue.Dequeue());
    }

    private static int HasherCalls(Action call)
    {
        HasherCountdown.Arm(int.MaxValue);
        call();
        return HasherCountdown.Disarm();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullQueue_HashesTheNewElementOnce_BeforeItGrows(bool orUpdate)
    {
        // The one lookup finds where the element goes in the index, so nothing is hashed again after it unless the
        // index itself has to grow. A hasher that throws there leaves a full queue at its capacity and a live
        // enumerator valid.
        var queue = new IndexedPriorityQueue<int, int, ArmableIntHasher>(4);
        for (int i = 0; i < 4; i++)
            queue.Enqueue(i * 6, i);
        Action enqueue = () => Assert.True(orUpdate ? queue.EnqueueOrUpdate(100, -1) : queue.TryEnqueue(100, -1));

        var live = queue.GetEnumerator();
        Assert.True(live.MoveNext());

        HasherCountdown.Arm(1);
        try
        {
            Assert.Throws<ArmedHasherException>(enqueue);
        }
        finally
        {
            HasherCountdown.Disarm();
        }

        Assert.Equal(4, queue.Count);
        Assert.Equal(4, queue.Capacity);
        Assert.False(queue.Contains(100));
        Assert.True(live.MoveNext());

        Assert.Equal(1, HasherCalls(enqueue));
        Assert.Equal(8, queue.Capacity);
        Assert.Equal(100, queue.Peek());
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)] // the index keeps its default key out of the table
    public void EnqueueThenRemove_NeverRehashesTheIndex(int element)
    {
        var queue = new IndexedPriorityQueue<int, int, ArmableIntHasher>(8);
        for (int i = 1; i <= 4; i++)
            queue.Enqueue(i * 6, i);

        // The queue holds four or five elements throughout, so every round costs what the first one did. An index
        // that kept counting removed elements would grow, and hash every element again, over and over.
        void Round()
        {
            queue.Enqueue(element, -1);
            Assert.True(queue.Remove(element));
        }

        int first = HasherCalls(Round);
        for (int round = 1; round < 100; round++)
            Assert.Equal(first, HasherCalls(Round));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    public void EnqueueThenRemove_LeavesRoomForTheNextElement(int element)
    {
        var queue = new IndexedPriorityQueue<int, int, ArmableIntHasher>(8);
        for (int i = 0; i < 100; i++)
        {
            queue.Enqueue(element, -1);
            Assert.True(queue.Remove(element));
        }

        // Seven elements fit the index that a queue of eight starts with, so none of them grows it.
        for (int i = 1; i <= 7; i++)
            Assert.Equal(1, HasherCalls(() => queue.Enqueue((i * 1000) + 1, i)));
    }
}
