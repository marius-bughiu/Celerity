using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// An element whose <c>GetHashCode</c> or <c>Equals</c> modifies the
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> that is calling it breaks the queue's rules, but it
/// must not corrupt the queue, or make it write outside its index: an entry the call found before belongs to a table
/// that may have been replaced with a smaller one since (#729). The call throws and makes no change of its own.
/// </summary>
public class IndexedPriorityQueueMeddlingElementTests
{
    // When armed, runs an action once, during the Nth call of GetHashCode or of Equals from then on.
    private static int s_remaining;
    private static bool s_inEquals;
    private static Action? s_action;

    private static void Arm(bool inEquals, int n, Action action) => (s_inEquals, s_remaining, s_action) = (inEquals, n, action);

    // Returns whether the action ran.
    private static bool Disarm()
    {
        bool ran = s_remaining == 0;
        s_remaining = 0;
        return ran;
    }

    private static void Tick(bool inEquals)
    {
        if (inEquals == s_inEquals && s_remaining > 0 && --s_remaining == 0)
            s_action!();
    }

    private interface IIdentified
    {
        int Id { get; }
    }

    private sealed class Element(int id, int hash) : IEquatable<Element>, IIdentified
    {
        public int Id => id;

        public bool Equals(Element? other)
        {
            Tick(inEquals: true);
            return other is not null && other.Id == Id;
        }

        public override bool Equals(object? obj) => Equals(obj as Element);

        public override int GetHashCode()
        {
            Tick(inEquals: false);
            return hash;
        }
    }

    // The index also asks a value's Equals whether a slot is vacant. Element 0 is default(Value), which the index keeps
    // out of its table.
    private readonly struct Value(int id, int hash) : IEquatable<Value>, IIdentified
    {
        private readonly int _hash = hash;

        public int Id => id;

        public bool Equals(Value other)
        {
            Tick(inEquals: true);
            return other.Id == Id;
        }

        public override bool Equals(object? obj) => obj is Value other && Equals(other);

        public override int GetHashCode()
        {
            Tick(inEquals: false);
            return _hash;
        }
    }

    public enum Call
    {
        TryEnqueue,
        EnqueueOrUpdateNew,
        EnqueueOrUpdateQueued,
        Update,
        TryUpdate,
        Remove,
        RemoveLastInTheHeap,
        Dequeue,
        TryDequeue,
        Contains,
        GetPriority,
        TryGetPriority,
        TrimExcess,
        EnsureCapacity,
    }

