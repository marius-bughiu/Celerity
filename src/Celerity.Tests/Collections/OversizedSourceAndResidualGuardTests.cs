using System.Collections;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Two residual guards that ordinary usage never trips, pinned here because the only way to reach either is
/// to drive the API in a way no <c>foreach</c> or well-behaved collection ever would.
///
/// <para>
/// <b>1. <see cref="FenwickTree{T}"/>'s oversized-source rejection.</b> The
/// <see cref="FenwickTree{T}(IEnumerable{T})"/> constructor takes a deliberate fast path for a counted
/// source: it reads <see cref="ICollection{T}.Count"/> and applies the <c>Array.MaxLength - 1</c> ceiling
/// <i>before</i> allocating the 1-based backing array, so a source that is too long reports the documented
/// <see cref="ArgumentException"/> instead of dying inside an impossible allocation. That ordering is the
/// whole point of the fast path and it is invisible from the outside — an oversized real collection cannot
/// be built to prove it. So the test supplies a counted source that only <i>claims</i> to be enormous: a
/// stub whose <c>Count</c> reports <see cref="int.MaxValue"/> and whose every other member throws
/// <see cref="NotSupportedException"/>. Reaching the documented <see cref="ArgumentException"/> — rather
/// than a <see cref="NotSupportedException"/> from <c>CopyTo</c>/<c>GetEnumerator</c>, or an
/// <see cref="OutOfMemoryException"/> — is precisely the evidence that the length check runs first and that
/// nothing is allocated or enumerated on the way to it. The whole test costs no memory at all.
/// <see cref="SegmentTree{T, TMonoid}"/> takes the same fast path against a lower ceiling
/// (<c>Array.MaxLength / 2</c>, since it stores two cells per element) and is pinned the same way, as does
/// <see cref="SparseTable{T, TMonoid}"/> — whose ceiling is lower again and, unlike the other two, is not a
/// fixed fraction of <see cref="Array.MaxLength"/>: it stores <c>floor(log2(n)) + 1</c> cells per element, so
/// the limit depends on the length being checked. That is the case where the check earns its keep rather
/// than merely improving a message, because the cell count is computed in <see cref="long"/> precisely so the
/// <c>int</c> multiplication cannot wrap to a small or negative array length and silently corrupt the table.
/// <see cref="BitPackedArray"/> applies its ceiling the same way to any counted source that is not an array or a
/// <see cref="List{T}"/>, checking it before the one copy it makes. Its limit depends on the <i>width</i>, because
/// it counts 64-bit words: below 64 bits a value every <see cref="int"/> length fits, and at 64 bits the padding
/// word puts <see cref="int.MaxValue"/> elements past <see cref="Array.MaxLength"/>.
/// <see cref="FrozenSortedSet{T}"/> checks a counted source against its own ceiling, the largest whole number of
/// cache-line nodes one array holds, before it allocates the padded leaf array it copies into.
/// <see cref="FrozenSortedMap{TKey, TValue}"/> holds its keys in the same layout and checks the same ceiling
/// before it copies the source's pairs. <see cref="IpPrefixTable{TValue}"/> checks its <c>2^26</c>-prefix ceiling
/// (<see cref="IpPrefixTable{TValue}.MaxCount"/>) the same way, before the pair copy. <see cref="AggregatingQueue{T, TMonoid}"/> sizes its ring from a counted
/// source and rejects a count past its <c>2^30</c> ceiling before it allocates the ring or enumerates anything.
/// </para>
///
/// <para>
/// <b>2. <see cref="Trie{TValue}.Enumerator"/>'s exhausted state is sticky.</b> The
/// <see cref="IEnumerator"/> contract says <c>MoveNext</c> keeps returning <c>false</c> once it has
/// returned <c>false</c>, but a <c>foreach</c> stops at the first <c>false</c> and therefore never
/// exercises it. The trie enumerator reaches its terminal state through two structurally distinct exits —
/// the no-traversal exit (nothing to walk past the subtree root) and the drained-stack exit — and both must
/// latch. These tests drive the struct enumerator by hand past the end and assert it stays exhausted,
/// covering both exits, and additionally pin the two things the terminal state must <i>not</i> swallow: a
/// concurrent modification detected after exhaustion still throws (the version check runs ahead of the
/// exhausted short-circuit), and <see cref="Trie{TValue}.Enumerator.Reset"/> clears the state so the same
/// enumerator replays the full sequence.
/// </para>
///
/// <para>
/// <see cref="SuccinctTrie{TValue}.Enumerator"/> reaches the same two exits over a completely different
/// traversal — an explicit frame stack over LOUDS node numbers rather than a stack of node references — so
/// it is held to the same contract here. It has no version check to pin, because the type it walks cannot
/// be modified at all.
/// </para>
/// </summary>
public class OversizedSourceAndResidualGuardTests
{
    // ---- FenwickTree: the counted-source ceiling ---------------------------------------------------

