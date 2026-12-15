using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace Celerity.Collections;

/// <summary>
/// A <b>build-once, immutable</b> map from IP prefixes (<see cref="IPNetwork"/>, IPv4 and IPv6 in one table) to
/// values that answers <b>longest-prefix match</b>: the most specific stored prefix covering an address, in at
/// most six node reads for an IPv4 address (22 for IPv6) however many prefixes the table holds.
/// </summary>
/// <remarks>
/// <para>
/// "Which of these CIDR prefixes is the most specific one that covers this address?" is the lookup behind a
/// routing table, a GeoIP or ASN database, an allow or block list with exceptions (<c>10.0.0.0/8</c> blocked,
/// <c>10.1.2.0/24</c> allowed), and per-network rate limits or tenant settings. .NET can test one prefix at a
/// time with <see cref="IPNetwork.Contains"/> and has nothing that answers over many. The usual hand-roll is
/// one <see cref="Dictionary{TKey, TValue}"/> per prefix length, probed from the longest length present down
/// to the shortest with the address masked each time: a table with twenty distinct lengths costs up to twenty
/// hash probes a lookup, each a likely cache miss once the table is large. Those probes are what this type
/// saves, so its lead depends on how many lengths a lookup has to try: with only one to three, the hand-roll
/// needs at most three probes and can be the faster of the two, depending on how deep the trie descends for
/// the addresses looked up.
/// </para>
/// <para>
/// <b>Layout.</b> This is the compressed trie of Asai &amp; Ohara's <i>Poptrie</i> (SIGCOMM 2015). Each node
/// consumes six bits of the address, so an IPv4 lookup reads at most six nodes. A lookup descends as deep as
/// the longest stored prefix along the address's path, whatever length it finally matches: where no stored
/// prefix on that path is longer than <c>/24</c>, it reads at most four. A node is two 64-bit bitmaps and two
/// base indices (24 bytes): one bitmap marks which of the 64 slots descend to a child, the other where a run of
/// equal answers starts, and a population count over either turns a slot into an index into the node's
/// contiguous children or answers. Every slot that does not descend already holds the longest match for its
/// range (the shorter prefixes are pushed down at build), so a lookup stops at the first slot without a child
/// and never backtracks. IPv6 uses the same nodes, at most 22 deep; where the longest prefix on an address's
/// path is <c>/32</c> to <c>/64</c>, it stops within six to eleven.
/// </para>
/// <para>
/// <b>Build once, query many.</b> There is no mutating member, which matches how these tables are used: a
/// routing, GeoIP or blocklist update builds a new table and swaps the reference. Building sorts the prefixes,
/// <c>O(n log n)</c>, then visits each trie node once. The type holds no mutable state a lookup can observe,
/// so an instance is safe to share across threads (as long as the values themselves are).
/// </para>
/// <para>
/// <b>Families.</b> IPv4 and IPv6 prefixes live in separate tries, and an address is looked up only against
/// its own family. An IPv4-mapped IPv6 address (<c>::ffff:192.0.2.1</c>) is therefore an IPv6 address here,
/// although <see cref="IPNetwork.Contains"/> on .NET 10 matches one against IPv4 networks too; call
/// <see cref="IPAddress.MapToIPv4"/> first to match it against IPv4 prefixes. An IPv6
/// <see cref="IPAddress.ScopeId"/> is ignored, on the addresses looked up and on the stored prefixes alike (see
/// the constructor).
/// </para>
/// <para>
/// The <see cref="IReadOnlyDictionary{TKey, TValue}"/> members (<see cref="TryGetValue"/>, the indexer,
/// <see cref="ContainsKey"/>) look up an <i>exact</i> prefix, by binary search over the sorted prefixes.
/// Enumeration is in ascending order: IPv4 before IPv6, then by address, then shorter prefix first.
/// </para>
/// </remarks>
/// <typeparam name="TValue">The value type. Any type, including a reference type or <c>null</c> values.</typeparam>
/// <example>
/// <code>
/// var acl = new IpPrefixTable&lt;string&gt;(new Dictionary&lt;IPNetwork, string&gt;
/// {
///     [IPNetwork.Parse("0.0.0.0/0")] = "allow",
///     [IPNetwork.Parse("10.0.0.0/8")] = "deny",
///     [IPNetwork.Parse("10.1.2.0/24")] = "allow",
///     [IPNetwork.Parse("2001:db8::/32")] = "deny",
/// });
///
/// acl.TryGetLongestPrefix(IPAddress.Parse("10.1.2.3"), out string? rule);       // "allow" (the /24)
/// acl.TryGetLongestPrefix(IPAddress.Parse("10.9.9.9"), out IPNetwork match, out rule);
///                                                     // match = 10.0.0.0/8, rule = "deny"
/// acl.TryGetLongestPrefixV4(0xC0000201, out rule);    // 192.0.2.1, no allocation: "allow" (the /0)
/// acl.TryGetLongestPrefix(IPAddress.Parse("2001:db9::1"), out rule);           // false: no IPv6 match
/// </code>
/// </example>
public sealed class IpPrefixTable<TValue> : IReadOnlyDictionary<IPNetwork, TValue>
{
    /// <summary>
    /// The most prefixes a table holds: 2^26 (67,108,864), well past any real routing table (the full IPv4
    /// Internet table is about a million prefixes) and low enough that the trie's node count cannot overflow
    /// an array index.
    /// </summary>
    public const int MaxCount = 1 << 26;

