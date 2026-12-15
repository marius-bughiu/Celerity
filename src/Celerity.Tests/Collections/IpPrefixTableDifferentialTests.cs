using System.Buffers.Binary;
using System.Net;
using Celerity.Collections;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Differential coverage for <see cref="IpPrefixTable{TValue}"/> against two independent oracles.
///
/// <para>
/// The CsCheck property generates the input's axes (how many IPv4 and IPv6 prefixes, how few base addresses they
/// are drawn around, and a seed) and checks every lookup overload against a scan of the stored prefixes with
/// <see cref="IPNetwork.Contains"/>, keeping the longest that covers the address. Drawing the prefixes around a
/// handful of bases makes them nest and abut, which is where a leaf-pushed trie goes wrong: a shorter prefix
/// lost under a longer one, or a run that does not resume after a hole. The queries are each prefix's first and
/// last address, the addresses either side of it, and random ones.
/// </para>
///
/// <para>
/// The seeded theories build tables of tens of thousands of prefixes, deep enough to fill every level, and check
/// them against the usual hand-roll this type replaces: one dictionary per prefix length, probed longest first.
/// </para>
/// </summary>
public class IpPrefixTableDifferentialTests
{
    private static readonly Gen<(int V4Count, int V6Count, int Bases, uint Seed)> GenTable =
        Gen.Select(Gen.Int[0, 160], Gen.Int[0, 80], Gen.Int[1, 12], Gen.UInt);

    [Fact]
    public void EveryLookup_ShouldMatchAScanOfIPNetworkContains()
    {
        GenTable.Sample(spec => AssertMatchesScan(spec.V4Count, spec.V6Count, spec.Bases, spec.Seed), iter: 100);
    }

    [Theory]
    [InlineData(1, 20_000, false)]
    [InlineData(2, 20_000, true)]
    [InlineData(3, 60_000, true)]
    public void IPv4Lookups_ShouldMatchThePerLengthDictionaryHandRoll(int seed, int count, bool clustered)
    {
        var random = new Random(seed);
        var stored = new Dictionary<(uint Bits, int Length), int>();
        uint[] blocks = Enumerable.Range(0, Math.Max(1, count / 20)).Select(_ => (uint)random.Next(1 << 16) << 16).ToArray();
        while (stored.Count < count)
        {
            int length = random.Next(0, 33);
            uint bits = (uint)random.NextInt64();
            if (clustered && length >= 16)
                bits = blocks[random.Next(blocks.Length)] | (bits & 0xFFFF);

            stored.TryAdd((bits & V4Mask(length), length), stored.Count);
        }

        var table = new IpPrefixTable<int>(stored.Select(p => new KeyValuePair<IPNetwork, int>(new IPNetwork(V4(p.Key.Bits), p.Key.Length), p.Value)));
        var byLength = new Dictionary<uint, int>?[33];
        foreach (var ((bits, length), value) in stored)
            (byLength[length] ??= new Dictionary<uint, int>()).Add(bits, value);

        var keys = stored.Keys.ToArray();
        for (int i = 0; i < 100_000; i++)
        {
            uint address = (uint)random.NextInt64();
            if (i % 2 == 0)
            {
                // Half the queries are drawn inside a stored prefix; the rest are random.
                var (bits, length) = keys[random.Next(keys.Length)];
                address = bits | (address & ~V4Mask(length));
            }

            int expected = -1;
            for (int length = 32; length >= 0 && expected < 0; length--)
            {
                if (byLength[length] is { } level && level.TryGetValue(address & V4Mask(length), out int value))
                    expected = value;
            }

            Assert.Equal(expected, table.TryGetLongestPrefixV4(address, out int actual) ? actual : -1);
        }
    }

