using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// An element whose <c>GetHashCode</c> or <c>Equals</c> modifies the
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}"/> that is calling it breaks the queue's rules, but it
/// must not make the queue write outside its index: the lookup's entry belongs to a table that a trim replaces with a
/// smaller one (#729). A call that notices throws and makes no change of its own.
/// </summary>
public class IndexedPriorityQueueMeddlingElementTests
{
    // When armed, runs an action once, during the Nth call of GetHashCode or of Equals from then on.
    private sealed class Element(int id, int hash) : IEquatable<Element>
    {
        private static int s_remaining;
        private static bool s_inEquals;
        private static Action? s_action;

        public int Id => id;

        public static void Arm(bool inEquals, int n, Action action) => (s_inEquals, s_remaining, s_action) = (inEquals, n, action);

        // Returns whether the action ran.
        public static bool Disarm()
        {
            bool ran = s_remaining == 0;
            s_remaining = 0;
            return ran;
        }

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

        private static void Tick(bool inEquals)
        {
            if (inEquals == s_inEquals && s_remaining > 0 && --s_remaining == 0)
                s_action!();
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
    }

    public static TheoryData<Call, bool, bool> LookupCases()
    {
        var cases = new TheoryData<Call, bool, bool>();
        foreach (Call call in Enum.GetValues<Call>())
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
        Element.Arm(inEquals, 1, queue.TrimExcess);
        Action act = call switch
        {
            Call.TryEnqueue => () => queue.TryEnqueue(element, 5),
            Call.EnqueueOrUpdateNew or Call.EnqueueOrUpdateQueued => () => queue.EnqueueOrUpdate(element, 5),
            Call.Update => () => queue.Update(element, 5),
            Call.TryUpdate => () => queue.TryUpdate(element, 5),
            Call.Dequeue => () => queue.Dequeue(),
            Call.TryDequeue => () => queue.TryDequeue(out _, out _),
            _ => () => queue.Remove(element),
        };

        var thrown = Assert.Throws<InvalidOperationException>(act);

        // An index that shrank in place must be noticed by the lookup itself: by the time the queue checks, it would
        // have read an entry past the end of the new table, and gone wrong or not depending on what lies there.
        Assert.Contains(withFreeHandle ? "The priority queue was modified" : "The collection was modified", thrown.Message);
        Assert.True(Element.Disarm());
        Assert.Equal(6, queue.Capacity);
        Assert.False(queue.Contains(new Element(99, 5 * 600)));
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i * 10, queue.GetPriority(new Element(i, i * 600)));
        for (int i = 1; i <= 6; i++)
            Assert.Equal(i, queue.Dequeue().Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ElementThatChangesTheQueue_WhileARemovalClosesTheIndexGap_LeavesTheHeapInOrder(bool dequeue)
    {
        // Every element shares one hash, so dropping one from the index hashes the ones after it. The heap entry that
        // fills the gap was planned before that, so a change made there needs a new plan.
        int changed = 0;
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var queue = new IndexedPriorityQueue<Element, int, DefaultHasher<Element>>(64);
            var expected = new Dictionary<int, int>();
            int count = random.Next(4, 16);
            for (int i = 1; i <= count; i++)
            {
                expected[i] = random.Next(100);
                queue.Enqueue(new Element(i, 1), expected[i]);
            }

            int removed = dequeue ? queue.Peek().Id : random.Next(1, count + 1);
            int other = 1 + (removed + random.Next(count - 1)) % count;
            int priority = random.Next(100);
            bool enqueue = random.Next(2) == 0;

            // Both look the element up once, which hashes it once; every later call is for a neighbour.
            Element.Arm(inEquals: false, random.Next(2, 4), () =>
            {
                if (enqueue)
                    queue.Enqueue(new Element(50, 1), priority);
                else
                    queue.Update(new Element(other, 1), priority);
            });
            if (dequeue)
                Assert.Equal(removed, queue.Dequeue().Id);
            else
                Assert.True(queue.Remove(new Element(removed, 1)));

            expected.Remove(removed);
            if (Element.Disarm())
            {
                changed++;
                expected[enqueue ? 50 : other] = priority;
            }

            var drained = new List<KeyValuePair<int, int>>();
            while (queue.TryDequeue(out Element element, out int drainedPriority))
                drained.Add(new(element.Id, drainedPriority));
            Assert.Equal(expected.OrderBy(e => e.Key), drained.OrderBy(e => e.Key));
            Assert.Equal(drained.Select(e => e.Value).Order(), drained.Select(e => e.Value));
        }

        Assert.True(changed > 200, $"only {changed} removals were interfered with");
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
        // The index can no longer find it. That must not make the queue give up on it, nor drop another entry instead.
        var queue = new IndexedPriorityQueue<ElementWithSettableHash?, int, DefaultHasher<ElementWithSettableHash?>>();
        var elements = new ElementWithSettableHash[count];
        for (int i = 0; i < count; i++)
        {
            elements[i] = new ElementWithSettableHash { Hash = i + 1 };
            queue.Enqueue(elements[i], i);
        }

        queue.Enqueue(null, count);
        elements[0].Hash = 1000;

        Assert.Same(elements[0], queue.Dequeue());
        Assert.Equal(count, queue.Count);
        Assert.Equal(count, queue.GetPriority(null));
        for (int i = 1; i < count; i++)
        {
            Assert.Equal(i, queue.GetPriority(elements[i]));
            Assert.Same(elements[i], queue.Dequeue());
        }

        Assert.Null(queue.Dequeue());
    }
}