    // Bits a node consumes: 64 slots, so each node's child and leaf maps are one ulong each.
    private const int Stride = 6;
    private const int SlotShift = 64 - Stride;

    // The roots sit at fixed positions; every other node is a child and lives in its parent's child block.
    private const int V4Root = 0;
    private const int V6Root = 1;

    private readonly Node[] _nodes;

    // Each leaf is the index of the longest stored prefix covering its slot run, or -1 for no match.
    private readonly int[] _leaves;

    // IPv4 prefixes as (address << 8) | length, ascending: the same order as (address, length).
    private readonly ulong[] _v4Keys;

    // IPv6 prefixes as left-aligned bits and lengths, ascending by (bits, length).
    private readonly UInt128[] _v6Bits;
    private readonly byte[] _v6Lengths;

    // The values: IPv4 entries first, in _v4Keys order, then IPv6 entries in _v6Bits order.
    private readonly TValue[] _values;


    /// <summary>
    /// Builds the table from <paramref name="source"/>, whose entries may be in any order and may mix IPv4 and
    /// IPv6 prefixes.
    /// </summary>
    /// <param name="source">
    /// The prefixes and their values. They are copied, so the caller's collection may be reused. Any
    /// <see cref="ICollection{T}"/> (including a <see cref="Dictionary{TKey, TValue}"/> or an array) is sized
    /// from its <c>Count</c>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="source"/> holds the same prefix twice, or more than <see cref="MaxCount"/> entries. A
    /// counted source is checked for size before anything is allocated.
    /// </exception>
    /// <remarks>
    /// A duplicate prefix is an error, as it is for <see cref="Dictionary{TKey, TValue}"/>, rather than a silent
    /// choice of one of the values. Two prefixes are the same when they have the same family, address and
    /// length; <c>10.0.0.0/8</c> and <c>10.0.0.0/16</c> are different prefixes. An IPv6 scope id is not part
    /// of a prefix here: <c>fe80::%2/64</c> and <c>fe80::%3/64</c>, which <see cref="IPNetwork.Equals(IPNetwork)"/>
    /// tells apart, are the same prefix, and the prefixes the table hands back carry no scope id. A <c>default</c>
    /// <see cref="IPNetwork"/> is <c>0.0.0.0/0</c>, as the BCL treats it.
    /// </remarks>
    public IpPrefixTable(IEnumerable<KeyValuePair<IPNetwork, TValue>> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        KeyValuePair<IPNetwork, TValue>[] pairs;
        int count;
        if (source is ICollection<KeyValuePair<IPNetwork, TValue>> collection)
        {
            int length = collection.Count;
            ThrowIfTooLong(length);
            pairs = new KeyValuePair<IPNetwork, TValue>[length];

            // Differs from `length` only when the source changed after it was counted; the slots past `count`
            // hold nothing the caller supplied. A source that grew may have passed the ceiling meanwhile.
            count = CountedSource.Read(collection, ref pairs, 0);
            ThrowIfTooLong(count);
        }
        else
        {
            pairs = source.ToArray();
            ThrowIfTooLong(pairs.Length);
            count = pairs.Length;
        }

        // Split by family, normalizing each prefix to (bits, length).
        int v4Count = 0;
        for (int i = 0; i < count; i++)
        {
            if (pairs[i].Key.BaseAddress.AddressFamily == AddressFamily.InterNetwork)
                v4Count++;
        }

        int v6Count = count - v4Count;
        var v4Keys = new ulong[v4Count];
        var v4Order = new int[v4Count];
        var v6Keys = new V6Key[v6Count];
        var v6Order = new int[v6Count];
        Span<byte> bytes = stackalloc byte[16];
        int a = 0, b = 0;
        for (int i = 0; i < count; i++)
        {
            IPNetwork network = pairs[i].Key;
            int prefixLength = network.PrefixLength;
            network.BaseAddress.TryWriteBytes(bytes, out int written);
            if (written == 4)
            {
                uint bits = BinaryPrimitives.ReadUInt32BigEndian(bytes) & V4Mask(prefixLength);
                v4Keys[a] = ((ulong)bits << 8) | (uint)prefixLength;
                v4Order[a++] = i;
            }
            else
            {
                UInt128 bits = BinaryPrimitives.ReadUInt128BigEndian(bytes) & V6Mask(prefixLength);
                v6Keys[b] = new V6Key(bits, (byte)prefixLength);
                v6Order[b++] = i;
            }
        }

        Array.Sort(v4Keys, v4Order);
        Array.Sort(v6Keys, v6Order);

        for (int i = 1; i < v4Count; i++)
        {
            if (v4Keys[i] == v4Keys[i - 1])
                throw Duplicate(pairs[v4Order[i]].Key);
        }

        for (int i = 1; i < v6Count; i++)
        {
            if (v6Keys[i].CompareTo(v6Keys[i - 1]) == 0)
                throw Duplicate(pairs[v6Order[i]].Key);
        }

        var values = new TValue[count];
        var bitsForBuild = new UInt128[count];
        var lengthsForBuild = new byte[count];
        var v6Bits = new UInt128[v6Count];
        var v6Lengths = new byte[v6Count];
        for (int i = 0; i < v4Count; i++)
        {
            values[i] = pairs[v4Order[i]].Value;
            bitsForBuild[i] = (UInt128)(v4Keys[i] >> 8) << 96;
            lengthsForBuild[i] = (byte)v4Keys[i];
        }

        for (int i = 0; i < v6Count; i++)
        {
            values[v4Count + i] = pairs[v6Order[i]].Value;
            v6Bits[i] = v6Keys[i].Bits;
            v6Lengths[i] = v6Keys[i].Length;
            bitsForBuild[v4Count + i] = v6Keys[i].Bits;
            lengthsForBuild[v4Count + i] = v6Keys[i].Length;
        }

        var builder = new Builder(bitsForBuild, lengthsForBuild, count);
        builder.BuildRoot(V4Root, 0, v4Count);
        builder.BuildRoot(V6Root, v4Count, count);

        _nodes = builder.Nodes;
        _leaves = builder.Leaves;
        _v4Keys = v4Keys;
        _v6Bits = v6Bits;
        _v6Lengths = v6Lengths;
        _values = values;
    }

