using System.Collections;
using System.Reflection;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// A priority comparer that throws partway through a call must leave an
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> exactly as it was (#729), and one that modifies
/// the queue must make the call throw and leave only the comparer's own change behind.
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
        // The twin's default comparer cannot throw, so the twin sifts in one pass. That must build the same heap as a plan.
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
                        if (n > 1)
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

        // Every comparing call failed after its first comparison many times over.
        foreach (string name in new[] { "Enqueue", "TryEnqueue", "EnqueueOrUpdate", "Update", "TryUpdate", "Remove", "Dequeue", "TryDequeue" })
            Assert.True(failuresBy.GetValueOrDefault(name) >= 20, $"{name} threw only {failuresBy.GetValueOrDefault(name)} times");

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

    private sealed class ForwardingComparer<T> : IComparer<T>
    {
        public int Compare(T? x, T? y) => Comparer<T>.Default.Compare(x, y);
    }

    [Fact]
    public void DefaultOrder_BuildsTheSameHeap_WhetherItIsPlannedOrNot()
    {
        Run(r => r.Next(40));
        Run(r => r.Next(8) == 0 ? double.NaN : r.Next(40) / 4.0);
        Run(r => r.Next(40) / 10m);
        Run(r => new DateTime(r.Next(40)));
        Run(r => (DayOfWeek)r.Next(7));

        static void Run<TPriority>(Func<Random, TPriority> next)
        {
            var queue = new IndexedPriorityQueue<int, TPriority, Int32WangHasher>();
            var planned = new IndexedPriorityQueue<int, TPriority, Int32WangHasher>(new ForwardingComparer<TPriority>());
            var random = new Random(729);
            for (int step = 0; step < 2000; step++)
            {
                int key = random.Next(60);
                TPriority priority = next(random);
                Func<IndexedPriorityQueue<int, TPriority, Int32WangHasher>, bool> act = random.Next(5) switch
                {
                    0 or 1 => q => q.EnqueueOrUpdate(key, priority),
                    2 => q => q.TryUpdate(key, priority),
                    3 => q => q.Remove(key),
                    _ => q => q.TryDequeue(out _, out _),
                };

                Assert.Equal(act(planned), act(queue));
                Assert.True(planned.SequenceEqual(queue), $"{typeof(TPriority).Name}, step {step}");
            }
        }
    }

    [Fact]
    public void Plan_IsSkipped_OnlyForBuiltInPrioritiesInDefaultOrder()
    {
        AssertSkipped<byte>();
        AssertSkipped<sbyte>();
        AssertSkipped<short>();
        AssertSkipped<ushort>();
        AssertSkipped<int>();
        AssertSkipped<uint>();
        AssertSkipped<long>();
        AssertSkipped<ulong>();
        AssertSkipped<nint>();
        AssertSkipped<nuint>();
        AssertSkipped<float>();
        AssertSkipped<double>();
        AssertSkipped<char>();
        AssertSkipped<bool>();
        AssertSkipped<decimal>();
        AssertSkipped<Half>();
        AssertSkipped<Int128>();
        AssertSkipped<UInt128>();
        AssertSkipped<TimeSpan>();
        AssertSkipped<DateTime>();
        AssertSkipped<DateTimeOffset>();
        AssertSkipped<DateOnly>();
        AssertSkipped<TimeOnly>();
        AssertSkipped<DayOfWeek>();

        Assert.False(SkipsThePlan(new ArmableComparer()));
        Assert.False(SkipsThePlan<string>(null));
        Assert.False(SkipsThePlan<TouchyPriority>(null));
        Assert.False(SkipsThePlan<TouchyPriority?>(null));

        static void AssertSkipped<T>()
        {
            Assert.True(SkipsThePlan<T>(null), typeof(T).Name);
            Assert.True(SkipsThePlan<T>(Comparer<T>.Default), typeof(T).Name);
            Assert.False(SkipsThePlan(new ForwardingComparer<T>()), typeof(T).Name);
        }

        static bool SkipsThePlan<T>(IComparer<T>? comparer)
        {
            var queue = new IndexedPriorityQueue<int, T, Int32WangHasher>(comparer);
            Assert.Same(comparer ?? Comparer<T>.Default, queue.Comparer);
            FieldInfo? field = queue.GetType().GetField("_comparer", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            return field.GetValue(queue) is null;
        }
    }

    // A priority whose own CompareTo throws while it is armed. Comparer<T>.Default calls that.
    private readonly struct TouchyPriority(int value, ArmableComparer comparer) : IComparable<TouchyPriority>
    {
        public int Value { get; } = value;

        public int CompareTo(TouchyPriority other) => comparer.Compare(Value, other.Value);
    }

    [Fact]
    public void DefaultComparer_ThrowsBecauseThePriorityDoes_LeavesTheQueueAsItWas()
    {
        var comparer = new ArmableComparer();
        TouchyPriority Priority(int value) => new(value, comparer);
        var queue = new IndexedPriorityQueue<int, TouchyPriority, Int32WangHasher>();
        for (int i = 0; i < 20; i++)
            queue.Enqueue(i, Priority((i * 7) % 20));

        List<(int, int)> Entries() => queue.Select(e => (e.Key, e.Value.Value)).ToList();
        List<(int, int)> before = Entries();

        foreach (Action act in new Action[]
        {
            () => queue.Enqueue(99, Priority(-1)),
            () => queue.EnqueueOrUpdate(99, Priority(-1)),
            () => queue.Update(19, Priority(-1)),
            () => queue.Update(0, Priority(50)),
            () => queue.Remove(3),
            () => queue.Dequeue(),
        })
        {
            comparer.Arm(2);
            Assert.Throws<ArmedComparerException>(act);
            comparer.Disarm();
            Assert.Equal(before, Entries());
            Assert.False(queue.Contains(99));
            Assert.All(before, e => Assert.Equal(e.Item2, queue.GetPriority(e.Item1).Value));
        }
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
        // Removing b moves d into b's slot and compares it with a; a throw there must leave b in the index.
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

    // Orders ints ascending; when armed, runs an action during its Nth call from then on.
    private sealed class MeddlingComparer : IComparer<int>
    {
        private int _remaining;
        private Action? _action;

        public void Arm(int n, Action action) => (_remaining, _action) = (n, action);

        // Returns whether the action ran.
        public bool Disarm()
        {
            bool ran = _remaining == 0;
            _remaining = 0;
            return ran;
        }

        public int Compare(int x, int y)
        {
            if (_remaining > 0 && --_remaining == 0)
                _action!();

            return x.CompareTo(y);
        }
    }

    private static Action<IndexedPriorityQueue<int, int, Int32WangHasher>> PickComparingCall(Random random, out string what)
    {
        int key = random.Next(KeySpan);
        int priority = random.Next(60);
        switch (random.Next(5))
        {
            case 0:
                what = $"TryEnqueue({key}, {priority})";
                return q => q.TryEnqueue(key, priority);
            case 1:
                what = $"EnqueueOrUpdate({key}, {priority})";
                return q => q.EnqueueOrUpdate(key, priority);
            case 2:
                what = $"TryUpdate({key}, {priority})";
                return q => q.TryUpdate(key, priority);
            case 3:
                what = $"Remove({key})";
                return q => q.Remove(key);
            default:
                what = "TryDequeue()";
                return q => q.TryDequeue(out _, out _);
        }
    }

    private static Action<IndexedPriorityQueue<int, int, Int32WangHasher>> PickMeddling(Random random, out string what)
    {
        int key = random.Next(KeySpan);
        int priority = random.Next(60);
        int extra = random.Next(1, 100);
        switch (random.Next(10))
        {
            case 0:
                what = $"TryEnqueue({key}, {priority})";
                return q => q.TryEnqueue(key, priority);
            case 1:
                what = $"TryUpdate({key}, {priority})";
                return q => q.TryUpdate(key, priority);
            case 2:
                what = $"Remove({key})";
                return q => q.Remove(key);
            case 3:
                what = "TryDequeue()";
                return q => q.TryDequeue(out _, out _);
            case 4:
                what = "TrimExcess()";
                return q => q.TrimExcess();
            case 5:
                what = $"EnsureCapacity(+{extra})";
                return q => q.EnsureCapacity(q.Capacity + extra);
            case 6:
                what = "Clear()";
                return q => q.Clear();
            case 7:
                what = "Clear() and TrimExcess()";
                return q =>
                {
                    q.Clear();
                    q.TrimExcess();
                };
            default:
                what = "a read";
                return q =>
                {
                    q.TryPeek(out _, out _);
                    q.TryGetPriority(key, out _);
                    Assert.Equal(q.Count, q.Count());
                };
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(737)]
    public void ComparerThatModifiesTheQueue_MakesTheCallThrow_AndLeavesOnlyItsOwnChange(int seed)
    {
        // An index entry found before the comparer ran may lie outside the index's arrays once the comparer has
        // trimmed the queue, so using it would write into other memory.
        var comparer = new MeddlingComparer();
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(comparer);
        var twin = new IndexedPriorityQueue<int, int, Int32WangHasher>();
        var random = new Random(seed);
        int refused = 0, unaffected = 0;

        for (int step = 0; step < 10_000; step++)
        {
            // Clearing keeps the queue small, so refill it now and then.
            if (queue.Count < 3)
            {
                for (int key = 0; key < KeySpan; key += 2)
                {
                    int priority = random.Next(60);
                    queue.EnqueueOrUpdate(key, priority);
                    twin.EnqueueOrUpdate(key, priority);
                }
            }

            Action<IndexedPriorityQueue<int, int, Int32WangHasher>> act = PickComparingCall(random, out string what);
            Action<IndexedPriorityQueue<int, int, Int32WangHasher>> meddle = PickMeddling(random, out string meddling);
            int at = random.Next(1, 6);
            string context = $"step {step}: {what}, whose comparer call {at} did {meddling}";

            // Trimming a queue whose arrays are full can shrink its index, which no enumerator shows. The call may notice.
            bool mayTrimOnlyTheIndex = false;
            comparer.Arm(at, () =>
            {
                mayTrimOnlyTheIndex = meddling == "TrimExcess()" && queue.Count == queue.Capacity;
                meddle(queue);
            });
            bool threw = false;
            try
            {
                act(queue);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            bool changed = false;
            if (comparer.Disarm())
            {
                IndexedPriorityQueue<int, int, Int32WangHasher>.Enumerator live = twin.GetEnumerator();
                meddle(twin);
                try
                {
                    live.MoveNext();
                }
                catch (InvalidOperationException)
                {
                    changed = true;
                }
            }

            Assert.True(threw ? changed || mayTrimOnlyTheIndex : !changed, $"{context}: {(threw ? "threw" : "completed")}");
            if (threw)
            {
                refused++;
            }
            else
            {
                act(twin);
                unaffected++;
            }

            AssertSameAsTwin(queue, twin, context);
        }

        Assert.True(refused > 1000 && unaffected > 1000, $"{refused} calls refused, {unaffected} unaffected");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComparerThatTrimsOnlyTheIndex_MakesAnEnqueueThrow(bool orUpdate)
    {
        // Four elements fill a new queue's arrays, so the trim changes nothing but the index, from 16 slots to 8. The
        // entry the enqueue found before may lie in the half that is gone.
        for (int element = 5; element < 100; element++)
        {
            var comparer = new MeddlingComparer();
            var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(comparer);
            for (int i = 1; i <= 4; i++)
                queue.Enqueue(i, i * 10);

            comparer.Arm(1, queue.TrimExcess);
            Assert.Throws<InvalidOperationException>(
                () => orUpdate ? queue.EnqueueOrUpdate(element, 5) : queue.TryEnqueue(element, 5));

            Assert.False(queue.Contains(element));
            Assert.True(queue.TryEnqueue(element, 5));
            Assert.Equal(element, queue.Dequeue());
            for (int i = 1; i <= 4; i++)
                Assert.Equal(i, queue.Dequeue());
        }
    }

    private sealed record Rank(int Value);

    // Orders ranks by value, and reads both, so a null fails here. When armed, runs an action during its Nth call.
    private sealed class MeddlingRankComparer : IComparer<Rank>
    {
        private int _remaining;
        private Action? _action;

        public void Arm(int n, Action action) => (_remaining, _action) = (n, action);

        // Returns whether the action ran.
        public bool Disarm()
        {
            bool ran = _remaining == 0;
            _remaining = 0;
            return ran;
        }

        public int Compare(Rank? x, Rank? y)
        {
            int order = x!.Value.CompareTo(y!.Value);
            if (_remaining > 0 && --_remaining == 0)
                _action!();

            return order;
        }
    }

    [Theory]
    [InlineData("Clear")]
    [InlineData("Dequeue")]
    [InlineData("Remove")]
    public void ComparerThatReleasesPriorities_IsNotGivenANullToCompare(string meddling)
    {
        // Removing an element clears its slot in the array of priorities, which the call that is comparing still reads.
        // The queue never held a null, so its comparer must not meet one: the call throws for the change instead.
        int refused = 0;
        foreach (string call in new[] { "Enqueue", "Update", "Remove", "Dequeue" })
        {
            for (int count = 2; count <= 12; count++)
            {
                for (int n = 1; ; n++)
                {
                    var comparer = new MeddlingRankComparer();
                    var queue = new IndexedPriorityQueue<int, Rank, Int32WangHasher>(comparer);
                    for (int i = 0; i < count; i++)
                        queue.Enqueue(i, new Rank(i));

                    comparer.Arm(n, () =>
                    {
                        switch (meddling)
                        {
                            case "Clear": queue.Clear(); break;
                            case "Dequeue": queue.Dequeue(); break;
                            default: queue.Remove(count - 1); break;
                        }
                    });
                    Exception? thrown = Record.Exception(() =>
                    {
                        switch (call)
                        {
                            case "Enqueue": queue.Enqueue(100, new Rank(-1)); break;
                            case "Update": queue.Update(0, new Rank(100)); break;
                            case "Remove": queue.Remove(0); break;
                            default: queue.Dequeue(); break;
                        }
                    });

                    if (!comparer.Disarm())
                    {
                        Assert.Null(thrown);
                        break;
                    }

                    Assert.IsType<InvalidOperationException>(thrown);
                    Assert.Equal(meddling == "Clear" ? 0 : count - 1, queue.Count);
                    refused++;
                }
            }
        }

        Assert.True(refused > 100, $"only {refused} calls were interfered with");
    }

    [Fact]
    public void ComparerWhoseOwnEnqueueFails_CannotMisplaceTheElementInTheIndex()
    {
        // The comparer enqueues an element and swallows the failure. That changes nothing in the queue, but it can
        // have grown the index first, which moves the entry the outer call is about to use. The removed element is not
        // 0, which the index keeps apart from its table.
        int refused = 0;
        for (int count = 3; count < 40; count++)
        {
            foreach (bool remove in new[] { false, true })
            {
                var comparer = new MeddlingComparer();
                var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(64, comparer);
                var twin = new IndexedPriorityQueue<int, int, Int32WangHasher>();
                for (int i = 0; i < count; i++)
                {
                    queue.Enqueue(i, i);
                    twin.Enqueue(i, i);
                }

                // Trimmed, the index has the smallest table these elements fit, which some counts fill exactly.
                queue.TrimExcess();
                Action<IndexedPriorityQueue<int, int, Int32WangHasher>> act =
                    remove ? q => Assert.True(q.Remove(1)) : q => Assert.True(q.TryEnqueue(100, -1));
                comparer.Arm(1, () =>
                {
                    comparer.Arm(1, () => throw new ArmedComparerException());
                    Assert.Throws<ArmedComparerException>(() => queue.TryEnqueue(200, -1));
                });

                try
                {
                    act(queue);
                    act(twin);
                }
                catch (InvalidOperationException)
                {
                    // An enqueue that needs a larger index has grown it before the comparer runs, so the comparer's own
                    // enqueue finds room.
                    Assert.True(remove);
                    refused++;
                }

                Assert.True(comparer.Disarm());
                Assert.False(queue.Contains(200));
                Assert.Equal(twin.Count, queue.Count);
                foreach (KeyValuePair<int, int> entry in twin)
                    Assert.Equal(entry.Value, queue.GetPriority(entry.Key));
                while (twin.TryDequeue(out int element, out _))
                    Assert.Equal(element, queue.Dequeue());
            }
        }

        Assert.True(refused > 0);
    }

    [Fact]
    public void ComparerWhoseOwnRemoveFails_CannotMisplaceTheElementInTheIndex()
    {
        // The comparer removes an element and swallows the hasher's failure to finish it. The element is still queued,
        // but the index has moved entries by then, so the one the outer Remove found may belong to another element.
        int refused = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var comparer = new MeddlingComparer();
            var queue = new IndexedPriorityQueue<int, int, ArmableIntHasher>(comparer);
            var twin = new IndexedPriorityQueue<int, int, ArmableIntHasher>();
            int count = random.Next(8, 30);
            for (int i = 1; i <= count; i++)
            {
                int priority = random.Next(50);
                queue.Enqueue(i, priority);
                twin.Enqueue(i, priority);
            }

            int element = random.Next(1, count + 1);
            int other = 1 + (element + random.Next(count - 1)) % count;
            int at = random.Next(2, 6);
            bool failed = false;
            comparer.Arm(1, () =>
            {
                HasherCountdown.Arm(at);
                try
                {
                    queue.Remove(other);
                }
                catch (ArmedHasherException)
                {
                    failed = true;
                }
                finally
                {
                    HasherCountdown.Disarm();
                }
            });

            bool removed = false;
            try
            {
                removed = queue.Remove(element);
            }
            catch (InvalidOperationException)
            {
                refused++;
            }

            comparer.Disarm();
            if (!failed)
                continue;

            if (removed)
                Assert.True(twin.Remove(element));

            Assert.Equal(!removed, queue.Contains(element));
            Assert.Equal(twin.Count, queue.Count);
            foreach (KeyValuePair<int, int> entry in twin)
                Assert.Equal(entry.Value, queue.GetPriority(entry.Key));
        }

        Assert.True(refused > 100, $"only {refused} calls were refused");
    }

    [Fact]
    public void TrimExcess_ReleasesTheIndexGrowthOfARefusedEnqueue()
    {
        // 48 elements fill a 64-slot index. Enqueueing another grows it before the comparer refuses, and the queue's own
        // arrays are full, so the trim has nothing else to release.
        var comparer = new ArmableComparer();
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(48, comparer);
        for (int i = 1; i <= 48; i++)
            queue.Enqueue(i, i);
        int before = IndexSlots(queue);

        comparer.Arm(1);
        Assert.Throws<ArmedComparerException>(() => queue.Enqueue(49, 0));
        Assert.Equal(2 * before, IndexSlots(queue));

        queue.TrimExcess();
        Assert.Equal(before, IndexSlots(queue));
        Assert.Equal(48, queue.Capacity);
        for (int i = 1; i <= 48; i++)
            Assert.Equal(i, queue.Dequeue());

        static int IndexSlots(IndexedPriorityQueue<int, int, Int32WangHasher> queue)
        {
            const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            object index = queue.GetType().GetField("_index", Hidden)!.GetValue(queue)!;
            return ((Array)index.GetType().GetField("_keys", Hidden)!.GetValue(index)!).Length;
        }
    }

    private sealed class CountingComparer : IComparer<int>
    {
        public int Calls { get; private set; }

        public int Compare(int x, int y)
        {
            Calls++;
            return x.CompareTo(y);
        }
    }

    [Fact]
    public void EveryMutation_StopsAtTheFirstLevel_WhenEveryPriorityIsEqual()
    {
        // Dijkstra seeds every vertex at the same priority, so an entry must not travel past its equals: neither to the
        // top when it is added or updated, nor to the bottom when it fills the gap that a removal leaves.
        var comparer = new CountingComparer();
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>(1000, comparer);
        for (int i = 0; i < 1000; i++)
            queue.Enqueue(i, int.MaxValue);
        Assert.Equal(999, comparer.Calls);

        // Element 999 is a leaf, so an update only looks up.
        int before = comparer.Calls;
        queue.Update(999, int.MaxValue);
        Assert.Equal(1, comparer.Calls - before);

        before = comparer.Calls;
        for (int i = 0; i < 500; i++)
            queue.Dequeue();
        Assert.Equal(1000, comparer.Calls - before);
    }
}
