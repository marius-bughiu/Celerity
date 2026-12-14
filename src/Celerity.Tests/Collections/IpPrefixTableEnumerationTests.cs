using System.Collections;
using System.Net;
using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Enumeration coverage for <see cref="IpPrefixTable{TValue}"/>: the documented order (IPv4 before IPv6, then by
/// address, then shorter first), the struct enumerator's states, the non-generic and interface paths, and every
/// read (<c>Keys</c>, the enumerator, the matched-prefix lookup) handing out its own <see cref="IPNetwork"/> over
/// a new <see cref="IPAddress"/>, so writing to a returned prefix cannot change the table.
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
    public void WritingToAReturnedAddress_ShouldNotChangeTheTable()
    {
        // Regression: the prefixes used to be cached and shared, so writing to a returned IPAddress (through the
        // obsolete Address setter, or ScopeId on IPv6) changed what the table enumerated and returned while the
        // trie still matched the original prefix.
        var table = new IpPrefixTable<int>(new[]
        {
            new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("10.0.0.0/8"), 1),
            new KeyValuePair<IPNetwork, int>(IPNetwork.Parse("fe80::/10"), 2),
        });

#pragma warning disable CS0618 // IPAddress.Address is obsolete, and it is exactly the writer this test guards against
        table.Keys.First().BaseAddress.Address = IPAddress.Parse("11.0.0.0").Address;
        foreach (KeyValuePair<IPNetwork, int> entry in table)
        {
            if (entry.Value == 1)
                entry.Key.BaseAddress.Address = IPAddress.Parse("12.0.0.0").Address;
        }

        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.1.1.1"), out IPNetwork match, out _));
        match.BaseAddress.Address = IPAddress.Parse("13.0.0.0").Address;
#pragma warning restore CS0618
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("fe80::1"), out IPNetwork v6Match, out _));
        v6Match.BaseAddress.ScopeId = 9;

        Assert.Equal(new[] { "10.0.0.0/8", "fe80::/10" }, table.Keys.Select(k => k.ToString()));
        Assert.Equal(new[] { "10.0.0.0/8", "fe80::/10" }, table.Select(e => e.Key.ToString()));
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("10.1.1.1"), out match, out _));
        Assert.Equal(IPNetwork.Parse("10.0.0.0/8"), match);
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("fe80::1"), out v6Match, out _));
        Assert.Equal(0, v6Match.BaseAddress.ScopeId);
        Assert.True(table.ContainsKey(IPNetwork.Parse("10.0.0.0/8")));
    }

    [Fact]
    public void EveryRead_ShouldHandOutItsOwnAddress()
    {
        IpPrefixTable<int> table = Sample();

        IPNetwork first = table.Keys.First();
        IPNetwork again = table.Keys.First();
        Assert.True(table.TryGetLongestPrefix(IPAddress.Parse("1.2.3.4"), out IPNetwork matched, out _));

        Assert.Equal(first, again);
        Assert.Equal(first, matched);
        Assert.NotSame(first.BaseAddress, again.BaseAddress);
        Assert.NotSame(first.BaseAddress, matched.BaseAddress);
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
        Assert.Empty(table.Keys);
        Assert.True(table.Values.IsEmpty);
    }
}