    /// <summary>
    /// A counted source that lies about its size. Only <see cref="LyingCountCollection{T}.Count"/> is usable; every other member
    /// throws, so any test that reaches the documented ArgumentException has proven that the constructor
    /// consulted the count and rejected the source without allocating, copying, or enumerating.
    /// </summary>
    private sealed class LyingCountCollection<T> : ICollection<T>
    {
        public LyingCountCollection(int count) => Count = count;

        public int Count { get; }

        public bool IsReadOnly => throw new NotSupportedException();

        public void Add(T item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(T item) => throw new NotSupportedException();

        public void CopyTo(T[] array, int arrayIndex) => throw new NotSupportedException();

        public bool Remove(T item) => throw new NotSupportedException();

        public IEnumerator<T> GetEnumerator() => throw new NotSupportedException();

        IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    [Fact]
    public void Constructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // int.MaxValue is comfortably above Array.MaxLength - 1, the largest logical length the 1-based
        // layout can hold.
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FenwickTree<int>(oversized));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains("maximum supported length", ex.Message);
    }

    [Fact]
    public void Constructor_ShouldNotEnumerateOrCopy_WhenCountedSourceExceedsTheMaximumLength()
    {
        // Every member other than Count throws NotSupportedException, so an ArgumentException — not a
        // NotSupportedException — is the observable proof that the ceiling is applied before the backing
        // array is allocated and before a single element is read.
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        Assert.Throws<ArgumentException>(() => new FenwickTree<int>(oversized));
    }

    [Fact]
    public void Constructor_ShouldAcceptCountedSource_WhenCountIsWithinTheMaximumLength()
    {
        // The companion case: a genuinely counted source of a sane size takes the same fast path and is
        // copied straight into the 1-based array, so the ceiling only rejects the impossible.
        var tree = new FenwickTree<int>(new List<int> { 3, 1, 4, 1, 5 });

        Assert.Equal(5, tree.Count);
        Assert.Equal(14, tree.Total);
        Assert.Equal(4, tree[2]);
        Assert.Equal(8, tree.PrefixSum(3));
    }

    // ---- AggregatingQueue: the ring's power-of-two ceiling -------------------------------------------

    [Fact]
    public void AggregatingQueueConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumCount()
    {
        // The ring's capacity is a power of two, so the largest it can be is 2^30. The count is checked before
        // the ring is sized, so a stub that only claims to be enormous reaches the ArgumentException without
        // allocating anything or being enumerated (its GetEnumerator throws NotSupportedException).
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new AggregatingQueue<int, SumMonoid<int>>(oversized));

