using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// Pins the two "cold" halves of the mutation-tracking contract that the rest of the suite exercises only
/// from their happy side: the version check inside <c>Enumerator.Reset()</c>, and the early-out /
/// reference-clearing arms of <c>Clear()</c>, <c>TrimExcess()</c> and the removal path.
///
/// <para>
/// <b>Why <c>Reset()</c> specifically.</b> Every enumerator in the family snapshots the collection's
/// <c>_version</c> at construction and re-checks it on <i>both</i> <c>MoveNext()</c> and <c>Reset()</c>.
/// The <c>MoveNext()</c> guard is hit constantly — every <c>foreach</c> in the suite runs it on the
/// "unmodified" side, and the dedicated enumeration test classes run it on the throwing side. The
/// <c>Reset()</c> guard is not: <c>Reset()</c> is only reachable through the explicit struct method or the
/// boxed <see cref="System.Collections.IEnumerator"/> surface, and no existing test resets an enumerator
/// that has been invalidated. That leaves the throw unproven, which matters because <c>Reset()</c> rewinds
/// the enumerator's cursor to a position derived from state the mutation may have invalidated (a shrunk
/// element array, a rebuilt free-node list, a reallocated heap). These tests assert the documented
/// <see cref="InvalidOperationException"/> — carrying the type's own diagnostic message, so a copy/paste
/// slip between collections is caught — and, for <see cref="FenwickTree{T}"/>, assert the deliberate
/// <i>exception</i> to the rule: a zero delta changes nothing observable, so by design it does not bump the
/// version and must leave live enumerators usable. <see cref="SegmentTree{T, TMonoid}"/> deliberately has no
/// such exception (its fold carries no equality contract), so its companion test pins the weaker guarantee
/// that survives: pure queries are not mutations.
/// </para>
///
/// <para>
/// <b>Why these <c>Clear()</c> / capacity paths.</b> Each of these collections short-circuits a
/// <c>Clear()</c> on an already-empty instance, and the short-circuit is not merely an optimization: taking
/// it means the version is <i>not</i> bumped, so a live enumerator survives. That is the observable
/// difference pinned here (a redundant bump would be a silent behavioural regression for callers who clear
/// defensively). The same reasoning covers
/// <see cref="IndexedPriorityQueue{TElement, TPriority, THasher}.TrimExcess"/> when the backing arrays are
/// already exactly sized. The remaining arms are the
/// <c>RuntimeHelpers.IsReferenceOrContainsReferences&lt;T&gt;()</c> guards that null out vacated slots so a
/// removed element or priority is not pinned by the retained arrays; they only execute for reference-typed
/// instantiations, so each is driven through a <c>string</c>-parameterized collection. Pinning them keeps
/// the storage-retaining <c>Clear()</c> from quietly turning into a memory leak.
/// </para>
/// </summary>
public class EnumeratorInvalidationAndClearCoverageTests
{
    // ---- Target A: Reset() version checks ----------------------------------------------------------