    [Theory]
    [InlineData(4, 15_000)]
    [InlineData(5, 40_000)]
    public void IPv6Lookups_ShouldMatchThePerLengthDictionaryHandRoll(int seed, int count)
    {
        var random = new Random(seed);
        var stored = new Dictionary<(UInt128 Bits, int Length), int>();
        UInt128[] bases = Enumerable.Range(0, Math.Max(1, count / 50)).Select(_ => RandomUInt128(random)).ToArray();
        while (stored.Count < count)
        {
            // Mostly the lengths real IPv6 tables hold (/16 to /64), some host routes, some anything.
            int length = random.Next(10) switch
            {
                0 => random.Next(0, 129),
                1 => 128,
                _ => random.Next(16, 65),
            };
            UInt128 bits = bases[random.Next(bases.Length)] ^ (RandomUInt128(random) >> random.Next(16, 128));
            stored.TryAdd((bits & V6Mask(length), length), stored.Count);
        }

        var table = new IpPrefixTable<int>(stored.Select(p => new KeyValuePair<IPNetwork, int>(new IPNetwork(V6(p.Key.Bits), p.Key.Length), p.Value)));
        var byLength = new Dictionary<UInt128, int>?[129];
        foreach (var ((bits, length), value) in stored)
            (byLength[length] ??= new Dictionary<UInt128, int>()).Add(bits, value);

        var keys = stored.Keys.ToArray();
        for (int i = 0; i < 60_000; i++)
        {
            var (bits, length) = keys[random.Next(keys.Length)];
            UInt128 address = bits | (RandomUInt128(random) & ~V6Mask(length));
            if (i % 3 == 0)
                address ^= UInt128.One << random.Next(0, 128);

            int expected = -1;
            for (int l = 128; l >= 0 && expected < 0; l--)
            {
                if (byLength[l] is { } level && level.TryGetValue(address & V6Mask(l), out int value))
                    expected = value;
            }

            Assert.Equal(expected, table.TryGetLongestPrefixV6(address, out int actual) ? actual : -1);
        }
    }

    private static void AssertMatchesScan(int v4Count, int v6Count, int baseCount, uint seed)
    {
        var random = new Random((int)seed);
        uint[] v4Bases = Enumerable.Range(0, baseCount).Select(_ => (uint)random.NextInt64()).ToArray();
        UInt128[] v6Bases = Enumerable.Range(0, baseCount).Select(_ => RandomUInt128(random)).ToArray();

        var prefixes = new HashSet<IPNetwork>();
        for (int i = 0; i < v4Count; i++)
        {
            int length = random.Next(0, 33);
            uint bits = v4Bases[random.Next(baseCount)] ^ (uint)(random.NextInt64() >> random.Next(0, 64));
            prefixes.Add(new IPNetwork(V4(bits & V4Mask(length)), length));
        }

        for (int i = 0; i < v6Count; i++)
        {
            int length = random.Next(0, 129);
            UInt128 bits = v6Bases[random.Next(baseCount)] ^ (RandomUInt128(random) >> random.Next(0, 129));
            prefixes.Add(new IPNetwork(V6(bits & V6Mask(length)), length));
        }

        IPNetwork[] stored = prefixes.ToArray();
        var source = stored.Select((p, i) => new KeyValuePair<IPNetwork, string>(p, "v" + i)).ToArray();
        var valueOf = source.ToDictionary(p => p.Key, p => p.Value);

        // Both constructor paths: a counted array and a lazy sequence.
        AssertMatchesScan(new IpPrefixTable<string>(source), source, valueOf, random);
        AssertMatchesScan(new IpPrefixTable<string>(source.Select(p => p)), source, valueOf, random);
    }