    /// <summary>Gets the number of prefixes in the table, IPv4 and IPv6 together.</summary>
    public int Count => _values.Length;

    /// <summary>Gets the number of IPv4 prefixes. They come first in enumeration order.</summary>
    public int IPv4Count => _v4Keys.Length;

    /// <summary>Gets the number of IPv6 prefixes. They follow the IPv4 prefixes in enumeration order.</summary>
    public int IPv6Count => _v6Bits.Length;

    /// <summary>
    /// Gets the prefixes in enumeration order (IPv4 before IPv6, then by address, then shorter first).
    /// </summary>
    /// <remarks>
    /// The table stores its prefixes as packed numbers, so each one read here is a new <see cref="IPNetwork"/>
    /// over a new <see cref="IPAddress"/>. That costs one allocation for an IPv4 prefix and two for an IPv6 one
    /// (an IPv6 <see cref="IPAddress"/> keeps its address in an array of its own), and it means a caller cannot
    /// change the table by writing to a returned address (<see cref="IPAddress"/> has a writable
    /// <see cref="IPAddress.ScopeId"/> and an obsolete writable <c>Address</c>).
    /// </remarks>
    public IEnumerable<IPNetwork> Keys
    {
        get
        {
            for (int i = 0; i < _values.Length; i++)
                yield return NetworkAt(i);
        }
    }

