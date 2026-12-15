using System.Collections;
using Celerity.Collections;
using Celerity.Hashing;

namespace Celerity.Tests.Collections;

/// <summary>
/// The cross-collection contract for <c>Clear()</c>: <b>a <c>Clear()</c> that removes nothing does not bump
/// the version</b>, so it leaves active enumerators valid, while a <c>Clear()</c> that actually empties a
/// populated collection still invalidates them.
///
/// <para>
/// This is one of the family-wide invariants the library holds itself to — the same reasoning behind
/// <see cref="FenwickTree{T}"/> documenting that a zero delta is a no-op, <c>BTreeDictionary</c> documenting
/// that a rejected duplicate <c>TryAdd</c> is a true no-op, and <c>LruCache</c> skipping the bump for a hit
/// on the already-MRU entry. A caller who clears defensively before reusing a collection should not have
/// their in-flight enumeration torn down by a call that changed nothing observable.
/// </para>
///
/// <para>
/// It was previously pinned only per-collection and only for a handful of types (see
/// <see cref="EnumeratorInvalidationAndClearCoverageTests"/>), which let <see cref="Deque{T}"/> ship as the
/// single count-based outlier: its version bump sat <i>outside</i> the guard that skipped the array clearing,
/// so clearing an already-empty deque invalidated every live enumerator. This class asserts the rule once per
/// collection so a future type — or a future edit to an existing one — cannot drift back out of the family
/// without failing a test.
/// </para>
///
/// <para>
/// <b>Deliberate exceptions.</b> <see cref="BitSet"/>, <see cref="BitPackedArray"/>, <see cref="FenwickTree{T}"/>
/// and <see cref="SegmentTree{T, TMonoid}"/> are fixed-length, so "already empty" means "every word / cell already
/// holds the neutral value" — establishing that costs a full scan, which is the same work as the unconditional
/// clear it would be trying to skip. All four therefore bump the version every time, they agree with each
/// other, and the four tests at the bottom pin that judgement so it reads as a decision rather than as the
/// same oversight. The probabilistic sketches (<c>BloomFilter</c>,
/// <c>CountMinSketch</c>, <c>CuckooFilter</c>, <c>HyperLogLog</c>, <c>SlidingHyperLogLog</c>, <c>MinHashSketch</c>, <c>ThetaSketch</c>, <c>TopKSketch</c>,
/// <c>InvertibleBloomFilter</c>) are out of scope
/// entirely: they track no version and expose no enumerator, so there is nothing for a redundant
/// <c>Clear()</c> to invalidate. The <b>build-once</b> types are out of scope one step further still —
/// <see cref="WaveletTree"/>, <see cref="SparseTable{T, TMonoid}"/>, <see cref="EliasFanoSequence"/>,
/// <see cref="FrozenSortedSet{T}"/>, <see cref="FrozenSortedMap{TKey, TValue}"/>, <see cref="IpPrefixTable{TValue}"/> and <see cref="AncestryIndex"/> are
/// immutable after construction, so
/// they expose no <c>Clear()</c> to be redundant and carry no version for one to bump; their enumerators
/// cannot be invalidated by anything and are pinned on that basis in their own suites.
/// <see cref="PersistentVector{T}"/> is out of scope for the same reason arrived at from the other
/// direction: it is not built once but <i>never mutated</i> — every operation returns a new vector — so it
/// deliberately ships no <c>Clear()</c> at all, since that name means in-place mutation everywhere else in
/// this family. The empty vector is <c>PersistentVector&lt;T&gt;.Empty</c>, and
/// <see cref="PersistentHashMap{TKey, TValue, THasher}"/> is out of scope on exactly that reasoning —
/// its empty map is <c>PersistentHashMap&lt;TKey, TValue, THasher&gt;.Empty</c> — as is
/// <see cref="PersistentHashSet{T, THasher}"/>, whose empty set is <c>PersistentHashSet&lt;T, THasher&gt;.Empty</c>,
/// <see cref="PersistentSortedMap{TKey, TValue, TComparer}"/>, whose empty map is
/// <c>PersistentSortedMap&lt;TKey, TValue, TComparer&gt;.Empty</c>, and
/// <see cref="PersistentSortedSet{T, TComparer}"/>, whose empty set is
/// <c>PersistentSortedSet&lt;T, TComparer&gt;.Empty</c>.
/// </para>
/// </summary>
public class ClearNoOpVersionTests
{
    /// <summary>
    /// Drives one collection through the three <c>Clear()</c> states that matter. The enumerators are taken
    /// through the non-generic <see cref="IEnumerator"/> so a single helper can serve every element shape in
    /// the family (elements, <c>KeyValuePair</c>s, <c>(element, count)</c> pairs); the boxed copy still carries
    /// the version snapshot the struct enumerator took at construction, which is what is under test.
    /// </summary>
    /// <param name="enumerate">Takes a fresh enumerator over the collection.</param>
    /// <param name="clear">Invokes the collection's <c>Clear()</c>.</param>
    /// <param name="count">Reads the collection's element count.</param>
    /// <param name="populate">Adds at least one element, so the next <c>Clear()</c> has work to do.</param>
    private static void AssertClearBumpsVersionOnlyWhenItRemovesSomething(
        Func<IEnumerator> enumerate,
        Action clear,
        Func<int> count,
        Action populate)
    {
        // 1. Never populated: Clear() must be a true no-op and the live enumerator must still drain.
        Assert.Equal(0, count());
        IEnumerator neverPopulated = enumerate();
        clear();
        Assert.Equal(0, count());
        Assert.False(neverPopulated.MoveNext());

        // 2. Populated: Clear() is a real structural change and must invalidate the live enumerator.
        populate();
        Assert.True(count() > 0);
        IEnumerator doomed = enumerate();
        clear();
        Assert.Equal(0, count());
        Assert.Throws<InvalidOperationException>(() => doomed.MoveNext());

        // 3. Emptied by that Clear(): the redundant defensive clear is a no-op again. This is the state a
        //    caller actually reaches — clear, refill, clear — so it is the one most likely to be hit.
        IEnumerator afterClear = enumerate();
        clear();
        Assert.Equal(0, count());
        Assert.False(afterClear.MoveNext());
    }