    private static void AssertMatchesScan(IpPrefixTable<string> table, KeyValuePair<IPNetwork, string>[] source,
        Dictionary<IPNetwork, string> valueOf, Random random)
    {
        // Enumeration: IPv4 first, then by address bytes, then length.
        string[] expectedOrder = source
            .Select(p => p.Key)
            .OrderBy(p => p.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(p => Convert.ToHexString(p.BaseAddress.GetAddressBytes()), StringComparer.Ordinal)
            .ThenBy(p => p.PrefixLength)
            .Select(p => p.ToString())
            .ToArray();
        Assert.Equal(expectedOrder, table.Select(p => p.Key.ToString()));
        Assert.Equal(source.Length, table.Count);

        // Exact lookups, for every stored prefix and for a neighbour one bit longer and one bit shorter.
        foreach (var (prefix, value) in source)
        {
            Assert.Equal(value, table[prefix]);
            foreach (int delta in new[] { -1, 1 })
            {
                int length = prefix.PrefixLength + delta;
                int width = prefix.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
                if (length < 0 || length > width)
                    continue;

                var neighbour = new IPNetwork(Truncate(prefix.BaseAddress, length), length);
                Assert.Equal(valueOf.TryGetValue(neighbour, out string? expected), table.TryGetValue(neighbour, out string? actual));
                Assert.Equal(expected, actual);
            }
        }

        // Longest-prefix lookups.
        var queries = new List<IPAddress>();
        foreach (var (prefix, _) in source)
        {
            byte[] first = prefix.BaseAddress.GetAddressBytes();
            byte[] last = Last(first, prefix.PrefixLength);
            queries.Add(new IPAddress(first));
            queries.Add(new IPAddress(last));
            queries.Add(new IPAddress(Step(first, -1)));
            queries.Add(new IPAddress(Step(last, +1)));
        }

        for (int i = 0; i < 64; i++)
        {
            queries.Add(new IPAddress(BitConverter.GetBytes((uint)random.NextInt64())));
            queries.Add(new IPAddress(RandomBytes(random, 16)));
        }

        foreach (IPAddress query in queries)
        {
            IPNetwork? best = null;
            foreach (var (prefix, _) in source)
            {
                if (prefix.Contains(query) && (best is null || prefix.PrefixLength > best.Value.PrefixLength))
                    best = prefix;
            }

            string? expected = best is { } match ? valueOf[match] : null;

            Assert.Equal(best is not null, table.TryGetLongestPrefix(query, out string? value));
            Assert.Equal(expected, value);

            Assert.Equal(best is not null, table.TryGetLongestPrefix(query, out IPNetwork prefixFound, out value));
            Assert.Equal(expected, value);
            Assert.Equal(best ?? default, prefixFound);

            byte[] bytes = query.GetAddressBytes();
            Assert.Equal(best is not null, table.TryGetLongestPrefix(bytes, out value));
            Assert.Equal(expected, value);

            bool found = bytes.Length == 4
                ? table.TryGetLongestPrefixV4(BinaryPrimitives.ReadUInt32BigEndian(bytes), out value)
                : table.TryGetLongestPrefixV6(BinaryPrimitives.ReadUInt128BigEndian(bytes), out value);
            Assert.Equal(best is not null, found);
            Assert.Equal(expected, value);
        }
    }

    // The address with every bit past `length` cleared.
    private static IPAddress Truncate(IPAddress address, int length)
    {
        byte[] bytes = address.GetAddressBytes();
        for (int bit = length; bit < bytes.Length * 8; bit++)
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));

        return new IPAddress(bytes);
    }

    // The last address of the prefix starting at `first`: every bit past `length` set.
    private static byte[] Last(byte[] first, int length)
    {
        byte[] bytes = (byte[])first.Clone();
        for (int bit = length; bit < bytes.Length * 8; bit++)
            bytes[bit / 8] |= (byte)(0x80 >> (bit % 8));

        return bytes;
    }

    // The address one above or below, wrapping at the ends of the space.
    private static byte[] Step(byte[] address, int delta)
    {
        byte[] bytes = (byte[])address.Clone();
        for (int i = bytes.Length - 1; i >= 0; i--)
        {
            int next = bytes[i] + delta;
            bytes[i] = (byte)next;
            if (next is >= 0 and <= 255)
                break;
        }

        return bytes;
    }

    private static byte[] RandomBytes(Random random, int length)
    {
        var bytes = new byte[length];
        random.NextBytes(bytes);
        return bytes;
    }

    // Every bit uniform. NextInt64 never sets bit 63, so two of its draws would leave bits 127 and 63 clear, and no
    // generated IPv6 prefix would sit in the upper half of the address space.
    private static UInt128 RandomUInt128(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return BinaryPrimitives.ReadUInt128LittleEndian(bytes);
    }

    private static uint V4Mask(int length) => length == 0 ? 0 : uint.MaxValue << (32 - length);

    private static UInt128 V6Mask(int length) => length == 0 ? UInt128.Zero : UInt128.MaxValue << (128 - length);

    private static IPAddress V4(uint address)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, address);
        return new IPAddress(bytes);
    }

    private static IPAddress V6(UInt128 address)
    {
        var bytes = new byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, address);
        return new IPAddress(bytes);
    }
}