    /// <summary>Gets the values in the same order as <see cref="Keys"/>, as a read-only span over the table's storage.</summary>
    public ReadOnlySpan<TValue> Values => _values;

    // Wrapped, so a caller cannot cast the interface views back to the backing arrays and write through them.
    IEnumerable<IPNetwork> IReadOnlyDictionary<IPNetwork, TValue>.Keys => Keys;

    IEnumerable<TValue> IReadOnlyDictionary<IPNetwork, TValue>.Values => Array.AsReadOnly(_values);

    /// <summary>Gets the value mapped to exactly the prefix <paramref name="key"/>.</summary>
    /// <param name="key">The prefix to look up.</param>
    /// <returns>The value mapped to the prefix.</returns>
    /// <exception cref="KeyNotFoundException">The table does not hold the prefix <paramref name="key"/>.</exception>
    /// <remarks>
    /// This is an exact lookup: a table holding only <c>10.0.0.0/8</c> has no entry for <c>10.1.0.0/16</c>. For
    /// the most specific prefix covering an address use <see cref="TryGetLongestPrefix(IPAddress, out TValue)"/>.
    /// </remarks>
    public TValue this[IPNetwork key]
    {
        get
        {
            int index = IndexOfKey(key);
            if (index >= 0)
                return _values[index];

            throw new KeyNotFoundException($"The given prefix '{key}' was not present in the table.");
        }
    }

    /// <summary>Determines whether the table holds exactly the prefix <paramref name="key"/>.</summary>
    /// <param name="key">The prefix to locate.</param>
    /// <returns><c>true</c> if the prefix is present.</returns>
    public bool ContainsKey(IPNetwork key) => IndexOfKey(key) >= 0;

