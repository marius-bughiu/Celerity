using System.Buffers.Binary;
using System.Net;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Deterministic coverage for <see cref="IpPrefixTable{TValue}"/>: the documented example, longest-prefix
/// selection over nested and adjacent prefixes, every prefix length in both families (each node boundary and the
/// padded last levels among them), the family split, every lookup overload and its argument checks, and the exact
/// <see cref="IReadOnlyDictionary{TKey, TValue}"/> members. The randomized oracle comparison is
/// <see cref="IpPrefixTableDifferentialTests"/>.
/// </summary>
public class IpPrefixTableTests
{
    private static KeyValuePair<IPNetwork, TValue> Entry<TValue>(string prefix, TValue value) =>
        new(IPNetwork.Parse(prefix), value);

    private static IpPrefixTable<TValue> Table<TValue>(params (string Prefix, TValue Value)[] entries) =>
        new(entries.Select(e => Entry(e.Prefix, e.Value)));

    private static string? Lookup(IpPrefixTable<string> table, string address) =>
        table.TryGetLongestPrefix(IPAddress.Parse(address), out string? value) ? value : null;

    [Fact]
    public void DocumentationExample_ShouldBehaveAsDocumented()
    {
        var acl = new IpPrefixTable<string>(new Dictionary<IPNetwork, string>
        {
            [IPNetwork.Parse("0.0.0.0/0")] = "allow",
            [IPNetwork.Parse("10.0.0.0/8")] = "deny",
            [IPNetwork.Parse("10.1.2.0/24")] = "allow",
            [IPNetwork.Parse("2001:db8::/32")] = "deny",
        });

        Assert.True(acl.TryGetLongestPrefix(IPAddress.Parse("10.1.2.3"), out string? rule));
        Assert.Equal("allow", rule);

        Assert.True(acl.TryGetLongestPrefix(IPAddress.Parse("10.9.9.9"), out IPNetwork match, out rule));
        Assert.Equal(IPNetwork.Parse("10.0.0.0/8"), match);
        Assert.Equal("deny", rule);

        Assert.True(acl.TryGetLongestPrefixV4(0xC0000201, out rule));
        Assert.Equal("allow", rule);

        Assert.False(acl.TryGetLongestPrefix(IPAddress.Parse("2001:db9::1"), out rule));
        Assert.Null(rule);
    }

    [Fact]
    public void TryGetLongestPrefix_ShouldPickTheMostSpecificOfANestedChain()
    {
        var table = Table(("0.0.0.0/0", "/0"), ("10.0.0.0/8", "/8"), ("10.1.0.0/16", "/16"), ("10.1.2.0/24", "/24"),
            ("10.1.2.3/32", "/32"));

        Assert.Equal("/32", Lookup(table, "10.1.2.3"));
        Assert.Equal("/24", Lookup(table, "10.1.2.4"));
        Assert.Equal("/24", Lookup(table, "10.1.2.2"));
        Assert.Equal("/16", Lookup(table, "10.1.3.0"));
        Assert.Equal("/8", Lookup(table, "10.2.0.0"));
        Assert.Equal("/0", Lookup(table, "11.0.0.0"));
        Assert.Equal("/0", Lookup(table, "255.255.255.255"));
    }

    [Fact]
    public void TryGetLongestPrefix_ShouldResumeTheShorterPrefixAfterAHole()
    {
        // The /24 punches a hole in the /16 inside one node; the slots after the hole must fall back to the /16,
        // not to whatever the run before them was.
        var table = Table(("172.16.0.0/16", "outer"), ("172.16.5.0/24", "hole"), ("172.16.5.128/25", "deeper"));

        Assert.Equal("outer", Lookup(table, "172.16.4.255"));
        Assert.Equal("hole", Lookup(table, "172.16.5.127"));
        Assert.Equal("deeper", Lookup(table, "172.16.5.128"));
        Assert.Equal("deeper", Lookup(table, "172.16.5.255"));
        Assert.Equal("outer", Lookup(table, "172.16.6.0"));
        Assert.Null(Lookup(table, "172.17.0.0"));
        Assert.Null(Lookup(table, "172.15.255.255"));
    }

    [Fact]
    public void TryGetLongestPrefix_ShouldKeepAdjacentSiblingsApart()
    {
        var table = Table(("192.0.2.0/25", "low"), ("192.0.2.128/25", "high"), ("192.0.2.0/24", "both"));

        Assert.Equal("low", Lookup(table, "192.0.2.127"));
        Assert.Equal("high", Lookup(table, "192.0.2.128"));
        Assert.Null(Lookup(table, "192.0.3.0"));
    }