    public static TheoryData<Call, bool, bool> LookupCases()
    {
        var cases = new TheoryData<Call, bool, bool>();
        foreach (Call call in Enum.GetValues<Call>().Where(c => c is not (Call.TrimExcess or Call.EnsureCapacity)))
        {
            foreach (bool inEquals in new[] { false, true })
            {
                cases.Add(call, inEquals, false);
                cases.Add(call, inEquals, true);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(LookupCases))]
    public void ElementThatTrimsTheQueue_WhileItIsLookedUp_MakesTheCallThrow(Call call, bool inEquals, bool withFreeHandle)
    {
        // The index has 4,096 slots and the elements hash far into them, so a trim leaves the entry that the lookup is
        // about to return far outside the new table. With a free handle the trim builds a new index; without one it
        // shrinks the index in place.
        var queue = new IndexedPriorityQueue<Element, int, DefaultHasher<Element>>(3000);
        for (int i = 1; i <= 6; i++)
            queue.Enqueue(new Element(i, i * 600), i * 10);
        if (withFreeHandle)
        {
            queue.Enqueue(new Element(7, 7), 1);
            Assert.Equal(7, queue.Dequeue().Id);
        }

        // A new element shares a queued one's hash, so that the lookup compares the two. Element 6 is last in the heap,
        // where a removal has nothing to move and so nothing to plan.
        int id = call == Call.RemoveLastInTheHeap ? 6 : 5;
        bool isNew = call is Call.TryEnqueue or Call.EnqueueOrUpdateNew;
        var element = new Element(isNew ? 99 : id, id * 600);
        Arm(inEquals, 1, queue.TrimExcess);

        var thrown = Assert.Throws<InvalidOperationException>(() => LookUp(queue, call, element));

        // An index that shrank in place must be noticed by the lookup itself: by the time the queue checks, it would
        // have read an entry past the end of the new table, and gone wrong or not depending on what lies there.
        // Contains reads no entry, and leaves a change that the hasher made to the queue.
        Assert.Contains(
            withFreeHandle || (call == Call.Contains && !inEquals) ? "The priority queue was modified" : "The collection was modified",
            thrown.Message);
        Assert.True(Disarm());
        Assert.Equal(6, queue.Capacity);
        Assert.False(queue.Contains(new Element(99, 5 * 600)));
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i * 10, queue.GetPriority(new Element(i, i * 600)));
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i, queue.Dequeue().Id);
    }

    // Makes a call that has to find this element in the index first.
    private static void LookUp(IndexedPriorityQueue<Element, int, DefaultHasher<Element>> queue, Call call, Element element)
    {
        switch (call)
        {
            case Call.TryEnqueue: queue.TryEnqueue(element, 5); break;
            case Call.EnqueueOrUpdateNew or Call.EnqueueOrUpdateQueued: queue.EnqueueOrUpdate(element, 5); break;
            case Call.Update: queue.Update(element, 5); break;
            case Call.TryUpdate: queue.TryUpdate(element, 5); break;
            case Call.Remove or Call.RemoveLastInTheHeap: queue.Remove(element); break;
            case Call.Dequeue: queue.Dequeue(); break;
            case Call.TryDequeue: queue.TryDequeue(out _, out _); break;
            case Call.Contains: queue.Contains(element); break;
            case Call.GetPriority: queue.GetPriority(element); break;
            default: queue.TryGetPriority(element, out _); break;
        }
    }

    [Theory]
    [InlineData(Call.TryEnqueue)]
    [InlineData(Call.EnqueueOrUpdateNew)]
    [InlineData(Call.EnqueueOrUpdateQueued)]
    [InlineData(Call.Update)]
    [InlineData(Call.TryUpdate)]
    [InlineData(Call.Remove)]
    [InlineData(Call.RemoveLastInTheHeap)]
    [InlineData(Call.Dequeue)]
    [InlineData(Call.TryDequeue)]
    [InlineData(Call.Contains)]
    [InlineData(Call.GetPriority)]
    [InlineData(Call.TryGetPriority)]
    public void ElementWhoseOwnRemovalFails_WhileItIsLookedUp_MakesTheCallThrow(Call call)
    {
        var queue = new IndexedPriorityQueue<Element, int, DefaultHasher<Element>>();
        for (int i = 1; i <= 3; i++)
            queue.Enqueue(new Element(i, 0), i);

        // The first Equals call, on element 1, tries to remove that element and fails at the third hash: after its own,
        // and that of element 2, which has taken its place in the index by then. A lookup that went on from there would
        // not come across element 2 any more. The queue has not changed, only its index has.
        Arm(inEquals: true, 1, () =>
        {
            Arm(inEquals: false, 3, () => throw new NotSupportedException());
            Assert.Throws<NotSupportedException>(() => queue.Remove(new Element(1, 0)));
        });
        bool isNew = call is Call.TryEnqueue or Call.EnqueueOrUpdateNew;
        var element = new Element(isNew ? 99 : call == Call.RemoveLastInTheHeap ? 3 : 2, 0);

        Assert.Throws<InvalidOperationException>(() => LookUp(queue, call, element));

        Assert.True(Disarm());
        Assert.False(queue.Contains(new Element(99, 0)));
        for (int i = 1; i <= 3; i++)
            Assert.Equal(i, queue.GetPriority(new Element(i, 0)));
        for (int i = 1; i <= 3; i++)
            Assert.Equal(i, queue.Dequeue().Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ElementThatTrimsTheIndex_WhileARemovalClosesItsGap_MakesTheCallThrow(bool inEquals)
    {
        // The arrays are full, so the trim changes only the index, and the index alone can tell. It has 16 slots until
        // the trim leaves it 8, and the elements sit in the upper half.
        var comparer = new RefusingComparer();
        var queue = new IndexedPriorityQueue<Value, int, DefaultHasher<Value>>(comparer);
        for (int i = 1; i <= 6; i++)
            queue.Enqueue(new Value(i, 9), i);
        queue.TrimExcess();
        comparer.Refuse = true;
        Assert.Throws<NotSupportedException>(() => queue.Enqueue(new Value(7, 9), 7));
        comparer.Refuse = false;

        // Removing element 3 hashes it, then each of the three behind it. Then it asks the vacant slot, last of all.
        Arm(inEquals, int.MaxValue, () => { });
        var twin = new IndexedPriorityQueue<Value, int, DefaultHasher<Value>>(64);
        for (int i = 1; i <= 6; i++)
            twin.Enqueue(new Value(i, 9), i);
        int before = s_remaining;
        Assert.True(twin.Remove(new Value(3, 9)));
        int last = before - s_remaining;

        Arm(inEquals, last, queue.TrimExcess);
        var thrown = Assert.Throws<InvalidOperationException>(() => queue.Remove(new Value(3, 9)));

        Assert.Contains("The collection was modified", thrown.Message);
        Assert.True(Disarm());
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i, queue.GetPriority(new Value(i, 9)));
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i, queue.Dequeue().Id);
        Assert.Equal(0, queue.Count);
    }

    private sealed class RefusingComparer : IComparer<int>
    {
        public bool Refuse { get; set; }

        public int Compare(int x, int y) => Refuse ? throw new NotSupportedException() : x.CompareTo(y);
    }

    public enum Shape
    {
        Roomy,
        Full,
        FullWithRoomInTheIndex,
        FreeHandles,
    }

    public enum Meddling
    {
        EnqueueAnother,
        EnqueueTheSame,
        UpdateAnother,
        RemoveAnother,
        RemoveTheSame,
        Dequeue,
        Clear,
        TrimExcess,
        EnsureCapacity,
        Read,
    }

    public static TheoryData<Call, Meddling> SweepCases()
    {
        var cases = new TheoryData<Call, Meddling>();
        foreach (Call call in Enum.GetValues<Call>())
        {
            foreach (Meddling meddling in Enum.GetValues<Meddling>())
                cases.Add(call, meddling);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(SweepCases))]
    public void ElementThatChangesTheQueue_AtAnyPoint_MakesTheCallThrow_AndLeavesOnlyItsOwnChange(Call call, Meddling meddling)
    {
        Sweep<Element?>(call, meddling, id => id == 0 ? null : new Element(id, id / 3));
        Sweep(call, meddling, id => id == 0 ? default : new Value(id, id / 3));
    }

    private static void Sweep<T>(Call call, Meddling meddling, Func<int, T> create) where T : IIdentified?
    {
        int threw = 0;
        foreach (Shape shape in Enum.GetValues<Shape>())
        {
            foreach (int count in new[] { 1, 2, 3, 6, 12 })
            {
                // The element the call is about: every one for a removal, whose gap closes differently for each.
                for (int id = 0; id < (call == Call.Remove ? count : Math.Min(count, 2)); id++)
                {
                    foreach (bool inEquals in new[] { false, true })
                    {
                        for (int n = 1; Meddle(call, meddling, create, shape, count, id, inEquals, n, ref threw); n++)
                        {
                        }
                    }
                }
            }
        }

        // A call goes ahead if nothing changed: after a read, or the removal of an element that is only being added.
        bool harmless = meddling == Meddling.Read
            || (meddling == Meddling.RemoveTheSame && call is Call.TryEnqueue or Call.EnqueueOrUpdateNew);
        Assert.Equal(harmless, threw == 0);
    }

    // Makes the call on a queue whose Nth hasher or Equals call meddles with it, and compares the queue with a twin that
    // was only meddled with, or also had the call if that was entitled to succeed. Returns whether the callback ran.
    private static bool Meddle<T>(
        Call call, Meddling meddling, Func<int, T> create, Shape shape, int count, int id, bool inEquals, int n, ref int threw)
        where T : IIdentified?
    {
        string context = $"{typeof(T).Name}, {shape}, {count} elements, about {id}, {(inEquals ? "Equals" : "hash")} call {n}";
        IndexedPriorityQueue<T, int, DefaultHasher<T>> queue = Build(create, shape, count);
        IndexedPriorityQueue<T, int, DefaultHasher<T>> twin = Build(create, shape, count);

        // The queued elements are 0 to count - 1, and a new one has the hash of some of them.
        const int NewId = 14;
        bool isNew = call is Call.TryEnqueue or Call.EnqueueOrUpdateNew;
        T element = create(isNew ? NewId : call == Call.RemoveLastInTheHeap ? queue.Last().Key?.Id ?? 0 : id);
        T another = create(count - 1);

        // Returns what the call returned.
        int Act(IndexedPriorityQueue<T, int, DefaultHasher<T>> q)
        {
            int priority = 0;
            switch (call)
            {
                case Call.TryEnqueue: return q.TryEnqueue(element, 5) ? 1 : 0;
                case Call.EnqueueOrUpdateNew or Call.EnqueueOrUpdateQueued: return q.EnqueueOrUpdate(element, 5) ? 1 : 0;
                case Call.Update: q.Update(element, 5); return 0;
                case Call.TryUpdate: return q.TryUpdate(element, 5) ? 1 : 0;
                case Call.Remove or Call.RemoveLastInTheHeap: return q.Remove(element) ? 1 : 0;
                case Call.Dequeue: return q.Dequeue()?.Id ?? 0;
                case Call.TryDequeue: return q.TryDequeue(out T dequeued, out priority) ? priority * 100 + (dequeued?.Id ?? 0) : -1;
                case Call.Contains: return q.Contains(element) ? 1 : 0;
                case Call.GetPriority: return q.GetPriority(element);
                case Call.TryGetPriority: return q.TryGetPriority(element, out priority) ? priority : -1;
                case Call.TrimExcess: q.TrimExcess(); return q.Capacity;
                default: return q.EnsureCapacity(q.Capacity * 2 + 1);
            }
        }

        void Interfere(IndexedPriorityQueue<T, int, DefaultHasher<T>> q)
        {
            switch (meddling)
            {
                case Meddling.EnqueueAnother: q.Enqueue(create(NewId + 1), 7); break;
                case Meddling.EnqueueTheSame: q.EnqueueOrUpdate(element, 7); break;
                case Meddling.UpdateAnother: q.Update(another, -1); break;
                case Meddling.RemoveAnother: q.Remove(another); break;
                case Meddling.RemoveTheSame: q.Remove(element); break;
                case Meddling.Dequeue: q.Dequeue(); break;
                case Meddling.Clear: q.Clear(); break;
                case Meddling.TrimExcess: q.TrimExcess(); break;
                case Meddling.EnsureCapacity: q.EnsureCapacity(q.Capacity + 1); break;
                default: q.TryPeek(out _, out _); q.TryGetPriority(element, out _); break;
            }
        }

        Arm(inEquals, n, () => Interfere(queue));
        int result = 0;
        bool refused = false;
        try
        {
            result = Act(queue);
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }

        bool ran = Disarm();
        bool changed = false;
        if (ran)
        {
            IndexedPriorityQueue<T, int, DefaultHasher<T>>.Enumerator live = twin.GetEnumerator();
            Interfere(twin);
            try
            {
                live.MoveNext();
            }
            catch (InvalidOperationException)
            {
                changed = true;
            }
        }

        // Trimming a queue whose arrays are full can shrink its index, which no enumerator shows. The call may notice.
        bool mayRefuse = changed || (ran && meddling == Meddling.TrimExcess && shape == Shape.FullWithRoomInTheIndex);
        Assert.True(refused ? mayRefuse : !changed, $"{context}: {(refused ? "threw" : "completed")}");
        if (refused)
            threw++;
        else
            Assert.True(Act(twin) == result, $"{context}: returned {result}");

        AssertSame(create, queue, twin, NewId + 2, context);
        return ran;
    }

    private static IndexedPriorityQueue<T, int, DefaultHasher<T>> Build<T>(Func<int, T> create, Shape shape, int count)
    {
        var comparer = new RefusingComparer();
        var queue = new IndexedPriorityQueue<T, int, DefaultHasher<T>>(shape == Shape.Roomy ? 64 : 0, comparer);

        // Two elements come and go for the free handles, one of them before the others, so that they hold the others.
        if (shape == Shape.FreeHandles)
            queue.Enqueue(create(20), 0);
        for (int id = 0; id < count; id++)
            queue.Enqueue(create(id), (id * 7 + 3) % 11);
        if (shape == Shape.FreeHandles)
        {
            queue.Enqueue(create(21), 0);
            queue.Remove(create(20));
            queue.Remove(create(21));
        }

        // An enqueue the comparer refuses grows an index with no room left, and nothing else.
        if (shape is Shape.Full or Shape.FullWithRoomInTheIndex)
            queue.TrimExcess();
        if (shape == Shape.FullWithRoomInTheIndex)
        {
            comparer.Refuse = true;
            Assert.Throws<NotSupportedException>(() => queue.Enqueue(create(22), 0));
            comparer.Refuse = false;
        }

        return queue;
    }

    private static void AssertSame<T>(
        Func<int, T> create,
        IndexedPriorityQueue<T, int, DefaultHasher<T>> queue,
        IndexedPriorityQueue<T, int, DefaultHasher<T>> twin,
        int ids,
        string context)
        where T : IIdentified?
    {
        (int Id, int Priority)[] entries = queue.Select(e => (e.Key?.Id ?? 0, e.Value)).ToArray();
        (int Id, int Priority)[] expected = twin.Select(e => (e.Key?.Id ?? 0, e.Value)).ToArray();
        Assert.True(entries.SequenceEqual(expected), $"{context}: {string.Join(' ', entries)}, not {string.Join(' ', expected)}");
        Assert.True(queue.Count == expected.Length && queue.Capacity == twin.Capacity, $"{context}: count or capacity");
        for (int id = 0; id < ids; id++)
        {
            bool queued = queue.TryGetPriority(create(id), out int priority);
            bool expectedToBe = twin.TryGetPriority(create(id), out int expectedPriority);
            Assert.True(queued == expectedToBe && priority == expectedPriority, $"{context}: priority of {id}");
        }

        // Both must also go on working alike: this enqueue takes a handle, and draining frees them all.
        Assert.True(queue.TryEnqueue(create(30), 4) && twin.TryEnqueue(create(30), 4), $"{context}: enqueue");
        int last = int.MinValue;
        while (twin.TryDequeue(out T expectedElement, out int expectedPriority))
        {
            Assert.True(
                queue.TryDequeue(out T element, out int priority) && priority == expectedPriority && priority >= last
                    && (element?.Id ?? 0) == (expectedElement?.Id ?? 0),
                $"{context}: dequeued {element?.Id ?? 0} at {priority}, not {expectedElement?.Id ?? 0} at {expectedPriority}");
            last = priority;
        }

        Assert.True(queue.Count == 0 && !queue.Contains(create(30)), $"{context}: not drained");
    }

    private sealed class ElementWithSettableHash
    {
        public int Hash;

        public override int GetHashCode() => Hash;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void Dequeue_StillReturnsTheRoot_WhenItsHashChangedWhileItWasQueued(int count)
    {
        // The index can no longer find it. That must not make the queue give up on it, nor drop another entry instead,
        // such as the one with handle 0, which goes to the first element enqueued.
        var queue = new IndexedPriorityQueue<ElementWithSettableHash?, int, DefaultHasher<ElementWithSettableHash?>>();
        var elements = new ElementWithSettableHash[count];
        queue.Enqueue(null, count);
        for (int i = 0; i < count; i++)
        {
            elements[i] = new ElementWithSettableHash { Hash = i + 1 };
            queue.Enqueue(elements[i], i);
        }

        elements[0].Hash = 1000;

        Assert.Same(elements[0], queue.Dequeue());
        Assert.Equal(count, queue.Count);

        // The next element takes over the handle that this freed, and must not share it.
        var next = new ElementWithSettableHash { Hash = 500 };
        queue.Enqueue(next, -1);
        Assert.Equal(-1, queue.GetPriority(next));
        Assert.Equal(count, queue.GetPriority(null));
        Assert.Same(next, queue.Dequeue());
        for (int i = 1; i < count; i++)
        {
            Assert.Equal(i, queue.GetPriority(elements[i]));
            Assert.Same(elements[i], queue.Dequeue());
        }

        Assert.Null(queue.Dequeue());
    }
}