    /// <summary>Gets the value mapped to exactly the prefix <paramref name="key"/>, if there is one.</summary>
    /// <param name="key">The prefix to look up.</param>
    /// <param name="value">The mapped value, or <c>default</c> when the prefix is absent.</param>
    /// <returns><c>true</c> if the prefix is present.</returns>
    public bool TryGetValue(IPNetwork key, [MaybeNullWhen(false)] out TValue value)
    {
        int index = IndexOfKey(key);
        if (index >= 0)
        {
            value = _values[index];
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Determines whether any prefix maps to <paramref name="value"/>, compared with
    /// <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    /// <param name="value">The value to locate; may be <c>null</c> for a reference type.</param>
    /// <returns><c>true</c> if some prefix maps to the value.</returns>
    /// <remarks>A linear scan of the values, <c>O(n)</c>, as on <see cref="Dictionary{TKey, TValue}"/>.</remarks>
    public bool ContainsValue(TValue value) => Array.IndexOf(_values, value) >= 0;

    /// <summary>
    /// Finds the longest (most specific) stored prefix that covers <paramref name="address"/> and returns its
    /// value.
    /// </summary>
    /// <param name="address">The address to match, IPv4 or IPv6.</param>
    /// <param name="value">The value of the longest covering prefix, or <c>default</c> when none covers it.</param>
    /// <returns><c>true</c> if some prefix of the address's family covers it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is <c>null</c>.</exception>
    /// <remarks>Does not allocate.</remarks>
    public bool TryGetLongestPrefix(IPAddress address, [MaybeNullWhen(false)] out TValue value) =>
        TryGetValueAt(Find(address), out value);

    /// <summary>
    /// Finds the longest (most specific) stored prefix that covers <paramref name="address"/>, returning the
    /// prefix as well as its value.
    /// </summary>
    /// <param name="address">The address to match, IPv4 or IPv6.</param>
    /// <param name="prefix">The longest covering prefix, or <c>default</c> when none covers the address.</param>
    /// <param name="value">Its value, or <c>default</c> when none covers the address.</param>
    /// <returns><c>true</c> if some prefix of the address's family covers it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is <c>null</c>.</exception>
    /// <remarks>
    /// A match allocates the returned prefix's <see cref="IPAddress"/>, a new instance on every call, so writing
    /// to it cannot change the table. Use <see cref="TryGetLongestPrefix(IPAddress, out TValue)"/> to look up
    /// without allocating.
    /// </remarks>
    public bool TryGetLongestPrefix(IPAddress address, out IPNetwork prefix, [MaybeNullWhen(false)] out TValue value)
    {
        int index = Find(address);
        if (index >= 0)
        {
            prefix = NetworkAt(index);
            value = _values[index];
            return true;
        }

        prefix = default;
        value = default;
        return false;
    }

    /// <summary>
    /// Finds the longest stored prefix that covers the address in <paramref name="address"/>, given as its
    /// bytes in network order: four for IPv4 or sixteen for IPv6 (what <see cref="IPAddress.TryWriteBytes"/>
    /// writes).
    /// </summary>
    /// <param name="address">The address's bytes, most significant first.</param>
    /// <param name="value">The value of the longest covering prefix, or <c>default</c> when none covers it.</param>
    /// <returns><c>true</c> if some prefix of the address's family covers it.</returns>
    /// <exception cref="ArgumentException"><paramref name="address"/> is neither 4 nor 16 bytes long.</exception>
    public bool TryGetLongestPrefix(ReadOnlySpan<byte> address, [MaybeNullWhen(false)] out TValue value)
    {
        int index = address.Length switch
        {
            4 => FindV4(BinaryPrimitives.ReadUInt32BigEndian(address)),
            16 => FindV6(BinaryPrimitives.ReadUInt128BigEndian(address)),
            _ => throw BadAddressLength(address.Length),
        };
        return TryGetValueAt(index, out value);
    }

    /// <summary>
    /// Finds the longest stored IPv4 prefix that covers <paramref name="address"/>, given as a 32-bit number
    /// with the first octet most significant (<c>192.0.2.1</c> is <c>0xC0000201</c>).
    /// </summary>
    /// <param name="address">The IPv4 address as a number.</param>
    /// <param name="value">The value of the longest covering prefix, or <c>default</c> when none covers it.</param>
    /// <returns><c>true</c> if some IPv4 prefix covers the address.</returns>
    public bool TryGetLongestPrefixV4(uint address, [MaybeNullWhen(false)] out TValue value) =>
        TryGetValueAt(FindV4(address), out value);

    /// <summary>
    /// Finds the longest stored IPv6 prefix that covers <paramref name="address"/>, given as a 128-bit number
    /// with the first byte most significant.
    /// </summary>
    /// <param name="address">The IPv6 address as a number.</param>
    /// <param name="value">The value of the longest covering prefix, or <c>default</c> when none covers it.</param>
    /// <returns><c>true</c> if some IPv6 prefix covers the address.</returns>
    public bool TryGetLongestPrefixV6(UInt128 address, [MaybeNullWhen(false)] out TValue value) =>
        TryGetValueAt(FindV6(address), out value);

    /// <summary>Returns an enumerator over the entries in ascending order, IPv4 before IPv6.</summary>
    /// <returns>A struct enumerator over the entries.</returns>
    /// <remarks>
    /// Each entry's prefix is a new <see cref="IPNetwork"/> over a new <see cref="IPAddress"/>, so enumeration
    /// allocates one address an entry (see <see cref="Keys"/>).
    /// </remarks>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<IPNetwork, TValue>> IEnumerable<KeyValuePair<IPNetwork, TValue>>.GetEnumerator() =>
        GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // The prefix at `index` in enumeration order, over a fresh IPAddress the caller may keep or change.
    private IPNetwork NetworkAt(int index)
    {
        Span<byte> bytes = stackalloc byte[16];
        int v4Count = _v4Keys.Length;
        if (index < v4Count)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)(_v4Keys[index] >> 8));
            return new IPNetwork(new IPAddress(bytes[..4]), (int)(_v4Keys[index] & 0xFF));
        }

