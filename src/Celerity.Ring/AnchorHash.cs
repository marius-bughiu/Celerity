using System.Buffers;
using System.Runtime.CompilerServices;

namespace Celerity.Ring;

/// <summary>
/// An AnchorHash consistent hash (Mendelson et&#160;al., <i>AnchorHash: A Scalable Consistent Hash</i>, IEEE/ACM
/// Transactions on Networking 2021): routes a key to a node in expected constant time, gives every node exactly its
/// weighted share in expectation, and moves <strong>only</strong> the keys that must move when a node joins or
/// leaves — parameterized on the caller's key type and a zero-cost inlined <see cref="IHashProvider{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>How it routes.</b> The instance owns a fixed <see cref="Capacity"/> of buckets. A node of weight <c>w</c>
/// holds <c>w</c> of them; the rest are <i>removed</i>, and each removed bucket remembers how many buckets were
/// working right after it left. A key hashes to a bucket in <c>[0, Capacity)</c>. If that bucket is working, its node
/// owns the key. If not, the key rehashes into the working set as it stood when that bucket was removed, and
/// repeats until it lands on a working bucket. The expected number of steps is about <c>1 + ln(Capacity / W)</c>,
/// with <c>W</c> the total weight of the nodes, so a capacity a few times the fleet keeps lookups short.
/// </para>
/// <para>
/// <b>Balance and disruption.</b> Every working bucket receives the same share of keys in expectation, so a node's
/// share is its weight over the total weight, with no virtual-node variance. <see cref="Remove"/> moves exactly the
/// departing node's keys, spread over the remaining nodes in proportion to their weight, and <see cref="Add"/> moves
/// keys only <em>onto</em> the new node. <see cref="MaglevHash{TNode, TKey, THasher}"/> also moves a small fraction
/// of the other nodes' keys on every change.
/// </para>
/// <para>
/// <b>Cost of a change.</b> The bucket bookkeeping of a change is <c>O(weight)</c>, but <see cref="Add"/> and
/// <see cref="Remove"/> then publish a fresh routing snapshot, which copies <c>12</c> bytes per bucket and sorts the
/// node identities: <c>O(Capacity + N log N)</c> time and allocation. That is far below
/// <see cref="MaglevHash{TNode, TKey, THasher}"/>'s full table refill.
/// </para>
/// <para>
/// <b>Determinism depends on history.</b> Which buckets a node holds is decided by the <em>order</em> of the
/// <see cref="Add"/> and <see cref="Remove"/> calls: <see cref="Add"/> takes the most recently removed buckets
/// first. That is what keeps disruption minimal, and it means two instances agree on every key only when they were
/// built with the same capacity and the same sequence of calls (same weights, same order). Node identities do not
/// enter the placement at all. <see cref="ConsistentHashRing{TNode, TKey, THasher}"/>,
/// <see cref="RendezvousHash{TNode, TKey, THasher}"/> and <see cref="MaglevHash{TNode, TKey, THasher}"/> need only
/// the same node <em>set</em>. Apply membership changes from one ordered source on every member — a configuration
/// list read in a fixed order, a membership log — and the assignment is byte-identical on every runtime, because
/// the routing is pure integer arithmetic. Do <strong>not</strong> use <see cref="DefaultHasher{T}"/> for
/// <see cref="string"/> keys if you need cross-process agreement, because it delegates to the per-run-randomized
/// BCL hash.
/// </para>
/// <para>
/// <b>Replicas.</b> <see cref="GetReplicas(TKey, int)"/> returns the key's owner, then the owners of the key
/// rehashed with the salts 1, 2, …, skipping nodes already returned. Each salted draw is itself an AnchorHash
/// route, so removing a node outside a key's replica set leaves that set unchanged. Removing a member, or adding a
/// node, can replace surviving backups too: a draw that named the departed node, or now names the new one, can
/// take a slot a later draw used to fill. After <c>4·count + 16</c> salted draws (reached
/// only when weights are very uneven or nearly every node is asked for), the remaining slots are filled with the
/// unreturned nodes in ordinal order of their identities. Only the primary carries the balance guarantee.
/// </para>
/// <para>
/// <b>Concurrency.</b> Routing (<see cref="GetNode"/> / <see cref="TryGetNode"/> / the two <c>GetReplicas</c>
/// overloads), <see cref="NodeCount"/> and <see cref="Capacity"/> are lock-free: each mutation publishes a fresh
/// immutable snapshot with a single volatile write. <see cref="Add"/>, <see cref="Remove"/> and
/// <see cref="Contains"/> touch the node registry and must be serialized by the caller.
/// </para>
/// </remarks>
/// <typeparam name="TNode">The node payload returned by a lookup (an endpoint, a connection, an id, …).</typeparam>
/// <typeparam name="TKey">The key type routed to a node.</typeparam>
/// <typeparam name="THasher">
/// The hasher used to route a key. Must be a value type implementing <see cref="IHashProvider{T}"/> so the JIT can
/// devirtualize and inline it on the routing hot path. Use a deterministic hasher for cross-process agreement.
/// </typeparam>
public class AnchorHash<TNode, TKey, THasher>
    where THasher : struct, IHashProvider<TKey>
{
    /// <summary>
    /// The default capacity when a constructor does not specify one: 1,024 buckets, enough for a fleet of up to
    /// about 100 weight-1 nodes with lookups of a few steps.
    /// </summary>
    public const int DefaultCapacity = 1_024;

    /// <summary>
    /// The largest accepted capacity: 4,194,304 buckets (2^22). The instance then holds about 100 MB of bucket
    /// state, and every change copies about 50 MB of it.
    /// </summary>
    public const int MaxCapacity = 1 << 22;

    // The replica walk's seen-set is one bit per physical node. Up to this many 64-bit words (1,024 nodes,
    // 128 bytes) it lives on the stack; a larger fleet rents it from the shared array pool.
    private const int StackSeenWords = 16;

    // The "node hash" argument of RingHash.Mix64 for a key's first bucket. Bucket ids, which seed every rehash, are
    // below MaxCapacity, and replica salts set the top bit and stay far below this value, so the three uses never
    // share a mixing input.
    private const uint InitialDomain = 0xFFFF_FFFF;

    // Salt j's key hash is mixed under (SaltDomain | j).
    private const uint SaltDomain = 0x8000_0000;

    private readonly int _capacity;
    private readonly THasher _keyHasher;
    private readonly Dictionary<string, Registration> _registry;

    // The anchor's bookkeeping, as in the paper. _removedAt[b] is the working-bucket count right after b was
    // removed (0 while b works); _next[b] is the bucket that took b's place in the working list when b was removed;
    // _working[0.._workingCount) lists the working buckets and _location[b] is b's index in it; _removed is the
    // stack of removed buckets, the most recently removed on top.
    private readonly int[] _removedAt;
    private readonly int[] _next;
    private readonly int[] _working;
    private readonly int[] _location;
    private readonly int[] _removed;
    private int _removedCount;
    private int _workingCount;

    private volatile Snapshot _snapshot;

    /// <summary>
    /// Initializes a new, empty <see cref="AnchorHash{TNode, TKey, THasher}"/>.
    /// </summary>
    /// <param name="capacity">
    /// The number of buckets, fixed for the life of the instance: the largest total weight the nodes can ever
    /// reach. Must be between 1 and <see cref="MaxCapacity"/>. A lookup takes about <c>1 + ln(capacity / W)</c>
    /// steps for a total weight <c>W</c>, and every change copies 12 bytes per bucket, so size it a few times the
    /// largest fleet you expect rather than far beyond it.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than 1 or greater than <see cref="MaxCapacity"/>.
    /// </exception>
    public AnchorHash(int capacity = DefaultCapacity)
    {
        if (capacity < 1 || capacity > MaxCapacity)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, $"Capacity must be between 1 and {MaxCapacity}.");

        _capacity = capacity;
        _keyHasher = default;
        _registry = new Dictionary<string, Registration>(StringComparer.Ordinal);

        _removedAt = new int[capacity];
        _next = new int[capacity];
        _working = new int[capacity];
        _location = new int[capacity];
        _removed = new int[capacity];

        // The paper's INITANCHOR with no working bucket: every bucket starts removed, pushed from the top down so
        // bucket 0 is the first one Add takes, and every bucket is its own successor and list position.
        for (int b = capacity - 1; b >= 0; b--)
        {
            _removed[_removedCount++] = b;
            _removedAt[b] = b;
        }

        for (int b = 0; b < capacity; b++)
        {
            _next[b] = b;
            _working[b] = b;
            _location[b] = b;
        }

        _snapshot = Snapshot.Empty;
    }

    /// <summary>Gets the number of physical nodes currently routed to.</summary>
    /// <remarks>Read from the published snapshot, so it is lock-free and always agrees with what routing sees.</remarks>
    public int NodeCount => _snapshot.Nodes.Length;

    /// <summary>Gets the number of buckets (the constructor argument): the largest total weight the nodes can reach.</summary>
    public int Capacity => _capacity;

    /// <summary>
    /// Adds a node under a stable identity string, giving it <paramref name="weight"/> buckets.
    /// </summary>
    /// <param name="nodeId">
    /// The node's identity, used by <see cref="Remove"/> and <see cref="Contains"/> and to order the replica
    /// fallback. It does not decide which buckets the node gets: <see cref="Add"/> takes the most recently removed
    /// buckets first. Must be non-<c>null</c>.
    /// </param>
    /// <param name="node">The payload returned when a key routes to this node.</param>
    /// <param name="weight">
    /// The node's relative capacity: the number of buckets it holds, so it owns <c>weight / W</c> of the keys in
    /// expectation for a total weight <c>W</c>. Must be at least 1.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="nodeId"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weight"/> is less than 1.</exception>
    /// <exception cref="ArgumentException">A node with the same <paramref name="nodeId"/> is already present.</exception>
    /// <exception cref="InvalidOperationException">
    /// The total weight of the nodes would exceed <see cref="Capacity"/>; construct the instance with a larger
    /// capacity.
    /// </exception>
    /// <remarks>
    /// Only keys that now route to the new node move; every other key keeps its owner.
    /// </remarks>
    public void Add(string nodeId, TNode node, int weight = 1)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        if (weight < 1)
            throw new ArgumentOutOfRangeException(nameof(weight), weight, "Weight must be at least 1.");
        if (_registry.ContainsKey(nodeId))
            throw new ArgumentException($"A node with id '{nodeId}' is already present.", nameof(nodeId));
        if (weight > _removedCount)
            throw new InvalidOperationException(
                $"The total node weight would be {(long)_workingCount + weight}, exceeding the capacity of {_capacity}. Use a larger capacity.");

        // Allocate everything the change needs before touching the anchor, so a failure (an out-of-memory snapshot,
        // say) leaves the anchor, the registry and the published snapshot exactly as they were.
        var registration = new Registration(node, new int[weight]);
        List<KeyValuePair<string, Registration>> members = Members(exclude: null);
        members.Add(new KeyValuePair<string, Registration>(nodeId, registration));
        Snapshot next = Allocate(members);

        // The registry insert can allocate (a first insert, a growth), so it goes before the first bucket moves too:
        // a failure past this point would leave working buckets that no registration owns.
        _registry.Add(nodeId, registration);

        int[] buckets = registration.Buckets;
        for (int i = 0; i < buckets.Length; i++)
            buckets[i] = AddBucket();

        Fill(next, members);
        _snapshot = next;
    }

    /// <summary>
    /// Removes a node by its identity, returning its buckets to the anchor.
    /// </summary>
    /// <param name="nodeId">The identity the node was added under.</param>
    /// <returns><c>true</c> if a node was found and removed; <c>false</c> if no node had that identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodeId"/> is <c>null</c>.</exception>
    /// <remarks>
    /// Exactly the departing node's keys move, spread over the remaining nodes in proportion to their weight; every
    /// other key keeps its owner. Adding a node of the same weight straight back gives it the same buckets, so every
    /// key returns to the owner it had before the removal.
    /// </remarks>
    public bool Remove(string nodeId)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        if (!_registry.TryGetValue(nodeId, out Registration? registration))
            return false;

        // As in Add: allocate first, then change the anchor, so a failed allocation changes nothing.
        List<KeyValuePair<string, Registration>> members = Members(exclude: nodeId);
        Snapshot next = Allocate(members);

        // Newest bucket first, so a re-add pops them back in the order they were taken.
        int[] buckets = registration.Buckets;
        for (int i = buckets.Length - 1; i >= 0; i--)
            RemoveBucket(buckets[i]);

        Fill(next, members);
        _registry.Remove(nodeId);
        _snapshot = next;
        return true;
    }

    /// <summary>Determines whether a node with the specified identity is present.</summary>
    /// <param name="nodeId">The identity to test.</param>
    /// <returns><c>true</c> if the instance contains that node.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodeId"/> is <c>null</c>.</exception>
    /// <remarks>
    /// Unlike routing, this reads the node registry rather than the published snapshot, so it must not run
    /// concurrently with <see cref="Add"/> or <see cref="Remove"/>.
    /// </remarks>
    public bool Contains(string nodeId)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        return _registry.ContainsKey(nodeId);
    }

    /// <summary>Routes a key to its owning node.</summary>
    /// <param name="key">The key to route.</param>
    /// <returns>The owning node.</returns>
    /// <exception cref="InvalidOperationException">No nodes have been added.</exception>
    public TNode GetNode(TKey key)
    {
        Snapshot snapshot = _snapshot;
        TNode[] nodes = snapshot.Nodes;
        if (nodes.Length == 0)
            throw new InvalidOperationException("The anchor is empty; add at least one node before routing keys.");

        return nodes[Route(snapshot.Buckets, (uint)_keyHasher.Hash(key))];
    }

    /// <summary>
    /// Attempts to route a key to its owning node, returning <c>false</c> instead of throwing when no nodes have been
    /// added.
    /// </summary>
    /// <param name="key">The key to route.</param>
    /// <param name="node">
    /// When this method returns <c>true</c>, the owning node; otherwise the default value of
    /// <typeparamref name="TNode"/>.
    /// </param>
    /// <returns><c>true</c> if the key was routed; <c>false</c> if the anchor is empty.</returns>
    public bool TryGetNode(TKey key, out TNode node)
    {
        Snapshot snapshot = _snapshot;
        TNode[] nodes = snapshot.Nodes;
        if (nodes.Length == 0)
        {
            node = default!;
            return false;
        }

        node = nodes[Route(snapshot.Buckets, (uint)_keyHasher.Hash(key))];
        return true;
    }

    /// <summary>
    /// Returns up to <paramref name="count"/> <em>distinct</em> nodes for a key: its owner, then the owners of the key
    /// rehashed with successive salts.
    /// </summary>
    /// <param name="key">The key to route.</param>
    /// <param name="count">The maximum number of distinct nodes to return. <c>0</c> returns an empty list.</param>
    /// <returns>
    /// The distinct nodes, owner first. Fewer than <paramref name="count"/> are returned when there are fewer nodes;
    /// an empty list when there are none.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <remarks>
    /// Allocates the returned array, plus — with more than 1,024 physical nodes — a seen-set rented from
    /// <see cref="ArrayPool{T}.Shared"/>, which allocates only when the pool has no buffer to lend. On a per-request
    /// path, prefer <see cref="GetReplicas(TKey, Span{TNode})"/>.
    /// </remarks>
    public IReadOnlyList<TNode> GetReplicas(TKey key, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "Replica count must be non-negative.");

        Snapshot snapshot = _snapshot;
        int take = Math.Min(count, snapshot.Nodes.Length);
        if (take == 0)
            return Array.Empty<TNode>();

        var replicas = new TNode[take];
        WalkReplicas(snapshot, (uint)_keyHasher.Hash(key), replicas);
        return replicas;
    }

    /// <summary>
    /// Writes the <em>distinct</em> nodes for a key into <paramref name="destination"/> — the allocation-free form of
    /// <see cref="GetReplicas(TKey, int)"/>, with the buffer's length as the replica count.
    /// </summary>
    /// <param name="key">The key to route.</param>
    /// <param name="destination">
    /// The buffer to fill, owner first. Its length is the number of distinct nodes asked for; an empty buffer asks for
    /// none.
    /// </param>
    /// <returns>
    /// The number of nodes written: <c>destination.Length</c>, or <see cref="NodeCount"/> when there are fewer nodes;
    /// <c>0</c> when there are none. Elements past the returned count are left unchanged.
    /// </returns>
    /// <remarks>
    /// Writes exactly the nodes <see cref="GetReplicas(TKey, int)"/> returns for the same count, in the same order,
    /// read from one consistent snapshot. Nothing is allocated with up to 1,024 physical nodes, where the walk's
    /// seen-set lives on the stack; a larger fleet rents it from <see cref="ArrayPool{T}.Shared"/>.
    /// </remarks>
    public int GetReplicas(TKey key, Span<TNode> destination)
    {
        Snapshot snapshot = _snapshot;
        int take = Math.Min(destination.Length, snapshot.Nodes.Length);
        if (take == 0)
            return 0;

        WalkReplicas(snapshot, (uint)_keyHasher.Hash(key), destination.Slice(0, take));
        return take;
    }

    // The paper's GETBUCKET, returning the owning node's index. The caller guarantees at least one working bucket.
    // While the key sits on a removed bucket b, it rehashes into [0, removedAt[b]) — the working list as it stood
    // right after b left — and follows each candidate's successor chain past every bucket removed no later than b.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Route(Bucket[] buckets, uint keyHash)
    {
        int b = Reduce(RingHash.Mix64(InitialDomain, keyHash), buckets.Length);
        while (true)
        {
            Bucket bucket = buckets[b];
            int removedAt = bucket.RemovedAt;
            if (removedAt == 0)
                return bucket.Node;

            int h = Reduce(RingHash.Mix64((uint)b, keyHash), removedAt);
            while (buckets[h].RemovedAt >= removedAt)
                h = buckets[h].Next;

            b = h;
        }
    }

    // Lemire's multiply-shift range reduction of the high 32 bits of a 64-bit mix into [0, range).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Reduce(ulong mix, int range) => (int)(((mix >> 32) * (uint)range) >> 32);

    // Fills `replicas` with the owner, then distinct owners of salted routes, then — if the salted draws run out —
    // the unreturned nodes in index (ordinal identity) order. The caller guarantees 1 <= replicas.Length <= NodeCount.
    private static void WalkReplicas(Snapshot snapshot, uint keyHash, Span<TNode> replicas)
    {
        Bucket[] buckets = snapshot.Buckets;
        TNode[] nodes = snapshot.Nodes;

        int owner = Route(buckets, keyHash);
        replicas[0] = nodes[owner];
        if (replicas.Length == 1)
            return;

        // One bit per physical node, set once that node has been written.
        int words = (nodes.Length + 63) >> 6;
        ulong[]? rented = null;
        Span<ulong> seen = words <= StackSeenWords
            ? stackalloc ulong[StackSeenWords]
            : (rented = ArrayPool<ulong>.Shared.Rent(words));
        seen = seen.Slice(0, words);
        seen.Clear();

        try
        {
            seen[owner >> 6] |= 1UL << (owner & 63);
            int written = 1;
            int draws = 4 * replicas.Length + 16;
            for (uint salt = 1; written < replicas.Length && salt <= (uint)draws; salt++)
            {
                uint saltedHash = (uint)(RingHash.Mix64(SaltDomain | salt, keyHash) >> 32);
                written += TryWrite(Route(buckets, saltedHash), seen, nodes, replicas, written);
            }

            for (int index = 0; written < replicas.Length; index++)
                written += TryWrite(index, seen, nodes, replicas, written);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<ulong>.Shared.Return(rented);
        }
    }

    // Writes nodes[index] at replicas[written] unless it was already written; returns the number written (0 or 1).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TryWrite(int index, Span<ulong> seen, TNode[] nodes, Span<TNode> replicas, int written)
    {
        ref ulong word = ref seen[index >> 6];
        ulong bit = 1UL << (index & 63);
        if ((word & bit) != 0)
            return 0;

        word |= bit;
        replicas[written] = nodes[index];
        return 1;
    }

    // The paper's ADDBUCKET: restore the most recently removed bucket to the working list.
    private int AddBucket()
    {
        int b = _removed[--_removedCount];
        _removedAt[b] = 0;
        _location[_working[_workingCount]] = _workingCount;
        _working[_location[b]] = b;
        _next[b] = b;
        _workingCount++;
        return b;
    }

    // The paper's REMOVEBUCKET: the last working bucket takes b's place in the working list, and b records the
    // shrunken count and that replacement.
    private void RemoveBucket(int b)
    {
        _removed[_removedCount++] = b;
        _workingCount--;
        _removedAt[b] = _workingCount;
        int last = _working[_workingCount];
        _working[_location[b]] = last;
        _next[b] = last;
        _location[last] = _location[b];
    }

    // The registered nodes, minus `exclude` when it is non-null.
    private List<KeyValuePair<string, Registration>> Members(string? exclude)
    {
        var members = new List<KeyValuePair<string, Registration>>(_registry.Count + 1);
        foreach (KeyValuePair<string, Registration> entry in _registry)
        {
            if (!string.Equals(entry.Key, exclude, StringComparison.Ordinal))
                members.Add(entry);
        }

        return members;
    }

    // Sorts `members` by ordinal identity — the node index order — and allocates the snapshot they will need, without
    // reading the anchor. An empty member list publishes the shared empty snapshot.
    private Snapshot Allocate(List<KeyValuePair<string, Registration>> members)
    {
        if (members.Count == 0)
            return Snapshot.Empty;

        members.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        return new Snapshot(new Bucket[_capacity], new TNode[members.Count]);
    }

    // Copies the anchor's routing state into a snapshot from Allocate. Allocates nothing.
    private void Fill(Snapshot snapshot, List<KeyValuePair<string, Registration>> members)
    {
        Bucket[] buckets = snapshot.Buckets;
        if (buckets.Length == 0)
            return;

        for (int b = 0; b < buckets.Length; b++)
            buckets[b] = new Bucket(_removedAt[b], _next[b], -1);

        TNode[] nodes = snapshot.Nodes;
        for (int i = 0; i < members.Count; i++)
        {
            Registration registration = members[i].Value;
            nodes[i] = registration.Node;
            foreach (int b in registration.Buckets)
                buckets[b].Node = i;
        }
    }

    private sealed class Registration
    {
        internal Registration(TNode node, int[] buckets)
        {
            Node = node;
            Buckets = buckets;
        }

        internal TNode Node { get; }

        // The node's buckets, in the order Add took them.
        internal int[] Buckets { get; }
    }

    // One bucket's routing state, packed so a lookup step reads one 12-byte record.
    private struct Bucket
    {
        internal int RemovedAt;
        internal int Next;
        internal int Node;

        internal Bucket(int removedAt, int next, int node)
        {
            RemovedAt = removedAt;
            Next = next;
            Node = node;
        }
    }

    // An immutable routing snapshot: the anchor's per-bucket state plus each working bucket's node index into Nodes.
    // Published atomically via the volatile _snapshot field so readers never observe a half-applied change.
    private sealed class Snapshot
    {
        internal static readonly Snapshot Empty = new Snapshot(Array.Empty<Bucket>(), Array.Empty<TNode>());

        internal Snapshot(Bucket[] buckets, TNode[] nodes)
        {
            Buckets = buckets;
            Nodes = nodes;
        }

        internal Bucket[] Buckets { get; }

        internal TNode[] Nodes { get; }
    }
}

/// <summary>
/// An <see cref="AnchorHash{TNode, TKey, THasher}"/> specialized for <see cref="string"/> keys with the deterministic,
/// cross-runtime <see cref="StringXxHash3Hasher"/> — the common case, so callers routing string keys avoid spelling
/// out the three type arguments.
/// </summary>
/// <typeparam name="TNode">The node payload returned by a lookup.</typeparam>
public sealed class StringAnchorHash<TNode> : AnchorHash<TNode, string, StringXxHash3Hasher>
{
    /// <summary>
    /// Initializes a new, empty <see cref="StringAnchorHash{TNode}"/>.
    /// </summary>
    /// <param name="capacity">The number of buckets, fixed for the life of the instance; see the base constructor.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="capacity"/> is less than 1 or greater than <see cref="AnchorHash{TNode, TKey, THasher}.MaxCapacity"/>.
    /// </exception>
    public StringAnchorHash(int capacity = DefaultCapacity)
        : base(capacity)
    {
    }
}
