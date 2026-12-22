using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Core behavioural coverage for <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/>:
/// construction and validation, enqueue / try-enqueue / enqueue-or-update, peek / dequeue min-order, the
/// addressable <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}.Update"/> (decrease- and
/// increase-key) and <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}.Remove(TElement)"/>
/// operations, priority lookups, custom comparers, capacity management, and the out-of-band default/null
/// element.
/// </summary>
public class IndexedPriorityQueueTests
{
    private static IndexedPriorityQueue<int, int, Int32WangHasher> NewIntQueue(int capacity = 0)
        => new(capacity);

    [Fact]
    public void NewQueue_IsEmpty()
    {
        var pq = NewIntQueue();

        Assert.Equal(0, pq.Count);
        Assert.False(pq.Contains(1));
        Assert.Same(Comparer<int>.Default, pq.Comparer);
    }

    [Fact]
    public void Enqueue_ThenPeek_ReturnsElement()
    {
        var pq = NewIntQueue();
        pq.Enqueue(42, 5);

        Assert.Equal(1, pq.Count);
        Assert.True(pq.Contains(42));
        Assert.Equal(42, pq.Peek());
        Assert.Equal(5, pq.GetPriority(42));
    }

    [Fact]
    public void Dequeue_ReturnsElementsInAscendingPriorityOrder()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 30);
        pq.Enqueue(2, 10);
        pq.Enqueue(3, 20);
        pq.Enqueue(4, 5);

        Assert.Equal(4, pq.Dequeue());
        Assert.Equal(2, pq.Dequeue());
        Assert.Equal(3, pq.Dequeue());
        Assert.Equal(1, pq.Dequeue());
        Assert.Equal(0, pq.Count);
    }

    [Fact]
    public void Enqueue_DuplicateElement_Throws()
    {
        var pq = NewIntQueue();
        pq.Enqueue(7, 1);

        Assert.Throws<ArgumentException>(() => pq.Enqueue(7, 2));
        // The failed enqueue must not have changed the existing priority.
        Assert.Equal(1, pq.GetPriority(7));
        Assert.Equal(1, pq.Count);
    }

    [Fact]
    public void TryEnqueue_ReturnsFalseOnDuplicate_TrueOnNew()
    {
        var pq = NewIntQueue();

        Assert.True(pq.TryEnqueue(7, 1));
        Assert.False(pq.TryEnqueue(7, 99));
        Assert.Equal(1, pq.GetPriority(7));
        Assert.Equal(1, pq.Count);
    }

    [Fact]
    public void EnqueueOrUpdate_AddsThenUpdates()
    {
        var pq = NewIntQueue();

        Assert.True(pq.EnqueueOrUpdate(7, 10));   // new
        Assert.False(pq.EnqueueOrUpdate(7, 3));   // update
        Assert.Equal(3, pq.GetPriority(7));
        Assert.Equal(1, pq.Count);
        Assert.Equal(7, pq.Peek());
    }

    [Fact]
    public void PeekAndDequeue_OnEmpty_Throw()
    {
        var pq = NewIntQueue();

        Assert.Throws<InvalidOperationException>(() => pq.Peek());
        Assert.Throws<InvalidOperationException>(() => pq.Dequeue());
    }

    [Fact]
    public void TryPeekAndTryDequeue_OnEmpty_ReturnFalse()
    {
        var pq = NewIntQueue();

        Assert.False(pq.TryPeek(out int e1, out int p1));
        Assert.Equal(0, e1);
        Assert.Equal(0, p1);

        Assert.False(pq.TryDequeue(out int e2, out int p2));
        Assert.Equal(0, e2);
        Assert.Equal(0, p2);
    }

    [Fact]
    public void TryPeekAndTryDequeue_ReturnMinAndPriority()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 30);
        pq.Enqueue(2, 10);

        Assert.True(pq.TryPeek(out int pe, out int pp));
        Assert.Equal(2, pe);
        Assert.Equal(10, pp);
        Assert.Equal(2, pq.Count); // peek does not remove

        Assert.True(pq.TryDequeue(out int de, out int dp));
        Assert.Equal(2, de);
        Assert.Equal(10, dp);
        Assert.Equal(1, pq.Count);
    }

    [Fact]
    public void GetPriority_OnAbsent_Throws()
    {
        var pq = NewIntQueue();
        Assert.Throws<KeyNotFoundException>(() => pq.GetPriority(99));
    }

    [Fact]
    public void TryGetPriority_ReflectsPresence()
    {
        var pq = NewIntQueue();
        pq.Enqueue(5, 50);

        Assert.True(pq.TryGetPriority(5, out int p));
        Assert.Equal(50, p);
        Assert.False(pq.TryGetPriority(6, out int missing));
        Assert.Equal(0, missing);
    }

    [Fact]
    public void Update_DecreaseKey_MovesElementToFront()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 20);
        pq.Enqueue(3, 30);

        pq.Update(3, 1); // decrease-key: 3 becomes the new minimum

        Assert.Equal(3, pq.Peek());
        Assert.Equal(3, pq.Dequeue());
        Assert.Equal(1, pq.Dequeue());
        Assert.Equal(2, pq.Dequeue());
    }

    [Fact]
    public void Update_IncreaseKey_SinksElement()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 20);
        pq.Enqueue(3, 30);

        pq.Update(1, 100); // increase-key: 1 sinks to the back

        Assert.Equal(2, pq.Dequeue());
        Assert.Equal(3, pq.Dequeue());
        Assert.Equal(1, pq.Dequeue());
    }

    [Fact]
    public void Update_OnAbsent_Throws()
    {
        var pq = NewIntQueue();
        Assert.Throws<KeyNotFoundException>(() => pq.Update(99, 1));
    }

    [Fact]
    public void TryUpdate_ReflectsPresence()
    {
        var pq = NewIntQueue();
        pq.Enqueue(5, 50);

        Assert.True(pq.TryUpdate(5, 1));
        Assert.Equal(1, pq.GetPriority(5));
        Assert.False(pq.TryUpdate(6, 1));
    }

    [Fact]
    public void Remove_ArbitraryElement_KeepsHeapValid()
    {
        var pq = NewIntQueue();
        for (int i = 0; i < 10; i++)
            pq.Enqueue(i, i * 10);

        Assert.True(pq.Remove(5));
        Assert.False(pq.Contains(5));
        Assert.Equal(9, pq.Count);

        // Draining the rest must still yield ascending priorities, with 5 absent.
        int prev = int.MinValue;
        var seen = new List<int>();
        while (pq.TryDequeue(out int e, out int p))
        {
            Assert.True(p >= prev);
            prev = p;
            seen.Add(e);
        }

        Assert.DoesNotContain(5, seen);
        Assert.Equal(9, seen.Count);
    }

    [Fact]
    public void Remove_Absent_ReturnsFalse()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 1);
        Assert.False(pq.Remove(99));
        Assert.Equal(1, pq.Count);
    }

    [Fact]
    public void Remove_OutPriority_ReturnsOldPriority()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 20);

        Assert.True(pq.Remove(2, out int removed));
        Assert.Equal(20, removed);
        Assert.False(pq.Remove(2, out int missing));
        Assert.Equal(0, missing);
    }

    [Fact]
    public void Remove_MinElement_MatchesDequeue()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 5);
        pq.Enqueue(3, 20);

        Assert.True(pq.Remove(2)); // removing the current min
        Assert.Equal(1, pq.Peek());
    }

    [Fact]
    public void Clear_EmptiesAndIsReusable()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 1);
        pq.Enqueue(2, 2);

        pq.Clear();
        Assert.Equal(0, pq.Count);
        Assert.False(pq.Contains(1));

        pq.Enqueue(3, 3);
        Assert.Equal(1, pq.Count);
        Assert.Equal(3, pq.Peek());
    }

    [Fact]
    public void CustomComparer_ProducesMaxHeap()
    {
        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>(
            Comparer<int>.Create((a, b) => b.CompareTo(a)));
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 30);
        pq.Enqueue(3, 20);

        Assert.Equal(2, pq.Dequeue()); // highest priority first
        Assert.Equal(3, pq.Dequeue());
        Assert.Equal(1, pq.Dequeue());
    }

    [Fact]
    public void Capacity_GrowsAsElementsAreAdded()
    {
        var pq = NewIntQueue();
        int initial = pq.Capacity;
        for (int i = 0; i < 100; i++)
            pq.Enqueue(i, i);

        Assert.True(pq.Capacity >= 100);
        Assert.True(pq.Capacity >= initial);
        Assert.Equal(100, pq.Count);
    }

    [Fact]
    public void EnsureCapacity_GrowsToAtLeastRequested()
    {
        var pq = NewIntQueue();
        int result = pq.EnsureCapacity(64);

        Assert.True(result >= 64);
        Assert.True(pq.Capacity >= 64);
    }

    [Fact]
    public void EnsureCapacity_Negative_Throws()
    {
        var pq = NewIntQueue();
        Assert.Throws<ArgumentOutOfRangeException>(() => pq.EnsureCapacity(-1));
    }

    // Above 805,306,368 the element index's 2^30-slot table cannot hold the capacity at its 0.75 load
    // factor (#570). The queue must reject it before growing its own arrays (#577).
    private const int BeyondIndexCap = 805_306_369;

    [Fact]
    public void EnsureCapacity_BeyondIndexCap_Throws_AndLeavesQueueUnchanged()
    {
        var pq = NewIntQueue();
        pq.Enqueue(1, 1);
        int before = pq.Capacity;
        var e = pq.GetEnumerator();
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => pq.EnsureCapacity(BeyondIndexCap));

        Assert.Equal("capacity", ex.ParamName);
        // Rejected before the heap arrays grow: growing them first would allocate about 6.4 GB.
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore < 1_000_000);
        Assert.Equal(before, pq.Capacity);
        Assert.True(e.MoveNext()); // no version bump
        Assert.Equal(1, pq.Dequeue());
    }

    [Fact]
    public void Constructor_BeyondIndexCap_Throws_BeforeAllocatingArrays()
    {
        // The unfixed constructor threw the same exception, but only after allocating both heap arrays
        // (about 6.4 GB), so on a runner with the memory the exception alone does not pin the order.
        long before = GC.GetAllocatedBytesForCurrentThread();

        var ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new IndexedPriorityQueue<int, int, Int32WangHasher>(BeyondIndexCap));

        Assert.Equal("capacity", ex.ParamName);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1_000_000);
    }

    [Fact]
    public void TrimExcess_ShrinksToCount()
    {
        var pq = NewIntQueue(64);
        pq.Enqueue(1, 1);
        pq.Enqueue(2, 2);

        pq.TrimExcess();
        Assert.Equal(2, pq.Capacity);
        // Contents survive the trim and stay ordered.
        Assert.Equal(1, pq.Dequeue());
        Assert.Equal(2, pq.Dequeue());
    }

    [Fact]
    public void TryEnqueue_DuplicateIntoFullQueue_DoesNotGrowIt()
    {
        // A full queue grows before the element index learns a new element, so a duplicate must be
        // turned away before that growth, not after it.
        var pq = NewIntQueue(4);
        for (int i = 0; i < 4; i++)
            pq.Enqueue(i, i);
        Assert.Equal(4, pq.Capacity);

        Assert.False(pq.TryEnqueue(2, 99));
        Assert.Throws<ArgumentException>(() => pq.Enqueue(3, 99));
        Assert.False(pq.EnqueueOrUpdate(1, 50));

        Assert.Equal(4, pq.Capacity);
        Assert.Equal(4, pq.Count);
        Assert.Equal(2, pq.GetPriority(2));
        Assert.Equal(50, pq.GetPriority(1));
    }

    [Fact]
    public void FreedElements_AreReplaced_AndTrimExcessKeepsEveryElementReachable()
    {
        // Each queued element owns a handle that a removed element gives back. Remove 52 of 64 elements,
        // refill part of the gap, and trim while freed handles above Count still exist: the trim must
        // renumber the survivors so they fit the shorter arrays.
        var pq = NewIntQueue();
        var model = new Dictionary<int, int>();
        for (int i = 0; i < 64; i++)
        {
            pq.Enqueue(i, (i * 37) % 101);
            model[i] = (i * 37) % 101;
        }

        for (int i = 8; i < 60; i++)
        {
            Assert.True(pq.Remove(i, out int priority));
            Assert.Equal(model[i], priority);
            model.Remove(i);
        }

        for (int i = 100; i < 110; i++)
        {
            pq.Enqueue(i, i % 13);
            model[i] = i % 13;
        }

        pq.TrimExcess();
        Assert.Equal(model.Count, pq.Capacity);

        // Growing again after the trim hands out handles past the renumbered ones.
        for (int i = 200; i < 205; i++)
        {
            pq.Enqueue(i, 7);
            model[i] = 7;
        }

        Assert.True(pq.Remove(105));
        model.Remove(105);
        pq.Update(200, -1);
        model[200] = -1;

        foreach (var (element, priority) in model)
            Assert.Equal(priority, pq.GetPriority(element));
        Assert.False(pq.Contains(8));

        int last = int.MinValue;
        while (pq.TryDequeue(out int element, out int priority))
        {
            Assert.True(priority >= last);
            Assert.True(model.Remove(element, out int expected));
            Assert.Equal(expected, priority);
            last = priority;
        }

        Assert.Empty(model);
    }

    [Fact]
    public void TrimExcess_OfAQueueThatOnlyGrew_KeepsItsIndex()
    {
        // With no element ever removed, the handles in use are exactly 0..Count-1, so a trim keeps every
        // handle and the element index as they are. Grown by doubling, the index is already the smallest
        // table that holds its elements, so the trim makes no hasher call at all.
        var pq = new IndexedPriorityQueue<int, int, ArmableIntHasher>();
        var model = new Dictionary<int, int>();
        for (int i = 0; i < 100; i++)
        {
            pq.Enqueue(i, (i * 37) % 101);
            model[i] = (i * 37) % 101;
        }

        Assert.Equal(128, pq.Capacity);

        HasherCountdown.Arm(int.MaxValue);
        int calls;
        try
        {
            pq.TrimExcess();
        }
        finally
        {
            calls = HasherCountdown.Disarm();
        }

        Assert.Equal(0, calls);
        Assert.Equal(100, pq.Capacity);

        // Grow past the trimmed capacity, then free a handle and hand it back out.
        for (int i = 100; i < 120; i++)
        {
            pq.Enqueue(i, i % 7);
            model[i] = i % 7;
        }

        Assert.True(pq.Remove(42));
        model.Remove(42);
        pq.Enqueue(500, -3);
        model[500] = -3;
        pq.Update(7, -9);
        model[7] = -9;

        foreach (var (element, priority) in model)
            Assert.Equal(priority, pq.GetPriority(element));
        Assert.False(pq.Contains(42));

        int last = int.MinValue;
        while (pq.TryDequeue(out int element, out int priority))
        {
            Assert.True(priority >= last);
            Assert.True(model.Remove(element, out int expected));
            Assert.Equal(expected, priority);
            last = priority;
        }

        Assert.Empty(model);
    }

    [Fact]
    public void TrimExcess_AfterDrainingAndClearing_KeepsItsIndex()
    {
        // Draining a queue frees every handle. Clear on the now-empty queue must still forget them, so the
        // refilled queue numbers its handles from 0 and trims like one that has only grown: no hasher call.
        // Refilled with one element fewer, it would otherwise keep a free handle and rebuild the index.
        var pq = new IndexedPriorityQueue<int, int, ArmableIntHasher>();
        for (int i = 0; i < 100; i++)
            pq.Enqueue(i, (i * 37) % 101);
        while (pq.Count > 0)
            pq.Dequeue();

        pq.Clear();

        var model = new Dictionary<int, int>();
        for (int i = 0; i < 99; i++)
        {
            pq.Enqueue(1000 + i, (i * 53) % 97);
            model[1000 + i] = (i * 53) % 97;
        }

        Assert.Equal(128, pq.Capacity);

        HasherCountdown.Arm(int.MaxValue);
        int calls;
        try
        {
            pq.TrimExcess();
        }
        finally
        {
            calls = HasherCountdown.Disarm();
        }

        Assert.Equal(0, calls);
        Assert.Equal(99, pq.Capacity);

        foreach (var (element, priority) in model)
            Assert.Equal(priority, pq.GetPriority(element));

        int last = int.MinValue;
        while (pq.TryDequeue(out int element, out int priority))
        {
            Assert.True(priority >= last);
            Assert.True(model.Remove(element, out int expected));
            Assert.Equal(expected, priority);
            last = priority;
        }

        Assert.Empty(model);
    }

    [Fact]
    public void Constructor_NegativeCapacity_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new IndexedPriorityQueue<int, int, Int32WangHasher>(-1));
    }

    [Fact]
    public void SeedingConstructor_LoadsAllPairs_LastPriorityWinsOnDuplicate()
    {
        var items = new[]
        {
            new KeyValuePair<int, int>(1, 100),
            new KeyValuePair<int, int>(2, 50),
            new KeyValuePair<int, int>(1, 1), // duplicate key: last priority wins
        };

        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>(items);

        Assert.Equal(2, pq.Count);
        Assert.Equal(1, pq.GetPriority(1));
        Assert.Equal(1, pq.Peek()); // element 1 with the winning priority 1 is the min
    }

    [Fact]
    public void SeedingConstructor_NullItems_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => new IndexedPriorityQueue<int, int, Int32WangHasher>((IEnumerable<KeyValuePair<int, int>>)null!));
    }

    [Fact]
    public void DefaultOrNullElement_IsHandled()
    {
        // Reference-type element: the null element must route through the dogfooded index like any other.
        var pq = new IndexedPriorityQueue<string, int, DefaultHasher<string>>();
        pq.Enqueue(null!, 5);
        pq.Enqueue("a", 10);
        pq.Enqueue("b", 1);

        Assert.True(pq.Contains(null!));
        Assert.Equal(3, pq.Count);
        Assert.Equal(5, pq.GetPriority(null!));

        pq.Update(null!, 0); // the null element becomes the min
        Assert.Null(pq.Peek());
        Assert.Null(pq.Dequeue());

        Assert.True(pq.Remove("a", out int ap));
        Assert.Equal(10, ap);
        Assert.Equal("b", pq.Dequeue());
    }

    [Fact]
    public void DijkstraStyleRelaxation_ProducesShortestFirstOrder()
    {
        // Frontier seeded at "infinity", then relaxed (decrease-key) as shorter paths are found — the
        // canonical addressable-heap workload the BCL PriorityQueue cannot express without lazy deletion.
        var pq = NewIntQueue();
        for (int v = 0; v < 5; v++)
            pq.Enqueue(v, int.MaxValue);

        pq.Update(0, 0);   // source
        pq.Update(3, 2);
        pq.Update(1, 4);
        pq.Update(3, 1);   // a shorter path to 3 is found (second decrease-key)
        pq.Update(2, 3);

        Assert.Equal(0, pq.Dequeue()); // dist 0
        Assert.Equal(3, pq.Dequeue()); // dist 1
        Assert.Equal(2, pq.Dequeue()); // dist 3
        Assert.Equal(1, pq.Dequeue()); // dist 4
        Assert.Equal(4, pq.Dequeue()); // dist int.MaxValue (unreached)
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void RemovedReferences_AreNotRetained_ByTheBackingArrays(int count)
    {
        var pq = new IndexedPriorityQueue<object, object, DefaultHasher<object>>(
            Comparer<object>.Create((_, _) => 0));
        WeakReference[] removed = EnqueueThenDrain(pq, count);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(removed, reference => Assert.False(reference.IsAlive));
        Assert.Equal(0, pq.Count);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference[] EnqueueThenDrain(
        IndexedPriorityQueue<object, object, DefaultHasher<object>> pq, int count)
    {
        var references = new List<WeakReference>();
        for (int i = 0; i < count; i++)
        {
            object element = new();
            object priority = new();
            pq.Enqueue(element, priority);
            references.Add(new WeakReference(element));
            references.Add(new WeakReference(priority));
        }

        while (pq.TryDequeue(out _, out _))
        {
        }

        return references.ToArray();
    }
}