        BinaryPrimitives.WriteUInt128BigEndian(bytes, _v6Bits[index - v4Count]);
        return new IPNetwork(new IPAddress(bytes), _v6Lengths[index - v4Count]);
    }

    private bool TryGetValueAt(int index, [MaybeNullWhen(false)] out TValue value)
    {
        if (index >= 0)
        {
            value = _values[index];
            return true;
        }

        value = default;
        return false;
    }

    private int Find(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out int written);
        return written == 4
            ? FindV4(BinaryPrimitives.ReadUInt32BigEndian(bytes))
            : FindV6(BinaryPrimitives.ReadUInt128BigEndian(bytes));
    }

    // The index of the longest IPv4 prefix covering `address`, or -1.
    private int FindV4(uint address)
    {
        Node[] nodes = _nodes;

        // Left-aligned in 64 bits, so each level takes the top six bits and shifts them out. Past bit 32 the
        // shifted-in zeros are the padding the builder assumed for the last, two-bit level.
        ulong key = (ulong)address << 32;
        ref Node node = ref nodes[V4Root];
        while (true)
        {
            ulong bit = 1UL << (int)(key >> SlotShift);
            if ((node.ChildBits & bit) == 0)
                return _leaves[node.LeafBase + BitOperations.PopCount(node.LeafBits & (bit | (bit - 1))) - 1];

            node = ref nodes[node.ChildBase + BitOperations.PopCount(node.ChildBits & (bit - 1))];
            key <<= Stride;
        }
    }

    // The index of the longest IPv6 prefix covering `address`, or -1.
    private int FindV6(UInt128 address)
    {
        Node[] nodes = _nodes;
        ulong high = (ulong)(address >> 64);
        ulong low = (ulong)address;
        ref Node node = ref nodes[V6Root];
        while (true)
        {
            ulong bit = 1UL << (int)(high >> SlotShift);
            if ((node.ChildBits & bit) == 0)
                return _leaves[node.LeafBase + BitOperations.PopCount(node.LeafBits & (bit | (bit - 1))) - 1];

            node = ref nodes[node.ChildBase + BitOperations.PopCount(node.ChildBits & (bit - 1))];
            high = (high << Stride) | (low >> SlotShift);
            low <<= Stride;
        }
    }

    // The position of exactly `key` in enumeration order, or -1.
    private int IndexOfKey(IPNetwork key)
    {
        Span<byte> bytes = stackalloc byte[16];
        key.BaseAddress.TryWriteBytes(bytes, out int written);
        int prefixLength = key.PrefixLength;
        if (written == 4)
        {
            uint bits = BinaryPrimitives.ReadUInt32BigEndian(bytes) & V4Mask(prefixLength);
            int index = Array.BinarySearch(_v4Keys, ((ulong)bits << 8) | (uint)prefixLength);
            return index >= 0 ? index : -1;
        }

        var target = new V6Key(BinaryPrimitives.ReadUInt128BigEndian(bytes) & V6Mask(prefixLength), (byte)prefixLength);
        int lo = 0, hi = _v6Bits.Length - 1;
        while (lo <= hi)
        {
            int mid = (int)((uint)(lo + hi) >> 1);
            int order = new V6Key(_v6Bits[mid], _v6Lengths[mid]).CompareTo(target);
            if (order == 0)
                return _v4Keys.Length + mid;

            if (order < 0)
                lo = mid + 1;
            else
                hi = mid - 1;
        }

        return -1;
    }

    // An IPNetwork's base address has no bits past its length, but masking keeps a hand-made one from
    // corrupting the build.
    private static uint V4Mask(int prefixLength) => prefixLength == 0 ? 0 : uint.MaxValue << (32 - prefixLength);

    private static UInt128 V6Mask(int prefixLength) => prefixLength == 0 ? UInt128.Zero : UInt128.MaxValue << (128 - prefixLength);

    private static ArgumentException Duplicate(IPNetwork prefix) =>
        new($"An item with the same key has already been added. Key: {prefix}", "source");

    private static ArgumentException BadAddressLength(int length) =>
        new($"An address is 4 bytes (IPv4) or 16 bytes (IPv6) long, not {length}.", "address");

    private static void ThrowIfTooLong(int length)
    {
        if (length > MaxCount)
            throw new ArgumentException($"An IpPrefixTable holds at most {MaxCount} prefixes.", "source");
    }

    // One trie node: bit v of ChildBits says slot v descends, to the child at ChildBase + (set bits below v);
    // otherwise its answer is the leaf at LeafBase + (set bits of LeafBits at or below v) - 1, since LeafBits
    // marks the slots where a run of equal answers starts (the slots that descend take no part in the runs).
    private readonly struct Node(ulong childBits, ulong leafBits, int childBase, int leafBase)
    {
        public readonly ulong ChildBits = childBits;
        public readonly ulong LeafBits = leafBits;
        public readonly int ChildBase = childBase;
        public readonly int LeafBase = leafBase;
    }

    private readonly struct V6Key(UInt128 bits, byte length) : IComparable<V6Key>
    {
        public UInt128 Bits { get; } = bits;

        public byte Length { get; } = length;

        public int CompareTo(V6Key other)
        {
            int order = Bits.CompareTo(other.Bits);
            return order != 0 ? order : Length.CompareTo(other.Length);
        }
    }

    // Builds both tries over prefixes sorted by (left-aligned bits, length) within each family. Sorted that
    // way, the prefixes covering any one slot arrive shortest first (a longer prefix inside a shorter one has
    // bits at least as large, and equal bits sort by length), so painting them in order leaves each slot with
    // its longest match, and the prefixes under one slot are contiguous.
    private sealed class Builder(UInt128[] bits, byte[] lengths, int count)
    {
        private Node[] _nodes = new Node[Math.Max(2, count)];
        private int _nodeCount = 2; // the two roots
        private int[] _leaves = new int[Math.Max(2, count)];
        private int _leafCount;

        public Node[] Nodes => _nodes.AsSpan(0, _nodeCount).ToArray();

        public int[] Leaves => _leaves.AsSpan(0, _leafCount).ToArray();

        public void BuildRoot(int root, int lo, int hi)
        {
            // A /0 prefix sorts first and covers everything, so it is the root's inherited answer rather than
            // a slot painting.
            int inherited = lo < hi && lengths[lo] == 0 ? lo : -1;
            BuildNode(root, 0, lo, hi, inherited);
        }

        private void BuildNode(int node, int offset, int lo, int hi, int inherited)
        {
            Span<int> best = stackalloc int[1 << Stride];
            best.Fill(inherited);
            ulong childBits = 0;
            int end = offset + Stride;
            for (int i = lo; i < hi; i++)
            {
                int length = lengths[i];
                if (length <= offset)
                    continue; // painted (or inherited) above this node

                int slot = Slot(bits[i], offset);
                if (length <= end)
                    best.Slice(slot, 1 << (end - length)).Fill(i);
                else
                    childBits |= 1UL << slot;
            }

            ulong leafBits = 0;
            int leafBase = _leafCount;
            for (int v = 0; v < best.Length; v++)
            {
                if ((childBits & (1UL << v)) != 0)
                    continue;

                if (_leafCount == leafBase || best[v] != _leaves[_leafCount - 1])
                {
                    leafBits |= 1UL << v;
                    AppendLeaf(best[v]);
                }
            }

            int childCount = BitOperations.PopCount(childBits);
            int childBase = _nodeCount;
            EnsureNodeCapacity(_nodeCount + childCount);
            _nodeCount += childCount;
            _nodes[node] = new Node(childBits, leafBits, childBase, leafBase);

            int cursor = lo;
            int child = childBase;
            for (ulong remaining = childBits; remaining != 0; remaining &= remaining - 1)
            {
                int v = BitOperations.TrailingZeroCount(remaining);
                while (Slot(bits[cursor], offset) < v)
                    cursor++;

                int start = cursor;
                while (cursor < hi && Slot(bits[cursor], offset) == v)
                    cursor++;

                BuildNode(child++, end, start, cursor, best[v]);
            }
        }

        // The six bits of `value` from bit `offset` (counted from the top), as a slot number. For IPv4's last
        // level and IPv6's last level fewer than six real bits remain, and the zeros shifted in pad them.
        private static int Slot(UInt128 value, int offset) => (int)((value << offset) >> (128 - Stride));

        private void AppendLeaf(int leaf)
        {
            if (_leafCount == _leaves.Length)
                Array.Resize(ref _leaves, Grow(_leaves.Length));

            _leaves[_leafCount++] = leaf;
        }

        private void EnsureNodeCapacity(int needed)
        {
            if (needed > _nodes.Length)
                Array.Resize(ref _nodes, Math.Max(needed, Grow(_nodes.Length)));
        }

        private static int Grow(int length) => (int)Math.Min(Array.MaxLength, 2L * length);
    }

    /// <summary>
    /// Enumerates the entries in ascending order, IPv4 before IPv6. The enumerator itself is a struct, but each
    /// entry's prefix is created over a new <see cref="IPAddress"/>. The table is immutable, so there is no version
    /// to check.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<IPNetwork, TValue>>
    {
        private readonly IpPrefixTable<TValue> _table;
        private readonly TValue[] _values;
        private int _index;
        private KeyValuePair<IPNetwork, TValue> _current;

        internal Enumerator(IpPrefixTable<TValue> table)
        {
            _table = table;
            _values = table._values;
            _index = -1;
            _current = default;
        }

        /// <summary>Gets the entry at the current position.</summary>
        public readonly KeyValuePair<IPNetwork, TValue> Current => _current;

        readonly object IEnumerator.Current => _current;

        /// <summary>Advances to the next entry.</summary>
        /// <returns><c>true</c> while an entry remains; otherwise <c>false</c>.</returns>
        public bool MoveNext()
        {
            int next = _index + 1;
            if (next < _values.Length)
            {
                _index = next;
                _current = new KeyValuePair<IPNetwork, TValue>(_table.NetworkAt(next), _values[next]);
                return true;
            }

            _index = _values.Length;
            _current = default;
            return false;
        }

        /// <summary>Resets the enumerator to before the first entry.</summary>
        public void Reset()
        {
            _index = -1;
            _current = default;
        }

        /// <summary>Does nothing; the enumerator holds no resources.</summary>
        public readonly void Dispose()
        {
        }
    }
}