    [Fact]
    public void EveryIPv4PrefixLength_ShouldCoverExactlyItsOwnRange()
    {
        // One prefix per table, at every length: the first and last address it covers match, and the addresses
        // either side do not. Lengths 6, 12, 18, 24 and 30 end a node; 31 and 32 sit in the padded last level.
        uint origin = 0xA5C3_96E1;
        for (int length = 0; length <= 32; length++)
        {
            uint mask = length == 0 ? 0 : uint.MaxValue << (32 - length);
            uint first = origin & mask;
            uint last = first | ~mask;
            var table = new IpPrefixTable<int>(new[]
            {
                new KeyValuePair<IPNetwork, int>(new IPNetwork(V4(first), length), length),
            });

            Assert.True(table.TryGetLongestPrefixV4(first, out int value), $"/{length} first");
            Assert.Equal(length, value);
            Assert.True(table.TryGetLongestPrefixV4(last, out value), $"/{length} last");
            Assert.Equal(length, value);
            if (first != 0)
                Assert.False(table.TryGetLongestPrefixV4(first - 1, out _), $"/{length} below");
            if (last != uint.MaxValue)
                Assert.False(table.TryGetLongestPrefixV4(last + 1, out _), $"/{length} above");
        }
    }

    [Fact]
    public void EveryIPv6PrefixLength_ShouldCoverExactlyItsOwnRange()
    {
        UInt128 origin = new(0x2001_0DB8_85A3_1234, 0x8A2E_0370_7334_F00D);
        for (int length = 0; length <= 128; length++)
        {
            UInt128 mask = length == 0 ? UInt128.Zero : UInt128.MaxValue << (128 - length);
            UInt128 first = origin & mask;
            UInt128 last = first | ~mask;
            var table = new IpPrefixTable<int>(new[]
            {
                new KeyValuePair<IPNetwork, int>(new IPNetwork(V6(first), length), length),
            });

            Assert.True(table.TryGetLongestPrefixV6(first, out int value), $"/{length} first");
            Assert.Equal(length, value);
            Assert.True(table.TryGetLongestPrefixV6(last, out value), $"/{length} last");
            Assert.Equal(length, value);
            if (first != UInt128.Zero)
                Assert.False(table.TryGetLongestPrefixV6(first - 1, out _), $"/{length} below");
            if (last != UInt128.MaxValue)
                Assert.False(table.TryGetLongestPrefixV6(last + 1, out _), $"/{length} above");
        }
    }

    [Fact]
    public void TheTwoFamilies_ShouldNotMatchEachOther()
    {
        var table = Table(("0.0.0.0/0", "v4"), ("2001:db8::/32", "v6"));

        Assert.Equal("v4", Lookup(table, "203.0.113.9"));
        Assert.Equal("v6", Lookup(table, "2001:db8::1"));
        Assert.Null(Lookup(table, "2001:db9::1"));

        // An IPv4-mapped IPv6 address is IPv6 here until the caller maps it. IPNetwork.Contains on .NET 10
        // matches it against an IPv4 network, which the docs say; this pins that difference.
        IPAddress mapped = IPAddress.Parse("::ffff:203.0.113.9");
        Assert.True(IPNetwork.Parse("203.0.113.0/24").Contains(mapped));
        Assert.False(table.TryGetLongestPrefix(mapped, out _));
        Assert.True(table.TryGetLongestPrefix(mapped.MapToIPv4(), out string? value));
        Assert.Equal("v4", value);

        var v6Only = Table(("::/0", "any"));
        Assert.False(v6Only.TryGetLongestPrefix(IPAddress.Loopback, out _));
        Assert.True(v6Only.TryGetLongestPrefix(IPAddress.IPv6Loopback, out value));
        Assert.Equal("any", value);
    }

    [Fact]
    public void TryGetLongestPrefix_ShouldIgnoreTheScopeId()
    {
        var table = Table(("fe80::/10", "link-local"));
        var scoped = IPAddress.Parse("fe80::1%7");

        Assert.Equal(7, scoped.ScopeId);
        Assert.True(table.TryGetLongestPrefix(scoped, out string? value));
        Assert.Equal("link-local", value);
    }

    [Fact]
    public void StoredPrefixes_ShouldIgnoreTheScopeId()
    {
        // IPNetwork.Equals tells these apart; the table does not keep a scope id, so they are one key, as the
        // constructor's docs say.
        var onTwo = new IPNetwork(IPAddress.Parse("fe80::%2"), 64);
        var onThree = new IPNetwork(IPAddress.Parse("fe80::%3"), 64);
        Assert.NotEqual(onTwo, onThree);

        Assert.Throws<ArgumentException>(() => new IpPrefixTable<int>(
            new[] { new KeyValuePair<IPNetwork, int>(onTwo, 2), new KeyValuePair<IPNetwork, int>(onThree, 3) }));

        var table = new IpPrefixTable<int>(new[] { new KeyValuePair<IPNetwork, int>(onTwo, 2) });
        Assert.True(table.TryGetValue(onThree, out int value));
        Assert.Equal(2, value);
        Assert.Equal(0, table.Keys.Single().BaseAddress.ScopeId);
    }