        Assert.Equal("collection", ex.ParamName);
        Assert.Contains("maximum supported count", ex.Message);
    }

    [Fact]
    public void AggregatingQueueConstructor_ShouldThrowArgumentException_JustPastTheCeiling()
    {
        var oversized = new LyingCountCollection<int>((1 << 30) + 1);

        Assert.Throws<ArgumentException>(() => new AggregatingQueue<int, SumMonoid<int>>(oversized));
    }

    // ---- SegmentTree: the same ceiling, half as tall ------------------------------------------------

    [Fact]
    public void SegmentTreeConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // The segment tree stores two cells per logical element, so its ceiling is Array.MaxLength / 2 — half
        // the Fenwick one, and reached by the same count-first ordering.
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new SegmentTree<int, SumMonoid<int>>(oversized));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains("maximum supported length", ex.Message);
    }

    [Fact]
    public void SegmentTreeConstructor_ShouldNotEnumerateOrCopy_WhenCountedSourceExceedsTheMaximumLength()
    {
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        Assert.Throws<ArgumentException>(() => new SegmentTree<int, SumMonoid<int>>(oversized));
    }

    [Fact]
    public void SegmentTreeConstructor_ShouldAcceptCountedSource_WhenCountIsWithinTheMaximumLength()
    {
        var tree = new SegmentTree<int, MinMonoid<int>>(new List<int> { 3, 1, 4, 1, 5 });

        Assert.Equal(5, tree.Count);
        Assert.Equal(1, tree.Aggregate);
        Assert.Equal(4, tree[2]);
        Assert.Equal(1, tree.Query(0, 3));
    }

    // ---- LazySegmentTree: a power-of-two ceiling --------------------------------------------------

    [Fact]
    public void LazySegmentTreeConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // The lazy tree pads its leaf count to a power of two and stores two cells per leaf, so its ceiling is
        // 2^29 — reached by the same count-first ordering, before CountedSource allocates anything.
        var oversized = new LyingCountCollection<long>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new LazySegmentTree<long, long, SumMonoid<long>, SumAddAction<long>>(oversized));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains("maximum supported length", ex.Message);
    }

    [Fact]
    public void LazySegmentTreeConstructor_ShouldAcceptCountedSource_WhenCountIsWithinTheMaximumLength()
    {
        var tree = new LazySegmentTree<int, int, MinMonoid<int>, MinMaxAddAction<int>>(new List<int> { 3, 1, 4, 1, 5 });

        Assert.Equal(5, tree.Count);
        Assert.Equal(1, tree.Aggregate);
        Assert.Equal(4, tree[2]);
        Assert.Equal(1, tree.Query(0, 3));
    }

    // ---- SparseTable: a ceiling that moves with the length -----------------------------------------

    [Fact]
    public void SparseTableConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // A table over int.MaxValue elements would need 31 rows of int.MaxValue cells. The product is
        // computed as a long for exactly this reason — as an int it wraps, and the constructor would allocate
        // a nonsensically small array instead of reporting anything.
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new SparseTable<int, MinMonoid<int>>(oversized));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains("exceeds the maximum array length", ex.Message);

        // int.MaxValue is also past SegmentTree's own Array.MaxLength / 2 ceiling, so the message must not
        // send the caller there — it would hit an identical rejection.
        Assert.DoesNotContain("Use SegmentTree", ex.Message);
        Assert.Contains("cannot hold it either", ex.Message);
    }

    [Fact]
    public void SparseTableConstructor_ShouldNotEnumerateOrCopy_WhenCountedSourceExceedsTheMaximumLength()
    {
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        Assert.Throws<ArgumentException>(() => new SparseTable<int, MinMonoid<int>>(oversized));
    }

    [Fact]
    public void SparseTableConstructor_ShouldRejectALengthASegmentTreeWouldAccept()
    {
        // The ceilings genuinely differ, and this is the evidence: a length inside SegmentTree's
        // Array.MaxLength / 2 allowance still needs 30 rows here, which is far outside a single array. Because
        // this length *is* one SegmentTree can hold, the message names it as the way out — unlike the
        // int.MaxValue case above, where it says the opposite.
        var oversized = new LyingCountCollection<int>(Array.MaxLength / 4);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => new SparseTable<int, MinMonoid<int>>(oversized));

        Assert.Contains("Use SegmentTree<T, TMonoid> instead", ex.Message);
    }

    [Fact]
    public void SparseTableConstructor_ShouldAcceptCountedSource_WhenTheTableFitsInOneArray()
    {
        var table = new SparseTable<int, MinMonoid<int>>(new List<int> { 3, 1, 4, 1, 5 });

        Assert.Equal(5, table.Count);
        Assert.Equal(3, table.LevelCount);
        Assert.Equal(1, table.Aggregate);
        Assert.Equal(4, table[2]);
        Assert.Equal(1, table.Query(0, 3));
    }

    // ---- BitPackedArray: a ceiling that depends on the width ---------------------------------------

    [Fact]
    public void BitPackedArrayConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // At 64 bits a value, int.MaxValue elements plus the padding word pass Array.MaxLength words. Reaching the
        // ArgumentException rather than a NotSupportedException from CopyTo proves the count is checked before
        // the copy is allocated.
        var oversized = new LyingCountCollection<ulong>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new BitPackedArray(oversized, 64));

        Assert.Equal("values", ex.ParamName);
        Assert.Contains("more words than one array can hold", ex.Message);
    }

    // ---- FrozenSortedSet: the counted-source ceiling, checked before the leaf array ------------------

    [Fact]
    public void FrozenSortedSetConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // The padded leaf array is allocated at the source's Count and filled by CopyTo, so reaching the
        // ArgumentException rather than a NotSupportedException proves the ceiling runs before both.
        var oversized = new LyingCountCollection<int>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FrozenSortedSet<int>(oversized));

        Assert.Equal("source", ex.ParamName);
        Assert.Contains("holds at most", ex.Message);
    }

    [Fact]
    public void FrozenSortedSetConstructor_ShouldThrowArgumentException_WhenCountedSourceIsOneOverTheCeiling()
    {
        // The ceiling is Array.MaxLength rounded down to a whole node; one key past it would need one more node
        // than an array can hold. Byte keys have 64-key nodes, the widest rounding of any key type.
        int ceiling = Array.MaxLength / FrozenSortedSet<byte>.NodeSize * FrozenSortedSet<byte>.NodeSize;
        var oversized = new LyingCountCollection<byte>(ceiling + 1);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FrozenSortedSet<byte>(oversized));

        Assert.Equal("source", ex.ParamName);
    }

    // ---- FrozenSortedMap: the same ceiling, checked before the pair copy ----------------------------

    [Fact]
    public void FrozenSortedMapConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // The map copies a counted source into a pair array sized from Count, then splits it into the padded key
        // array; reaching the ArgumentException rather than a NotSupportedException from CopyTo proves the
        // ceiling runs before either allocation.
        var oversized = new LyingCountCollection<KeyValuePair<int, string>>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FrozenSortedMap<int, string>(oversized));

        Assert.Equal("source", ex.ParamName);
        Assert.Contains("holds at most", ex.Message);
    }

    [Fact]
    public void FrozenSortedMapConstructor_ShouldThrowArgumentException_WhenCountedSourceIsOneOverTheCeiling()
    {
        // The map's ceiling is its key set's: one entry past it would need one more key node than an array holds.
        int ceiling = Array.MaxLength / FrozenSortedSet<byte>.NodeSize * FrozenSortedSet<byte>.NodeSize;
        var oversized = new LyingCountCollection<KeyValuePair<byte, int>>(ceiling + 1);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FrozenSortedMap<byte, int>(oversized));

        Assert.Equal("source", ex.ParamName);
    }

    // ---- IpPrefixTable: its 2^26 ceiling, checked before the pair copy -----------------------------

    [Fact]
    public void IpPrefixTableConstructor_ShouldThrowArgumentException_WhenCountedSourceExceedsTheMaximumLength()
    {
        // Reaching the ArgumentException rather than a NotSupportedException from CopyTo proves the ceiling runs
        // before the table copies the source.
        var oversized = new LyingCountCollection<KeyValuePair<System.Net.IPNetwork, int>>(int.MaxValue);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new IpPrefixTable<int>(oversized));

        Assert.Equal("source", ex.ParamName);
        Assert.Contains("holds at most", ex.Message);
    }

    [Fact]
    public void IpPrefixTableConstructor_ShouldThrowArgumentException_WhenCountedSourceIsOneOverTheCeiling()
    {
        var oversized = new LyingCountCollection<KeyValuePair<System.Net.IPNetwork, int>>(IpPrefixTable<int>.MaxCount + 1);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => new IpPrefixTable<int>(oversized));

        Assert.Equal("source", ex.ParamName);
    }

    // ---- Trie.Enumerator: the exhausted state latches ----------------------------------------------

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenCalledRepeatedlyAfterTheWalkDrained()
    {
        var trie = new Trie<int>
        {
            ["apple"] = 1,
            ["app"] = 2,
            ["banana"] = 3,
        };

        Trie<int>.Enumerator e = trie.GetEnumerator();

        var keys = new List<string>();
        while (e.MoveNext())
            keys.Add(e.Current.Key);

        Assert.Equal(new[] { "app", "apple", "banana" }, keys);

        // Past the end the enumerator must stay exhausted rather than restarting the traversal or throwing.
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenTheTrieIsEmpty()
    {
        // The no-traversal exit: no root value and no children, so the enumerator never allocates a stack
        // and latches on the very first call. Subsequent calls must take the exhausted short-circuit.
        var trie = new Trie<int>();

        Trie<int>.Enumerator e = trie.GetEnumerator();

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenTheOnlyEntryIsTheEmptyStringKey()
    {
        // The other way into the no-traversal exit: the subtree root itself carries the only value, so the
        // enumerator yields exactly one entry and then latches without ever building a traversal stack.
        var trie = new Trie<int>();
        trie.Add(string.Empty, 42);

        Trie<int>.Enumerator e = trie.GetEnumerator();

        Assert.True(e.MoveNext());
        Assert.Equal(string.Empty, e.Current.Key);
        Assert.Equal(42, e.Current.Value);

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void MoveNext_ShouldThrowInvalidOperationException_WhenTheTrieIsModifiedAfterExhaustion()
    {
        // The version check runs ahead of the exhausted short-circuit, so a stale enumerator reports the
        // modification instead of quietly answering false.
        var trie = new Trie<int>();
        trie.Add("a", 1);

        Trie<int>.Enumerator e = trie.GetEnumerator();
        while (e.MoveNext())
        {
        }

        Assert.False(e.MoveNext());

        trie.Add("b", 2);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => e.MoveNext());
        Assert.Contains("Collection was modified", ex.Message);
    }

    [Fact]
    public void Reset_ShouldClearTheExhaustedState_WhenCalledAfterTheWalkDrained()
    {
        var trie = new Trie<int>
        {
            ["ax"] = 1,
            ["ay"] = 2,
        };

        Trie<int>.Enumerator e = trie.GetEnumerator();

        var first = new List<string>();
        while (e.MoveNext())
            first.Add(e.Current.Key);

        Assert.False(e.MoveNext());

        e.Reset();

        var second = new List<string>();
        while (e.MoveNext())
            second.Add(e.Current.Key);

        Assert.Equal(new[] { "ax", "ay" }, first);
        Assert.Equal(first, second);

        // And the replayed walk latches exactly as the first one did.
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    // ---- SuccinctTrie.Enumerator: the same two exits, over a succinct encoding ---------------------

    private static SuccinctTrie<int> Frozen(params KeyValuePair<string, int>[] entries) => new(entries);

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenTheSuccinctWalkDrained()
    {
        SuccinctTrie<int> trie = Frozen(
            new KeyValuePair<string, int>("apple", 1),
            new KeyValuePair<string, int>("app", 2),
            new KeyValuePair<string, int>("banana", 3));

        SuccinctTrie<int>.Enumerator e = trie.GetEnumerator();

        var keys = new List<string>();
        while (e.MoveNext())
            keys.Add(e.Current.Key);

        Assert.Equal(new[] { "app", "apple", "banana" }, keys);

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenTheSuccinctTrieIsEmpty()
    {
        // The no-traversal exit: the root has no children, so no frame stack is ever allocated and the
        // enumerator latches on the first call.
        SuccinctTrie<int> trie = Frozen();

        SuccinctTrie<int>.Enumerator e = trie.GetEnumerator();

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void MoveNext_ShouldKeepReturningFalse_WhenTheOnlySuccinctEntryIsTheEmptyStringKey()
    {
        // The other way into the no-traversal exit: the root itself is the only key.
        SuccinctTrie<int> trie = Frozen(new KeyValuePair<string, int>(string.Empty, 42));

        SuccinctTrie<int>.Enumerator e = trie.GetEnumerator();

        Assert.True(e.MoveNext());
        Assert.Equal(string.Empty, e.Current.Key);
        Assert.Equal(42, e.Current.Value);

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }

    [Fact]
    public void Reset_ShouldClearTheExhaustedState_WhenTheSuccinctWalkDrained()
    {
        SuccinctTrie<int> trie = Frozen(
            new KeyValuePair<string, int>("ax", 1),
            new KeyValuePair<string, int>("ay", 2));

        SuccinctTrie<int>.Enumerator e = trie.GetEnumerator();

        var first = new List<string>();
        while (e.MoveNext())
            first.Add(e.Current.Key);

        Assert.False(e.MoveNext());

        e.Reset();

        var second = new List<string>();
        while (e.MoveNext())
            second.Add(e.Current.Key);

        Assert.Equal(new[] { "ax", "ay" }, first);
        Assert.Equal(first, second);

        Assert.False(e.MoveNext());
        Assert.False(e.MoveNext());
    }
}
