using System.Collections;
using System.Net;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Enumeration coverage for <see cref="IpPrefixTable{TValue}"/>: the documented order (IPv4 before IPv6, then by
/// address, then shorter first), the struct enumerator's states, the non-generic and interface paths, and the
/// prefixes being materialized once and shared by every later reader.
/// </summary>
public class IpPrefixTableEnumerationTests
{
    private static IpPrefixTable<int> Sample() => new(new[]
    {
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("2001:db8::/48"), 6),
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("10.0.0.0/16"), 3),
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("::/0"), 4),
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("10.0.0.0/8"), 2),
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("2001:db8::/32"), 5),
        new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("1.2.3.4/32"), 1),
    });

    private static readonly string[] ExpectedOrder =
        ["1.2.3.4/32", "10.0.0.0/8", "10.0.0.0/16", "::/0", "2001:db8::/32", "2001:db8::/48"];

    [Fact]
    public void Foreach_ShouldYieldIPv4ThenIPv6_ByAddressThenLength()
    {
        var keys = new List<string>();
        var values = new List<int>();
        foreach (KeyValuePair<IPNetwork, int> entry in Sample())
        {
            keys.Add(entry.Key.ToString());
            values.Add(entry.Value);
        }

        Assert.Equal(ExpectedOrder, keys);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, values);
    }

    [Fact]
    public void KeysAndValues_ShouldBeInEnumerationOrder()
    {
        IpPrefixTable<int> table = Sample();

        Assert.Equal(ExpectedOrder, table.Keys.ToArray().Select(k => k.ToString()));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, table.Values.ToArray());
    }

    [Fact]
    public void Keys_ShouldBeMaterializedOnce_AndShared()
    {
        IpPrefixTable<int> table = Sample();

        ReadOnlySpan<IPNetwork> first = table.Keys;
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.0.1.1"), out IPNetwork prefix, out _));
        ReadOnlySpan<IPNetwork> second = table.Keys;

        Assert.True(first.Overlaps(second));
        Assert.Same(first[2].BaseAddress, prefix.BaseAddress);
        Assert.Same(first[0].BaseAddress, second[0].BaseAddress);
    }

    [Fact]
    public void Keys_ShouldAgree_WhenMaterializedFromManyThreadsAtOnce()
    {
        IpPrefixTable<int> table = Sample();
        var seen = new IPAddress[16];

        Parallel.For(0, seen.Length, i =>
        {
            table.TryGetLongestPrefix(IPAddress.Parse("2001:db8::1"), out IPNetwork prefix, out _);
            seen[i] = prefix.BaseAddress;
        });

        // However the race fell, every reader ends up with the one array the table kept.
        Assert.All(seen, address => Assert.Same(table.Keys[5].BaseAddress, address));
    }

    [Fact]
    public void Enumerator_ShouldReportDefault_BeforeTheFirstAndAfterTheLastEntry()
    {
        IpPrefixTable<int>.Enumerator e = Sample().GetEnumerator();

        Assert.Equal(default, e.Current);
        for (int i = 0; i < ExpectedOrder.Length; i++)
            Assert.True(e.MoveNext());

        Assert.False(e.MoveNext());
        Assert.Equal(default, e.Current);
        Assert.False(e.MoveNext());
        e.Dispose();
    }

    [Fact]
    public void Enumerator_Reset_ShouldRestartFromTheFirstEntry()
    {
        IpPrefixTable<int>.Enumerator e = Sample().GetEnumerator();
        Assert.True(e.MoveNext());
        Assert.True(e.MoveNext());

        e.Reset();

        Assert.Equal(default, e.Current);
        Assert.True(e.MoveNext());
        Assert.Equal("1.2.3.4/32", e.Current.Key.ToString());
    }

    [Fact]
    public void NonGenericEnumerator_ShouldBoxTheSameEntries()
    {
        IEnumerator e = ((IEnumerable)Sample()).GetEnumerator();
        var keys = new List<string>();
        while (e.MoveNext())
            keys.Add(((KeyValuePair<IPNetwork, int>)e.Current).Key.ToString());

        Assert.Equal(ExpectedOrder, keys);
    }

    [Fact]
    public void InterfaceEnumerator_ShouldYieldTheSameEntries()
    {
        IEnumerable<KeyValuePair<IPNetwork, int>> table = Sample();

        Assert.Equal(ExpectedOrder, table.Select(p => p.Key.ToString()));
    }

    [Fact]
    public void EmptyTable_ShouldEnumerateNothing()
    {
        var table = new IpPrefixTable<int>(Array.Empty<KeyValuePair<IPNetwork, int>>());

        Assert.False(table.GetEnumerator().MoveNext());
        Assert.True(table.Keys.IsEmpty);
        Assert.True(table.Values.IsEmpty);
    }
}
