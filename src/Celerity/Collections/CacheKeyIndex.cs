using System.Numerics;
using System.Runtime.CompilerServices;
using Celerity.Hashing;

namespace Celerity.Collections;

/// <summary>
/// The key&#8594;node-slot index shared by the bounded caches (<see cref="LruCache{TKey, TValue, THasher}"/>,
/// <see cref="SieveCache{TKey, TValue, THasher}"/>, <see cref="LfuCache{TKey, TValue, THasher}"/>,
/// <see cref="TinyLfuCache{TKey, TValue, THasher}"/> and <see cref="TtlCache{TKey, TValue, THasher}"/>) and
/// by <see cref="TopKSketch{T, THasher}"/>'s monitors: a separately-chained hash table whose chains are
/// threaded through the owner's own fixed node slots.
/// </summary>
/// <remarks>
/// <para>
/// Each owner already keeps its entries in a fixed array of <c>capacity</c> node slots, and a slot
/// never moves while its entry is resident. So the index needs no entry storage of its own: a bucket
/// holds the first slot of its chain, and each slot records its key, its full hash, and the next slot
/// in the same bucket. Insertion pushes onto the bucket's chain; removal unlinks the slot from it.
/// Nothing is ever rehashed or relocated, and nothing allocates after construction.
/// </para>
/// <para>
/// Only <see cref="HashOf(TKey)"/> and the hashing <see cref="Find(TKey)"/> call the hasher; the
/// hash-taking <see cref="Find(TKey, int)"/>, <see cref="Insert(int, TKey, int)"/> and
/// <see cref="Remove(int)"/> never do. So an owner that hashes a key once, up front, can evict and
/// insert without giving a hasher that throws a chance to fail partway through (#718).
/// </para>
/// <para>
/// This replaced a <see cref="CelerityDictionary{TKey, TValue, THasher}"/> mapping key to slot (#544).
/// Its linear probing is the wrong shape for a cache. A miss walks a cluster of variable length, which
/// the branch predictor cannot learn over a stream of distinct keys. Each eviction ran a backward-shift
/// delete that rehashed every key after the gap in its cluster. Here a miss usually lands on an empty
/// bucket: the bucket count is at least twice the capacity, so most buckets are empty even when the
/// cache is full. A removal recomputes no hash, because the slot stores its own.
/// </para>
/// <para>
/// The default key (<c>0</c>, a <c>null</c> reference, or a <see cref="Nullable{T}"/> with no value)
/// hashes to <c>0</c> without consulting the hasher, so a cache accepts it whichever hasher it was built
/// with, as it did when it was backed by the dictionary.
/// </para>
/// <para>
/// Comparing keys runs the key type's <c>Equals</c>, which can call back into the owner and change the index. A
/// slot found before that may then be free or hold another key. So the index counts its changes, and a search
/// throws if one was made while it compared keys (see <see cref="CallbackGuard"/>). The owners' own versions will
/// not do for this: a hit that only reorders entries raises some of them, although every slot keeps its key.
/// </para>
/// <para>
/// The type is a struct, so an owner reaches the arrays with no extra indirection. An owner must not hold it in a
/// <see langword="readonly"/> field: each call would then count the change on a copy.
/// </para>
/// </remarks>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="THasher">The struct hasher used to compute key hashes.</typeparam>
internal struct CacheKeyIndex<TKey, THasher>
    where THasher : struct, IHashProvider<TKey>
{
    // Sentinel for "no slot" in a chain. Buckets store slot + 1 instead, so a freshly allocated
    // bucket array already reads as all-empty.
    private const int Nil = -1;

    // Bucket b holds (first slot of its chain) + 1, or 0 when the bucket is empty.
    private readonly int[] _buckets;

    // Per node slot: the next slot in the same bucket's chain (or Nil), and the key's full hash.
    private readonly int[] _chainNext;
    private readonly int[] _hashes;

    private readonly int _mask;

    // Incremented whenever a key enters or leaves a slot.
    private int _changes;

    /// <summary>
    /// The key resident in each node slot. Owned here because the chain walk compares against it; the
    /// caches read it through this array rather than keeping a second copy.
    /// </summary>
    internal readonly TKey[] Keys;

    /// <summary>
    /// Allocates an empty index over <paramref name="capacity"/> node slots.
    /// </summary>
    /// <param name="capacity">The number of node slots. The caller has validated it is at least 1.</param>
    internal CacheKeyIndex(int capacity)
    {
        // At least twice as many buckets as slots, so a full cache leaves most buckets empty and a miss
        // usually stops at the first load. Capped at 2^30 so the shift cannot overflow; past that cap
        // the chains just run a little longer.
        int buckets = (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)capacity) * 2UL, 1UL << 30);

        _buckets = new int[buckets];
        _mask = buckets - 1;
        _chainNext = new int[capacity];
        _hashes = new int[capacity];
        Keys = new TKey[capacity];
    }

    /// <summary>
    /// Returns the node slot holding <paramref name="key"/>, or <c>-1</c> when it is not resident.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly int Find(TKey key) => Find(key, HashOf(key));

    /// <summary>
    /// Returns the node slot holding <paramref name="key"/>, or <c>-1</c> when it is not resident, given
    /// the key's <paramref name="hash"/> as <see cref="HashOf(TKey)"/> computes it. For a caller that
    /// needs the hash for something else too, so the key is hashed once.
    /// </summary>
    /// <exception cref="InvalidOperationException">A key's <c>Equals</c> changed the index.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly int Find(TKey key, int hash)
    {
        int changes = _changes;
        int[] chainNext = _chainNext;
        int[] hashes = _hashes;
        TKey[] keys = Keys;
        var comparer = EqualityComparer<TKey>.Default;

        int node = _buckets[hash & _mask] - 1;
        while (node != Nil)
        {
            // For a value-type key the comparer is a JIT intrinsic, as cheap as the stored-hash test, so
            // the hash test only pays for itself on reference keys, whose Equals may be expensive.
            // typeof(TKey).IsValueType is a JIT-time constant, so each instantiation keeps one form.
            if (typeof(TKey).IsValueType
                    ? comparer.Equals(keys[node], key)
                    : hashes[node] == hash && comparer.Equals(keys[node], key))
            {
                if (changes != _changes)
                    CallbackGuard.ThrowModified();
                return node;
            }

            // Also here, not just at the end: a change can re-link the chain so that it never ends.
            if (changes != _changes)
                CallbackGuard.ThrowModified();
            node = chainNext[node];
        }
        return Nil;
    }

    /// <summary>
    /// Records <paramref name="key"/>, whose <see cref="HashOf(TKey)"/> is <paramref name="hash"/>, as
    /// resident in <paramref name="node"/>. The caller guarantees the key is absent and the slot is not
    /// linked into any chain.
    /// </summary>
    /// <remarks>
    /// There is deliberately no overload that hashes the key itself. A caller has already hashed the key
    /// to look it up, and usually evicted or unlinked something since; hashing again here would hand a
    /// throwing hasher a second chance to fail after that change (#718).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Insert(int node, TKey key, int hash)
    {
        ref int bucket = ref _buckets[hash & _mask];
        Keys[node] = key;
        _hashes[node] = hash;
        _chainNext[node] = bucket - 1;
        bucket = node + 1;
        _changes++;
    }

    /// <summary>
    /// Unlinks the resident slot <paramref name="node"/> from its chain and releases its key. The
    /// caller guarantees the slot is resident.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Remove(int node)
    {
        ref int bucket = ref _buckets[_hashes[node] & _mask];
        int next = _chainNext[node];
        if (bucket - 1 == node)
        {
            bucket = next + 1;
        }
        else
        {
            // Not the chain head: find its predecessor. Chains average well under one slot at the
            // load the bucket count guarantees, so this walk is short.
            int prev = bucket - 1;
            while (_chainNext[prev] != node)
                prev = _chainNext[prev];
            _chainNext[prev] = next;
        }
        Keys[node] = default!;
        _changes++;
    }

    /// <summary>
    /// Empties the index: every bucket, and every slot's key so no reference is retained.
    /// </summary>
    internal void Clear()
    {
        Array.Clear(_buckets);
        Array.Clear(Keys);
        _changes++;
    }

    /// <summary>
    /// The full hash recorded for the resident slot <paramref name="node"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly int HashAt(int node) => _hashes[node];

    /// <summary>
    /// The hash the index files <paramref name="key"/> under: the hasher's, except that the default key
    /// hashes to <c>0</c> without consulting it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int HashOf(TKey key)
    {
        // default(TKey) — a null reference, a Nullable<T> without a value, or 0 for an integer — never
        // reaches the hasher, which may not accept it. The dictionary this index replaced kept the
        // default key out of band, so no hasher ever saw it, and the caches keep that guarantee.
        // EmptySlot.Is costs one intrinsic comparison and never boxes, even in an unoptimized build.
        if (EmptySlot.Is(key))
            return 0;
        return default(THasher).Hash(key);
    }
}