    // ---- Hashed dictionaries -----------------------------------------------------------------------

    [Fact]
    public void CelerityDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new CelerityDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void IntDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new IntDictionary<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void LongDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new LongDictionary<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1L, 10));
    }

    [Fact]
    public void HashCachingDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new HashCachingDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void RobinHoodDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new RobinHoodDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void SwissDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new SwissDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void LinkedDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new LinkedDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void BiDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new BiDictionary<int, int, Int32WangHasher, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void PooledCelerityDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        using var dict = new PooledCelerityDictionary<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void SmallDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new SmallDictionary<int, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void BTreeDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new BTreeDictionary<int, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void RankedDictionaryClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var dict = new RankedDictionary<int, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => dict.GetEnumerator(), dict.Clear, () => dict.Count, () => dict.Add(1, 10));
    }

    [Fact]
    public void RangeMapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var map = new RangeMap<int, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => map.GetEnumerator(), map.Clear, () => map.Count, () => map.Set(1, 10, 10));
    }

    [Fact]
    public void EnumMapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var map = new EnumMap<EnumSetColor, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => map.GetEnumerator(), map.Clear, () => map.Count, () => map.Add(EnumSetColor.Green, 10));
    }

    [Fact]
    public void SparseMapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var map = new SparseMap<int>(universe: 16);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => map.GetEnumerator(), map.Clear, () => map.Count, () => map.Add(1, 10));
    }

    [Fact]
    public void SlotMapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var map = new SlotMap<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => map.GetEnumerator(), map.Clear, () => map.Count, () => map.Add(10));
    }

    [Fact]
    public void TrieClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var trie = new Trie<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => trie.GetEnumerator(), trie.Clear, () => trie.Count, () => trie.Add("alpha", 10));
    }

    // ---- Sets -------------------------------------------------------------------------------------

    [Fact]
    public void CeleritySetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new CeleritySet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void IntSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new IntSet();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void LongSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new LongSet();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1L));
    }

    [Fact]
    public void HashCachingSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new HashCachingSet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void RobinHoodSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new RobinHoodSet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void LinkedSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new LinkedSet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void SwissSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new SwissSet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void PooledCeleritySetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        using var set = new PooledCeleritySet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void SmallSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new SmallSet<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void BTreeSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new BTreeSet<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void RankedSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new RankedSet<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void RankedMultiSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new RankedMultiSet<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void SparseSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new SparseSet(universe: 16);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void HierarchicalBitSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new HierarchicalBitSet(universe: 16);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void CompressedIntSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new CompressedIntSet();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void CompressedLongSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new CompressedLongSet();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1L << 40));
    }

    [Fact]
    public void EnumSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new EnumSet<EnumSetColor>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(EnumSetColor.Cyan));
    }

    [Fact]
    public void DisjointSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var set = new DisjointSet<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => set.GetEnumerator(), set.Clear, () => set.Count, () => set.Add(1));
    }

    [Fact]
    public void MinHashLshIndexClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var index = new MinHashLshIndex<int, int, Int32WangHasher>(0.5);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => index.GetEnumerator(), index.Clear, () => index.Count,
            () => index.Add(1, new MinHashSketch<int, Int32WangHasher>(new[] { 1, 2, 3 })));
    }

    [Fact]
    public void HnswIndexClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var index = new HnswIndex<int, SquaredEuclideanDistance>(2);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => index.GetEnumerator(), index.Clear, () => index.Count,
            () => index.Add(new float[] { 1, 2 }, 1));
    }

    [Fact]
    public void HammingIndexClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var index = new HammingIndex<int>(3);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => index.GetEnumerator(), index.Clear, () => index.Count, () => index.Add(0xF0F0UL, 1));
    }

    [Fact]
    public void StringInternTableClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var table = new StringInternTable();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => table.GetEnumerator(), table.Clear, () => table.Count, () => table.GetOrAdd("alpha"));
    }

    // ---- One-to-many, caches, queues, deques ------------------------------------------------------

    [Fact]
    public void CelerityMultiMapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var map = new CelerityMultiMap<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => map.GetEnumerator(), map.Clear, () => map.Count, () => map.Add(1, 10));
    }

    [Fact]
    public void CelerityMultiSetClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var bag = new CelerityMultiSet<int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => bag.GetEnumerator(), bag.Clear, () => bag.Count, () => bag.Add(1));
    }

    [Fact]
    public void LruCacheClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var cache = new LruCache<int, string, Int32WangHasher>(capacity: 4);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => cache.GetEnumerator(), cache.Clear, () => cache.Count, () => cache.Add(1, "a"));
    }

    [Fact]
    public void LfuCacheClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var cache = new LfuCache<int, string, Int32WangHasher>(capacity: 4);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => cache.GetEnumerator(), cache.Clear, () => cache.Count, () => cache.Add(1, "a"));
    }

    [Fact]
    public void SieveCacheClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var cache = new SieveCache<int, string, Int32WangHasher>(capacity: 4);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => cache.GetEnumerator(), cache.Clear, () => cache.Count, () => cache.Add(1, "a"));
    }

    [Fact]
    public void TinyLfuCacheClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var cache = new TinyLfuCache<int, string, Int32WangHasher>(capacity: 4);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => cache.GetEnumerator(), cache.Clear, () => cache.Count, () => cache.Add(1, "a"));
    }

    [Fact]
    public void TtlCacheClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var cache = new TtlCache<int, string, Int32WangHasher>(4, TimeSpan.FromHours(1), new ManualTimeProvider());
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => cache.GetEnumerator(), cache.Clear, () => cache.Count, () => cache.Add(1, "a"));
    }

    [Fact]
    public void IndexedPriorityQueueClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var queue = new IndexedPriorityQueue<int, int, Int32WangHasher>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => queue.GetEnumerator(), queue.Clear, () => queue.Count, () => queue.Enqueue(1, 10));
    }

    [Fact]
    public void MinMaxHeapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var heap = new MinMaxHeap<int, int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => heap.GetEnumerator(), heap.Clear, () => heap.Count, () => heap.Enqueue(1, 10));
    }

    [Fact]
    public void RadixHeapClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var heap = new RadixHeap<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => heap.GetEnumerator(), heap.Clear, () => heap.Count, () => heap.Enqueue(1, 10));
    }

    [Fact]
    public void DequeClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        // The regression this class was written around: Deque bumped unconditionally.
        var deque = new Deque<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => deque.GetEnumerator(), deque.Clear, () => deque.Count, () => deque.PushBack(1));
    }

    [Fact]
    public void AggregatingQueueClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var queue = new AggregatingQueue<int, SumMonoid<int>>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => queue.GetEnumerator(), queue.Clear, () => queue.Count, () => queue.Enqueue(1));
    }

    [Fact]
    public void SpatialGridClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var grid = new SpatialGrid<int>(0, 0, 10, 10, 1);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => grid.GetEnumerator(), grid.Clear, () => grid.Count, () => grid.Add(1, 1, 1));
    }

    [Fact]
    public void TimerWheelClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var wheel = new TimerWheel<int>(4, 2);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => wheel.GetEnumerator(), wheel.Clear, () => wheel.Count, () => wheel.Schedule(3, 1));
    }

    [Fact]
    public void RopeClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        // A rope's "count" is its character count; the element shape is char rather than an entry, which is
        // exactly the variation the boxed-IEnumerator helper exists to absorb.
        var rope = new Rope();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => rope.GetEnumerator(), rope.Clear, () => rope.Length, () => rope.Append("text"));
    }

    [Fact]
    public void BTreeListClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        var list = new BTreeList<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => list.GetEnumerator(), list.Clear, () => list.Count, () => list.Add(1));
    }

    [Fact]
    public void GapBufferClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        // Empty but with a backing array: "already empty" is Count == 0, not "never allocated".
        var buffer = new GapBuffer<int>(16);
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => buffer.GetEnumerator(), buffer.Clear, () => buffer.Count, () => buffer.Add(1));
    }

    [Fact]
    public void SegmentedListClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        // Clear keeps the segments, so the third state (drained by removal, segments still allocated) is the
        // one this type can get wrong: its _count is zero but its capacity is not.
        var list = new SegmentedList<int>();
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => list.GetEnumerator(), list.Clear, () => list.Count, () => list.Add(1));
    }

    [Fact]
    public void CompressedTimeSeriesClear_ShouldNotBumpTheVersion_WhenAlreadyEmpty()
    {
        // Clear keeps the bit stream and the block index, so the series is empty with its arrays still
        // allocated after the populated state — "already empty" is Count == 0, not "never grown".
        var series = new CompressedTimeSeries(4);
        long next = 0;
        AssertClearBumpsVersionOnlyWhenItRemovesSomething(
            () => series.GetEnumerator(), series.Clear, () => series.Count, () => series.Append(next++, next * 0.5));
    }

    // ---- The four documented exceptions -----------------------------------------------------------

    [Fact]
    public void BitSetClear_ShouldBumpTheVersionUnconditionally_BecauseEmptinessCostsAScan()
    {
        // Fixed-length: "already empty" is "every word is zero", which costs the same scan as the clear
        // itself. Pinned so the unconditional bump reads as a decision, not as the Deque oversight repeated.
        var bits = new BitSet(128);

        IEnumerator overAllZeroes = bits.GetEnumerator();
        bits.Clear();
        Assert.Throws<InvalidOperationException>(() => overAllZeroes.MoveNext());

        bits.Set(7, true);
        IEnumerator overOneSetBit = bits.GetEnumerator();
        bits.Clear();
        Assert.Throws<InvalidOperationException>(() => overOneSetBit.MoveNext());
        Assert.Equal(0, bits.Count);
    }

    [Fact]
    public void BitPackedArrayClear_ShouldBumpTheVersionUnconditionally_BecauseEmptinessCostsAScan()
    {
        // BitSet's reasoning at any width: "already empty" is "every word is zero", which costs the same scan
        // as the clear itself.
        var packed = new BitPackedArray(128, 20);

        IEnumerator overAllZeroes = packed.GetEnumerator();
        packed.Clear();
        Assert.Throws<InvalidOperationException>(() => overAllZeroes.MoveNext());

        packed[7] = 99;
        IEnumerator overOneValue = packed.GetEnumerator();
        packed.Clear();
        Assert.Throws<InvalidOperationException>(() => overOneValue.MoveNext());
        Assert.Equal(0UL, packed[7]);
    }

    [Fact]
    public void FenwickTreeClear_ShouldBumpTheVersionUnconditionally_BecauseEmptinessCostsAScan()
    {
        // Same reasoning as BitSet, and the two agree with each other. FenwickTree's own no-op exception is a
        // zero-delta Add, which is covered in EnumeratorInvalidationAndClearCoverageTests.
        var tree = new FenwickTree<int>(8);

        IEnumerator overAllZeroes = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overAllZeroes.MoveNext());

        tree.Add(3, 5);
        IEnumerator overOneValue = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overOneValue.MoveNext());
        Assert.Equal(0, tree.PrefixSum(7));
    }

    [Fact]
    public void SegmentTreeClear_ShouldBumpTheVersionUnconditionally_BecauseEmptinessCostsAScan()
    {
        // The fourth fixed-length type, and it agrees with the other three. It goes further than they do: an
        // assignment that stores the value already there also bumps, because IMonoid<T> carries no equality
        // obligation and the tree will not invent one. That difference is pinned in SegmentTreeTests.
        var tree = new SegmentTree<int, MinMonoid<int>>(8);

        IEnumerator overAllIdentity = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overAllIdentity.MoveNext());

        tree[3] = 5;
        IEnumerator overOneValue = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overOneValue.MoveNext());
        Assert.Equal(int.MaxValue, tree.Aggregate);
    }

    [Fact]
    public void LazySegmentTreeClear_ShouldBumpTheVersionUnconditionally_BecauseEmptinessCostsAScan()
    {
        // The fifth fixed-length type, and it agrees with SegmentTree: neither of its two contracts carries an
        // equality obligation, so "already all identity" could only be established by the scan Clear performs.
        var tree = new LazySegmentTree<int, int, MinMonoid<int>, MinMaxAddAction<int>>(8);

        IEnumerator overAllIdentity = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overAllIdentity.MoveNext());

        tree[3] = 5;
        tree.Apply(2, 6, 1);
        IEnumerator overPendingUpdates = tree.GetEnumerator();
        tree.Clear();
        Assert.Throws<InvalidOperationException>(() => overPendingUpdates.MoveNext());
        Assert.Equal(int.MaxValue, tree.Aggregate);
    }
}
