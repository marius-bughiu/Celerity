using System.Buffers.Binary;
using System.Net;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Celerity.Collections;

// IpPrefixTable vs the usual longest-prefix-match hand-roll: one Dictionary per prefix length, probed from the
// longest length present down to the shortest with the address masked each time. .NET has no longest-prefix
// structure (IPNetwork.Contains tests one prefix), so the dictionaries are the honest baseline, marked Baseline
// in every category and named Dictionary_* so the dashboard classifies them as the reference arm.
//
// The tables are shaped like real routing tables rather than uniform noise. IPv4 lengths follow a BGP-like mix
// (about 60% /24, the rest spread over /8–/23, a few /25–/32), and prefixes of /16 and longer are clustered about
// twenty to a /16 block, roughly a full Internet table's density. IPv6 prefixes are mostly /32–/48 (a few host
// routes) drawn around one base for every fifty prefixes. At 100,000 prefixes that is 25 distinct IPv4 lengths and
// 18 IPv6 ones, and the dictionaries pay a probe for each length they try: with that many the trie's lookup win
// held whether the prefixes clustered or scattered, but with one to three lengths spread over the addresses
// queried the dictionaries can be faster (the docs list the shapes measured). Retained memory is measured outside
// this benchmark, and the docs publish it: at 100,000 prefixes the table holds about 1.16x these pre-sized
// dictionaries on this mix, about 2x for uniformly scattered IPv4 and 4.5–9.8x for host routes.
//
//   LookupV4 / LookupV6 — longest-prefix match, half the addresses drawn inside a stored prefix and half at
//                         random. At 100,000 the unclustered /8–/15 prefixes cover 81% of the IPv4 space, so 91%
//                         of the IPv4 queries match (51% at 1,000); about half the IPv6 queries match.
//   Build               — building the table from an array of (IPNetwork, value) pairs, against building the
//                         per-length dictionaries (pre-sized) from the same pairs.
//
// Each invocation reads the next QueryCount addresses from a pool of 2^19, so the branch predictor cannot learn
// a replayed order, and both arms of a category walk the same pool with cursors of their own. The loops sit in
// the arms themselves, so neither arm is a one-line inlining root around a shared helper.
[MemoryDiagnoser]
[CategoriesColumn]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class IpPrefixTableBenchmark
{
    private const int QueryCount = 1000;
    private const int PoolSize = 1 << 19;

    private KeyValuePair<IPNetwork, int>[] entries = null!;
    private IpPrefixTable<int> table = null!;
    private Dictionary<uint, int>[] v4ByLength = null!;
    private int[] v4Lengths = null!;
    private uint[] v4Masks = null!;
    private Dictionary<UInt128, int>[] v6ByLength = null!;
    private int[] v6Lengths = null!;
    private UInt128[] v6Masks = null!;
    private uint[] v4Queries = null!;
    private UInt128[] v6Queries = null!;
    private int dictionaryV4Cursor;
    private int tableV4Cursor;
    private int dictionaryV6Cursor;
    private int tableV6Cursor;

    [Params(1000, 100_000)]
    public int ItemCount;

    [GlobalSetup]
    public void Setup()
    {
        var rand = new Random(42);

        // Four IPv4 prefixes to each IPv6 one, about the ratio of the two Internet tables.
        int v6Count = ItemCount / 5;
        int v4Count = ItemCount - v6Count;

        var v4 = new HashSet<(uint Bits, int Length)>();
        uint[] blocks = new uint[Math.Max(1, v4Count / 20)];
        for (int i = 0; i < blocks.Length; i++)
            blocks[i] = (uint)rand.Next(1 << 16) << 16;

        while (v4.Count < v4Count)
        {
            int length = DrawV4Length(rand);
            uint bits = (uint)rand.NextInt64();
            if (length >= 16)
                bits = blocks[rand.Next(blocks.Length)] | (bits & 0xFFFF);

            v4.Add((bits & V4Mask(length), length));
        }

        var v6 = new HashSet<(UInt128 Bits, int Length)>();
        var bases = new UInt128[Math.Max(1, v6Count / 50)];
        for (int i = 0; i < bases.Length; i++)
            bases[i] = new UInt128(0x2000_0000_0000_0000 | ((ulong)rand.NextInt64() >> 3), (ulong)rand.NextInt64());

        while (v6.Count < v6Count)
        {
            int length = rand.Next(20) == 0 ? 128 : rand.Next(32, 49);
            UInt128 bits = bases[rand.Next(bases.Length)] ^ (new UInt128((ulong)rand.NextInt64(), (ulong)rand.NextInt64()) >> 32);
            v6.Add((bits & V6Mask(length), length));
        }

        var list = new List<KeyValuePair<IPNetwork, int>>(ItemCount);
        foreach (var (bits, length) in v4)
            list.Add(new(new IPNetwork(V4(bits), length), list.Count));
        foreach (var (bits, length) in v6)
            list.Add(new(new IPNetwork(V6(bits), length), list.Count));

        entries = list.ToArray();
        table = new IpPrefixTable<int>(entries);
        BuildDictionaries(entries, out v4ByLength, out v4Lengths, out v6ByLength, out v6Lengths);

        v4Masks = new uint[33];
        for (int length = 0; length <= 32; length++)
            v4Masks[length] = V4Mask(length);

        v6Masks = new UInt128[129];
        for (int length = 0; length <= 128; length++)
            v6Masks[length] = V6Mask(length);

        var v4Keys = v4.ToArray();
        var v6Keys = v6.ToArray();
        v4Queries = new uint[PoolSize];
        v6Queries = new UInt128[PoolSize];

        // NextInt64 never sets bit 63, so two draws alone would leave bits 127 and 63 of a random IPv6 query clear,
        // confining it to a quarter of the space and doubling its chance of landing in one of the trie's populated
        // root slots. A generator of its own fills those two bits, so the draws from rand, and with them every IPv4
        // query, are the same as without the fill.
        var highBits = new Random(43);
        for (int i = 0; i < PoolSize; i++)
        {
            uint randomV4 = (uint)rand.NextInt64();
            UInt128 randomV6 = new(
                (ulong)rand.NextInt64() | ((ulong)highBits.Next(2) << 63),
                (ulong)rand.NextInt64() | ((ulong)highBits.Next(2) << 63));
            if (rand.Next(2) == 0)
            {
                var (bits4, length4) = v4Keys[rand.Next(v4Keys.Length)];
                randomV4 = bits4 | (randomV4 & ~V4Mask(length4));
                var (bits6, length6) = v6Keys[rand.Next(v6Keys.Length)];
                randomV6 = bits6 | (randomV6 & ~V6Mask(length6));
            }

            v4Queries[i] = randomV4;
            v6Queries[i] = randomV6;
        }
    }

    // ---- LookupV4 ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("LookupV4")]
    public long Dictionary_LookupV4()
    {
        int start = Advance(ref dictionaryV4Cursor);
        Dictionary<uint, int>[] byLength = v4ByLength;
        int[] lengths = v4Lengths;
        uint[] masks = v4Masks;
        long sum = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            uint address = v4Queries[i];
            foreach (int length in lengths)
            {
                if (byLength[length].TryGetValue(address & masks[length], out int value))
                {
                    sum += value;
                    break;
                }
            }
        }

        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("LookupV4")]
    public long IpPrefixTable_LookupV4()
    {
        int start = Advance(ref tableV4Cursor);
        IpPrefixTable<int> t = table;
        long sum = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            if (t.TryGetLongestPrefixV4(v4Queries[i], out int value))
                sum += value;
        }

        return sum;
    }

    // ---- LookupV6 ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("LookupV6")]
    public long Dictionary_LookupV6()
    {
        int start = Advance(ref dictionaryV6Cursor);
        Dictionary<UInt128, int>[] byLength = v6ByLength;
        int[] lengths = v6Lengths;
        UInt128[] masks = v6Masks;
        long sum = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            UInt128 address = v6Queries[i];
            foreach (int length in lengths)
            {
                if (byLength[length].TryGetValue(address & masks[length], out int value))
                {
                    sum += value;
                    break;
                }
            }
        }

        return sum;
    }

    [Benchmark]
    [BenchmarkCategory("LookupV6")]
    public long IpPrefixTable_LookupV6()
    {
        int start = Advance(ref tableV6Cursor);
        IpPrefixTable<int> t = table;
        long sum = 0;
        for (int i = start; i < start + QueryCount; i++)
        {
            if (t.TryGetLongestPrefixV6(v6Queries[i], out int value))
                sum += value;
        }

        return sum;
    }

    // ---- Build ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Build")]
    public int Dictionary_Build()
    {
        BuildDictionaries(entries, out var byLength4, out var lengths4, out var byLength6, out var lengths6);
        return byLength4.Length + lengths4.Length + byLength6.Length + lengths6.Length;
    }

    [Benchmark]
    [BenchmarkCategory("Build")]
    public IpPrefixTable<int> IpPrefixTable_Build() => new(entries);

    // The hand-roll's build: count each family's prefixes per length, pre-size one dictionary per length, fill
    // them, and list the lengths present from longest to shortest.
    private static void BuildDictionaries(KeyValuePair<IPNetwork, int>[] source,
        out Dictionary<uint, int>[] v4, out int[] v4Present, out Dictionary<UInt128, int>[] v6, out int[] v6Present)
    {
        var v4Counts = new int[33];
        var v6Counts = new int[129];
        foreach (var (prefix, _) in source)
        {
            if (prefix.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                v4Counts[prefix.PrefixLength]++;
            else
                v6Counts[prefix.PrefixLength]++;
        }

        v4 = new Dictionary<uint, int>[33];
        v6 = new Dictionary<UInt128, int>[129];
        for (int length = 0; length <= 32; length++)
            v4[length] = new Dictionary<uint, int>(v4Counts[length]);
        for (int length = 0; length <= 128; length++)
            v6[length] = new Dictionary<UInt128, int>(v6Counts[length]);

        Span<byte> bytes = stackalloc byte[16];
        foreach (var (prefix, value) in source)
        {
            prefix.BaseAddress.TryWriteBytes(bytes, out int written);
            if (written == 4)
                v4[prefix.PrefixLength].Add(BinaryPrimitives.ReadUInt32BigEndian(bytes), value);
            else
                v6[prefix.PrefixLength].Add(BinaryPrimitives.ReadUInt128BigEndian(bytes), value);
        }

        v4Present = Enumerable.Range(0, 33).Where(l => v4Counts[l] != 0).Reverse().ToArray();
        v6Present = Enumerable.Range(0, 129).Where(l => v6Counts[l] != 0).Reverse().ToArray();
    }

    private static int DrawV4Length(Random rand)
    {
        double x = rand.NextDouble();
        return x switch
        {
            < 0.60 => 24,
            < 0.69 => 23,
            < 0.80 => 22,
            < 0.85 => 21,
            < 0.90 => 20,
            < 0.93 => 19,
            < 0.945 => 18,
            < 0.955 => 17,
            < 0.975 => 16,
            < 0.995 => rand.Next(8, 16),
            _ => rand.Next(25, 33),
        };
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

    // Returns where this invocation's batch starts and moves the cursor one batch on, wrapping at the end.
    private static int Advance(ref int cursor)
    {
        int start = cursor;
        cursor = start + QueryCount > PoolSize - QueryCount ? 0 : start + QueryCount;
        return start;
    }
}