    [Fact]
    public void TryGetLongestPrefix_WithPrefix_ShouldReturnTheMatchedPrefix()
    {
        var table = Table(("10.0.0.0/8", 8), ("10.20.0.0/14", 14), ("2001:db8::/32", 32), ("2001:db8:aa::/48", 48));

        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.21.1.1"), out IPNetwork prefix, out int value));
        Assert.Equal(IPNetwork.Parse("10.20.0.0/14"), prefix);
        Assert.Equal(14, value);

        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("2001:db8:aa::5"), out prefix, out value));
        Assert.Equal(IPNetwork.Parse("2001:db8:aa::/48"), prefix);
        Assert.Equal(48, value);

        Assert.False(table.TryGetLongestPrefix(IPAddress.Parse("11.0.0.0"), out prefix, out value));
        Assert.Equal(default, prefix);
        Assert.Equal(0, value);
    }

    [Fact]
    public void TryGetLongestPrefix_ShouldThrow_WhenTheAddressIsNull()
    {
        var table = Table(("10.0.0.0/8", 1));

        Assert.Equal("address", Assert.Throws<ArgumentNullException>(() => table.TryGetLongestPrefix((IPAddress)null!, out _)).ParamName);
        Assert.Equal("address", Assert.Throws<ArgumentNullException>(() => table.TryGetLongestPrefix(null!, out _, out _)).ParamName);
    }

    [Fact]
    public void TryGetLongestPrefix_FromBytes_ShouldMatchTheAddressOverload()
    {
        var table = Table(("198.51.100.0/24", "v4"), ("2001:db8::/32", "v6"));

        Assert.True(table.TryGetLongestPrefix(new byte[] { 198, 51, 100, 7 }, out string? value));
        Assert.Equal("v4", value);
        Assert.False(table.TryGetLongestPrefix(new byte[] { 198, 51, 101, 7 }, out value));
        Assert.Null(value);

        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("2001:db8::9").GetAddressBytes(), out value));
        Assert.Equal("v6", value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(17)]
    public void TryGetLongestPrefix_FromBytes_ShouldThrow_WhenTheLengthIsNotAnAddress(int length)
    {
        var table = Table(("0.0.0.0/0", 1));

        var ex = Assert.Throws<ArgumentException>(() => table.TryGetLongestPrefix(new byte[length], out _));

        Assert.Equal("address", ex.ParamName);
        Assert.Contains($"long, not {length}.", ex.Message);
    }

    [Fact]
    public void TryGetLongestPrefixV4AndV6_ShouldTakeTheAddressAsABigEndianNumber()
    {
        var table = Table(("192.0.2.0/24", "v4"), ("2001:db8::/32", "v6"));

        Assert.True(table.TryGetLongestPrefixV4(0xC000_02FF, out string? value));
        Assert.Equal("v4", value);
        Assert.False(table.TryGetLongestPrefixV4(0xC000_0300, out _));

        UInt128 v6 = BinaryPrimitives.ReadUInt128BigEndian(IPAddress.Parse("2001:db8:ffff::1").GetAddressBytes());
        Assert.True(table.TryGetLongestPrefixV6(v6, out value));
        Assert.Equal("v6", value);
        Assert.False(table.TryGetLongestPrefixV6(v6 + (UInt128.One << 96), out _));
    }

    [Fact]
    public void ExactLookups_ShouldFindOnlyStoredPrefixes()
    {
        var table = Table(("10.0.0.0/8", 1), ("10.0.0.0/16", 2), ("2001:db8::/32", 3), ("2001:db8::/48", 4),
            ("2001:db8:1::/48", 5), ("::/0", 6));

        Assert.Equal(1, table[IPNetwork.Parse("10.0.0.0/8")]);
        Assert.Equal(2, table[IPNetwork.Parse("10.0.0.0/16")]);
        Assert.Equal(4, table[IPNetwork.Parse("2001:db8::/48")]);
        Assert.Equal(5, table[IPNetwork.Parse("2001:db8:1::/48")]);
        Assert.Equal(6, table[IPNetwork.Parse("::/0")]);
        Assert.True(table.ContainsKey(IPNetwork.Parse("2001:db8::/32")));

        // Covered is not stored.
        Assert.False(table.ContainsKey(IPNetwork.Parse("10.0.0.0/24")));
        Assert.False(table.ContainsKey(IPNetwork.Parse("0.0.0.0/0")));
        Assert.False(table.ContainsKey(IPNetwork.Parse("2001:db8:2::/48")));
        Assert.False(table.ContainsKey(IPNetwork.Parse("2001:db7::/32")));
        Assert.False(table.TryGetValue(IPNetwork.Parse("2001:db8::/33"), out int missing));
        Assert.Equal(0, missing);
        var ex = Assert.Throws<KeyNotFoundException>(() => table[IPNetwork.Parse("11.0.0.0/8")]);
        Assert.Contains("11.0.0.0/8", ex.Message);
    }

    [Fact]
    public void ADefaultPrefix_ShouldBeTheIPv4DefaultRoute()
    {
        // The BCL's default(IPNetwork) is 0.0.0.0/0: equal to it, and containing every IPv4 address.
        var table = new IpPrefixTable<string>(new[] { new KeyValuePair<IPNetwork, string>(default, "default") });

        Assert.True(table.ContainsKey(IPNetwork.Parse("0.0.0.0/0")));
        Assert.Equal("default", table[default]);
        Assert.Equal("default", Lookup(table, "198.51.100.1"));
        Assert.Null(Lookup(table, "2001:db8::1"));
        Assert.Throws<ArgumentException>(() => new IpPrefixTable<string>(new[]
        {
            new KeyValuePair<IPNetwork, string>(default, "a"),
            new KeyValuePair<IPNetwork, string>(IPNetwork.Parse("0.0.0.0/0"), "b"),
        }));
    }

    [Fact]
    public void Counts_ShouldSplitByFamily()
    {
        var table = Table(("10.0.0.0/8", 1), ("::/0", 2), ("0.0.0.0/0", 3), ("fe80::/10", 4), ("fc00::/7", 5));

        Assert.Equal(5, table.Count);
        Assert.Equal(2, table.IPv4Count);
        Assert.Equal(3, table.IPv6Count);
        Assert.Equal(new[] { 3, 1, 2, 5, 4 }, table.Values.ToArray());
    }

    [Fact]
    public void NullValues_ShouldBeStoredAndReturned()
    {
        var table = Table(("10.0.0.0/8", (string?)null), ("10.1.0.0/16", "set"));

        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.2.0.0"), out string? value));
        Assert.Null(value);
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.1.0.0"), out value));
        Assert.Equal("set", value);
    }

    [Fact]
    public void TheTable_ShouldNotChange_WhenTheSourceChangesAfterwards()
    {
        var source = new Dictionary<IPNetwork, int> { [IPNetwork.Parse("10.0.0.0/8")] = 1 };
        var table = new IpPrefixTable<int>(source);

        source[IPNetwork.Parse("10.0.0.0/8")] = 2;
        source[IPNetwork.Parse("11.0.0.0/8")] = 3;

        Assert.Equal(1, table.Count);
        Assert.True(table.TryGetLongestPrefixV4(0x0A00_0001, out int value));
        Assert.Equal(1, value);
        Assert.False(table.TryGetLongestPrefixV4(0x0B00_0001, out _));
    }

    [Fact]
    public void DuplicatePrefixes_ShouldThrow_InEitherFamily_NamingThePrefix()
    {
        var v4 = Assert.Throws<ArgumentException>(() => Table(("10.0.0.0/8", 1), ("1.0.0.0/8", 2), ("10.0.0.0/8", 3)));
        Assert.Equal("source", v4.ParamName);
        Assert.Contains("10.0.0.0/8", v4.Message);

        var v6 = Assert.Throws<ArgumentException>(() => Table(("2001:db8::/32", 1), ("2001:db8::/48", 2), ("2001:db8::/32", 3)));
        Assert.Equal("source", v6.ParamName);
        Assert.Contains("2001:db8::/32", v6.Message);

        // Same address, different length, or same bits in the other family: not duplicates.
        var table = Table(("0.0.0.0/0", 1), ("::/0", 2), ("0.0.0.0/8", 3), ("::/8", 4));
        Assert.Equal(4, table.Count);
    }

    [Fact]
    public void ManyPrefixes_ShouldGrowTheTrieBeyondItsInitialStorage()
    {
        // Two prefixes, each forcing a full chain of nodes and a full set of leaf runs, outgrow the builder's
        // count-sized starting arrays several times over.
        var table = Table(("10.20.30.41/32", "a"), ("2001:db8:1:2:3:4:5:6/128", "b"));

        Assert.Equal("a", Lookup(table, "10.20.30.41"));
        Assert.Null(Lookup(table, "10.20.30.40"));
        Assert.Equal("b", Lookup(table, "2001:db8:1:2:3:4:5:6"));
        Assert.Null(Lookup(table, "2001:db8:1:2:3:4:5:7"));
    }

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