    [Fact]
    public void BitSetEnumeratorReset_ShouldThrowInvalidOperationException_WhenSetModified()
    {
        var bits = new BitSet(8);
        var enumerator = bits.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        bits.Set(3, true);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        // The same guard on the advance path, from a freshly created (and then invalidated) enumerator.
        var second = bits.GetEnumerator();
        bits.Flip(0);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void DisjointSetEnumeratorReset_ShouldThrowInvalidOperationException_WhenSetModified()
    {
        var ds = new DisjointSet<int>();
        ds.Add(1);
        ds.Add(2);

        var enumerator = ds.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        ds.Union(1, 2);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The disjoint-set was modified during enumeration.", ex.Message);

        var second = ds.GetEnumerator();
        ds.Add(3);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void FenwickTreeEnumeratorReset_ShouldThrowInvalidOperationException_WhenTreeModified()
    {
        var tree = new FenwickTree<int>(4);
        tree.Add(0, 5);

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        tree.Add(1, 7);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The Fenwick tree was modified during enumeration.", ex.Message);

        var second = tree.GetEnumerator();
        tree[2] = 9;
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void SegmentTreeEnumeratorReset_ShouldThrowInvalidOperationException_WhenTreeModified()
    {
        var tree = new SegmentTree<int, MinMonoid<int>>(4);
        tree[0] = 5;

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        tree.Combine(1, 7);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The segment tree was modified during enumeration.", ex.Message);

        var second = tree.GetEnumerator();
        tree[2] = 9;
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void AggregatingQueueEnumeratorReset_ShouldThrowInvalidOperationException_WhenQueueModified()
    {
        var queue = new AggregatingQueue<int, MaxMonoid<int>>(new[] { 5, 7 });

        var enumerator = queue.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        queue.Enqueue(9);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The queue was modified during enumeration.", ex.Message);

        // A dequeue is a mutation too, including the one that rebuilds the front from the back.
        var second = queue.GetEnumerator();
        queue.Dequeue();
        Assert.Throws<InvalidOperationException>(() => second.Reset());
    }

    [Fact]
    public void SegmentTreeEnumeratorReset_ShouldRewindWithoutThrowing_WhenTreeWasNotModified()
    {
        // The counterpart to the FenwickTree case below, and deliberately weaker: the segment tree has no
        // no-op detection to lean on (IMonoid<T> carries no equality contract), so the only mutation-free
        // window is one with no mutation in it at all. Queries must not close it.
        var tree = new SegmentTree<int, MinMonoid<int>>(new[] { 4, 6, 1 });

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        _ = tree.Query(0, 3);
        _ = tree.Aggregate;
        _ = tree[1];

        enumerator.Reset();

        var values = new List<int>();
        while (enumerator.MoveNext())
            values.Add(enumerator.Current);

        Assert.Equal(new[] { 4, 6, 1 }, values);
    }

    [Fact]
    public void LazySegmentTreeEnumeratorReset_ShouldThrowInvalidOperationException_WhenTreeModified()
    {
        var tree = new LazySegmentTree<int, int, MinMonoid<int>, MinMaxAddAction<int>>(new[] { 4, 6, 1, 3 });

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        tree.Apply(1, 3, 7);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The lazy segment tree was modified during enumeration.", ex.Message);

        var second = tree.GetEnumerator();
        tree[2] = 9;
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void LazySegmentTreeEnumeratorReset_ShouldRewindWithoutThrowing_WhenOnlyReadsRan()
    {
        // Reads push pending updates down — they write to the tree's arrays — but change no logical value, so
        // they must not close the mutation-free window an enumerator relies on.
        var tree = new LazySegmentTree<int, int, MinMonoid<int>, MinMaxAddAction<int>>(new[] { 4, 6, 1 });
        tree.Apply(0, 3, 10);

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        _ = tree.Query(1, 2);
        _ = tree.Aggregate;
        _ = tree[2];

        enumerator.Reset();

        var values = new List<int>();
        while (enumerator.MoveNext())
            values.Add(enumerator.Current);

        Assert.Equal(new[] { 14, 16, 11 }, values);
    }

    [Fact]
    public void FenwickTreeEnumeratorReset_ShouldRewindWithoutThrowing_WhenMutationWasZeroDelta()
    {
        // A zero delta (and an indexer assignment of the value already stored) leaves every cell
        // untouched, so by design it does not bump the version and must not invalidate enumerators.
        var tree = new FenwickTree<int>(3);
        tree.Add(0, 4);
        tree.Add(1, 6);

        var enumerator = tree.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        tree.Add(2, 0);
        tree[0] = 4;

        enumerator.Reset();

        var values = new List<int>();
        while (enumerator.MoveNext())
            values.Add(enumerator.Current);

        Assert.Equal(new[] { 4, 6, 0 }, values);
    }

    [Fact]
    public void IndexedPriorityQueueEnumeratorReset_ShouldThrowInvalidOperationException_WhenQueueModified()
    {
        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>();
        pq.Enqueue(1, 10);
        pq.Enqueue(2, 20);

        var enumerator = pq.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        pq.Update(1, 30);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The priority queue was modified during enumeration.", ex.Message);

        var second = pq.GetEnumerator();
        pq.Dequeue();
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void MinMaxHeapEnumeratorReset_ShouldThrowInvalidOperationException_WhenHeapModified()
    {
        var heap = new MinMaxHeap<int, int>();
        heap.Enqueue(1, 10);
        heap.Enqueue(2, 20);

        var enumerator = heap.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        heap.EnqueueDequeueMax(3, 15);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The heap was modified during enumeration.", ex.Message);

        var second = heap.GetEnumerator();
        heap.DequeueMax();
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void RadixHeapEnumeratorReset_ShouldThrowInvalidOperationException_WhenHeapModified()
    {
        var heap = new RadixHeap<int>();
        heap.Enqueue(1, 10);
        heap.Enqueue(2, 20);

        var enumerator = heap.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        heap.Enqueue(3, 15);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("The heap was modified during enumeration.", ex.Message);

        var second = heap.GetEnumerator();
        heap.Dequeue();
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void SlotMapEnumeratorReset_ShouldThrowInvalidOperationException_WhenMapModified()
    {
        var map = new SlotMap<int>();
        map.Add(1);
        SlotKey key = map.Add(2);

        var enumerator = map.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        map.Remove(key);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = map.GetEnumerator();
        map.Add(3);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void BitPackedArrayEnumeratorReset_ShouldThrowInvalidOperationException_WhenArrayModified()
    {
        var packed = new BitPackedArray(new ulong[] { 1, 2 }, 4);

        var enumerator = packed.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        packed[1] = 3;

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = packed.GetEnumerator();
        packed.Clear();
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void HierarchicalBitSetEnumeratorReset_ShouldThrowInvalidOperationException_WhenSetModified()
    {
        var set = new HierarchicalBitSet(100, new[] { 1, 2 });

        var enumerator = set.EnumerateRange(0, 100).GetEnumerator();
        Assert.True(enumerator.MoveNext());

        set.Remove(2);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = set.GetEnumerator();
        set.Add(3);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void SpatialGridEnumeratorReset_ShouldThrowInvalidOperationException_WhenGridModified()
    {
        var grid = new SpatialGrid<int>(0, 0, 10, 10, 1);
        grid.Add(1, 1, 1);
        grid.Add(2, 2, 2);

        var enumerator = grid.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        grid.Add(3, 3, 3);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = grid.GetEnumerator();
        grid.Add(4, 4, 4);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    /// <summary>
    /// The grid's own deliberate exception to the rule, and the reason it needs pinning next to
    /// <see cref="FenwickTree{T}"/>'s: a <c>Move</c> relocates a point but changes neither the set of entries
    /// nor the slot each one occupies, so the sequence an enumerator is walking is untouched and invalidating
    /// would be gratuitous. This is the mutation the type exists for, so the guarantee is load-bearing rather
    /// than incidental.
    /// </summary>
    [Fact]
    public void TimerWheelEnumeratorReset_ShouldThrowInvalidOperationException_WhenWheelModified()
    {
        var wheel = new TimerWheel<int>(4, 2);
        wheel.Schedule(1, 1);
        wheel.Schedule(2, 2);

        var enumerator = wheel.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        wheel.Schedule(3, 3);

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = wheel.GetEnumerator();
        wheel.Schedule(3, 4);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void RopeEnumeratorReset_ShouldThrowInvalidOperationException_WhenRopeModified()
    {
        var rope = new Rope("abcdefghij", Rope.MinChunkSize);

        Rope.Enumerator enumerator = rope.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        rope.Insert(3, "!");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        Rope.Enumerator second = rope.GetEnumerator();
        rope.Remove(0, 2);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    /// <summary>
    /// The rope's own deliberate exception to the rule, alongside <see cref="SpatialGrid{TValue}"/>'s
    /// <c>Move</c> and <see cref="TimerWheel{TValue}"/>'s empty advance: assigning through the indexer
    /// replaces one code unit inside one leaf. No leaf splits, no node is relinked and no chunk boundary
    /// moves, so the sequence an enumerator is walking is unchanged — the same call this library's
    /// dictionaries make when an indexer overwrites an existing key.
    /// </summary>
    [Fact]
    public void RopeIndexerSet_ShouldNotBumpTheVersion_BecauseTheSequenceIsUnchanged()
    {
        var rope = new Rope("abcdefghij", Rope.MinChunkSize);

        Rope.Enumerator enumerator = rope.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        rope[6] = 'Z';

        enumerator.Reset();
        Assert.True(enumerator.MoveNext());
        Assert.Equal('a', enumerator.Current);
        Assert.Equal("abcdefZhij", rope.ToString());
    }

    [Fact]
    public void BTreeListEnumeratorReset_ShouldThrowInvalidOperationException_WhenListModified()
    {
        var list = new BTreeList<int>(new[] { 1, 2, 3 });

        BTreeList<int>.Enumerator enumerator = list.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        list.Insert(1, 9);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        BTreeList<int>.Enumerator second = list.GetEnumerator();
        list.RemoveAt(0);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    /// <summary>
    /// The list's deliberate exception to the rule, the same one <see cref="Rope"/> and
    /// <see cref="Deque{T}"/> make: assigning through the indexer replaces one element inside one leaf and
    /// moves no leaf boundary, so the sequence an enumerator is walking keeps its shape.
    /// </summary>
    [Fact]
    public void BTreeListIndexerSet_ShouldNotBumpTheVersion_BecauseTheSequenceIsUnchanged()
    {
        var list = new BTreeList<int>(new[] { 1, 2, 3 });

        BTreeList<int>.Enumerator enumerator = list.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        list[2] = 30;

        enumerator.Reset();
        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current);
        Assert.Equal(new[] { 1, 2, 30 }, list);
    }

    [Fact]
    public void GapBufferEnumeratorReset_ShouldThrowInvalidOperationException_WhenBufferModified()
    {
        var buffer = new GapBuffer<int>(new[] { 1, 2, 3 });

        GapBuffer<int>.Enumerator enumerator = buffer.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        buffer.Insert(1, 9);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        GapBuffer<int>.Enumerator second = buffer.GetEnumerator();
        buffer.RemoveAt(0);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    /// <summary>
    /// The same deliberate exception <see cref="BTreeList{T}"/> makes: assigning through the indexer replaces
    /// one slot and moves neither the gap nor any element, so the sequence an enumerator is walking keeps its
    /// shape.
    /// </summary>
    [Fact]
    public void GapBufferIndexerSet_ShouldNotBumpTheVersion_BecauseTheSequenceIsUnchanged()
    {
        var buffer = new GapBuffer<int>(new[] { 1, 2, 3 });
        buffer.Insert(1, 5);
        buffer.RemoveAt(1); // gap in the middle

        GapBuffer<int>.Enumerator enumerator = buffer.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        buffer[2] = 30;

        enumerator.Reset();
        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current);
        Assert.Equal(new[] { 1, 2, 30 }, buffer);
    }

    [Fact]
    public void SegmentedListEnumeratorReset_ShouldThrowInvalidOperationException_WhenListModified()
    {
        var list = new SegmentedList<int>(new[] { 1, 2, 3 });

        SegmentedList<int>.Enumerator enumerator = list.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        list.Insert(1, 9);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        SegmentedList<int>.Enumerator second = list.GetEnumerator();
        list.RemoveAt(0);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    /// <summary>
    /// The same deliberate exception <see cref="BTreeList{T}"/> and <see cref="Deque{T}"/> make: assigning
    /// through the indexer stores into one slot of one segment and moves no segment boundary.
    /// </summary>
    [Fact]
    public void SegmentedListIndexerSet_ShouldNotBumpTheVersion_BecauseTheSequenceIsUnchanged()
    {
        var list = new SegmentedList<int>(new[] { 1, 2, 3 });

        SegmentedList<int>.Enumerator enumerator = list.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        list[2] = 30;

        enumerator.Reset();
        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, enumerator.Current);
        Assert.Equal(new[] { 1, 2, 30 }, list);
    }

    /// <summary>
    /// The wheel's own deliberate exception to the rule, alongside <see cref="SpatialGrid{TValue}"/>'s
    /// <c>Move</c>: an advance that fires nothing can still <i>relocate</i> timers, cascading a level-1 slot's
    /// contents down into level 0 as the clock reaches it, but it changes neither the set of pending timers
    /// nor the slot each one occupies. The sequence an enumerator is walking is therefore untouched, and this
    /// is the mutation the type exists for, so the guarantee is load-bearing rather than incidental.
    /// </summary>
    [Fact]
    public void TimerWheelAdvance_ShouldNotBumpTheVersion_WhenItFiresNothing()
    {
        var wheel = new TimerWheel<int>(4, 2);
        wheel.Schedule(9, 1);
        wheel.Schedule(11, 2);

        var enumerator = wheel.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        Assert.Equal(0, wheel.Advance(8, new List<int>()));

        enumerator.Reset();

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(2, seen);
    }

    [Fact]
    public void SpatialGridMove_ShouldNotBumpTheVersion_BecauseTheSequenceIsUnchanged()
    {
        var grid = new SpatialGrid<int>(0, 0, 10, 10, 1);
        var handle = grid.Add(1, 1, 1);
        grid.Add(2, 2, 2);

        var enumerator = grid.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        grid.Move(handle, 9, 9);

        enumerator.Reset();

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(2, seen);
    }

    [Fact]
    public void LruCacheEnumeratorReset_ShouldThrowInvalidOperationException_WhenCacheModified()
    {
        var cache = new LruCache<int, string, Int32WangHasher>(4);
        cache.Add(1, "a");
        cache.Add(2, "b");

        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        cache.AddOrUpdate(3, "c");

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = cache.GetEnumerator();
        cache.Remove(1);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void LfuCacheEnumeratorReset_ShouldThrowInvalidOperationException_WhenCacheModified()
    {
        var cache = new LfuCache<int, string, Int32WangHasher>(4);
        cache.Add(1, "a");
        cache.Add(2, "b");

        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        cache.AddOrUpdate(3, "c");

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        // Unlike LruCache, every successful read increments the frequency and invalidates, even when
        // its bucket is relabelled in place. There is no already-at-the-front exemption.
        var second = cache.GetEnumerator();
        Assert.True(cache.TryGet(1, out _));
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    // ---- Target B: Clear() / capacity early-outs and reference-clearing arms ------------------------

    [Fact]
    public void DisjointSetClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var ds = new DisjointSet<int>();
        var enumerator = ds.GetEnumerator();

        ds.Clear();

        Assert.Equal(0, ds.Count);
        Assert.Equal(0, ds.SetCount);

        // The early-out must not bump the version: the live enumerator still runs to completion.
        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        // ...and the set is still fully usable afterwards.
        Assert.True(ds.Add(7));
        Assert.Equal(1, ds.Count);
        Assert.Equal(7, ds.Find(7));
    }

    [Fact]
    public void DisjointSetClear_ShouldReleaseElementsAndResetPartition_WhenElementsAreReferenceTyped()
    {
        var ds = new DisjointSet<string>();
        ds.Union("a", "b");
        ds.Add("c");
        Assert.Equal(3, ds.Count);
        Assert.Equal(2, ds.SetCount);

        int capacityBefore = ds.Capacity;
        ds.Clear();

        Assert.Equal(0, ds.Count);
        Assert.Equal(0, ds.SetCount);
        Assert.False(ds.Contains("a"));
        Assert.False(ds.Contains("c"));
        Assert.Empty(ds.GetComponents());
        Assert.Empty(ds);

        // Storage is retained, and the cleared elements are genuinely gone rather than shadowed.
        Assert.Equal(capacityBefore, ds.Capacity);
        Assert.True(ds.Add("a"));
        Assert.Equal(1, ds.ComponentSize("a"));
        Assert.False(ds.Connected("a", "b"));
    }

    [Fact]
    public void MinHashLshIndexClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var index = new MinHashLshIndex<string, int, Int32WangHasher>(0.5);
        var enumerator = index.GetEnumerator();

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.False(enumerator.MoveNext());

        var sketch = new MinHashSketch<int, Int32WangHasher>(new[] { 1, 2, 3 });
        index.Add("a", sketch);
        Assert.Equal(new[] { "a" }, index.Query(sketch));
    }

    [Fact]
    public void MinHashLshIndexClear_ShouldReleaseKeys_WhenKeysAreReferenceTyped()
    {
        var index = new MinHashLshIndex<string, int, Int32WangHasher>(0.5);
        var sketch = new MinHashSketch<int, Int32WangHasher>(new[] { 1, 2, 3 });
        index.Add("a", sketch);
        index.Add("b", new MinHashSketch<int, Int32WangHasher>(new[] { 4, 5, 6 }));

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.False(index.ContainsKey("a"));
        Assert.Empty(index.Query(sketch));
        Assert.True(index.TryAdd("a", sketch));
    }

    [Fact]
    public void HnswIndexClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var index = new HnswIndex<string, CosineDistance>(3);
        var enumerator = index.GetEnumerator();

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.False(enumerator.MoveNext());

        index.Add(new float[] { 1, 0, 0 }, "a");
        Assert.Equal("a", Assert.Single(index.Search(new float[] { 1, 0, 0 }, 3)).Value);
    }

    [Fact]
    public void HnswIndexClear_ShouldReleaseValues_WhenValuesAreReferenceTyped()
    {
        var index = new HnswIndex<string, CosineDistance>(3);
        index.Add(new float[] { 1, 0, 0 }, "a");
        index.Add(new float[] { 0, 1, 0 }, "b");

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.Empty(index.Search(new float[] { 1, 0, 0 }, 3));
        Assert.Equal(0, index.Add(new float[] { 0, 0, 1 }, "c"));
    }

    [Fact]
    public void HammingIndexClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var index = new HammingIndex<string>(3);
        var enumerator = index.GetEnumerator();

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.False(enumerator.MoveNext());

        index.Add(0xABCDUL, "a");
        Assert.Equal("a", Assert.Single(index.GetWithin(0xABCDUL, 0)).Value);
    }

    [Fact]
    public void HammingIndexClear_ShouldReleaseValues_WhenValuesAreReferenceTyped()
    {
        var index = new HammingIndex<string>(3);
        index.Add(1, "a");
        index.Add(2, "b");

        index.Clear();

        Assert.Equal(0, index.Count);
        Assert.Empty(index);
        Assert.False(index.ContainsWithin(1, 3));
        index.Add(1, "c");
        Assert.Equal("c", Assert.Single(index).Value);
    }

    [Fact]
    public void LruCacheClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var cache = new LruCache<int, string, Int32WangHasher>(4);
        var enumerator = cache.GetEnumerator();

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(4, cache.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        cache.Add(1, "a");
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void LfuCacheClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var cache = new LfuCache<int, string, Int32WangHasher>(4);
        var enumerator = cache.GetEnumerator();

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(4, cache.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        cache.Add(1, "a");
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void SieveCacheEnumeratorReset_ShouldThrowInvalidOperationException_WhenCacheModified()
    {
        var cache = new SieveCache<int, string, Int32WangHasher>(4);
        cache.Add(1, "a");
        cache.Add(2, "b");

        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        cache.AddOrUpdate(3, "c");

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = cache.GetEnumerator();
        cache.Remove(1);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void SieveCacheClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var cache = new SieveCache<int, string, Int32WangHasher>(4);
        var enumerator = cache.GetEnumerator();

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(4, cache.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        cache.Add(1, "a");
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void TinyLfuCacheEnumeratorReset_ShouldThrowInvalidOperationException_WhenCacheModified()
    {
        var cache = new TinyLfuCache<int, string, Int32WangHasher>(4);
        cache.Add(1, "a");
        cache.Add(2, "b");

        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        cache.AddOrUpdate(3, "c");

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = cache.GetEnumerator();
        cache.Remove(1);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void TinyLfuCacheClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var cache = new TinyLfuCache<int, string, Int32WangHasher>(4);
        var enumerator = cache.GetEnumerator();

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(4, cache.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        cache.Add(1, "a");
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void TtlCacheEnumeratorReset_ShouldThrowInvalidOperationException_WhenCacheModified()
    {
        var cache = new TtlCache<int, string, Int32WangHasher>(4, TimeSpan.FromHours(1), new ManualTimeProvider());
        cache.Add(1, "a");
        cache.Add(2, "b");

        var enumerator = cache.GetEnumerator();
        Assert.True(enumerator.MoveNext());

        cache.AddOrUpdate(3, "c");

        var ex = Assert.Throws<InvalidOperationException>(() => enumerator.Reset());
        Assert.Contains("Collection was modified", ex.Message);

        var second = cache.GetEnumerator();
        cache.Remove(1);
        Assert.Throws<InvalidOperationException>(() => second.MoveNext());
    }

    [Fact]
    public void TtlCacheClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var cache = new TtlCache<int, string, Int32WangHasher>(4, TimeSpan.FromHours(1), new ManualTimeProvider());
        var enumerator = cache.GetEnumerator();

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.Equal(4, cache.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);

        cache.Add(1, "a");
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void TopKSketchClear_ShouldBeNoOp_WhenSketchNeverObservedAnything()
    {
        var sketch = new TopKSketch<int, Int32Murmur3Hasher>(8);

        sketch.Clear();

        Assert.Equal(0, sketch.Count);
        Assert.Equal(0, sketch.TotalCount);
        Assert.Equal(8, sketch.Capacity);
        Assert.Empty(sketch.GetTopK());

        // Still usable: the no-op must not have disturbed the monitor arrays or the element index.
        sketch.Add(42, 3);
        Assert.True(sketch.TryGetCount(42, out long count, out long error));
        Assert.Equal(3, count);
        Assert.Equal(0, error);
    }

    [Fact]
    public void TopKSketchClear_ShouldBeIdempotent_WhenCalledTwiceAfterAdds()
    {
        var sketch = new TopKSketch<int, Int32Murmur3Hasher>(4);
        for (int i = 0; i < 10; i++)
            sketch.Add(i % 3);

        Assert.Equal(3, sketch.Count);
        Assert.Equal(10, sketch.TotalCount);

        sketch.Clear();
        Assert.Equal(0, sketch.Count);
        Assert.Equal(0, sketch.TotalCount);

        // Second clear takes the already-empty early-out and must leave the same state.
        sketch.Clear();
        Assert.Equal(0, sketch.Count);
        Assert.Equal(0, sketch.TotalCount);
        Assert.Empty(sketch.GetTopK());
        Assert.False(sketch.TryGetCount(0, out long count, out long error));
        Assert.Equal(0, count);
        Assert.Equal(0, error);
    }

    [Fact]
    public void IndexedPriorityQueueClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>(4);
        pq.Enqueue(1, 10);
        pq.Dequeue();
        Assert.Equal(0, pq.Count);

        var enumerator = pq.GetEnumerator();
        pq.Clear();

        Assert.Equal(0, pq.Count);
        Assert.Equal(4, pq.Capacity);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);
    }

    [Fact]
    public void SpatialGridClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var grid = new SpatialGrid<int>(0, 0, 10, 10, 1, capacity: 4);
        var handle = grid.Add(1, 1, 1);
        grid.Remove(handle);
        Assert.Equal(0, grid.Count);

        var enumerator = grid.GetEnumerator();
        grid.Clear();

        Assert.Equal(0, grid.Count);

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(0, seen);
    }

    [Fact]
    public void SpatialGridClearAndRemove_ShouldReleaseThePayloads_WhenTheValueIsReferenceTyped()
    {
        var grid = new SpatialGrid<string>(0, 0, 10, 10, 1);
        var alpha = grid.Add(1, 1, "alpha");
        grid.Add(2, 2, "beta");
        grid.Add(3, 3, "gamma");

        // The removal arm of the reference-clearing guard.
        grid.Remove(alpha);
        Assert.Equal(2, grid.Count);
        Assert.False(grid.TryGetPoint(alpha, out SpatialPoint<string> vacated));
        Assert.Null(vacated.Value);

        // ...and the Clear() arm, which vacates every slot at once.
        grid.Clear();
        Assert.Equal(0, grid.Count);
        Assert.Empty(grid);

        // The storage is retained and reused, so a refilled grid still reads back correctly.
        var reused = grid.Add(4, 4, "delta");
        Assert.True(grid.TryGetPoint(reused, out SpatialPoint<string> point));
        Assert.Equal("delta", point.Value);
    }

    [Fact]
    public void IndexedPriorityQueueClear_ShouldReleaseElementsAndPriorities_WhenBothAreReferenceTyped()
    {
        var pq = new IndexedPriorityQueue<string, string, StringFnV1AHasher>();
        pq.Enqueue("alpha", "p2");
        pq.Enqueue("beta", "p1");
        pq.Enqueue("gamma", "p3");
        Assert.Equal(3, pq.Count);

        int capacityBefore = pq.Capacity;
        pq.Clear();

        Assert.Equal(0, pq.Count);
        Assert.Equal(capacityBefore, pq.Capacity);
        Assert.False(pq.Contains("alpha"));
        Assert.False(pq.TryGetPriority("beta", out string? priority));
        Assert.Null(priority);
        Assert.False(pq.TryPeek(out string? peeked, out string? peekedPriority));
        Assert.Null(peeked);
        Assert.Null(peekedPriority);
        Assert.Empty(pq);

        // The index was cleared too, so the same elements can be re-enqueued rather than rejected.
        pq.Enqueue("alpha", "p9");
        Assert.Equal("alpha", pq.Peek());
    }

    [Fact]
    public void IndexedPriorityQueueRemove_ShouldReleaseVacatedPriority_WhenPriorityIsReferenceTyped()
    {
        var pq = new IndexedPriorityQueue<string, string, StringFnV1AHasher>();
        pq.Enqueue("alpha", "p1");
        pq.Enqueue("beta", "p2");
        pq.Enqueue("gamma", "p3");

        // Removing the root moves the tail into slot 0 and clears the vacated tail slot.
        Assert.True(pq.Remove("alpha", out string? removedPriority));
        Assert.Equal("p1", removedPriority);
        Assert.Equal(2, pq.Count);
        Assert.False(pq.Contains("alpha"));
        Assert.Equal("beta", pq.Peek());

        // Removing the last remaining slot takes the "slot == last" arm of the same clearing path.
        Assert.True(pq.Remove("gamma"));
        Assert.True(pq.Remove("beta", out string? lastPriority));
        Assert.Equal("p2", lastPriority);
        Assert.Equal(0, pq.Count);
        Assert.False(pq.Remove("beta", out string? absent));
        Assert.Null(absent);
    }

    [Fact]
    public void IndexedPriorityQueueTrimExcess_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyExactlySized()
    {
        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>(4);
        for (int i = 0; i < 4; i++)
            pq.Enqueue(i, i);

        Assert.Equal(4, pq.Capacity);
        Assert.Equal(4, pq.Count);

        var enumerator = pq.GetEnumerator();
        pq.TrimExcess();

        Assert.Equal(4, pq.Capacity);
        Assert.Equal(4, pq.Count);

        // Nothing was reallocated, so the version must not have moved and the enumerator still drains.
        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(4, seen);
    }

    [Fact]
    public void IndexedPriorityQueueTrimExcess_ShouldBeNoOp_WhenQueueIsEmptyWithNoStorage()
    {
        var pq = new IndexedPriorityQueue<int, int, Int32WangHasher>();
        Assert.Equal(0, pq.Capacity);

        pq.TrimExcess();

        Assert.Equal(0, pq.Capacity);
        Assert.Equal(0, pq.Count);

        // The trimmed-to-nothing queue still grows normally on the next enqueue.
        pq.Enqueue(1, 1);
        Assert.Equal(1, pq.Count);
        Assert.Equal(1, pq.Peek());
    }

    [Fact]
    public void RadixHeapTrimExcess_ShouldBeNoOpAndKeepEnumeratorsValid_WhenEveryBucketIsExactlySized()
    {
        var heap = new RadixHeap<int>();

        // A fresh heap holds no storage, so TrimExcess has nothing to free.
        var fresh = heap.GetEnumerator();
        heap.TrimExcess();
        Assert.False(fresh.MoveNext());

        // Four entries exactly fill bucket 0's default array; every other bucket is still unallocated.
        for (int i = 0; i < 4; i++)
            heap.Enqueue(i, 0);

        var enumerator = heap.GetEnumerator();
        heap.TrimExcess();

        int seen = 0;
        while (enumerator.MoveNext())
            seen++;
        Assert.Equal(4, seen);
    }

    [Fact]
    public void RadixHeapClear_ShouldBeNoOpAndKeepEnumeratorsValid_WhenAlreadyEmpty()
    {
        var heap = new RadixHeap<string>();
        heap.Enqueue("a", 9);
        heap.Dequeue();
        Assert.Equal(9UL, heap.Floor);

        var enumerator = heap.GetEnumerator();
        heap.Clear();

        // The floor resets even though nothing was removed, and the version does not move.
        Assert.Equal(0UL, heap.Floor);
        Assert.False(enumerator.MoveNext());
    }
}
