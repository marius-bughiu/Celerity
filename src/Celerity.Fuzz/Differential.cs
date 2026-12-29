using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Celerity.Collections;
using Celerity.Hashing;
using Celerity.Primitives;
using Celerity.Sorting;
using Celerity.Statistics;

namespace Celerity.Fuzz;

/// <summary>
/// Raised the instant a Celerity collection's observable state diverges from its
/// BCL oracle inside a fuzz case. The message captures what differed; the case
/// seed (printed by the driver) reproduces the exact sequence.
/// </summary>
internal sealed class DivergenceException(string message) : Exception(message);

/// <summary>
/// The differential fuzz cases. Each takes a seeded <see cref="Random"/>, drives
/// the same randomized operation sequence against a Celerity collection and an
/// equivalent BCL collection, and throws <see cref="DivergenceException"/> the
/// moment they disagree. A case is a pure function of its RNG, so a single seed
/// reproduces it byte-for-byte.
/// </summary>
internal static class Differential
{
    /// <summary>Every registered fuzz target, keyed by name for <c>--target</c>.</summary>
    public static readonly (string Name, Action<Random> Run)[] All =
    [
        ("CelerityDictionary", CelerityDictionaryCase),
        ("RobinHoodDictionary", RobinHoodDictionaryCase),
        ("SwissDictionary", SwissDictionaryCase),
        ("LinkedDictionary", LinkedDictionaryCase),
        ("BiDictionary", BiDictionaryCase),
        ("HashCachingDictionary", HashCachingDictionaryCase),
        ("PooledCelerityDictionary", PooledCelerityDictionaryCase),
        ("IntDictionary", IntDictionaryCase),
        ("LongDictionary", LongDictionaryCase),
        ("SmallDictionary", SmallDictionaryCase),
        ("CeleritySet", CeleritySetCase),
        ("RobinHoodSet", RobinHoodSetCase),
        ("SwissSet", SwissSetCase),
        ("LinkedSet", LinkedSetCase),
        ("HashCachingSet", HashCachingSetCase),
        ("PooledCeleritySet", PooledCeleritySetCase),
        ("IntSet", IntSetCase),
        ("LongSet", LongSetCase),
        ("SmallSet", SmallSetCase),
        ("SparseSet", SparseSetCase),
        ("HierarchicalBitSet", HierarchicalBitSetCase),
        ("SparseMap", SparseMapCase),
        ("SlotMap", SlotMapCase),
        ("CompressedIntSet", CompressedIntSetCase),
        ("CompressedLongSet", CompressedLongSetCase),
        ("BTreeDictionary", BTreeDictionaryCase),
        ("BTreeSet", BTreeSetCase),
        ("RankedSet", RankedSetCase),
        ("RankedDictionary", RankedDictionaryCase),
        ("RankedMultiSet", RankedMultiSetCase),
        ("LfuCache", LfuCacheCase),
        ("SieveCache", SieveCacheCase),
        ("TinyLfuCache", TinyLfuCacheCase),
        ("TtlCache", TtlCacheCase),
        ("CelerityMultiMap", CelerityMultiMapCase),
        ("FrozenCelerityDictionary", FrozenCase),
        ("FrozenCeleritySet", FrozenSetCase),
        ("StringInternTable", StringInternTableCase),
        ("BloomFilter", BloomFilterCase),
        ("CuckooFilter", CuckooFilterCase),
        ("XorFilter", XorFilterCase),
        ("BinaryFuseFilter", BinaryFuseFilterCase),
        ("RangeFilter", RangeFilterCase),
        ("IpPrefixTable", IpPrefixTableCase),
        ("MinimalPerfectHash", MinimalPerfectHashCase),
        ("BitSet", BitSetCase),
        ("BitPackedArray", BitPackedArrayCase),
        ("RankSelectBitVector", RankSelectBitVectorCase),
        ("WaveletTree", WaveletTreeCase),
        ("EliasFanoSequence", EliasFanoSequenceCase),
        ("FrozenSortedSet", FrozenSortedSetCase),
        ("FrozenSortedMap", FrozenSortedMapCase),
        ("SegmentTree", SegmentTreeCase),
        ("LazySegmentTree", LazySegmentTreeCase),
        ("AggregatingQueue", AggregatingQueueCase),
        ("SparseTable", SparseTableCase),
        ("KdTree", KdTreeCase),
        ("SpatialGrid", SpatialGridCase),
        ("TimerWheel", TimerWheelCase),
        ("RTree", RTreeCase),
        ("HnswIndex", HnswIndexCase),
        ("HammingIndex", HammingIndexCase),
        ("IntervalTree", IntervalTreeCase),
        ("RangeMap", RangeMapCase),
        ("MinMaxHeap", MinMaxHeapCase),
        ("RadixHeap", RadixHeapCase),
        ("CompressedGraph", CompressedGraphCase),
        ("IncrementalTopologicalOrder", IncrementalTopologicalOrderCase),
        ("AncestryIndex", AncestryIndexCase),
        ("SuffixArray", SuffixArrayCase),
        ("AhoCorasick", AhoCorasickCase),
        ("EditDistanceIndex", EditDistanceIndexCase),
        ("SequenceDiff", SequenceDiffCase),
        ("Rope", RopeCase),
        ("BTreeList", BTreeListCase),
        ("GapBuffer", GapBufferCase),
        ("SegmentedList", SegmentedListCase),
        ("CompressedTimeSeries", CompressedTimeSeriesCase),
        ("SuccinctTrie", SuccinctTrieCase),
        ("SortedSpan", SortedSpanCase),
        ("ValueListBuilder", ValueListBuilderCase),
        ("StreamVByte", StreamVByteCase),
        ("EditDistance", EditDistanceCase),
        ("HyperLogLog", HyperLogLogCase),
        ("MinHashSketch", MinHashSketchCase),
        ("MinHashLshIndex", MinHashLshIndexCase),
        ("ThetaSketch", ThetaSketchCase),
        ("CountMinSketch", CountMinSketchCase),
        ("BloomFilterMerge", BloomFilterMergeCase),
        ("CuckooFilterMerge", CuckooFilterMergeCase),
        ("HyperLogLogMerge", HyperLogLogMergeCase),
        ("SlidingHyperLogLog", SlidingHyperLogLogCase),
        ("MinHashSketchMerge", MinHashSketchMergeCase),
        ("ThetaSketchMerge", ThetaSketchMergeCase),
        ("InvertibleBloomFilter", InvertibleBloomFilterCase),
        ("InvertibleBloomFilterWire", InvertibleBloomFilterWireCase),
        ("CountMinSketchMerge", CountMinSketchMergeCase),
        ("BloomFilterHash64", BloomFilterHash64Case),
        ("CuckooFilterHash64", CuckooFilterHash64Case),
        ("XorFilterHash64", XorFilterHash64Case),
        ("BinaryFuseFilterHash64", BinaryFuseFilterHash64Case),
        ("HyperLogLogHash64", HyperLogLogHash64Case),
        ("CountMinSketchHash64", CountMinSketchHash64Case),
        ("PersistentVector", PersistentVectorCase),
        ("PersistentHashMap", PersistentHashMapCase),
        ("PersistentSortedMap", PersistentSortedMapCase),
        ("PersistentHashSet", PersistentHashSetCase),
        ("PersistentSortedSet", PersistentSortedSetCase),
        ("RadixSort", RadixSortCase),
        ("StringSort", StringSortCase),
        ("CountingSort", CountingSortCase),
        ("PartialSort", PartialSortCase),
        ("KWayMerge", KWayMergeCase),
        ("StableSort", StableSortCase),
        ("SpaceFillingCurve", SpaceFillingCurveCase),
        ("DDSketch", DDSketchCase),
        ("RunningStatistics", RunningStatisticsCase),
        ("RunningCovariance", RunningCovarianceCase),
        ("ReservoirSampler", ReservoirSamplerCase),
        ("WeightedReservoirSampler", WeightedReservoirSamplerCase),
        ("RollingQuantile", RollingQuantileCase),
        ("AliasTable", AliasTableCase),
        ("DynamicWeightedSampler", DynamicWeightedSamplerCase),
        ("KllSketch", KllSketchCase),
    ];

    private const int MinKey = -8;
    private const int MaxKey = 24;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new DivergenceException(message);
    }

    // The ordered collections pack 31 keys into a node, so the hash-table key domain above would never
    // split one. These two widen the domain and lengthen the run so a case builds two to three levels and
    // drives splits, borrows, and merges instead of staying inside a single root leaf.
    private const int MinOrderedKey = -8;
    private const int MaxOrderedKey = 300;

    private static int Key(Random rng) => rng.Next(MinKey, MaxKey + 1);
    private static int Value(Random rng) => rng.Next(0, 1000);
    private static int OpCount(Random rng) => rng.Next(0, 200);

    private static int OrderedKey(Random rng) => rng.Next(MinOrderedKey, MaxOrderedKey + 1);
    private static int OrderedOpCount(Random rng) => rng.Next(0, 800);

    // ---- key/value dictionaries --------------------------------------------

    private static void CelerityDictionaryCase(Random rng)
    {
        var sut = new CelerityDictionary<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5:
                    int v = Value(rng);
                    sut[key] = v;
                    oracle[key] = v;
                    break;
                case < 8:
                    Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key}) disagreed");
                    break;
                case < 9:
                    int v2 = Value(rng);
                    Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key}) disagreed");
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");
    }

    private static void RobinHoodDictionaryCase(Random rng)
    {
        var sut = new RobinHoodDictionary<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5:
                    int v = Value(rng);
                    sut[key] = v;
                    oracle[key] = v;
                    break;
                case < 8:
                    Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key}) disagreed");
                    break;
                case < 9:
                    int v2 = Value(rng);
                    Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key}) disagreed");
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");
    }

    private static void PooledCelerityDictionaryCase(Random rng)
    {
        using var sut = new PooledCelerityDictionary<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5:
                    int v = Value(rng);
                    sut[key] = v;
                    oracle[key] = v;
                    break;
                case < 8:
                    Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key}) disagreed");
                    break;
                case < 9:
                    int v2 = Value(rng);
                    Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key}) disagreed");
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");
    }

    private static void SwissDictionaryCase(Random rng)
    {
        var sut = new SwissDictionary<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5:
                    int v = Value(rng);
                    sut[key] = v;
                    oracle[key] = v;
                    break;
                case < 8:
                    Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key}) disagreed");
                    break;
                case < 9:
                    int v2 = Value(rng);
                    Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key}) disagreed");
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");
    }

    // LinkedDictionary vs a List of keys in insertion order plus a Dictionary of values. Contents
    // alone would pass a table that forgot its links, so every check compares the full order:
    // removal from the middle, MoveToEnd / MoveToFront, popping either end, an overwrite that must
    // keep its position, and a rebuild (EnsureCapacity / TrimExcess) that must preserve the order.
    private static void LinkedDictionaryCase(Random rng)
    {
        var sut = new LinkedDictionary<int, int, Int32WangNaiveHasher>(rng.Next(0, 9));
        var order = new List<int>(); // [0] = oldest
        var values = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 20))
            {
                case < 6:
                {
                    // Indexer: insert at the end, or overwrite in place without moving.
                    int v = Value(rng);
                    sut[key] = v;
                    if (!values.ContainsKey(key))
                        order.Add(key);
                    values[key] = v;
                    break;
                }
                case < 8:
                {
                    int v = Value(rng);
                    bool added = values.TryAdd(key, v);
                    if (added)
                        order.Add(key);
                    Check(sut.TryAdd(key, v) == added, $"TryAdd({key}) disagreed");
                    break;
                }
                case < 11:
                {
                    bool had = values.Remove(key, out int ev);
                    if (had)
                        order.Remove(key);
                    Check(sut.Remove(key, out int av) == had, $"Remove({key}) disagreed");
                    Check(!had || av == ev, $"Remove({key}) value {av} != {ev}");
                    break;
                }
                case < 13:
                {
                    bool had = values.ContainsKey(key);
                    if (had)
                    {
                        order.Remove(key);
                        order.Add(key);
                    }
                    Check(sut.MoveToEnd(key) == had, $"MoveToEnd({key}) disagreed");
                    break;
                }
                case < 15:
                {
                    bool had = values.ContainsKey(key);
                    if (had)
                    {
                        order.Remove(key);
                        order.Insert(0, key);
                    }
                    Check(sut.MoveToFront(key) == had, $"MoveToFront({key}) disagreed");
                    break;
                }
                case < 16:
                {
                    bool any = order.Count > 0;
                    Check(sut.TryRemoveFirst(out int k, out int v) == any, "TryRemoveFirst presence disagreed");
                    if (any)
                    {
                        int ek = order[0];
                        Check(k == ek && v == values[ek], $"TryRemoveFirst ({k},{v}) != ({ek},{values[ek]})");
                        order.RemoveAt(0);
                        values.Remove(ek);
                    }
                    break;
                }
                case < 17:
                {
                    bool any = order.Count > 0;
                    Check(sut.TryRemoveLast(out int k, out int v) == any, "TryRemoveLast presence disagreed");
                    if (any)
                    {
                        int ek = order[^1];
                        Check(k == ek && v == values[ek], $"TryRemoveLast ({k},{v}) != ({ek},{values[ek]})");
                        order.RemoveAt(order.Count - 1);
                        values.Remove(ek);
                    }
                    break;
                }
                case < 18:
                    sut.EnsureCapacity(rng.Next(0, 64));
                    break;
                case < 19:
                    sut.TrimExcess();
                    break;
                default:
                    sut.Clear();
                    order.Clear();
                    values.Clear();
                    break;
            }

            if (rng.Next(0, 8) == 0)
                CheckSameSequence(sut.Keys, order, $"order after op {i}");
        }

        Check(sut.Count == values.Count, $"Count {sut.Count} != {values.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = values.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
            Check(sut.ContainsKey(k) == e, $"ContainsKey({k}) disagreed");
        }

        CheckSameSequence(sut.Select(kv => kv.Key), order, "enumeration keys");
        CheckSameSequence(sut.Select(kv => kv.Value), order.Select(k => values[k]), "enumeration values");
        CheckSameSequence(sut.Keys, order, "Keys");
        CheckSameSequence(sut.Values, order.Select(k => values[k]), "Values");

        bool nonEmpty = order.Count > 0;
        Check(sut.TryGetFirst(out int fk, out int fv) == nonEmpty, "TryGetFirst presence disagreed");
        Check(!nonEmpty || (fk == order[0] && fv == values[order[0]]), "TryGetFirst entry disagreed");
        Check(sut.TryGetLast(out int lk, out int lv) == nonEmpty, "TryGetLast presence disagreed");
        Check(!nonEmpty || (lk == order[^1] && lv == values[order[^1]]), "TryGetLast entry disagreed");
    }

    // BiDictionary vs a forward and an inverse Dictionary kept in sync by hand. Values are drawn from the
    // same small domain as keys, so a write often hits a value another key already owns: the indexer and
    // Add must refuse it and leave the table unchanged, TryAdd must return false, and ForceSet must evict
    // the owner. Every check reads both directions, since a table whose two chain families drift apart
    // would still pass a key-side oracle.
    private static void BiDictionaryCase(Random rng)
    {
        var sut = new BiDictionary<int, int, Int32WangNaiveHasher, Int32WangNaiveHasher>(rng.Next(0, 9));
        var fwd = new Dictionary<int, int>();
        var inv = new Dictionary<int, int>();
        int ops = OpCount(rng);

        // The model's write, once the caller has cleared the value of any foreign owner.
        void Bind(int key, int value)
        {
            if (fwd.Remove(key, out int old))
                inv.Remove(old);
            fwd[key] = value;
            inv[value] = key;
        }

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            int value = Key(rng);
            switch (rng.Next(0, 20))
            {
                case < 5:
                {
                    // Indexer: refuses a value that belongs to a different key; otherwise binds.
                    bool conflict = inv.TryGetValue(value, out int owner) && owner != key;
                    bool threw = false;
                    try { sut[key] = value; }
                    catch (ArgumentException) { threw = true; }
                    Check(threw == conflict, $"indexer[{key}] = {value} threw {threw}, expected {conflict}");
                    if (!conflict)
                        Bind(key, value);
                    break;
                }
                case < 7:
                {
                    bool reject = fwd.ContainsKey(key) || inv.ContainsKey(value);
                    bool threw = false;
                    try { sut.Add(key, value); }
                    catch (ArgumentException) { threw = true; }
                    Check(threw == reject, $"Add({key}, {value}) threw {threw}, expected {reject}");
                    if (!reject)
                        Bind(key, value);
                    break;
                }
                case < 9:
                {
                    bool added = !fwd.ContainsKey(key) && !inv.ContainsKey(value);
                    Check(sut.TryAdd(key, value) == added, $"TryAdd({key}, {value}) disagreed");
                    if (added)
                        Bind(key, value);
                    break;
                }
                case < 12:
                {
                    bool evict = inv.TryGetValue(value, out int owner) && owner != key;
                    if (evict)
                    {
                        fwd.Remove(owner);
                        inv.Remove(value);
                    }
                    Check(sut.ForceSet(key, value) == evict, $"ForceSet({key}, {value}) disagreed");
                    Bind(key, value);
                    break;
                }
                case < 14:
                {
                    bool had = fwd.Remove(key, out int ev);
                    if (had)
                        inv.Remove(ev);
                    Check(sut.Remove(key, out int av) == had, $"Remove({key}) disagreed");
                    Check(!had || av == ev, $"Remove({key}) value {av} != {ev}");
                    break;
                }
                case < 16:
                {
                    bool had = inv.Remove(value, out int ek);
                    if (had)
                        fwd.Remove(ek);
                    Check(sut.RemoveValue(value, out int ak) == had, $"RemoveValue({value}) disagreed");
                    Check(!had || ak == ek, $"RemoveValue({value}) key {ak} != {ek}");
                    break;
                }
                case < 17:
                    sut.EnsureCapacity(rng.Next(0, 64));
                    break;
                case < 19:
                    sut.TrimExcess();
                    break;
                default:
                    sut.Clear();
                    fwd.Clear();
                    inv.Clear();
                    break;
            }

            Check(sut.Count == fwd.Count, $"Count {sut.Count} != {fwd.Count} after op {i}");
        }

        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = fwd.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
            Check(sut.ContainsKey(k) == e, $"ContainsKey({k}) disagreed");

            bool ie = inv.TryGetValue(k, out int ik);
            bool ia = sut.TryGetKey(k, out int iak);
            Check(ie == ia, $"TryGetKey({k}) presence {ia} != {ie}");
            Check(!ie || ik == iak, $"key of value {k}: {iak} != {ik}");
            Check(sut.ContainsValue(k) == ie, $"ContainsValue({k}) disagreed");
            Check(sut.Inverse.TryGetValue(k, out int vk) == ie && (!ie || vk == ik), $"Inverse.TryGetValue({k}) disagreed");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == fwd.Count, $"enumeration count {seen.Count} != {fwd.Count}");
        foreach (var kv in fwd)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");

        var seenInverse = new Dictionary<int, int>();
        foreach (var kv in sut.Inverse)
            Check(seenInverse.TryAdd(kv.Key, kv.Value), $"inverse enumeration yielded duplicate value {kv.Key}");
        Check(seenInverse.Count == inv.Count, $"inverse enumeration count {seenInverse.Count} != {inv.Count}");
        foreach (var kv in inv)
            Check(seenInverse.TryGetValue(kv.Key, out int sk) && sk == kv.Value, $"inverse enumeration missing/wrong {kv.Key}");
    }

    private static void HashCachingDictionaryCase(Random rng)
    {
        var sut = new HashCachingDictionary<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5:
                    int v = Value(rng);
                    sut[key] = v;
                    oracle[key] = v;
                    break;
                case < 8:
                    Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key}) disagreed");
                    break;
                case < 9:
                    int v2 = Value(rng);
                    Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key}) disagreed");
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a, $"TryGetValue({k}) presence {a} != {e}");
            Check(!e || ev == av, $"value[{k}] {av} != {ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(seen.TryGetValue(kv.Key, out int sv) && sv == kv.Value, $"enumeration missing/wrong {kv.Key}");
    }

    private static void IntDictionaryCase(Random rng)
    {
        var sut = new IntDictionary<int>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5: int v = Value(rng); sut[key] = v; oracle[key] = v; break;
                case < 8: Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key})"); break;
                case < 9: int v2 = Value(rng); Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a && (!e || ev == av), $"lookup({k}) {a}/{av} != {e}/{ev}");
        }
    }

    private static void SmallDictionaryCase(Random rng)
    {
        var sut = new SmallDictionary<int, int>();
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 5: int v = Value(rng); sut[key] = v; oracle[key] = v; break;
                case < 8: Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key})"); break;
                case < 9: int v2 = Value(rng); Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a && (!e || ev == av), $"lookup({k}) {a}/{av} != {e}/{ev}");
        }

        var seen = new Dictionary<int, int>();
        foreach (var kv in sut)
            Check(seen.TryAdd(kv.Key, kv.Value), $"enumeration yielded duplicate key {kv.Key}");
        Check(seen.Count == oracle.Count, $"enumeration count {seen.Count} != {oracle.Count}");
    }

    private static void LongDictionaryCase(Random rng)
    {
        var sut = new LongDictionary<int>();
        var oracle = new Dictionary<long, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long key = Spread(Key(rng));
            switch (rng.Next(0, 10))
            {
                case < 5: int v = Value(rng); sut[key] = v; oracle[key] = v; break;
                case < 8: Check(sut.Remove(key) == oracle.Remove(key), $"Remove({key})"); break;
                case < 9: int v2 = Value(rng); Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(sut.TryGetValue(kv.Key, out int av) && av == kv.Value, $"lookup({kv.Key}) missing/wrong");
    }

    // ---- sets ---------------------------------------------------------------

    private static void CeleritySetCase(Random rng)
    {
        var sut = new CeleritySet<int, Int32WangNaiveHasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    private static void IntSetCase(Random rng)
    {
        var sut = new IntSet();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
    }

    private static void LongSetCase(Random rng)
    {
        var sut = new LongSet();
        var oracle = new HashSet<long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = Spread(Key(rng));
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
    }

    // ---- specialized sets (probe/deletion machinery vs a HashSet oracle) -----

    // The specialized sets carry the library's most intricate probe/deletion
    // machinery — Robin Hood displacement + backward-shift, SIMD group probing,
    // fingerprint caching, and ArrayPool lifecycle — so each is driven against a
    // HashSet<int> oracle exactly like CeleritySetCase, the layer most likely to
    // surface a wrap-around / tombstone / backward-shift edge case. A naive
    // collision-heavy hasher (Int32WangNaiveHasher) keeps probe chains long.

    private static void RobinHoodSetCase(Random rng)
    {
        var sut = new RobinHoodSet<int, Int32WangNaiveHasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    private static void SwissSetCase(Random rng)
    {
        var sut = new SwissSet<int, Int32WangNaiveHasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // LinkedSet vs a List of elements in insertion order. Contents alone would pass a table that
    // forgot its links, so every check compares the full order: removal from the middle,
    // MoveToEnd / MoveToFront, popping either end, a duplicate add that must keep its position, the
    // order-preserving set algebra, and a rebuild (EnsureCapacity / TrimExcess) that must keep the order.
    private static void LinkedSetCase(Random rng)
    {
        var sut = new LinkedSet<int, Int32WangNaiveHasher>(rng.Next(0, 9));
        var order = new List<int>(); // [0] = oldest
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 20))
            {
                case < 7:
                {
                    // A duplicate add leaves the element where it is.
                    bool added = !order.Contains(item);
                    if (added)
                        order.Add(item);
                    Check(sut.TryAdd(item) == added, $"TryAdd({item}) disagreed");
                    break;
                }
                case < 10:
                    Check(sut.Remove(item) == order.Remove(item), $"Remove({item}) disagreed");
                    break;
                case < 12:
                {
                    bool had = order.Remove(item);
                    if (had)
                        order.Add(item);
                    Check(sut.MoveToEnd(item) == had, $"MoveToEnd({item}) disagreed");
                    break;
                }
                case < 14:
                {
                    bool had = order.Remove(item);
                    if (had)
                        order.Insert(0, item);
                    Check(sut.MoveToFront(item) == had, $"MoveToFront({item}) disagreed");
                    break;
                }
                case < 15:
                {
                    bool any = order.Count > 0;
                    Check(sut.TryRemoveFirst(out int v) == any, "TryRemoveFirst presence disagreed");
                    if (any)
                    {
                        Check(v == order[0], $"TryRemoveFirst {v} != {order[0]}");
                        order.RemoveAt(0);
                    }
                    break;
                }
                case < 16:
                {
                    bool any = order.Count > 0;
                    Check(sut.TryRemoveLast(out int v) == any, "TryRemoveLast presence disagreed");
                    if (any)
                    {
                        Check(v == order[^1], $"TryRemoveLast {v} != {order[^1]}");
                        order.RemoveAt(order.Count - 1);
                    }
                    break;
                }
                case < 17:
                {
                    // Set algebra: survivors keep their order, new elements are appended in the
                    // order `other` first yields them.
                    var other = new List<int>();
                    for (int n = rng.Next(0, 6); n > 0; n--)
                        other.Add(Key(rng));
                    var otherSet = new HashSet<int>(other);
                    switch (rng.Next(0, 3))
                    {
                        case 0:
                            sut.UnionWith(other);
                            foreach (int o in other)
                                if (!order.Contains(o))
                                    order.Add(o);
                            break;
                        case 1:
                            sut.IntersectWith(other);
                            order.RemoveAll(x => !otherSet.Contains(x));
                            break;
                        default:
                            sut.ExceptWith(other);
                            order.RemoveAll(otherSet.Contains);
                            break;
                    }
                    break;
                }
                case < 18:
                    sut.EnsureCapacity(rng.Next(0, 64));
                    break;
                case < 19:
                    sut.TrimExcess();
                    break;
                default:
                    sut.Clear();
                    order.Clear();
                    break;
            }

            if (rng.Next(0, 8) == 0)
                CheckSameSequence(sut, order, $"order after op {i}");
        }

        Check(sut.Count == order.Count, $"Count {sut.Count} != {order.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == order.Contains(k), $"Contains({k}) disagreed");

        CheckSameSequence(sut, order, "enumeration");
        var copy = new int[sut.Count];
        sut.CopyTo(copy, 0);
        CheckSameSequence(copy, order, "CopyTo");

        bool nonEmpty = order.Count > 0;
        Check(sut.TryGetFirst(out int first) == nonEmpty, "TryGetFirst presence disagreed");
        Check(!nonEmpty || first == order[0], "TryGetFirst element disagreed");
        Check(sut.TryGetLast(out int last) == nonEmpty, "TryGetLast presence disagreed");
        Check(!nonEmpty || last == order[^1], "TryGetLast element disagreed");
    }

    private static void HashCachingSetCase(Random rng)
    {
        var sut = new HashCachingSet<int, Int32WangNaiveHasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    private static void PooledCeleritySetCase(Random rng)
    {
        using var sut = new PooledCeleritySet<int, Int32WangNaiveHasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // SmallSet is the flat-array, linear-scan set (no hasher); reconcile the same
    // Add / Remove / Clear churn and enumeration against a HashSet<int> oracle as
    // CeleritySet, over the tiny key domain the type is built for.
    private static void SmallSetCase(Random rng)
    {
        var sut = new SmallSet<int>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = MinKey; k <= MaxKey; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // SparseSet is the bounded-universe integer set (Briggs–Torczon). It stores only
    // non-negative values below its universe, so it draws from [0, SparseUniverse)
    // rather than the shared [-8, 24] key domain (which spans negatives it rejects by
    // design). Same Add / Remove / Clear churn and enumeration reconciled against a
    // HashSet<int> oracle — the O(1) clear that never wipes the sparse array makes the
    // clear-then-reuse steps the interesting ones.
    private const int SparseUniverse = 32;

    private static void SparseSetCase(Random rng)
    {
        var sut = new SparseSet(SparseUniverse);
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = rng.Next(0, SparseUniverse);
            switch (rng.Next(0, 10))
            {
                case < 6: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 9: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = 0; k < SparseUniverse; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
        int enumerated = 0;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            enumerated++;
        }
        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // HierarchicalBitSet is the ordered bounded-universe set: a bit vector under a 64-ary tree of summary
    // words. The universe is drawn per case from one word, two levels and four levels, and the values
    // cluster around a few centres so words fill and empty. An ordered query runs after every update,
    // so a summary bit left stale by one update fails at the next query that walks through it.
    private static void HierarchicalBitSetCase(Random rng)
    {
        int universe = rng.Next(0, 3) switch
        {
            0 => rng.Next(1, 65),
            1 => rng.Next(65, 4097),
            _ => rng.Next(262_145, 270_000),
        };
        int[] centres = { 0, universe / 2, universe - 1, rng.Next(universe) };
        var sut = new HierarchicalBitSet(universe);
        var oracle = new SortedSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Math.Clamp(centres[rng.Next(centres.Length)] + rng.Next(-100, 101), 0, universe - 1);
            switch (rng.Next(0, 20))
            {
                case < 11: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 19: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }

            int probe = Math.Clamp(centres[rng.Next(centres.Length)] + rng.Next(-150, 151), -1, universe);
            var above = oracle.GetViewBetween(Math.Max(probe, 0), int.MaxValue);
            var below = oracle.GetViewBetween(int.MinValue, probe);
            Check(sut.TryGetLowerBound(probe, out int lower) == (above.Count > 0) && (above.Count == 0 || lower == above.Min),
                $"LowerBound({probe})");
            Check(sut.TryGetFloor(probe, out int floor) == (below.Count > 0) && (below.Count == 0 || floor == below.Max),
                $"Floor({probe})");
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        CheckSameSequence(sut, oracle, "enumeration");

        int from = rng.Next(-5, universe + 5);
        int to = from + rng.Next(0, 300);
        CheckSameSequence(
            sut.EnumerateRange(from, to),
            oracle.Where(v => v >= from && v < to),
            $"range[{from},{to})");
    }

    // SparseMap is SparseSet's dictionary half: the same dense/sparse pair with a parallel
    // value array. It draws from the same [0, SparseUniverse) domain for the same reason, and
    // adds the two things a map has that a set does not — a value that has to survive the
    // swap-remove that moves its entry, and an indexer overwrite that must not change the
    // count. Reconciled against a Dictionary<int, int> oracle.
    private static void SparseMapCase(Random rng)
    {
        var sut = new SparseMap<int>(SparseUniverse);
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(0, SparseUniverse);
            int value = rng.Next(-1000, 1000);
            switch (rng.Next(0, 10))
            {
                case < 4:
                    Check(sut.TryAdd(key, value) == oracle.TryAdd(key, value), $"TryAdd({key})");
                    break;
                case < 6:
                    sut[key] = value;
                    oracle[key] = value;
                    break;
                case < 9:
                {
                    bool expected = oracle.Remove(key, out int expectedValue);
                    bool actual = sut.Remove(key, out int actualValue);
                    Check(actual == expected, $"Remove({key})");
                    Check(actualValue == expectedValue, $"Remove({key}) out value");
                    break;
                }

                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        for (int k = 0; k < SparseUniverse; k++)
        {
            bool expected = oracle.TryGetValue(k, out int expectedValue);
            Check(sut.TryGetValue(k, out int actualValue) == expected, $"TryGetValue({k})");
            if (expected)
                Check(actualValue == expectedValue, $"value at {k}: {actualValue} != {expectedValue}");
        }

        int enumerated = 0;
        foreach (KeyValuePair<int, int> entry in sut)
        {
            Check(oracle.TryGetValue(entry.Key, out int expectedValue) && expectedValue == entry.Value,
                $"enumeration yielded unexpected entry {entry.Key}");
            enumerated++;
        }

        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // SlotMap issues its own keys, so the oracle cannot mint them: it records every key the map
    // hands out, and removals and lookups draw from that whole history — retired keys included —
    // plus the default key. Removal-heavy churn keeps the free list busy, which is where a slot is
    // reused and where only its version stands between a retired key and the new occupant. Every
    // key ever issued is reconciled at the end: live ones against a Dictionary<SlotKey, int>
    // oracle, retired ones as absent.
    private static void SlotMapCase(Random rng)
    {
        var sut = new SlotMap<int>();
        var oracle = new Dictionary<SlotKey, int>();
        var issued = new List<SlotKey>();
        var everIssued = new HashSet<SlotKey>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int value = rng.Next(-1000, 1000);
            SlotKey key = issued.Count == 0 || rng.Next(0, 16) == 0 ? default : issued[rng.Next(issued.Count)];
            switch (rng.Next(0, 20))
            {
                case < 8:
                {
                    SlotKey added = sut.Add(value);
                    Check(everIssued.Add(added), $"Add re-issued {added}");
                    issued.Add(added);
                    oracle.Add(added, value);
                    break;
                }

                case < 15:
                {
                    bool expected = oracle.Remove(key, out int expectedValue);
                    bool actual = sut.Remove(key, out int actualValue);
                    Check(actual == expected, $"Remove({key})");
                    Check(actualValue == expectedValue, $"Remove({key}) out value");
                    break;
                }

                case < 19:
                    if (oracle.ContainsKey(key))
                    {
                        sut[key] = value;
                        oracle[key] = value;
                    }

                    break;

                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        Check(!sut.ContainsKey(default), "the default key resolved");
        foreach (SlotKey k in issued)
        {
            bool expected = oracle.TryGetValue(k, out int expectedValue);
            Check(sut.TryGetValue(k, out int actualValue) == expected, $"TryGetValue({k})");
            if (expected)
                Check(actualValue == expectedValue, $"value at {k}: {actualValue} != {expectedValue}");
        }

        int enumerated = 0;
        foreach (KeyValuePair<SlotKey, int> entry in sut)
        {
            Check(oracle.TryGetValue(entry.Key, out int expectedValue) && expectedValue == entry.Value,
                $"enumeration yielded unexpected entry {entry.Key}");
            enumerated++;
        }

        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
    }

    // CompressedIntSet is the chunk-compressed integer set, and its container state machine —
    // sorted array ⇄ bitmap ⇄ run-length, per 65,536-value chunk — is the whole risk surface: a
    // wrong transition loses or resurrects elements while every individual operation still looks
    // correct. So this case deliberately interleaves single-element churn with range adds (the only
    // path that produces a run container outside Optimize), Optimize itself, and the four mutating
    // set operations against a second set, reconciling against a HashSet<int> oracle throughout.
    //
    // The key domain is narrow enough that one chunk repeatedly crosses the array→bitmap crossover
    // at 4096, and CompressedChunkStride spreads a second band into a neighbouring chunk so the
    // chunk-index merge is exercised as well as the containers.
    private const int CompressedDomain = 5000;
    private const int CompressedChunkStride = 65_536;

    private static void CompressedIntSetCase(Random rng)
    {
        var sut = new CompressedIntSet();
        var oracle = new HashSet<int>();
        var other = new CompressedIntSet();
        var otherOracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = CompressedValue(rng);
            switch (rng.Next(0, 24))
            {
                case < 8:
                    Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})");
                    break;
                case < 12:
                    Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})");
                    break;
                case < 15:
                    Check(other.TryAdd(item) == otherOracle.Add(item), $"other.Add({item})");
                    break;
                case < 17:
                {
                    int hi = item + rng.Next(0, 600);
                    long added = sut.AddRange(item, hi);
                    long expected = 0;
                    for (int v = item; v <= hi; v++)
                    {
                        if (oracle.Add(v))
                            expected++;
                    }

                    Check(added == expected, $"AddRange({item}, {hi}) reported {added}, expected {expected}");
                    break;
                }

                case < 19:
                    sut.Optimize();
                    break;
                case 19:
                    sut.UnionWith(other);
                    oracle.UnionWith(otherOracle);
                    break;
                case 20:
                    sut.IntersectWith(other);
                    oracle.IntersectWith(otherOracle);
                    break;
                case 21:
                    sut.ExceptWith(other);
                    oracle.ExceptWith(otherOracle);
                    break;
                case 22:
                    sut.SymmetricExceptWith(other);
                    oracle.SymmetricExceptWith(otherOracle);
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }

            Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count} at op {i}");
        }

        Check(sut.Cardinality == oracle.Count, $"Cardinality {sut.Cardinality} != {oracle.Count}");
        Check(sut.IntersectCount(other) == oracle.Count(otherOracle.Contains), "IntersectCount disagreed");
        Check(sut.SetEquals(other) == oracle.SetEquals(otherOracle), "SetEquals disagreed");
        Check(sut.Overlaps(other) == oracle.Overlaps(otherOracle), "Overlaps disagreed");
        Check(sut.IsSubsetOf(other) == oracle.IsSubsetOf(otherOracle), "IsSubsetOf disagreed");
        Check(sut.IsSupersetOf(other) == oracle.IsSupersetOf(otherOracle), "IsSupersetOf disagreed");

        // Enumeration must reproduce the oracle exactly and in ascending signed order, both before
        // and after a re-encode that changes representation only.
        CheckContents(sut, oracle);
        sut.Optimize();
        CheckContents(sut, oracle);
    }

    private static int CompressedValue(Random rng) =>
        rng.Next(0, 2) == 0
            ? rng.Next(-CompressedDomain, CompressedDomain)
            : CompressedChunkStride + rng.Next(0, CompressedDomain);

    private static void CheckContents(CompressedIntSet sut, HashSet<int> oracle)
    {
        int enumerated = 0;
        int previous = int.MinValue;
        bool first = true;
        foreach (int item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            Check(first || item > previous, $"enumeration went backwards at {item}");
            previous = item;
            first = false;
            enumerated++;
        }

        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
        foreach (int item in oracle)
            Check(sut.Contains(item), $"Contains({item}) said absent");
    }

    // CompressedLongSet shares CompressedIntSet's container engine, so the container state machine is
    // already fuzzed above; what is new is the 48-bit chunk key. The same op mix therefore runs over
    // four bands chosen to stress the key mapping: one straddling zero, one past 2^40, one exactly
    // 2^32 above it (identical low 32 bits, so only the key's upper half tells them apart), and one
    // just below long.MaxValue, where the sign-flipped key is at its maximum. The last band stops
    // 2 * CompressedDomain short of the top so a range add cannot overflow.
    private const long CompressedLongBand = 1L << 40;

    private static void CompressedLongSetCase(Random rng)
    {
        var sut = new CompressedLongSet();
        var oracle = new HashSet<long>();
        var other = new CompressedLongSet();
        var otherOracle = new HashSet<long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = CompressedLongValue(rng);
            switch (rng.Next(0, 24))
            {
                case < 8:
                    Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})");
                    break;
                case < 12:
                    Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})");
                    break;
                case < 15:
                    Check(other.TryAdd(item) == otherOracle.Add(item), $"other.Add({item})");
                    break;
                case < 17:
                {
                    long hi = item + rng.Next(0, 600);
                    long added = sut.AddRange(item, hi);
                    long expected = 0;
                    for (long v = item; v <= hi; v++)
                    {
                        if (oracle.Add(v))
                            expected++;
                    }

                    Check(added == expected, $"AddRange({item}, {hi}) reported {added}, expected {expected}");
                    break;
                }

                case < 19:
                    sut.Optimize();
                    break;
                case 19:
                    sut.UnionWith(other);
                    oracle.UnionWith(otherOracle);
                    break;
                case 20:
                    sut.IntersectWith(other);
                    oracle.IntersectWith(otherOracle);
                    break;
                case 21:
                    sut.ExceptWith(other);
                    oracle.ExceptWith(otherOracle);
                    break;
                case 22:
                    sut.SymmetricExceptWith(other);
                    oracle.SymmetricExceptWith(otherOracle);
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }

            Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count} at op {i}");
        }

        Check(sut.Cardinality == oracle.Count, $"Cardinality {sut.Cardinality} != {oracle.Count}");
        Check(sut.IntersectCount(other) == oracle.Count(otherOracle.Contains), "IntersectCount disagreed");
        Check(sut.SetEquals(other) == oracle.SetEquals(otherOracle), "SetEquals disagreed");
        Check(sut.Overlaps(other) == oracle.Overlaps(otherOracle), "Overlaps disagreed");
        Check(sut.IsSubsetOf(other) == oracle.IsSubsetOf(otherOracle), "IsSubsetOf disagreed");
        Check(sut.IsSupersetOf(other) == oracle.IsSupersetOf(otherOracle), "IsSupersetOf disagreed");

        CheckContents(sut, oracle);
        sut.Optimize();
        CheckContents(sut, oracle);
    }

    private static long CompressedLongValue(Random rng) =>
        rng.Next(0, 4) switch
        {
            0 => rng.Next(-CompressedDomain, CompressedDomain),
            1 => CompressedLongBand + rng.Next(0, CompressedDomain),
            2 => CompressedLongBand + (1L << 32) + rng.Next(0, CompressedDomain),
            _ => long.MaxValue - 2L * CompressedDomain + rng.Next(0, CompressedDomain),
        };

    private static void CheckContents(CompressedLongSet sut, HashSet<long> oracle)
    {
        int enumerated = 0;
        long previous = long.MinValue;
        bool first = true;
        foreach (long item in sut)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            Check(first || item > previous, $"enumeration went backwards at {item}");
            previous = item;
            first = false;
            enumerated++;
        }

        Check(enumerated == oracle.Count, $"enumeration count {enumerated} != {oracle.Count}");
        foreach (long item in oracle)
            Check(sut.Contains(item), $"Contains({item}) said absent");
    }

    // ---- ordered (B-tree) collections ---------------------------------------
    //
    // Unlike the hash-table targets, these are order-sensitive: the oracle is a SortedDictionary /
    // SortedSet and the check compares the enumerated *sequence*, element for element. A B-tree that has
    // lost balance or dropped a promoted key can still answer lookups correctly for a while, so the
    // sequence — not just membership — is what actually catches a bad split, borrow, or merge.

    private static void BTreeDictionaryCase(Random rng)
    {
        var sut = new BTreeDictionary<int, int>();
        var oracle = new SortedDictionary<int, int>();
        int ops = OrderedOpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = OrderedKey(rng);
            switch (rng.Next(0, 20))
            {
                case < 9: int v = Value(rng); sut[key] = v; oracle[key] = v; break;
                case < 14: int v2 = Value(rng); Check(sut.TryAdd(key, v2) == oracle.TryAdd(key, v2), $"TryAdd({key})"); break;
                case < 19:
                    bool expected = oracle.TryGetValue(key, out int expectedValue);
                    oracle.Remove(key);
                    bool actual = sut.Remove(key, out int actualValue);
                    Check(expected == actual, $"Remove({key}) {actual} != {expected}");
                    Check(!expected || expectedValue == actualValue, $"Remove({key}) value {actualValue} != {expectedValue}");
                    break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");

        for (int k = MinOrderedKey - 2; k <= MaxOrderedKey + 2; k++)
        {
            bool e = oracle.TryGetValue(k, out int ev);
            bool a = sut.TryGetValue(k, out int av);
            Check(e == a && (!e || ev == av), $"lookup({k}) {a}/{av} != {e}/{ev}");

            // The ordered surface has to agree at every probe too, including both open ends.
            bool expectedLower = false;
            int expectedLowerKey = 0;
            bool expectedUpper = false;
            int expectedUpperKey = 0;
            foreach (int oracleKey in oracle.Keys)
            {
                if (!expectedLower && oracleKey >= k)
                {
                    expectedLower = true;
                    expectedLowerKey = oracleKey;
                }

                if (!expectedUpper && oracleKey > k)
                {
                    expectedUpper = true;
                    expectedUpperKey = oracleKey;
                    break;
                }
            }

            Check(sut.TryGetLowerBound(k, out KeyValuePair<int, int> lower) == expectedLower, $"lower({k})");
            Check(!expectedLower || lower.Key == expectedLowerKey, $"lower({k}) {lower.Key} != {expectedLowerKey}");
            Check(sut.TryGetUpperBound(k, out KeyValuePair<int, int> upper) == expectedUpper, $"upper({k})");
            Check(!expectedUpper || upper.Key == expectedUpperKey, $"upper({k}) {upper.Key} != {expectedUpperKey}");
        }

        CheckSameSequence(sut.Select(e => e.Key), oracle.Keys, "enumeration");
        CheckSameSequence(sut.Select(e => e.Value), oracle.Values, "values");

        // A range scan must be the same sequence as the equivalent filter over the oracle.
        int from = OrderedKey(rng);
        int to = from + rng.Next(0, 120);
        CheckSameSequence(
            sut.EnumerateRange(from, to).Select(e => e.Key),
            oracle.Keys.Where(k => k >= from && k < to),
            $"range[{from},{to})");
    }

    private static void BTreeSetCase(Random rng)
    {
        var sut = new BTreeSet<int>();
        var oracle = new SortedSet<int>();
        int ops = OrderedOpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = OrderedKey(rng);
            switch (rng.Next(0, 20))
            {
                case < 11: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 19: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");

        for (int k = MinOrderedKey - 2; k <= MaxOrderedKey + 2; k++)
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");

        CheckSameSequence(sut, oracle, "enumeration");

        int from = OrderedKey(rng);
        int to = from + rng.Next(0, 120);
        CheckSameSequence(
            sut.EnumerateRange(from, to),
            oracle.Where(v => v >= from && v < to),
            $"range[{from},{to})");
    }

    private static void RankedSetCase(Random rng)
    {
        var sut = new RankedSet<int>();
        var oracle = new SortedSet<int>();
        int ops = OrderedOpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = OrderedKey(rng);
            switch (rng.Next(0, 20))
            {
                case < 11: Check(sut.TryAdd(item) == oracle.Add(item), $"Add({item})"); break;
                case < 18: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                case < 19 when oracle.Count > 0:
                    int rank = rng.Next(0, oracle.Count);
                    int removed = sut[rank];
                    sut.RemoveAt(rank);
                    Check(oracle.Remove(removed), $"RemoveAt({rank}) removed {removed}, which the oracle lacked");
                    break;
                case < 19: break;
                case < 20 when rng.Next(0, 4) == 0:
                    // TrimExcess rebuilds every bucket and the index over them, so it has to leave the set
                    // observably identical — which is exactly what the oracle can check.
                    sut.TrimExcess();
                    break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");

        for (int k = MinOrderedKey - 2; k <= MaxOrderedKey + 2; k++)
        {
            Check(sut.Contains(k) == oracle.Contains(k), $"Contains({k})");
            Check(sut.CountLessThan(k) == oracle.Count(v => v < k), $"CountLessThan({k})");
        }

        CheckSameSequence(sut, oracle, "enumeration");

        // The rank surface is the part no oracle method answers, so it is reconciled against the oracle's
        // own order: element i of the sorted sequence must be at rank i, both ways round.
        int index = 0;
        foreach (int expected in oracle)
        {
            Check(sut[index] == expected, $"[{index}] {sut[index]} != {expected}");
            Check(sut.IndexOf(expected) == index, $"IndexOf({expected}) != {index}");
            index++;
        }

        int from = OrderedKey(rng);
        int to = from + rng.Next(0, 120);
        CheckSameSequence(
            sut.EnumerateRange(from, to),
            oracle.Where(v => v >= from && v < to),
            $"range[{from},{to})");
    }

    // RankedDictionary vs SortedDictionary: RankedSet's layout with a value array beside each bucket, so on
    // top of the rank surface this checks that splits, merges, drops and TrimExcess move each value with its
    // key; a value left behind would keep every rank right and the entry at that rank wrong. The shared
    // ordered-key domain (309 keys) never fills one 512-slot bucket, so this case draws keys from a domain
    // several buckets wide and, in half the cases, turns remove-heavy halfway through so buckets thin out
    // enough to merge and drop rather than only split.
    private const int RankedDictionaryKeyDomain = 3000;

    private static void RankedDictionaryCase(Random rng)
    {
        var sut = new RankedDictionary<int, int>();
        var oracle = new SortedDictionary<int, int>();
        int ops = rng.Next(0, 8000);
        bool drain = rng.Next(0, 2) == 0;

        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(0, RankedDictionaryKeyDomain);
            int value = rng.Next();

            // In the draining half every insert becomes a removal, half by key and half by rank, so the map
            // contracts across buckets far enough to merge and drop them.
            int roll = rng.Next(0, 24);
            if (drain && i >= ops / 2 && roll < 13)
                roll = rng.Next(0, 2) == 0 ? 13 : 20;

            switch (roll)
            {
                case < 10: Check(sut.TryAdd(key, value) == oracle.TryAdd(key, value), $"TryAdd({key})"); break;
                case < 13: sut[key] = value; oracle[key] = value; break;
                case < 20:
                    bool removed = sut.Remove(key, out int got);
                    Check(removed == oracle.Remove(key, out int want), $"Remove({key})");
                    Check(got == want, $"Remove({key}) returned {got}, oracle held {want}");
                    break;
                case < 21 when oracle.Count > 0:
                    int rank = rng.Next(0, oracle.Count);
                    int atRank = sut.GetKeyAtIndex(rank);
                    sut.RemoveAt(rank);
                    Check(oracle.Remove(atRank), $"RemoveAt({rank}) removed {atRank}, which the oracle lacked");
                    break;
                case < 22 when oracle.Count > 0:
                    int slot = rng.Next(0, oracle.Count);
                    sut.SetValueAtIndex(slot, value);
                    oracle[sut.GetKeyAtIndex(slot)] = value;
                    break;
                case < 22: break;

                // Both of these undo the structure the case is trying to build (Clear empties the map, and
                // TrimExcess repacks every bucket to three quarters), so each is drawn only rarely.
                case < 23:
                    if (rng.Next(0, 200) == 0)
                        sut.TrimExcess();
                    break;
                default:
                    if (rng.Next(0, 1000) == 0)
                    {
                        sut.Clear();
                        oracle.Clear();
                    }

                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");

        for (int k = -2; k <= RankedDictionaryKeyDomain + 2; k++)
        {
            bool has = oracle.TryGetValue(k, out int expectedValue);
            Check(sut.TryGetValue(k, out int actualValue) == has, $"TryGetValue({k})");
            Check(!has || actualValue == expectedValue, $"[{k}] {actualValue} != {expectedValue}");
            Check(sut.CountLessThan(k) == oracle.Keys.Count(v => v < k), $"CountLessThan({k})");
        }

        CheckSameSequence(sut.Select(e => e.Key), oracle.Keys, "enumeration");
        CheckSameSequence(sut.Select(e => e.Value), oracle.Values, "values");

        int index = 0;
        foreach (KeyValuePair<int, int> expected in oracle)
        {
            KeyValuePair<int, int> actual = sut.GetEntryAtIndex(index);
            Check(actual.Equals(expected), $"entry [{index}] {actual} != {expected}");
            Check(sut.IndexOfKey(expected.Key) == index, $"IndexOfKey({expected.Key}) != {index}");
            index++;
        }

        int from = rng.Next(-2, RankedDictionaryKeyDomain + 2);
        int to = from + rng.Next(0, 1200);
        CheckSameSequence(
            sut.EnumerateRange(from, to).Select(e => e.Key),
            oracle.Keys.Where(k => k >= from && k < to),
            $"range[{from},{to})");
    }

    // RankedMultiSet vs a sorted List: duplicates kept and counted. Keys come from a small domain whose width
    // is drawn per case (1..64), and the op count reaches several thousand, so runs of copies grow long
    // enough to span buckets that share one maximum. Elements are plain ints, so this checks content and
    // ranks; FIFO order among equal elements is covered by the (Key, Id) CsCheck suite.
    private static void RankedMultiSetCase(Random rng)
    {
        var sut = new RankedMultiSet<int>();
        var oracle = new List<int>();
        int width = rng.Next(1, 65);
        int ops = rng.Next(0, 6000);

        for (int i = 0; i < ops; i++)
        {
            int item = rng.Next(0, width);
            switch (rng.Next(0, 20))
            {
                case < 12:
                    sut.Add(item);
                    int at = oracle.BinarySearch(item);
                    oracle.Insert(at < 0 ? ~at : at, item);
                    break;
                case < 17: Check(sut.Remove(item) == oracle.Remove(item), $"Remove({item})"); break;
                case < 18:
                    int all = oracle.RemoveAll(v => v == item);
                    Check(sut.RemoveAll(item) == all, $"RemoveAll({item}) != {all}");
                    break;
                case < 19 when oracle.Count > 0:
                    int rank = rng.Next(0, oracle.Count);
                    Check(sut[rank] == oracle[rank], $"[{rank}] {sut[rank]} != {oracle[rank]}");
                    sut.RemoveAt(rank);
                    oracle.RemoveAt(rank);
                    break;
                case < 19: break;
                case < 20 when rng.Next(0, 50) != 0: sut.TrimExcess(); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");

        for (int k = -2; k <= width + 1; k++)
        {
            Check(sut.CountOf(k) == oracle.Count(v => v == k), $"CountOf({k})");
            Check(sut.CountLessThan(k) == oracle.Count(v => v < k), $"CountLessThan({k})");
            Check(sut.IndexOf(k) == oracle.IndexOf(k), $"IndexOf({k})");
            Check(sut.LastIndexOf(k) == oracle.LastIndexOf(k), $"LastIndexOf({k})");
        }

        CheckSameSequence(sut, oracle, "enumeration");

        for (int index = 0; index < oracle.Count; index++)
            Check(sut[index] == oracle[index], $"[{index}] {sut[index]} != {oracle[index]}");

        int from = rng.Next(-1, width + 1);
        int to = from + rng.Next(0, 4);
        CheckSameSequence(
            sut.EnumerateRange(from, to),
            oracle.Where(v => v >= from && v < to),
            $"range[{from},{to})");
    }

    // SieveCache vs a list-based reference SIEVE: a List in insertion order (newest first), a set of
    // visited keys, and a hand held as a key rather than a slot. SIEVE is deterministic, so membership
    // after every insert pins the eviction choice exactly — where the hand resumed, which bits it
    // cleared, and whether it wrapped. The soak's depth matters here as for LfuCache: small
    // capacities make almost every insert a sweep, and long runs carry the hand through many laps and
    // removals, which is where a stale-hand or free-slot bug lives.
    private static void SieveCacheCase(Random rng)
    {
        int capacity = rng.Next(1, 9);
        var sut = new SieveCache<int, int, Int32WangNaiveHasher>(capacity);

        var order = new List<int>(); // [0] = newest
        var values = new Dictionary<int, int>();
        var visited = new HashSet<int>();
        int? hand = null;

        void Put(int key, int value)
        {
            if (values.ContainsKey(key))
            {
                values[key] = value;
                visited.Add(key);
                return;
            }
            if (values.Count == capacity)
            {
                int i = hand is int h ? order.IndexOf(h) : order.Count - 1;
                while (visited.Remove(order[i]))
                {
                    i--;
                    if (i < 0)
                        i = order.Count - 1;
                }
                int victim = order[i];
                hand = i > 0 ? order[i - 1] : null;
                order.RemoveAt(i);
                values.Remove(victim);
            }
            values[key] = value;
            order.Insert(0, key);
        }

        int ops = OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            int value = rng.Next();
            switch (rng.Next(0, 20))
            {
                case < 7:
                    sut.AddOrUpdate(key, value);
                    Put(key, value);
                    break;
                case < 13:
                {
                    bool hit = values.TryGetValue(key, out int expected);
                    if (hit) visited.Add(key);
                    Check(sut.TryGet(key, out int actual) == hit, $"TryGet({key}) hit");
                    Check(!hit || actual == expected, $"TryGet({key}) value");
                    break;
                }
                case < 15:
                {
                    bool added = !values.ContainsKey(key);
                    if (added) Put(key, value);
                    Check(sut.TryAdd(key, value) == added, $"TryAdd({key})");
                    break;
                }
                case < 18:
                {
                    bool removed = values.Remove(key);
                    if (removed)
                    {
                        int at = order.IndexOf(key);
                        if (hand == key)
                            hand = at > 0 ? order[at - 1] : null;
                        order.RemoveAt(at);
                        visited.Remove(key);
                    }
                    Check(sut.Remove(key) == removed, $"Remove({key})");
                    break;
                }
                case < 19:
                    // A peek must not mark the entry visited in either implementation.
                    Check(sut.TryPeek(key, out int peeked) == values.ContainsKey(key), $"TryPeek({key})");
                    Check(!values.TryGetValue(key, out int want) || peeked == want, $"TryPeek({key}) value");
                    break;
                default:
                    sut.Clear();
                    order.Clear();
                    values.Clear();
                    visited.Clear();
                    hand = null;
                    break;
            }
        }

        Check(sut.Count == values.Count, $"Count {sut.Count} != {values.Count}");
        Check(sut.Count <= capacity, $"Count {sut.Count} exceeds capacity {capacity}");

        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool expectedPresent = values.ContainsKey(k);
            Check(sut.ContainsKey(k) == expectedPresent, $"ContainsKey({k})");
            Check(sut.TryPeek(k, out int v) == expectedPresent, $"TryPeek({k})");
            Check(!expectedPresent || v == values[k], $"value at {k}");
        }

        // The queue itself: insertion order, newest first, untouched by hits.
        CheckSameSequence(sut.Select(e => e.Key), order, "enumeration");
    }

    // TinyLfuCache vs a list-based reference W-TinyLFU: three Lists (window, probation, protected, each
    // most-recently-used first) re-deriving the documented segment shares, candidate/victim choice,
    // strict-win admission, promotion and demotion. The one input shared with the type under test is
    // the frequency estimate, read from the SUT just before each insert, because the sketch's collisions
    // are part of its output; the sketch itself is checked against exact counts in the xUnit suite.
    // Most cases use capacities 1-24 over the shared key range, where the window is one entry and the
    // protected share runs from zero up; one case in eight takes a capacity of 200-230 over a key domain
    // of its own, so the window holds two entries and the main region actually fills.
    private static void TinyLfuCacheCase(Random rng)
    {
        bool wide = rng.Next(0, 8) == 0;
        int capacity = wide ? rng.Next(200, 231) : rng.Next(1, 25);
        int keyLo = wide ? 0 : MinKey;
        int keyHi = wide ? capacity + 30 : MaxKey;
        var sut = new TinyLfuCache<int, int, Int32WangNaiveHasher>(capacity);

        int windowCap = Math.Max(1, capacity / 100);
        int mainCap = capacity - windowCap;
        int protectedCap = mainCap * 4 / 5;
        var window = new List<int>();
        var probation = new List<int>();
        var guarded = new List<int>();
        var values = new Dictionary<int, int>();

        void Use(int key)
        {
            if (window.Remove(key))
            {
                window.Insert(0, key);
            }
            else if (guarded.Remove(key))
            {
                guarded.Insert(0, key);
            }
            else
            {
                probation.Remove(key);
                guarded.Insert(0, key);
                if (guarded.Count > protectedCap)
                {
                    int demoted = guarded[^1];
                    guarded.RemoveAt(guarded.Count - 1);
                    probation.Insert(0, demoted);
                }
            }
        }

        void Put(int key, int value)
        {
            if (values.ContainsKey(key))
            {
                values[key] = value;
                Use(key);
                return;
            }
            if (values.Count == capacity)
            {
                int candidate = window[^1];
                window.RemoveAt(window.Count - 1);
                int evicted = candidate;
                if (mainCap > 0)
                {
                    int victim = probation[^1];
                    if (sut.GetFrequencyEstimate(candidate) > sut.GetFrequencyEstimate(victim))
                    {
                        evicted = victim;
                        probation.RemoveAt(probation.Count - 1);
                        probation.Insert(0, candidate);
                    }
                }
                values.Remove(evicted);
            }
            else if (window.Count == windowCap)
            {
                int overflow = window[^1];
                window.RemoveAt(window.Count - 1);
                probation.Insert(0, overflow);
            }
            values[key] = value;
            window.Insert(0, key);
        }

        int ops = wide ? rng.Next(0, 2000) : OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(keyLo, keyHi + 1);
            int value = rng.Next();
            switch (rng.Next(0, 40))
            {
                case < 14:
                    Put(key, value);
                    sut.AddOrUpdate(key, value);
                    break;
                case < 28:
                {
                    bool hit = values.TryGetValue(key, out int expected);
                    if (hit) Use(key);
                    Check(sut.TryGet(key, out int actual) == hit, $"TryGet({key}) hit");
                    Check(!hit || actual == expected, $"TryGet({key}) value");
                    break;
                }
                case < 32:
                {
                    bool added = !values.ContainsKey(key);
                    if (added) Put(key, value);
                    Check(sut.TryAdd(key, value) == added, $"TryAdd({key})");
                    break;
                }
                case < 36:
                {
                    bool removed = values.Remove(key);
                    if (removed && !window.Remove(key) && !probation.Remove(key))
                        guarded.Remove(key);
                    Check(sut.Remove(key) == removed, $"Remove({key})");
                    break;
                }
                case < 39:
                    // A peek must not count as a use in either implementation.
                    Check(sut.TryPeek(key, out int peeked) == values.ContainsKey(key), $"TryPeek({key})");
                    Check(!values.TryGetValue(key, out int want) || peeked == want, $"TryPeek({key}) value");
                    break;
                default:
                    if (rng.Next(0, 4) != 0)
                        break; // keep Clear rare, so the segments fill and the sketch builds history
                    sut.Clear();
                    window.Clear();
                    probation.Clear();
                    guarded.Clear();
                    values.Clear();
                    break;
            }
        }

        Check(sut.Count == values.Count, $"Count {sut.Count} != {values.Count}");
        Check(sut.Count <= capacity, $"Count {sut.Count} exceeds capacity {capacity}");

        for (int k = keyLo; k <= keyHi; k++)
        {
            bool expectedPresent = values.ContainsKey(k);
            Check(sut.ContainsKey(k) == expectedPresent, $"ContainsKey({k})");
            Check(sut.TryPeek(k, out int v) == expectedPresent, $"TryPeek({k})");
            Check(!expectedPresent || v == values[k], $"value at {k}");
        }

        // The segments themselves: window, probation, protected, each newest first.
        CheckSameSequence(sut.Select(e => e.Key), [.. window, .. probation, .. guarded], "enumeration");
    }

    // TtlCache vs a scan-based reference: one Dictionary of (value, expiry), purged by scanning every
    // entry and evicted by scanning for the earliest expiry, sharing nothing with the cache's in-order list
    // and out-of-order heap. Time-to-live values run 1-12 ticks plus infinite against a default of 5, and
    // the clock moves 0-3 ticks at a time, so writes land on both sides of write order and entries expire
    // constantly. Entries whose expiry ties may be evicted in any order, so the reference evicts whichever
    // of the tied keys the cache dropped and fails unless it dropped exactly one. One case in eight takes a
    // capacity of 40-80 over a key domain of its own, so the heap grows several levels deep.
    private static void TtlCacheCase(Random rng)
    {
        const long Never = long.MaxValue;
        const long DefaultTicks = 5;
        bool wide = rng.Next(0, 8) == 0;
        int capacity = wide ? rng.Next(40, 81) : rng.Next(1, 13);
        int keyLo = wide ? 0 : MinKey;
        int keyHi = wide ? capacity + 20 : MaxKey;
        var clock = new FuzzClock();
        var sut = new TtlCache<int, int, Int32WangNaiveHasher>(capacity, TimeSpan.FromTicks(DefaultTicks), clock);
        var map = new Dictionary<int, (int Value, long Expiry)>();

        int Purge()
        {
            var dead = map.Where(p => p.Value.Expiry <= clock.Now).Select(p => p.Key).ToList();
            foreach (int k in dead)
                map.Remove(k);
            return dead.Count;
        }

        bool Write(int key, int value, long ticks, bool overwrite)
        {
            Purge();
            long expiry = ticks == Never ? Never : clock.Now + ticks;
            if (map.ContainsKey(key))
            {
                if (!overwrite)
                    return false;
                map[key] = (value, expiry);
                return true;
            }
            if (map.Count == capacity)
            {
                long earliest = map.Values.Min(e => e.Expiry);
                var dropped = map.Where(p => p.Value.Expiry == earliest && !sut.ContainsKey(p.Key)).Select(p => p.Key).ToList();
                Check(dropped.Count == 1, $"eviction dropped {dropped.Count} of the earliest-expiring keys");
                map.Remove(dropped[0]);
            }
            map.Add(key, (value, expiry));
            return true;
        }

        int ops = wide ? rng.Next(0, 3000) : OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(keyLo, keyHi + 1);
            int value = rng.Next();
            int ttl = rng.Next(0, 13); // 0 is infinite
            long ticks = ttl == 0 ? Never : ttl;
            TimeSpan span = ttl == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(ttl);
            switch (rng.Next(0, 40))
            {
                case < 9:
                    sut.AddOrUpdate(key, value);
                    Write(key, value, DefaultTicks, overwrite: true);
                    break;
                case < 17:
                    sut.AddOrUpdate(key, value, span);
                    Write(key, value, ticks, overwrite: true);
                    break;
                case < 21:
                {
                    bool useDefault = rng.Next(0, 2) == 0;
                    bool added = useDefault ? sut.TryAdd(key, value) : sut.TryAdd(key, value, span);
                    Check(added == Write(key, value, useDefault ? DefaultTicks : ticks, overwrite: false), $"TryAdd({key})");
                    break;
                }
                case < 27:
                {
                    bool hit = map.TryGetValue(key, out var e) && clock.Now < e.Expiry;
                    Check(sut.TryGet(key, out int actual) == hit, $"TryGet({key}) hit");
                    Check(!hit || actual == e.Value, $"TryGet({key}) value");
                    break;
                }
                case < 31:
                {
                    Purge();
                    Check(sut.Remove(key) == map.Remove(key), $"Remove({key})");
                    break;
                }
                case < 33:
                    Check(sut.RemoveExpired() == Purge(), "RemoveExpired count");
                    break;
                case < 39:
                    clock.Now += rng.Next(0, 4);
                    break;
                default:
                    if (rng.Next(0, 8) != 0)
                        break; // keep Clear rare, so the cache fills and the heap builds up
                    sut.Clear();
                    map.Clear();
                    break;
            }
        }

        Check(sut.Count == map.Count, $"Count {sut.Count} != {map.Count}");
        Check(sut.Count <= capacity, $"Count {sut.Count} exceeds capacity {capacity}");

        var live = new HashSet<int>();
        for (int k = keyLo; k <= keyHi; k++)
        {
            bool expected = map.TryGetValue(k, out var e) && clock.Now < e.Expiry;
            if (expected)
                live.Add(k);
            Check(sut.ContainsKey(k) == expected, $"ContainsKey({k})");
            Check(sut.TryGet(k, out int v) == expected && (!expected || v == e.Value), $"value at {k}");
            Check(sut.TryGetTimeToLive(k, out TimeSpan left) == expected
                && (!expected || left == (e.Expiry == Never ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(e.Expiry - clock.Now))),
                $"time to live at {k}");
        }
        Check(live.SetEquals(sut.Select(p => p.Key)), "enumeration is the live set");
    }

    // A clock that moves only when the case moves it; one timestamp tick is one TimeSpan tick.
    private sealed class FuzzClock : TimeProvider
    {
        public long Now;

        public override long GetTimestamp() => Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    // LfuCache vs a sort-based reference LFU. The BCL has no cache of any policy, so the oracle is the
    // definition rather than a BCL type: every key carries its use count and the stamp of its most
    // recent use, and the eviction order is "lowest count first, oldest stamp breaking ties" — read off
    // by sorting, with none of the bucket machinery under test. What this reconciles that the xUnit
    // differential cannot is depth: the soak runs far more operations per case, over capacities small
    // enough that eviction is almost every insert, which is where a bucket-chain or free-slot bug lives.
    private static void LfuCacheCase(Random rng)
    {
        int capacity = rng.Next(1, 9);
        var sut = new LfuCache<int, int, Int32WangNaiveHasher>(capacity);

        var values = new Dictionary<int, int>();
        var freq = new Dictionary<int, long>();
        var stamp = new Dictionary<int, long>();
        long clock = 0;

        void Use(int key)
        {
            freq[key] += 1;
            stamp[key] = ++clock;
        }

        // The next entry an insert-at-capacity would drop: lowest frequency, oldest stamp among equals.
        int Victim()
        {
            int victim = 0;
            long bestFreq = long.MaxValue, bestStamp = long.MaxValue;
            foreach (int key in values.Keys)
            {
                long f = freq[key], t = stamp[key];
                if (f < bestFreq || (f == bestFreq && t < bestStamp))
                {
                    victim = key;
                    bestFreq = f;
                    bestStamp = t;
                }
            }
            return victim;
        }

        void Put(int key, int value)
        {
            if (values.ContainsKey(key))
            {
                values[key] = value;
                Use(key);
                return;
            }
            if (values.Count == capacity)
            {
                int victim = Victim();
                values.Remove(victim);
                freq.Remove(victim);
                stamp.Remove(victim);
            }
            values[key] = value;
            freq[key] = 1;
            stamp[key] = ++clock;
        }

        int ops = OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int key = Key(rng);
            int value = rng.Next();
            switch (rng.Next(0, 20))
            {
                case < 7:
                    sut.AddOrUpdate(key, value);
                    Put(key, value);
                    break;
                case < 13:
                {
                    bool hit = values.TryGetValue(key, out int expected);
                    if (hit) Use(key);
                    Check(sut.TryGet(key, out int actual) == hit, $"TryGet({key}) hit");
                    Check(!hit || actual == expected, $"TryGet({key}) value");
                    break;
                }
                case < 15:
                {
                    bool added = !values.ContainsKey(key);
                    if (added) Put(key, value);
                    Check(sut.TryAdd(key, value) == added, $"TryAdd({key})");
                    break;
                }
                case < 18:
                {
                    bool removed = values.Remove(key);
                    if (removed) { freq.Remove(key); stamp.Remove(key); }
                    Check(sut.Remove(key) == removed, $"Remove({key})");
                    break;
                }
                case < 19:
                    // A peek must not count as a use in either implementation.
                    Check(sut.TryPeek(key, out int peeked) == values.ContainsKey(key), $"TryPeek({key})");
                    Check(!values.TryGetValue(key, out int want) || peeked == want, $"TryPeek({key}) value");
                    break;
                default:
                    sut.Clear();
                    values.Clear();
                    freq.Clear();
                    stamp.Clear();
                    break;
            }
        }

        Check(sut.Count == values.Count, $"Count {sut.Count} != {values.Count}");
        Check(sut.Count <= capacity, $"Count {sut.Count} exceeds capacity {capacity}");

        for (int k = MinKey; k <= MaxKey; k++)
        {
            bool expectedPresent = values.ContainsKey(k);
            Check(sut.ContainsKey(k) == expectedPresent, $"ContainsKey({k})");
            Check(sut.TryPeek(k, out int v) == expectedPresent, $"TryPeek({k})");
            Check(!expectedPresent || v == values[k], $"value at {k}");
            Check(sut.TryGetFrequency(k, out long f) == expectedPresent, $"TryGetFrequency({k})");
            Check(!expectedPresent || f == freq[k], $"frequency at {k}: {f} != {(expectedPresent ? freq[k] : 0)}");
        }

        // The eviction order itself — most-frequently-used first, most-recently-used breaking ties.
        CheckSameSequence(
            sut.Select(e => e.Key),
            values.Keys.OrderByDescending(k => freq[k]).ThenByDescending(k => stamp[k]),
            "enumeration");

        if (values.Count > 0)
        {
            Check(sut.TryPeekLeastFrequentlyUsed(out int lfu, out _), "TryPeekLeastFrequentlyUsed on a non-empty cache");
            Check(lfu == Victim(), $"next victim {lfu} != {Victim()}");
        }
        else
        {
            Check(!sut.TryPeekLeastFrequentlyUsed(out _, out _), "TryPeekLeastFrequentlyUsed on an empty cache");
        }
    }

    // Order-sensitive comparison: both sequences must yield the same elements in the same positions.
    private static void CheckSameSequence(IEnumerable<int> actual, IEnumerable<int> expected, string what)
    {
        using IEnumerator<int> a = actual.GetEnumerator();
        using IEnumerator<int> e = expected.GetEnumerator();
        int index = 0;

        while (true)
        {
            bool hasA = a.MoveNext();
            bool hasE = e.MoveNext();
            if (hasA != hasE)
                throw new DivergenceException($"{what} length differs at index {index}");
            if (!hasA)
                return;
            if (a.Current != e.Current)
                throw new DivergenceException($"{what}[{index}] {a.Current} != {e.Current}");

            index++;
        }
    }

    // ---- bloom filter (probabilistic, one-directional) ----------------------

    // A Bloom filter permits false positives but never false negatives, so the
    // oracle check is one-directional: every element the HashSet holds must test
    // present. Absence is not reconciled (a true Contains may be a legitimate false
    // positive). Sized for the tiny key domain so add / clear churn dominates.
    private static void BloomFilterCase(Random rng)
    {
        var sut = new BloomFilter<int, Int32WangNaiveHasher>(64);
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 9: sut.Add(item); oracle.Add(item); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        foreach (int k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");
    }

    // ---- cuckoo filter (probabilistic, deletable, one-directional) ----------

    // A cuckoo filter permits false positives but never false negatives, and unlike a
    // Bloom filter it supports Remove, so the oracle is a multiset (per-key copy counts).
    // The check is one-directional: every key with a live copy must test present. Inserts
    // go through TryAdd so the oracle only records stored copies (the filter can refuse an
    // insert once full); a Remove of a present key must succeed. Sized generously so the
    // add / remove / clear churn dominates over fill behaviour.
    private static void CuckooFilterCase(Random rng)
    {
        var sut = new CuckooFilter<int, Int32WangNaiveHasher>(512);
        var oracle = new Dictionary<int, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 7:
                    if (sut.TryAdd(item))
                        oracle[item] = oracle.TryGetValue(item, out int c) ? c + 1 : 1;
                    break;
                case < 9:
                    if (oracle.TryGetValue(item, out int n) && n > 0)
                    {
                        Check(sut.Remove(item), $"present element {item} failed to remove");
                        if (n == 1) oracle.Remove(item);
                        else oracle[item] = n - 1;
                    }
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        foreach (var kv in oracle)
            if (kv.Value > 0)
                Check(sut.Contains(kv.Key), $"false negative for {kv.Key}");
    }

    // ---- xor filter (probabilistic, build-once, one-directional) ------------

    // An xor filter is built once from a fixed element set and is then immutable. It permits false positives
    // but never false negatives, so the check is one-directional: every element of the construction set must
    // test present. The set is drawn from the tiny key domain (so duplicates exercise the constructor's
    // set-dedupe) and includes a fresh random-range membership build each trial, stressing the peel + reseed
    // construction path against different layouts.
    private static void XorFilterCase(Random rng)
    {
        var oracle = new HashSet<int>();
        int size = OpCount(rng); // 0..199 elements, including the empty-set edge case
        for (int i = 0; i < size; i++)
            oracle.Add(Key(rng));

        var sut = new XorFilter<int, Int32WangNaiveHasher>(oracle);

        // Count is the distinct-element-*hash* count: the weak naive hasher can collide two distinct ints onto
        // one 64-bit key, which the constructor folds into a single entry, so it is a lower bound on the oracle
        // (never above, since dedupe only ever removes).
        Check(sut.Count <= oracle.Count, $"distinct count {sut.Count} exceeds oracle {oracle.Count}");

        foreach (int k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");

        // An empty filter must report every probe absent (the _count == 0 short-circuit).
        if (oracle.Count == 0)
            for (int k = MinKey; k <= MaxKey; k++)
                Check(!sut.Contains(k), $"empty xor filter reported {k} present");
    }

    // ---- binary fuse filter (probabilistic, build-once, one-directional) ----

    // The same one-directional check as the xor filter. The fuse store's shape steps with the set size (the
    // segment length doubles roughly every 3.3x, and the slot factor shrinks toward 1.125), so half the
    // trials draw a set up to 5,000 wide from a domain a few times that, reaching sizes the tiny shared key
    // domain cannot; the other half use the shared domain, where duplicates are dense.
    private static void BinaryFuseFilterCase(Random rng)
    {
        var oracle = new HashSet<int>();
        if (rng.Next(0, 2) == 0)
        {
            int size = OpCount(rng);
            for (int i = 0; i < size; i++)
                oracle.Add(Key(rng));
        }
        else
        {
            int size = rng.Next(0, 5_000);
            int domain = Math.Max(1, size * rng.Next(1, 4));
            for (int i = 0; i < size; i++)
                oracle.Add(rng.Next(-domain, domain));
        }

        var sut = new BinaryFuseFilter<int, Int32WangNaiveHasher>(oracle);

        // The weak naive hasher can fold two distinct ints onto one key, so Count is a lower bound.
        Check(sut.Count <= oracle.Count, $"distinct count {sut.Count} exceeds oracle {oracle.Count}");
        Check(sut.SlotCount >= sut.Count, $"slot count {sut.SlotCount} below count {sut.Count}");

        foreach (int k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");

        if (oracle.Count == 0)
            for (int k = MinKey; k <= MaxKey; k++)
                Check(!sut.Contains(k), $"empty binary fuse filter reported {k} present");
    }

    // ---- minimal perfect hash (build-once, exact on members) ----------------

    // The function must be a bijection from the distinct keys onto [0, Count), with Count equal to the
    // oracle's size. The shared tiny key domain would never fill a second level, so this case draws its own:
    // up to 3,000 keys from a domain a few times wider, so duplicates still occur and later levels fill. Half
    // the trials hash with a colliding hasher, so the exact table and the poison entries that keep its keys'
    // positions clear are exercised alongside the levels, at a random gamma.
    private static void MinimalPerfectHashCase(Random rng)
    {
        int size = rng.Next(0, 3000);
        int domain = Math.Max(1, size * rng.Next(1, 4));
        var keys = new int[size];
        for (int i = 0; i < size; i++)
            keys[i] = rng.Next(-domain, domain);

        var oracle = new HashSet<int>(keys);
        double gamma = 1.0 + rng.NextDouble() * 4.0;

        if (rng.Next(2) == 0)
            CheckMinimalPerfectHash(new MinimalPerfectHash<int, Int32WangNaiveHasher>(keys, gamma), oracle);
        else
            CheckMinimalPerfectHash(new MinimalPerfectHash<int, FuzzPairCollidingHasher>(keys, gamma), oracle);
    }

    private static void CheckMinimalPerfectHash<THasher>(MinimalPerfectHash<int, THasher> sut, HashSet<int> oracle)
        where THasher : struct, IHashProvider<int>
    {
        Check(sut.Count == oracle.Count, $"distinct count {sut.Count} != oracle {oracle.Count}");

        var seen = new bool[sut.Count];
        foreach (int k in oracle)
        {
            int index = sut.GetIndex(k);
            Check(index >= 0 && index < sut.Count, $"index {index} for {k} is outside [0, {sut.Count})");
            Check(!seen[index], $"index {index} given to two keys (second: {k})");
            seen[index] = true;
        }
    }

    // Collides keys in pairs inside [-64, 64) and hashes every other key to itself.
    private readonly struct FuzzPairCollidingHasher : IHashProvider<int>
    {
        public int Hash(int key) => key is >= -64 and < 64 ? key >> 1 : key;
    }

    // ---- bit set (exact, two-directional) -----------------------------------

    // A BitSet is exact, so it reconciles fully against a bool[] oracle after every
    // single-bit op and after the bulk boolean operators. A length with a partial
    // tail word is used so tail-bit masking (SetAll / Not) is exercised; the SIMD
    // bulk paths kick in once the word count reaches the vector width.
    private static void BitSetCase(Random rng)
    {
        int length = rng.Next(1, 320);
        var sut = new BitSet(length);
        var oracle = new bool[length];
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int index = rng.Next(0, length);
            switch (rng.Next(0, 12))
            {
                case < 5: sut.Set(index, true); oracle[index] = true; break;
                case < 8: sut.Set(index, false); oracle[index] = false; break;
                case < 10: oracle[index] = sut.Flip(index); break;
                case < 11:
                    bool all = rng.Next(2) == 0;
                    sut.SetAll(all);
                    Array.Fill(oracle, all);
                    break;
                default:
                    sut.Clear();
                    Array.Clear(oracle);
                    break;
            }
        }

        int expectedCount = 0;
        var expectedSetBits = new List<int>();
        for (int i = 0; i < length; i++)
        {
            Check(sut[i] == oracle[i], $"bit {i} disagreed");
            if (oracle[i]) { expectedCount++; expectedSetBits.Add(i); }
        }
        Check(sut.Count == expectedCount, "Count disagreed");

        var actualSetBits = new List<int>();
        foreach (int idx in sut.EnumerateSetBits())
            actualSetBits.Add(idx);
        Check(actualSetBits.SequenceEqual(expectedSetBits), "EnumerateSetBits disagreed");

        // Bulk operators against a second random vector.
        var otherBits = new bool[length];
        for (int i = 0; i < length; i++)
            otherBits[i] = rng.Next(2) == 0;
        var other = new BitSet(otherBits);

        bool[] FromBitSet(BitSet s)
        {
            var arr = new bool[length];
            for (int i = 0; i < length; i++) arr[i] = s[i];
            return arr;
        }

        var and = new BitSet(FromBitSet(sut)).And(other);
        var or = new BitSet(FromBitSet(sut)).Or(other);
        var xor = new BitSet(FromBitSet(sut)).Xor(other);
        var not = new BitSet(FromBitSet(sut)).Not();
        for (int i = 0; i < length; i++)
        {
            Check(and[i] == (oracle[i] && otherBits[i]), $"And bit {i}");
            Check(or[i] == (oracle[i] || otherBits[i]), $"Or bit {i}");
            Check(xor[i] == (oracle[i] ^ otherBits[i]), $"Xor bit {i}");
            Check(not[i] == !oracle[i], $"Not bit {i}");
        }
    }

    // ---- succinct rank/select index -----------------------------------------

    // RankSelectBitVector is immutable, so the randomization is in the vector rather than
    // in an operation sequence: a random length that straddles the 64-bit block and
    // 256-bit superblock boundaries, at a random density that reaches both degenerate
    // ends. Every rank position and every select ordinal is then reconciled against the
    // naive bool[] counting loop the type exists to replace, and all three constructors
    // are checked to index the same bits.
    private static void RankSelectBitVectorCase(Random rng)
    {
        int length = rng.Next(0, 1200);
        int densityPercent = rng.Next(0, 101);

        var oracle = new bool[length];
        var positions = new List<int>();
        for (int i = 0; i < length; i++)
        {
            if (rng.Next(100) < densityPercent)
            {
                oracle[i] = true;
                positions.Add(i);
            }
        }

        var sut = new RankSelectBitVector(length, positions);
        var fromBitSet = new RankSelectBitVector(new BitSet(oracle));

        Check(sut.Length == length, "Length disagreed");
        Check(sut.Count == positions.Count, "Count disagreed");
        Check(fromBitSet.Count == positions.Count, "BitSet-snapshot Count disagreed");

        int rank = 0;
        for (int i = 0; i <= length; i++)
        {
            Check(sut.Rank(i) == rank, $"Rank({i}) disagreed");
            Check(sut.Rank0(i) == i - rank, $"Rank0({i}) disagreed");
            Check(fromBitSet.Rank(i) == rank, $"BitSet-snapshot Rank({i}) disagreed");
            if (i < length)
            {
                Check(sut[i] == oracle[i], $"bit {i} disagreed");
                if (oracle[i])
                    rank++;
            }
        }

        for (int k = 0; k < positions.Count; k++)
            Check(sut.Select(k) == positions[k], $"Select({k}) disagreed");

        Check(!sut.TrySelect(positions.Count, out int missing) && missing == -1,
            "TrySelect past the last set bit disagreed");

        // ToBitSet feeds the mutable type back in; re-indexing it must be a fixed point.
        var rebuilt = new RankSelectBitVector(sut.ToBitSet());
        Check(rebuilt.Length == length && rebuilt.Count == positions.Count, "ToBitSet round trip disagreed");
    }

    // ---- wavelet tree --------------------------------------------------------

    // WaveletTree is immutable, so the randomization is in the sequence rather than in an operation sequence:
    // a random length that straddles the 64-bit block and 256-bit superblock boundaries of every level's rank
    // index, over a random alphabet width that reaches both level-free degenerate shapes (empty, one symbol)
    // and an alphabet wide enough to need several levels. Every query is then reconciled against the brute
    // force it exists to replace — a sort of the window for a quantile, a counting loop for everything else.
    private static void WaveletTreeCase(Random rng)
    {
        int length = rng.Next(0, 700);
        int alphabet = rng.Next(1, 40);
        int origin = rng.Next(-1000, 1000);

        int[] values = new int[length];
        for (int i = 0; i < length; i++)
            values[i] = origin + rng.Next(alphabet);

        var sut = new WaveletTree(values);
        int[] symbols = values.Distinct().OrderBy(v => v).ToArray();

        Check(sut.Length == length, "WaveletTree Length disagreed");
        Check(sut.AlphabetSize == symbols.Length, "WaveletTree AlphabetSize disagreed");
        Check(sut.Symbols.ToArray().SequenceEqual(symbols), "WaveletTree Symbols disagreed");

        for (int i = 0; i < length; i++)
            Check(sut[i] == values[i], $"WaveletTree value at {i} disagreed");

        Check(sut.ToArray().SequenceEqual(values), "WaveletTree enumeration disagreed");

        // Rank against the counting loop, for every symbol and one that is deliberately absent.
        foreach (int value in symbols.Append(int.MaxValue))
        {
            int seen = 0;
            for (int i = 0; i <= length; i++)
            {
                Check(sut.Rank(i, value) == seen, $"WaveletTree Rank({i}) disagreed");
                if (i < length && values[i] == value)
                    seen++;
            }

            int[] occurrences = Enumerable.Range(0, length).Where(i => values[i] == value).ToArray();
            for (int k = 0; k < occurrences.Length; k++)
                Check(sut.Select(k, value) == occurrences[k], $"WaveletTree Select({k}) disagreed");

            Check(!sut.TrySelect(occurrences.Length, value, out int missing) && missing == -1,
                "WaveletTree TrySelect past the last occurrence disagreed");
        }

        for (int trial = 0; trial < 12; trial++)
        {
            int start = length == 0 ? 0 : rng.Next(length + 1);
            int window = rng.Next(length - start + 1);
            int[] sorted = values.Skip(start).Take(window).OrderBy(v => v).ToArray();

            for (int k = 0; k < sorted.Length; k++)
                Check(sut.Quantile(start, window, k) == sorted[k], $"WaveletTree Quantile({k}) disagreed");

            int lo = origin + rng.Next(-2, alphabet + 2);
            int hi = lo + rng.Next(-1, alphabet + 2);
            Check(sut.RangeCount(start, window, lo, hi) == sorted.Count(v => v >= lo && v <= hi),
                "WaveletTree RangeCount disagreed");

            foreach (int value in symbols)
            {
                Check(sut.RangeRank(start, window, value) == sorted.Count(v => v == value),
                    "WaveletTree RangeRank disagreed");
            }
        }
    }

    // ---- bit-packed array --------------------------------------------------------

    // Every width from 1 to 64, so each straddle period gcd(width, 64) is reached, and a mix of point writes,
    // range writes, fills and clears drawn towards the edge values where a lost or stray high bit shows. After
    // every operation the whole array, plus one random GetRange window, is reconciled against a ulong[].
    private static void BitPackedArrayCase(Random rng)
    {
        int bits = rng.Next(1, 65);
        int length = rng.Next(0, 600);
        var sut = new BitPackedArray(length, bits);
        var model = new ulong[length];
        ulong max = sut.MaxValue;

        ulong NextValue() => rng.Next(4) switch
        {
            0 => max,
            1 => (max >> 1) + 1,
            2 => 0,
            _ => (ulong)rng.NextInt64() * 2 + (ulong)rng.Next(2) & max,
        };

        for (int op = 0; op < 300; op++)
        {
            int roll = rng.Next(100);
            if (roll < 60 && length > 0)
            {
                int index = rng.Next(length);
                ulong value = NextValue();
                sut[index] = value;
                model[index] = value;
            }
            else if (roll < 90)
            {
                int start = rng.Next(length + 1);
                ulong[] run = new ulong[rng.Next(length - start + 1)];
                for (int i = 0; i < run.Length; i++)
                    run[i] = NextValue();
                sut.SetRange(start, run);
                run.CopyTo(model, start);
            }
            else if (roll < 95)
            {
                ulong value = NextValue();
                sut.Fill(value);
                Array.Fill(model, value);
            }
            else
            {
                sut.Clear();
                Array.Clear(model);
            }

            for (int i = 0; i < length; i++)
                Check(sut[i] == model[i], $"BitPackedArray value at {i} disagreed (width {bits})");

            int from = rng.Next(length + 1);
            var window = new ulong[rng.Next(length - from + 1)];
            sut.GetRange(from, window);
            Check(window.AsSpan().SequenceEqual(model.AsSpan(from, window.Length)),
                $"BitPackedArray GetRange({from}, {window.Length}) disagreed (width {bits})");
        }

        Check(sut.ToArray().SequenceEqual(model), "BitPackedArray enumeration disagreed");
        Check(new BitPackedArray(model, bits).ToArray().SequenceEqual(model), "BitPackedArray rebuild disagreed");
    }

    // ---- Range filter ---------------------------------------------------------

    // RangeFilter is immutable, so the randomization is in the build: a key count, a spread from a few values
    // (the exact mode) to the whole 64-bit space, an origin that can wrap the keys past ulong.MaxValue, a block
    // length and a rate up to 0.99 (a reduced universe barely wider than a block, where mapped keys and query
    // runs wrap). Every probe is reconciled with a lower-bound search of the sorted keys: a key in range must
    // always be reported, and an exact filter, or a range outside [min, max], must never report a false one.
    private static void RangeFilterCase(Random rng)
    {
        int count = rng.Next(0, 400);
        int spreadLog = rng.Next(0, 65);
        ulong mask = spreadLog == 64 ? ulong.MaxValue : (1UL << spreadLog) - 1;
        ulong origin = (ulong)rng.NextInt64() << 1 ^ (ulong)rng.Next(2);
        ulong length = 1UL << rng.Next(0, 13);
        double rate = 0.001 + rng.NextDouble() * 0.989;

        var keys = new ulong[count];
        for (int i = 0; i < count; i++)
            keys[i] = unchecked(origin + ((((ulong)rng.NextInt64() << 1) ^ (ulong)rng.Next(2)) & mask));

        var sut = new RangeFilter(keys, (long)length, rate, (ulong)rng.NextInt64());
        ulong[] sorted = keys.Distinct().Order().ToArray();
        Check(sut.Count == sorted.Length, "RangeFilter Count disagreed");

        for (int trial = 0; trial < 300; trial++)
        {
            ulong low = trial % 2 == 0 && count > 0
                ? unchecked(sorted[rng.Next(sorted.Length)] + (ulong)rng.NextInt64(-(long)length, (long)length + 1))
                : unchecked(origin + ((((ulong)rng.NextInt64() << 1) ^ (ulong)rng.Next(2)) & mask));
            ulong span = (ulong)rng.NextInt64(0, (long)length + 1);
            ulong high = low > ulong.MaxValue - span ? ulong.MaxValue : low + span;

            int index = Array.BinarySearch(sorted, low);
            if (index < 0)
                index = ~index;

            bool expected = index < sorted.Length && sorted[index] <= high;
            bool actual = sut.MayContainRange(low, high);
            Check(!expected || actual, $"RangeFilter missed a key in [{low}, {high}]");
            bool mustBeExact = sut.IsExact || sorted.Length == 0 || high < sorted[0] || low > sorted[^1];
            Check(!mustBeExact || actual == expected, $"RangeFilter false positive on exact query [{low}, {high}]");
        }
    }

    // ---- IP prefix table -------------------------------------------------------

    // A uniform 128-bit value. NextInt64 never sets bit 63, so two of its draws would leave bits 127 and 63 clear.
    private static UInt128 NextUInt128(Random rng)
    {
        Span<byte> bytes = stackalloc byte[16];
        rng.NextBytes(bytes);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(bytes);
    }

    // IpPrefixTable is immutable, so the randomization is in the build: a mix of IPv4 and IPv6 prefixes of every
    // length, drawn around a few base addresses so they nest, abut and punch holes in each other (where a
    // leaf-pushed trie loses a shorter prefix or fails to resume it after a longer one). Every lookup overload (the
    // address with and without the matched prefix, its bytes, and its number through TryGetLongestPrefixV4 or V6
    // by family) is reconciled with a scan of the stored prefixes through IPNetwork.Contains, keeping the longest
    // match, over each prefix's first and last address, the addresses either side, and random ones; every stored
    // prefix is also looked up exactly.
    private static void IpPrefixTableCase(Random rng)
    {
        int bases = rng.Next(1, 10);
        var v4Bases = new uint[bases];
        var v6Bases = new UInt128[bases];
        for (int i = 0; i < bases; i++)
        {
            v4Bases[i] = (uint)rng.NextInt64();
            v6Bases[i] = NextUInt128(rng);
        }

        var prefixes = new HashSet<System.Net.IPNetwork>();
        int v4Count = rng.Next(0, 120);
        int v6Count = rng.Next(0, 60);
        Span<byte> bytes = stackalloc byte[16];
        for (int i = 0; i < v4Count; i++)
        {
            int length = rng.Next(0, 33);
            uint bits = v4Bases[rng.Next(bases)] ^ (uint)(rng.NextInt64() >> rng.Next(0, 64));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, length == 0 ? 0 : bits & (uint.MaxValue << (32 - length)));
            prefixes.Add(new System.Net.IPNetwork(new System.Net.IPAddress(bytes[..4]), length));
        }

        for (int i = 0; i < v6Count; i++)
        {
            int length = rng.Next(0, 129);
            UInt128 bits = v6Bases[rng.Next(bases)] ^ (NextUInt128(rng) >> rng.Next(0, 129));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt128BigEndian(bytes, length == 0 ? UInt128.Zero : bits & (UInt128.MaxValue << (128 - length)));
            prefixes.Add(new System.Net.IPNetwork(new System.Net.IPAddress(bytes), length));
        }

        System.Net.IPNetwork[] stored = prefixes.ToArray();
        var sut = new IpPrefixTable<int>(stored.Select((p, i) => new KeyValuePair<System.Net.IPNetwork, int>(p, i)));
        Check(sut.Count == stored.Length, "IpPrefixTable Count disagreed");

        for (int i = 0; i < stored.Length; i++)
            Check(sut.TryGetValue(stored[i], out int exact) && exact == i, $"IpPrefixTable lost the exact prefix {stored[i]}");

        var queries = new List<System.Net.IPAddress>();
        foreach (System.Net.IPNetwork prefix in stored)
        {
            byte[] first = prefix.BaseAddress.GetAddressBytes();
            byte[] last = (byte[])first.Clone();
            for (int bit = prefix.PrefixLength; bit < last.Length * 8; bit++)
                last[bit / 8] |= (byte)(0x80 >> (bit % 8));

            queries.Add(new System.Net.IPAddress(first));
            queries.Add(new System.Net.IPAddress(last));
            queries.Add(new System.Net.IPAddress(StepAddress(first, -1)));
            queries.Add(new System.Net.IPAddress(StepAddress(last, +1)));
        }

        for (int i = 0; i < 100; i++)
        {
            var random = new byte[rng.Next(2) == 0 ? 4 : 16];
            rng.NextBytes(random);
            queries.Add(new System.Net.IPAddress(random));
        }

        foreach (System.Net.IPAddress query in queries)
        {
            int expected = -1;
            for (int i = 0; i < stored.Length; i++)
            {
                if (stored[i].Contains(query) && (expected < 0 || stored[i].PrefixLength > stored[expected].PrefixLength))
                    expected = i;
            }

            bool found = sut.TryGetLongestPrefix(query, out System.Net.IPNetwork match, out int value);
            Check(found == expected >= 0 && (!found || (value == expected && match == stored[expected])),
                $"IpPrefixTable longest match for {query} was {(found ? match.ToString() : "none")}, expected {(expected >= 0 ? stored[expected].ToString() : "none")}");
            byte[] raw = query.GetAddressBytes();
            Check(sut.TryGetLongestPrefix(raw, out int fromBytes) == found && (!found || fromBytes == expected),
                $"IpPrefixTable byte overload disagreed for {query}");
            Check(sut.TryGetLongestPrefix(query, out int fromAddress) == found && (!found || fromAddress == expected),
                $"IpPrefixTable value-only address overload disagreed for {query}");

            int fromNumber;
            bool numberFound = raw.Length == 4
                ? sut.TryGetLongestPrefixV4(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(raw), out fromNumber)
                : sut.TryGetLongestPrefixV6(System.Buffers.Binary.BinaryPrimitives.ReadUInt128BigEndian(raw), out fromNumber);
            Check(numberFound == found && (!found || fromNumber == expected),
                $"IpPrefixTable numeric overload (V{(raw.Length == 4 ? 4 : 6)}) disagreed for {query}");
        }
    }

    // The address one above or below `address`, wrapping at the ends of the space.
    private static byte[] StepAddress(byte[] address, int delta)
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

    // ---- Elias-Fano sequence --------------------------------------------------

    // EliasFanoSequence is immutable, so the randomization is in the sequence: a random length that straddles
    // the 64-bit word and 128-entry select-sample boundaries, gaps from dense (no low bits) to tens of bits
    // wide, an origin that can sit far above zero, and a random share of repeats. Every read and every
    // lower-bound query is then reconciled against the long[] it compresses.
    private static void EliasFanoSequenceCase(Random rng)
    {
        int length = rng.Next(0, 900);
        long gapLimit = 1L << rng.Next(0, 41);
        long current = rng.Next(2) == 0 ? 0 : rng.NextInt64(0, long.MaxValue / 4);
        int repeatPercent = rng.Next(0, 101);

        long[] values = new long[length];
        for (int i = 0; i < length; i++)
        {
            if (i > 0 && rng.Next(100) >= repeatPercent)
            {
                long gap = rng.NextInt64(1, gapLimit + 1);
                current = gap > long.MaxValue - current ? long.MaxValue : current + gap;
            }

            values[i] = current;
        }

        var sut = new EliasFanoSequence(values);

        Check(sut.Count == length, "EliasFanoSequence Count disagreed");
        for (int i = 0; i < length; i++)
            Check(sut[i] == values[i], $"EliasFanoSequence value at {i} disagreed");

        Check(sut.ToArray().SequenceEqual(values), "EliasFanoSequence enumeration disagreed");

        long top = length == 0 ? 1000 : values[^1];
        for (int trial = 0; trial < 200; trial++)
        {
            long probe = trial % 2 == 0 && length > 0
                ? values[rng.Next(length)] + rng.Next(-1, 2)
                : rng.NextInt64(-5, top == long.MaxValue ? long.MaxValue : top + 5);

            int expected = Array.FindIndex(values, v => v >= probe);
            if (expected < 0)
                expected = length;

            bool present = expected < length && values[expected] == probe;
            Check(sut.CountLessThan(probe) == expected, $"EliasFanoSequence CountLessThan({probe}) disagreed");
            Check(sut.Contains(probe) == present, $"EliasFanoSequence Contains({probe}) disagreed");
            Check(sut.IndexOf(probe) == (present ? expected : -1), $"EliasFanoSequence IndexOf({probe}) disagreed");
            Check(sut.TryGetLowerBound(probe, out long bound) == expected < length
                && bound == (expected < length ? values[expected] : 0),
                $"EliasFanoSequence TryGetLowerBound({probe}) disagreed");
        }
    }

    // ---- frozen sorted set ---------------------------------------------------

    // FrozenSortedSet is immutable, so the randomization is in the source: a length that straddles one leaf,
    // several leaves and several internal levels (the node holds 16 ints, 8 longs or 4 Int128s, so the same
    // length gives each key type a different depth), drawn from either a narrow range (dense, many repeats) or
    // the whole range, in random order, sometimes with T.MinValue and T.MaxValue mixed in. T.MaxValue is also
    // the padding value, which is what makes it the interesting key. The source is passed as an array (the
    // counted path) or as a lazy sequence (the ToArray path). Every query is then reconciled against the
    // sorted, distinct T[] oracle, and the set algebra against a HashSet<T>. Int128 has no hardware
    // Vector128 support, so it exercises the scalar node scan.
    private static void FrozenSortedSetCase(Random rng)
    {
        switch (rng.Next(3))
        {
            case 0:
                FrozenSortedSetCheck(rng, static v => (int)v);
                break;
            case 1:
                FrozenSortedSetCheck(rng, static v => v);
                break;
            default:
                // Spread the 64-bit draw across the high half too, so a key's upper 64 bits matter.
                FrozenSortedSetCheck(rng, static v => ((Int128)v << 40) ^ (Int128)(ulong)v);
                break;
        }
    }

    private static void FrozenSortedSetCheck<T>(Random rng, Func<long, T> make)
        where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
    {
        int length = rng.Next(4) switch
        {
            0 => rng.Next(0, 20),
            1 => rng.Next(0, 300),
            _ => rng.Next(0, 5000),
        };
        bool narrow = rng.Next(2) == 0;
        long origin = rng.NextInt64();
        long span = Math.Max(1, length / (rng.Next(1, 4)));
        T Draw() => make(narrow ? unchecked(origin + rng.NextInt64(0, span)) : rng.NextInt64(long.MinValue, long.MaxValue));

        var source = new T[length];
        for (int i = 0; i < length; i++)
            source[i] = Draw();
        if (length > 0 && rng.Next(3) == 0)
            source[rng.Next(length)] = T.MaxValue;
        if (length > 0 && rng.Next(3) == 0)
            source[rng.Next(length)] = T.MinValue;

        T[] oracle = source.Distinct().Order().ToArray();
        int count = oracle.Length;
        var sut = rng.Next(2) == 0
            ? new FrozenSortedSet<T>(source)
            : new FrozenSortedSet<T>(source.Select(static x => x));
        string type = typeof(T).Name;

        Check(sut.Count == count, $"FrozenSortedSet<{type}> Count disagreed");
        Check(sut.AsSpan().SequenceEqual(oracle), $"FrozenSortedSet<{type}> AsSpan disagreed");
        Check(sut.ToArray().SequenceEqual(oracle), $"FrozenSortedSet<{type}> enumeration disagreed");
        for (int i = 0; i < count; i++)
            Check(sut[i] == oracle[i], $"FrozenSortedSet<{type}> indexer at {i} disagreed");
        Check(sut.MemoryUsageInBytes >= (long)count * Unsafe.SizeOf<T>() && sut.Depth >= 1,
            $"FrozenSortedSet<{type}> footprint or depth out of range");
        if (count > 0)
            Check(sut.Min == oracle[0] && sut.Max == oracle[^1], $"FrozenSortedSet<{type}> Min/Max disagreed");

        T Probe()
        {
            switch (rng.Next(6))
            {
                case 0:
                    return T.MinValue;
                case 1:
                    return T.MaxValue;
                case 2:
                case 3:
                    if (count == 0)
                        return Draw();
                    T key = oracle[rng.Next(count)];
                    int step = rng.Next(-1, 2);
                    if (step < 0 && key != T.MinValue)
                        return key - T.One;
                    if (step > 0 && key != T.MaxValue)
                        return key + T.One;
                    return key;
                default:
                    return Draw();
            }
        }

        int LowerBound(T value)
        {
            int index = Array.BinarySearch(oracle, value);
            return index >= 0 ? index : ~index;
        }

        for (int trial = 0; trial < 200; trial++)
        {
            T probe = Probe();
            int expected = LowerBound(probe);
            bool present = expected < count && oracle[expected] == probe;

            Check(sut.CountLessThan(probe) == expected, $"FrozenSortedSet<{type}> CountLessThan({probe}) disagreed");
            Check(sut.Contains(probe) == present, $"FrozenSortedSet<{type}> Contains({probe}) disagreed");
            Check(sut.IndexOf(probe) == (present ? expected : -1), $"FrozenSortedSet<{type}> IndexOf({probe}) disagreed");
            Check(sut.TryGetLowerBound(probe, out T lower) == expected < count
                && lower == (expected < count ? oracle[expected] : T.Zero),
                $"FrozenSortedSet<{type}> TryGetLowerBound({probe}) disagreed");

            int above = present ? expected + 1 : expected;
            Check(sut.TryGetUpperBound(probe, out T upper) == above < count
                && upper == (above < count ? oracle[above] : T.Zero),
                $"FrozenSortedSet<{type}> TryGetUpperBound({probe}) disagreed");

            T other = Probe();
            (T from, T to) = probe <= other ? (probe, other) : (other, probe);
            int start = LowerBound(from);
            Check(sut.SliceRange(from, to).SequenceEqual(oracle.AsSpan(start, LowerBound(to) - start)),
                $"FrozenSortedSet<{type}> SliceRange({from}, {to}) disagreed");
        }

        // Set algebra against a HashSet<T>, with `other` drawn mostly from the set's own keys so that the
        // subset, superset and equality answers are not all trivially false.
        var model = new HashSet<T>(oracle);
        for (int trial = 0; trial < 8; trial++)
        {
            int size = rng.Next(0, Math.Min(count, 50) + 3);
            var other = new List<T>(size);
            int mode = rng.Next(3);
            if (mode == 0)
                other.AddRange(oracle);
            for (int i = 0; i < size; i++)
                other.Add(count > 0 && rng.Next(4) != 0 ? oracle[rng.Next(count)] : Probe());
            if (mode == 1 && other.Count > 0)
                other.RemoveAt(rng.Next(other.Count));

            IEnumerable<T> arg = rng.Next(4) == 0 ? new FrozenSortedSet<T>(other) : other;
            Check(sut.SetEquals(arg) == model.SetEquals(other), $"FrozenSortedSet<{type}> SetEquals disagreed");
            Check(sut.IsSubsetOf(arg) == model.IsSubsetOf(other), $"FrozenSortedSet<{type}> IsSubsetOf disagreed");
            Check(sut.IsProperSubsetOf(arg) == model.IsProperSubsetOf(other),
                $"FrozenSortedSet<{type}> IsProperSubsetOf disagreed");
            Check(sut.IsSupersetOf(arg) == model.IsSupersetOf(other), $"FrozenSortedSet<{type}> IsSupersetOf disagreed");
            Check(sut.IsProperSupersetOf(arg) == model.IsProperSupersetOf(other),
                $"FrozenSortedSet<{type}> IsProperSupersetOf disagreed");
            Check(sut.Overlaps(arg) == model.Overlaps(other), $"FrozenSortedSet<{type}> Overlaps disagreed");
        }
    }

    // ---- frozen sorted map ---------------------------------------------------

    // FrozenSortedMap's search is FrozenSortedSet's, which the case above already fuzzes; what is new is that every
    // value must travel with its key through the sort. So the source is a random set of distinct keys (the map
    // rejects a repeat), each mapped to a value derived from its position in the unsorted source, drawn narrow or
    // wide as above, sometimes with T.MinValue and T.MaxValue (the padding value) as real keys, and passed counted
    // or lazy. Every exact and ordered query is then reconciled, key and value, against sorted parallel arrays.
    private static void FrozenSortedMapCase(Random rng)
    {
        switch (rng.Next(3))
        {
            case 0:
                FrozenSortedMapCheck(rng, static v => (int)v);
                break;
            case 1:
                FrozenSortedMapCheck(rng, static v => v);
                break;
            default:
                FrozenSortedMapCheck(rng, static v => ((Int128)v << 40) ^ (Int128)(ulong)v);
                break;
        }
    }

    private static void FrozenSortedMapCheck<T>(Random rng, Func<long, T> make)
        where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
    {
        int length = rng.Next(4) switch
        {
            0 => rng.Next(0, 20),
            1 => rng.Next(0, 300),
            _ => rng.Next(0, 5000),
        };
        bool narrow = rng.Next(2) == 0;
        long origin = rng.NextInt64();
        long span = Math.Max(1, length * rng.Next(1, 4));
        T Draw() => make(narrow ? unchecked(origin + rng.NextInt64(0, span)) : rng.NextInt64(long.MinValue, long.MaxValue));

        var distinct = new HashSet<T>();
        for (int i = 0; i < length; i++)
            distinct.Add(Draw());
        if (rng.Next(3) == 0)
            distinct.Add(T.MaxValue);
        if (rng.Next(3) == 0)
            distinct.Add(T.MinValue);

        KeyValuePair<T, long>[] source = distinct.Select((k, i) => new KeyValuePair<T, long>(k, (i * 31L) + 7)).ToArray();
        KeyValuePair<T, long>[] oracle = source.OrderBy(static p => p.Key).ToArray();
        T[] keys = oracle.Select(static p => p.Key).ToArray();
        int count = oracle.Length;
        var sut = rng.Next(2) == 0
            ? new FrozenSortedMap<T, long>(source)
            : new FrozenSortedMap<T, long>(source.Select(static p => p));
        string type = typeof(T).Name;

        Check(sut.Count == count, $"FrozenSortedMap<{type}> Count disagreed");
        Check(sut.ToArray().SequenceEqual(oracle), $"FrozenSortedMap<{type}> enumeration disagreed");
        Check(sut.Keys.AsSpan().SequenceEqual(keys), $"FrozenSortedMap<{type}> Keys disagreed");
        for (int i = 0; i < count; i++)
            Check(sut.GetValueAtIndex(i) == oracle[i].Value, $"FrozenSortedMap<{type}> value at {i} disagreed");

        int LowerBound(T value)
        {
            int index = Array.BinarySearch(keys, value);
            return index >= 0 ? index : ~index;
        }

        bool Matches(int index, bool found, KeyValuePair<T, long> entry) =>
            index >= 0 && index < count ? found && entry.Equals(oracle[index]) : !found && entry.Equals(default(KeyValuePair<T, long>));

        for (int trial = 0; trial < 200; trial++)
        {
            T probe = count > 0 && rng.Next(2) == 0 ? keys[rng.Next(count)] : Draw();
            int step = rng.Next(-1, 2);
            if (step < 0 && probe != T.MinValue)
                probe -= T.One;
            else if (step > 0 && probe != T.MaxValue)
                probe += T.One;

            int lower = LowerBound(probe);
            bool present = lower < count && keys[lower] == probe;
            int above = present ? lower + 1 : lower;

            Check(sut.TryGetValue(probe, out long value) == present && value == (present ? oracle[lower].Value : 0),
                $"FrozenSortedMap<{type}> TryGetValue({probe}) disagreed");
            Check(sut.CountLessThan(probe) == lower, $"FrozenSortedMap<{type}> CountLessThan({probe}) disagreed");
            Check(Matches(lower, sut.TryGetLowerBound(probe, out var ceiling), ceiling),
                $"FrozenSortedMap<{type}> TryGetLowerBound({probe}) disagreed");
            Check(Matches(above, sut.TryGetUpperBound(probe, out var upper), upper),
                $"FrozenSortedMap<{type}> TryGetUpperBound({probe}) disagreed");
            Check(Matches(above - 1, sut.TryGetFloor(probe, out var floor), floor),
                $"FrozenSortedMap<{type}> TryGetFloor({probe}) disagreed");
            Check(Matches(lower - 1, sut.TryGetPredecessor(probe, out var predecessor), predecessor),
                $"FrozenSortedMap<{type}> TryGetPredecessor({probe}) disagreed");

            T other = Draw();
            (T from, T to) = probe <= other ? (probe, other) : (other, probe);
            Range range = sut.GetIndexRange(from, to);
            Check(range.Start.Value == LowerBound(from) && range.End.Value == LowerBound(to),
                $"FrozenSortedMap<{type}> GetIndexRange({from}, {to}) disagreed");
        }
    }

    // ---- segment tree --------------------------------------------------------

    // The oracle is a plain array folded left to right, which is the definition the tree has to reproduce.
    // Two things about the generated shape carry the weight. The length is drawn from a range that straddles
    // several powers of two, because the 2n layout leaves the elements in a rotated order at every other
    // length and that is the only place a wrapped internal node can reach the answer. And the fold is
    // *non-commutative* — "the first non-zero value wins" — so a mis-ordered combine changes the result;
    // under min or max it would not, which is exactly why those cannot be the oracle here.
    private static void SegmentTreeCase(Random rng)
    {
        int length = rng.Next(1, 130);
        var oracle = new int[length];
        for (int i = 0; i < length; i++)
            oracle[i] = rng.Next(0, 4) == 0 ? 0 : rng.Next(1, 100);   // zeroes are the identity

        var sut = new SegmentTree<int, FirstNonZero>(oracle);

        // Exhaustive on the freshly built tree, then sampled per operation and exhaustive again at the end.
        // Every range on every step would make a single case quadratic in both length and op count, which
        // would buy far fewer cases per second than it is worth.
        CheckSegmentTree(sut, oracle, rng, exhaustive: true);

        int ops = OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int index = rng.Next(0, length);
            int value = rng.Next(0, 4) == 0 ? 0 : rng.Next(1, 100);

            switch (rng.Next(0, 10))
            {
                case 0:
                    sut.Clear();
                    Array.Clear(oracle);
                    break;
                case < 6:
                    sut[index] = value;
                    oracle[index] = value;
                    break;
                default:
                    sut.Combine(index, value);
                    oracle[index] = oracle[index] != 0 ? oracle[index] : value;
                    break;
            }

            CheckSegmentTree(sut, oracle, rng, exhaustive: false);
        }

        CheckSegmentTree(sut, oracle, rng, exhaustive: true);
    }

    // ---- lazy segment tree ---------------------------------------------------

    // Two trees driven by the same range-update script, each against a plain array that applies every update
    // element by element. Both are chosen so the order of operations is observable, which a commutative fold
    // and a commutative update would hide:
    // - "the first non-zero value wins" under range *assign*: a non-commutative fold, so a mis-ordered refold or
    //   query changes the answer, and a padding leaf that received an assignment would surface as a phantom value;
    // - x -> a*x + b over range *sums*: updates that do not commute, so composing a node's pending update in the
    //   wrong order changes the sum, and the per-node element count reaches the answer through the b term.
    // Most checks read only the root and a few sampled ranges, because reading every element pushes every
    // pending update and would flush the very state a missed push hides in; the end of the case reads it all.
    private static void LazySegmentTreeCase(Random rng)
    {
        int length = rng.Next(1, 130);
        var firstOracle = new int[length];
        var affineOracle = new long[length];
        for (int i = 0; i < length; i++)
        {
            firstOracle[i] = rng.Next(0, 4) == 0 ? 0 : rng.Next(1, 100);
            affineOracle[i] = rng.Next(-100, 100);
        }

        var first = new LazySegmentTree<int, int?, FirstNonZero, IdempotentAssignAction<int>>(firstOracle);
        var affine = new LazySegmentTree<long, (long Mul, long Add), SumMonoid<long>, FuzzAffineSum>(affineOracle);

        int ops = OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int a = rng.Next(0, length + 1);
            int b = rng.Next(0, length + 1);
            if (a > b)
                (a, b) = (b, a);

            switch (rng.Next(0, 20))
            {
                case 0:
                    first.Clear();
                    affine.Clear();
                    Array.Clear(firstOracle);
                    Array.Clear(affineOracle);
                    break;
                case < 4:
                {
                    int index = rng.Next(0, length);
                    first[index] = firstOracle[index] = rng.Next(0, 100);
                    affine[index] = affineOracle[index] = rng.Next(-100, 100);
                    break;
                }

                default:
                {
                    int? assigned = rng.Next(0, 5) == 0 ? null : rng.Next(0, 100);
                    first.Apply(a, b, assigned);
                    if (assigned is int v)
                        Array.Fill(firstOracle, v, a, b - a);

                    // Multipliers in {-1, 1} keep the sums bounded however long the script runs.
                    (long Mul, long Add) update = (rng.Next(0, 2) == 0 ? -1 : 1, rng.Next(-100, 100));
                    affine.Apply(a, b, update);
                    for (int j = a; j < b; j++)
                        affineOracle[j] = affineOracle[j] * update.Mul + update.Add;
                    break;
                }
            }

            Check(first.Aggregate == FoldFirstNonZero(firstOracle, 0, length), "LazySegmentTree first-non-zero Aggregate disagreed");
            Check(affine.Aggregate == SumRange(affineOracle, 0, length), "LazySegmentTree affine Aggregate disagreed");

            for (int q = 0; q < 4; q++)
            {
                int qa = rng.Next(0, length + 1);
                int qb = rng.Next(0, length + 1);
                if (qa > qb)
                    (qa, qb) = (qb, qa);

                Check(first.Query(qa, qb) == FoldFirstNonZero(firstOracle, qa, qb), $"LazySegmentTree first-non-zero Query({qa}, {qb}) disagreed");
                Check(affine.Query(qa, qb) == SumRange(affineOracle, qa, qb), $"LazySegmentTree affine Query({qa}, {qb}) disagreed");
            }
        }

        for (int start = 0; start <= length; start++)
        {
            for (int end = start; end <= length; end++)
            {
                Check(first.Query(start, end) == FoldFirstNonZero(firstOracle, start, end), $"LazySegmentTree first-non-zero Query({start}, {end}) disagreed");
                Check(affine.Query(start, end) == SumRange(affineOracle, start, end), $"LazySegmentTree affine Query({start}, {end}) disagreed");
            }
        }

        for (int i = 0; i < length; i++)
        {
            Check(first[i] == firstOracle[i], $"LazySegmentTree first-non-zero indexer {i} disagreed");
            Check(affine[i] == affineOracle[i], $"LazySegmentTree affine indexer {i} disagreed");
        }

        Check(first.SequenceEqual(firstOracle), "LazySegmentTree first-non-zero enumeration disagreed");
        Check(affine.SequenceEqual(affineOracle), "LazySegmentTree affine enumeration disagreed");
    }

    private static long SumRange(long[] values, int start, int endExclusive)
    {
        long sum = 0;
        for (int i = start; i < endExclusive; i++)
            sum += values[i];

        return sum;
    }

    // x -> x * Mul + Add, lifted to sums: a range of n elements moves from s to s * Mul + Add * n.
    private readonly struct FuzzAffineSum : IRangeAction<long, (long Mul, long Add)>
    {
        public (long Mul, long Add) Identity => (1, 0);

        public (long Mul, long Add) Compose((long Mul, long Add) earlier, (long Mul, long Add) later) =>
            (earlier.Mul * later.Mul, earlier.Add * later.Mul + later.Add);

        public long Apply((long Mul, long Add) update, long aggregate, int count) =>
            aggregate * update.Mul + update.Add * count;
    }

    // ---- aggregating queue ---------------------------------------------------

    // The oracle is a Queue<T> re-folded oldest to newest after every operation, which is the definition the
    // two-stacks layout has to reproduce. The fold is affine-map composition over ulong (wrapping arithmetic):
    // associative, non-commutative, and it mixes every element into the result, so a front/back combine in the
    // wrong order or a suffix fold built backwards changes the answer. FirstNonZero would mostly report the oldest
    // element and miss a corrupted tail. Each case alternates a growth phase, a sliding phase at a drawn window
    // (the steady state the type is for, which flips every `window` steps) and a draining phase, with a rare
    // Clear, so the ring grows across a wrap and the front/back boundary moves through every position.
    private static void AggregatingQueueCase(Random rng)
    {
        var sut = rng.Next(0, 2) == 0
            ? new AggregatingQueue<Affine, AffineCompose>()
            : new AggregatingQueue<Affine, AffineCompose>(rng.Next(0, 40));
        var oracle = new Queue<Affine>();

        int ops = OpCount(rng);
        int window = rng.Next(1, 70);
        for (int i = 0; i < ops; i++)
        {
            int phase = (i / 64) % 3;
            int draw = rng.Next(0, 1000);
            var value = new Affine((ulong)rng.NextInt64() | 1, (ulong)rng.NextInt64());

            if (draw == 0)
            {
                sut.Clear();
                oracle.Clear();
            }
            else if (phase == 0 || (phase == 1 && oracle.Count < window) || (phase == 2 && draw < 300))
            {
                sut.Enqueue(value);
                oracle.Enqueue(value);
            }
            else
            {
                bool had = oracle.TryDequeue(out Affine expected);
                bool got = sut.TryDequeue(out Affine actual);
                Check(had == got && expected == actual, "AggregatingQueue TryDequeue disagreed");

                // The sliding phase enqueues straight after each dequeue, so the window stays full.
                if (phase == 1)
                {
                    sut.Enqueue(value);
                    oracle.Enqueue(value);
                }
            }

            Check(sut.Count == oracle.Count, "AggregatingQueue Count disagreed");
            Affine fold = AffineCompose.Fold(oracle);
            Check(sut.Aggregate == fold, "AggregatingQueue Aggregate disagreed");
            Check(sut.TryPeek(out Affine head) == oracle.TryPeek(out Affine expectedHead) && head == expectedHead,
                "AggregatingQueue TryPeek disagreed");
        }

        Check(sut.SequenceEqual(oracle), "AggregatingQueue enumeration disagreed");
    }

    private readonly record struct Affine(ulong Mul, ulong Add);

    // Composition of x => x * Mul + Add maps, applied left (older) first. Identity is x => x.
    private readonly struct AffineCompose : IMonoid<Affine>
    {
        public Affine Identity => new(1, 0);

        public Affine Combine(Affine left, Affine right) =>
            new(unchecked(left.Mul * right.Mul), unchecked((left.Add * right.Mul) + right.Add));

        public static Affine Fold(Queue<Affine> queue)
        {
            var monoid = default(AffineCompose);
            Affine fold = monoid.Identity;
            foreach (Affine item in queue)
                fold = monoid.Combine(fold, item);

            return fold;
        }
    }

    // ---- sparse table --------------------------------------------------------

    // The same oracle as the segment tree — a plain array folded left to right — against the other route to
    // the answer. Two things carry the weight here.
    //
    // First, the length straddles several powers of two, because a sparse table covers a range with the two
    // widest power-of-two windows that fit and those windows *overlap* by 2 * 2^k - length, which is never
    // zero: an exact power of two makes them the same window (the whole range folded twice) and any other
    // length makes the overlap partial. The type's whole correctness argument is that idempotence makes the
    // doubly-folded elements invisible. Every range of every generated sequence is reconciled, so both the
    // full-overlap case and every partial width the length admits are exercised.
    //
    // Second, the fold is *non-commutative* — "the first non-zero value wins", which is also idempotent, and
    // therefore one of the few folds that can be both accepted by the type and sensitive to the order its two
    // windows are combined in. Under min or max a table that combined right-before-left would pass.
    //
    // The table is immutable, so the randomization is in the sequence rather than in an operation sequence, as
    // it is for WaveletTree.
    private static void SparseTableCase(Random rng)
    {
        int length = rng.Next(0, 130);
        var oracle = new int[length];
        for (int i = 0; i < length; i++)
            oracle[i] = rng.Next(0, 4) == 0 ? 0 : rng.Next(1, 100);   // zeroes are the identity

        var sut = new SparseTable<int, FirstNonZero>(oracle);

        Check(sut.Count == length, "SparseTable Count disagreed");
        Check(sut.LevelCount == (length == 0 ? 0 : BitOperations.Log2((uint)length) + 1),
            "SparseTable LevelCount disagreed");
        Check(sut.IndexSizeInBytes == (long)sut.LevelCount * length * sizeof(int),
            "SparseTable IndexSizeInBytes disagreed");

        int i2 = 0;
        foreach (int value in sut)
        {
            Check(value == oracle[i2], $"SparseTable element {i2} disagreed");
            Check(sut[i2] == oracle[i2], $"SparseTable indexer {i2} disagreed");
            i2++;
        }

        Check(i2 == length, "SparseTable enumeration length disagreed");
        Check(sut.Aggregate == FoldFirstNonZero(oracle, 0, length), "SparseTable Aggregate disagreed");

        // Exhaustive over every range, and cross-checked against the segment tree, which reaches the same
        // answer by a walk that never overlaps. A disagreement localizes the defect to one of the two.
        var tree = new SegmentTree<int, FirstNonZero>(oracle);
        for (int start = 0; start <= length; start++)
        {
            for (int end = start; end <= length; end++)
            {
                int expected = FoldFirstNonZero(oracle, start, end);
                Check(sut.Query(start, end) == expected, $"SparseTable Query({start}, {end}) disagreed");
                Check(sut.Query(start, end) == tree.Query(start, end),
                    $"SparseTable and SegmentTree disagreed on ({start}, {end})");
            }
        }
    }

    // KdTree against the brute-force scan a caller writes instead. The failure mode a fuzzer is here to catch
    // is a wrong prune, which loses a match silently rather than throwing, so every query shape is reconciled
    // against an oracle that prunes nothing. Coordinates come off a small integer grid so duplicate points and
    // exactly-on-the-boundary queries are common instead of rare, and so every squared distance is exact.
    private static void KdTreeCase(Random rng)
    {
        int count = rng.Next(0, 200);
        int extent = rng.Next(1, 40);

        var points = new SpatialPoint<int>[count];
        for (int i = 0; i < count; i++)
            points[i] = new SpatialPoint<int>(rng.Next(-extent, extent + 1), rng.Next(-extent, extent + 1), i);

        var sut = new KdTree<int>(points);
        Check(sut.Count == count, "KdTree Count disagreed");

        var enumerated = new List<int>();
        foreach (SpatialPoint<int> point in sut)
            enumerated.Add(point.Value);

        enumerated.Sort();
        for (int i = 0; i < count; i++)
            Check(enumerated[i] == i, "KdTree enumeration is not a permutation of the input");

        int queries = OpCount(rng);
        for (int q = 0; q < queries; q++)
        {
            double x = rng.Next(-extent, extent + 1);
            double y = rng.Next(-extent, extent + 1);
            double radius = rng.Next(0, extent + 1);

            int expectedWithin = 0;
            double best = double.PositiveInfinity;
            foreach (SpatialPoint<int> point in points)
            {
                double distance = KdDistance(point, x, y);
                if (distance <= radius * radius)
                    expectedWithin++;
                if (distance < best)
                    best = distance;
            }

            Check(sut.CountWithin(x, y, radius) == expectedWithin, "KdTree CountWithin disagreed");
            Check(sut.ContainsWithin(x, y, radius) == (expectedWithin > 0), "KdTree ContainsWithin disagreed");
            Check(sut.GetWithin(x, y, radius).Length == expectedWithin, "KdTree GetWithin disagreed");

            bool found = sut.TryFindNearest(x, y, out SpatialPoint<int> nearest);
            Check(found == count > 0, "KdTree TryFindNearest disagreed on whether a point exists");
            if (found)
                Check(KdDistance(nearest, x, y) == best, "KdTree TryFindNearest did not return a closest point");

            double minX = rng.Next(-extent, extent + 1);
            double minY = rng.Next(-extent, extent + 1);
            double maxX = minX + rng.Next(0, extent + 1);
            double maxY = minY + rng.Next(0, extent + 1);

            int expectedInBox = 0;
            foreach (SpatialPoint<int> point in points)
            {
                if (point.X >= minX && point.X <= maxX && point.Y >= minY && point.Y <= maxY)
                    expectedInBox++;
            }

            Check(sut.CountInRectangle(minX, minY, maxX, maxY) == expectedInBox, "KdTree CountInRectangle disagreed");
            Check(sut.GetInRectangle(minX, minY, maxX, maxY).Length == expectedInBox, "KdTree GetInRectangle disagreed");

            // The k nearest are compared by distance, not identity: ties make the winning point ambiguous but
            // leave the sequence of distances — and therefore the ordering the type promises — exact.
            int k = rng.Next(0, 12);
            SpatialPoint<int>[] actual = sut.GetNearest(x, y, k);
            double[] expected = points.Select(p => KdDistance(p, x, y)).OrderBy(d => d).Take(k).ToArray();

            Check(actual.Length == expected.Length, "KdTree GetNearest returned the wrong count");
            for (int i = 0; i < actual.Length; i++)
                Check(KdDistance(actual[i], x, y) == expected[i], "KdTree GetNearest disagreed on distance or order");
        }
    }

    // HnswIndex against the exact scan it approximates. The shape of every answer is exact: the right count,
    // distinct ids, the metric's own distance, nearest first. With EfSearch as wide as the index a search keeps
    // every node it reaches, and the index's spanning tree of never-dropped links keeps every node reachable,
    // so the answer must be exact too: a missed neighbour means the graph has cut nodes off, the defect a
    // neighbour-selection bug produces, and one that throws nothing.
    // Values come off a coarse grid so duplicate vectors and tied distances are common; M and EfConstruction
    // vary so row re-selection runs at several widths. The metric alternates between squared Euclidean and
    // cosine, the two whose answers do not need normalised input.
    private static void HnswIndexCase(Random rng)
    {
        int count = rng.Next(0, 300);
        int dimension = rng.Next(1, 24);
        int m = rng.Next(HnswIndex<int, SquaredEuclideanDistance>.MinM, 13);
        int efConstruction = rng.Next(1, 100);
        int grid = rng.Next(2, 500);
        ulong seed = (ulong)rng.NextInt64();

        var vectors = new float[count][];
        for (int i = 0; i < count; i++)
            vectors[i] = HnswVector(rng, dimension, grid);

        // Cosine on a coarse grid in one or two dimensions makes most vectors scaled copies of a few directions,
        // the duplicate-heavy shape that splits an HNSW graph without the spanning tree; it is kept on purpose.
        if (rng.Next(2) == 0)
            HnswIndexAgainstScan<SquaredEuclideanDistance>(rng, vectors, dimension, m, efConstruction, seed, grid);
        else
            HnswIndexAgainstScan<CosineDistance>(rng, vectors, dimension, m, efConstruction, seed, grid);
    }

    private static void HnswIndexAgainstScan<TDistance>(
        Random rng, float[][] vectors, int dimension, int m, int efConstruction, ulong seed, int grid)
        where TDistance : struct, IVectorDistance
    {
        var sut = new HnswIndex<int, TDistance>(dimension, rng.Next(0, 3) * vectors.Length / 2, m, efConstruction, seed);
        for (int i = 0; i < vectors.Length; i++)
            Check(sut.Add(vectors[i], i) == i, "HnswIndex Add returned a non-dense id");
        Check(sut.Count == vectors.Length, "HnswIndex Count disagreed");
        sut.EfSearch = Math.Max(1, vectors.Length);

        int asked = 0;
        int hits = 0;
        for (int q = 0; q < 10; q++)
        {
            float[] query = HnswVector(rng, dimension, grid);
            int k = 1 + rng.Next(16);
            HnswMatch<int>[] found = sut.Search(query, k);
            float[] exact = vectors.Select(v => default(TDistance).Compute(query, v)).OrderBy(d => d).Take(k).ToArray();

            Check(found.Length == exact.Length, "HnswIndex Search returned the wrong count");
            Check(found.Select(x => x.Id).Distinct().Count() == found.Length, "HnswIndex Search repeated an id");
            for (int i = 0; i < found.Length; i++)
            {
                Check(found[i].Value == found[i].Id, "HnswIndex Search paired an id with the wrong value");
                Check(found[i].Distance == default(TDistance).Compute(query, sut.GetVector(found[i].Id)),
                    "HnswIndex Search reported a distance the metric does not give");
                Check(i == 0 || found[i - 1].Distance <= found[i].Distance, "HnswIndex Search is not nearest first");
            }

            asked += exact.Length;
            if (exact.Length > 0)
            {
                // Ties at the k-th distance count only up to how many the exact answer holds there.
                float kth = exact[^1];
                hits += found.Count(x => x.Distance < kth)
                    + Math.Min(found.Count(x => x.Distance == kth), exact.Count(d => d == kth));
            }
        }

        Check(hits == asked, $"HnswIndex recall {hits}/{asked} with a search as wide as the index [{typeof(TDistance).Name} n={vectors.Length} d={dimension} m={m} efc={efConstruction} grid={grid}]");
    }

    // HammingIndex against a linear scan over a plain list of its entries. The index is exact, so every query's
    // matches must equal the scan's as a multiset of (fingerprint, value, distance), and the nearest match's
    // distance must be the scan's minimum. The fingerprints vary in a random subset of bit positions — from one
    // bit, where every fingerprint shares one bucket in most blocks, to all 64, where the key tables fill and
    // grow — and removals run at up to two in three operations, so buckets empty and their keys are deleted
    // while the arenas relocate and compact. MaxDistance ranges over the whole supported span, so every block
    // layout is reached.
    private static void HammingIndexCase(Random rng)
    {
        int maxDistance = rng.Next(0, HammingIndex<int>.MaxSupportedDistance + 1);
        int varyingBits = rng.Next(1, 65);
        int removePercent = rng.Next(0, 67);
        int ops = rng.Next(0, 600);
        ulong baseFingerprint = (ulong)rng.NextInt64() ^ ((ulong)rng.Next(2) << 63);
        int[] positions = Enumerable.Range(0, 64).OrderBy(_ => rng.Next()).Take(varyingBits).ToArray();

        ulong Draw()
        {
            ulong fingerprint = baseFingerprint;
            foreach (int position in positions)
            {
                if (rng.Next(2) == 0)
                    fingerprint ^= 1UL << position;
            }

            return fingerprint;
        }

        var sut = new HammingIndex<int>(maxDistance, rng.Next(0, 3) == 0 ? rng.Next(0, 100) : 0);
        var model = new List<(ulong Fingerprint, int Value)>();
        for (int op = 0; op < ops; op++)
        {
            if (model.Count > 0 && rng.Next(100) < removePercent)
            {
                var victim = model[rng.Next(model.Count)];
                Check(sut.Remove(victim.Fingerprint, victim.Value), "HammingIndex Remove missed a stored entry");
                model.Remove(victim);
            }
            else if (rng.Next(20) == 0)
            {
                ulong fingerprint = Draw();
                Check(sut.Remove(fingerprint, -1) == false, "HammingIndex Remove found a value never stored");
            }
            else
            {
                ulong fingerprint = Draw();
                int value = rng.Next(0, 8);
                sut.Add(fingerprint, value);
                model.Add((fingerprint, value));
            }

            if (rng.Next(2000) == 0)
            {
                sut.Clear();
                model.Clear();
            }

            if (op % 25 == 0 || op == ops - 1)
                HammingIndexAgainstScan(rng, sut, model, maxDistance);
        }
    }

    private static void HammingIndexAgainstScan(Random rng, HammingIndex<int> sut, List<(ulong Fingerprint, int Value)> model, int maxDistance)
    {
        Check(sut.Count == model.Count, "HammingIndex Count disagreed");
        Check(sut.Select(e => (e.Key, e.Value)).OrderBy(e => e.Key).ThenBy(e => e.Value)
                .SequenceEqual(model.OrderBy(e => e.Fingerprint).ThenBy(e => e.Value)),
            "HammingIndex enumeration disagreed");

        for (int q = 0; q < 6; q++)
        {
            ulong query = model.Count > 0 && rng.Next(2) == 0
                ? model[rng.Next(model.Count)].Fingerprint ^ (1UL << rng.Next(64)) ^ (1UL << rng.Next(64))
                : (ulong)rng.NextInt64();
            int d = rng.Next(0, maxDistance + 1);
            var expected = model
                .Select(e => (e.Fingerprint, e.Value, Distance: System.Numerics.BitOperations.PopCount(e.Fingerprint ^ query)))
                .Where(e => e.Distance <= d)
                .OrderBy(e => e.Fingerprint).ThenBy(e => e.Value).ThenBy(e => e.Distance)
                .ToList();

            Check(sut.CountWithin(query, d) == expected.Count, $"HammingIndex CountWithin disagreed [k={maxDistance} d={d}]");
            Check(sut.ContainsWithin(query, d) == expected.Count > 0, "HammingIndex ContainsWithin disagreed");
            Check(sut.GetWithin(query, d).Select(m => (m.Fingerprint, m.Value, m.Distance))
                    .OrderBy(e => e.Fingerprint).ThenBy(e => e.Value).ThenBy(e => e.Distance).SequenceEqual(expected),
                $"HammingIndex GetWithin disagreed [k={maxDistance} d={d}]");
            bool found = sut.TryFindNearest(query, d, out var nearest);
            Check(found == expected.Count > 0, "HammingIndex TryFindNearest disagreed on whether a match exists");
            Check(!found || nearest.Distance == expected.Min(e => e.Distance), "HammingIndex TryFindNearest was not the nearest");
        }
    }

    private static float[] HnswVector(Random rng, int dimension, int grid)
    {
        var vector = new float[dimension];
        for (int j = 0; j < dimension; j++)
            vector[j] = rng.Next(grid) / (float)grid;
        return vector;
    }

    // RTree against the brute-force scan a caller writes instead. Same failure mode as KdTree's case and the
    // same reason for an oracle that prunes nothing — a wrong prune loses a match silently rather than
    // throwing — but the surface under test is wider here, because an R-tree's node boxes are computed by the
    // packing rather than implied by a split plane, so a mis-packed entry and an over-eager prune both show up
    // only as a missing result. Counts run past 256 so the generated trees are three levels deep and the
    // recursive tiling is exercised rather than only the single-node case. Edges come off a small integer grid
    // so zero-area boxes, duplicate extents and exactly-on-the-edge queries are common instead of rare, which
    // is where the closed-edge rule is decided.
    private static void RTreeCase(Random rng)
    {
        int count = rng.Next(0, 400);
        int extent = rng.Next(1, 40);
        int span = rng.Next(0, 12);

        var boxes = new SpatialBox<int>[count];
        for (int i = 0; i < count; i++)
        {
            double minX = rng.Next(-extent, extent + 1);
            double minY = rng.Next(-extent, extent + 1);
            boxes[i] = new SpatialBox<int>(minX, minY, minX + rng.Next(0, span + 1), minY + rng.Next(0, span + 1), i);
        }

        var sut = new RTree<int>(boxes);
        Check(sut.Count == count, "RTree Count disagreed");

        var enumerated = new List<int>();
        foreach (SpatialBox<int> box in sut)
            enumerated.Add(box.Value);

        enumerated.Sort();
        for (int i = 0; i < count; i++)
            Check(enumerated[i] == i, "RTree enumeration is not a permutation of the input");

        bool bounded = sut.TryGetBounds(out double rootMinX, out double rootMinY, out double rootMaxX, out double rootMaxY);
        Check(bounded == count > 0, "RTree TryGetBounds disagreed on whether the tree is empty");
        if (bounded)
        {
            Check(rootMinX == boxes.Min(b => b.MinX) && rootMinY == boxes.Min(b => b.MinY), "RTree bounds lower edge disagreed");
            Check(rootMaxX == boxes.Max(b => b.MaxX) && rootMaxY == boxes.Max(b => b.MaxY), "RTree bounds upper edge disagreed");
        }

        var buffer = new SpatialBox<int>[Math.Max(1, count)];
        int queries = OpCount(rng);
        for (int q = 0; q < queries; q++)
        {
            double minX = rng.Next(-extent, extent + 1);
            double minY = rng.Next(-extent, extent + 1);
            double maxX = minX + rng.Next(0, span + 1);
            double maxY = minY + rng.Next(0, span + 1);

            int expectedOverlap = 0;
            foreach (SpatialBox<int> box in boxes)
            {
                if (BoxesMeet(box, minX, minY, maxX, maxY))
                    expectedOverlap++;
            }

            Check(sut.CountOverlapping(minX, minY, maxX, maxY) == expectedOverlap, "RTree CountOverlapping disagreed");
            Check(sut.ContainsOverlapping(minX, minY, maxX, maxY) == (expectedOverlap > 0), "RTree ContainsOverlapping disagreed");
            Check(sut.GetOverlapping(minX, minY, maxX, maxY).Length == expectedOverlap, "RTree GetOverlapping disagreed");
            Check(sut.CopyOverlapping(minX, minY, maxX, maxY, buffer) == expectedOverlap, "RTree CopyOverlapping disagreed");

            double x = rng.Next(-extent, extent + 1);
            double y = rng.Next(-extent, extent + 1);

            int expectedAtPoint = 0;
            foreach (SpatialBox<int> box in boxes)
            {
                if (BoxesMeet(box, x, y, x, y))
                    expectedAtPoint++;
            }

            Check(sut.CountAtPoint(x, y) == expectedAtPoint, "RTree CountAtPoint disagreed");
            Check(sut.ContainsAtPoint(x, y) == (expectedAtPoint > 0), "RTree ContainsAtPoint disagreed");
            Check(sut.GetAtPoint(x, y).Length == expectedAtPoint, "RTree GetAtPoint disagreed");
            Check(sut.CopyAtPoint(x, y, buffer) == expectedAtPoint, "RTree CopyAtPoint disagreed");
        }
    }

    private static bool BoxesMeet(SpatialBox<int> box, double minX, double minY, double maxX, double maxY)
        => box.MinX <= maxX && box.MaxX >= minX && box.MinY <= maxY && box.MaxY >= minY;

    private static double KdDistance(SpatialPoint<int> point, double x, double y)
    {
        double dx = point.X - x;
        double dy = point.Y - y;
        return (dx * dx) + (dy * dy);
    }

    // TimerWheel against the definition of a deadline list: an advance fires exactly the timers whose deadline
    // has arrived and which nobody cancelled. The geometry is drawn tiny so a run of a couple of hundred
    // operations crosses whole revolutions of every level — that is where the cascade can misplace a timer,
    // and a misplaced timer does not throw, it simply never fires. Handles are held onto deliberately, so a
    // stale one is offered back to the wheel after its slot has been reused.
    private static void TimerWheelCase(Random rng)
    {
        int slots = 1 << rng.Next(1, 4);
        int levels = rng.Next(1, 4);

        var sut = new TimerWheel<int>(slots, levels);
        long horizon = sut.Horizon;

        var live = new Dictionary<int, (TimerHandle Handle, long Deadline)>();
        var retired = new List<TimerHandle>();
        var expired = new List<int>();
        int next = 0;

        int operations = OpCount(rng);
        for (int op = 0; op < operations; op++)
        {
            int roll = rng.Next(100);

            if (roll < 45)
            {
                long delay = rng.NextInt64(horizon);
                live[next] = (sut.Schedule(delay, next), sut.CurrentTick + delay);
                next++;
            }
            else if (roll < 65 && live.Count > 0)
            {
                int victim = live.Keys.ElementAt(rng.Next(live.Count));
                Check(sut.Cancel(live[victim].Handle), "TimerWheel refused to cancel a pending timer");
                retired.Add(live[victim].Handle);
                live.Remove(victim);
            }
            else if (roll < 97)
            {
                // A tick as often as a jump: the two take different paths through the advance, since a jump
                // past a full revolution visits every slot on a level rather than the ones it crossed.
                long jump = rng.Next(3) == 0 ? rng.Next(0, 2) : rng.NextInt64(horizon + 1);
                long target = sut.CurrentTick + jump;

                expired.Clear();
                int fired = sut.Advance(target, expired!);

                int[] due = [.. live.Where(t => t.Value.Deadline <= target).Select(t => t.Key).Order()];
                Check(fired == due.Length, "TimerWheel fired a different number of timers than were due");
                Check(expired.Order().SequenceEqual(due), "TimerWheel fired the wrong set of timers");

                foreach (int id in due)
                {
                    retired.Add(live[id].Handle);
                    live.Remove(id);
                }
            }
            else
            {
                sut.Clear();
                foreach (var entry in live)
                    retired.Add(entry.Value.Handle);

                live.Clear();
            }

            Check(sut.Count == live.Count, "TimerWheel Count disagreed");

            foreach (TimerHandle stale in retired)
            {
                Check(!sut.TryGetDeadline(stale, out _), "TimerWheel resolved a retired handle");
                Check(!sut.Cancel(stale), "TimerWheel cancelled through a retired handle");
            }

            foreach (var entry in live)
            {
                Check(sut.TryGetDeadline(entry.Value.Handle, out long deadline), "TimerWheel lost a live handle");
                Check(deadline == entry.Value.Deadline, "TimerWheel disagreed on a pending timer's deadline");
            }

            Check(sut.Select(timer => timer.Deadline).Order().SequenceEqual(
                    live.Values.Select(t => t.Deadline).Order()),
                "TimerWheel enumerated a different set of deadlines than are pending");
        }
    }

    // SpatialGrid against the same brute-force scan, but driven by a randomized *operation sequence* rather
    // than by a fixed point set. That is the difference that matters for a mutable structure: the queries can
    // only lose a match by visiting the wrong cells, while the mutations can corrupt a cell's intrusive list —
    // a Move that unlinks from the cell the entry used to be in, a Remove that takes its neighbour with it —
    // and a corrupted list shows up as a silently missing point many operations later. Handles are held onto
    // deliberately, so a stale one is offered back to the grid after its slot has been reused.
    private static void SpatialGridCase(Random rng)
    {
        int extent = rng.Next(4, 32);
        double cellSize = rng.Next(1, 6);

        var sut = new SpatialGrid<int>(0, 0, extent, extent, cellSize);
        var live = new List<(SpatialGridHandle Handle, double X, double Y, int Value)>();
        var retired = new List<SpatialGridHandle>();
        int next = 0;

        int operations = OpCount(rng);
        for (int op = 0; op < operations; op++)
        {
            int roll = rng.Next(100);

            if (roll < 45 || live.Count == 0)
            {
                // A slice of the coordinates falls outside the declared world, so the clamped edge cells are
                // exercised rather than assumed to be unreachable.
                double x = rng.Next(-2, extent + 3);
                double y = rng.Next(-2, extent + 3);
                live.Add((sut.Add(x, y, next), x, y, next));
                next++;
            }
            else if (roll < 85)
            {
                int index = rng.Next(live.Count);
                double x = rng.Next(-2, extent + 3);
                double y = rng.Next(-2, extent + 3);
                sut.Move(live[index].Handle, x, y);
                live[index] = (live[index].Handle, x, y, live[index].Value);
            }
            else if (roll < 97)
            {
                int index = rng.Next(live.Count);
                sut.Remove(live[index].Handle);
                retired.Add(live[index].Handle);
                live.RemoveAt(index);
            }
            else
            {
                sut.Clear();
                foreach (var entry in live)
                    retired.Add(entry.Handle);

                live.Clear();
            }

            Check(sut.Count == live.Count, "SpatialGrid Count disagreed");

            foreach (SpatialGridHandle stale in retired)
                Check(!sut.TryGetPoint(stale, out _), "SpatialGrid resolved a retired handle");

            foreach (var entry in live)
            {
                Check(sut.TryGetPoint(entry.Handle, out SpatialPoint<int> point), "SpatialGrid lost a live handle");
                Check(point.X == entry.X && point.Y == entry.Y, "SpatialGrid disagreed on a live entry's position");
            }

            double qx = rng.Next(-2, extent + 3);
            double qy = rng.Next(-2, extent + 3);
            double radius = rng.Next(0, extent + 1);

            int expectedWithin = 0;
            double best = double.PositiveInfinity;
            foreach (var entry in live)
            {
                double distance = SpatialGridDistance(entry.X, entry.Y, qx, qy);
                if (distance <= radius * radius)
                    expectedWithin++;
                if (distance < best)
                    best = distance;
            }

            Check(sut.CountWithin(qx, qy, radius) == expectedWithin, "SpatialGrid CountWithin disagreed");
            Check(sut.ContainsWithin(qx, qy, radius) == (expectedWithin > 0), "SpatialGrid ContainsWithin disagreed");
            Check(sut.GetWithin(qx, qy, radius).Length == expectedWithin, "SpatialGrid GetWithin disagreed");

            bool found = sut.TryFindNearest(qx, qy, out SpatialPoint<int> nearest);
            Check(found == live.Count > 0, "SpatialGrid TryFindNearest disagreed on whether a point exists");
            if (found)
            {
                Check(SpatialGridDistance(nearest.X, nearest.Y, qx, qy) == best,
                    "SpatialGrid TryFindNearest did not return a closest point");
            }

            double minX = rng.Next(-2, extent + 3);
            double minY = rng.Next(-2, extent + 3);
            double maxX = minX + rng.Next(0, extent + 1);
            double maxY = minY + rng.Next(0, extent + 1);

            int expectedInBox = 0;
            foreach (var entry in live)
            {
                if (entry.X >= minX && entry.X <= maxX && entry.Y >= minY && entry.Y <= maxY)
                    expectedInBox++;
            }

            Check(sut.CountInRectangle(minX, minY, maxX, maxY) == expectedInBox, "SpatialGrid CountInRectangle disagreed");
            Check(sut.GetInRectangle(minX, minY, maxX, maxY).Length == expectedInBox, "SpatialGrid GetInRectangle disagreed");
        }

        var enumerated = new List<int>();
        foreach (SpatialPoint<int> point in sut)
            enumerated.Add(point.Value);

        enumerated.Sort();
        int[] expectedValues = live.Select(e => e.Value).OrderBy(v => v).ToArray();
        Check(enumerated.Count == expectedValues.Length, "SpatialGrid enumeration did not yield every live entry");
        for (int i = 0; i < expectedValues.Length; i++)
            Check(enumerated[i] == expectedValues[i], "SpatialGrid enumeration disagreed with the live entries");
    }

    private static double SpatialGridDistance(double px, double py, double x, double y)
    {
        double dx = px - x;
        double dy = py - y;
        return (dx * dx) + (dy * dy);
    }

    private static void CheckSegmentTree(SegmentTree<int, FirstNonZero> sut, int[] oracle, Random rng, bool exhaustive)
    {
        Check(sut.Count == oracle.Length, "Count disagreed");

        int i = 0;
        foreach (int value in sut)
        {
            Check(value == oracle[i], $"element {i} disagreed");
            Check(sut[i] == oracle[i], $"indexer {i} disagreed");
            i++;
        }

        Check(i == oracle.Length, "enumeration length disagreed");
        Check(sut.Aggregate == FoldFirstNonZero(oracle, 0, oracle.Length), "Aggregate disagreed");

        if (exhaustive)
        {
            for (int start = 0; start <= oracle.Length; start++)
            {
                for (int end = start; end <= oracle.Length; end++)
                    Check(sut.Query(start, end) == FoldFirstNonZero(oracle, start, end),
                        $"Query({start}, {end}) disagreed");
            }

            return;
        }

        for (int q = 0; q < 8; q++)
        {
            int a = rng.Next(0, oracle.Length + 1);
            int b = rng.Next(0, oracle.Length + 1);
            if (a > b)
                (a, b) = (b, a);

            Check(sut.Query(a, b) == FoldFirstNonZero(oracle, a, b), $"Query({a}, {b}) disagreed");
        }
    }

    // The oracle: fold the half-open range left to right, exactly as the monoid's laws define it.
    private static int FoldFirstNonZero(int[] oracle, int start, int endExclusive)
    {
        for (int k = start; k < endExclusive; k++)
        {
            if (oracle[k] != 0)
                return oracle[k];
        }

        return 0;
    }

    /// <summary>
    /// "The first non-zero value wins": associative, identity <c>0</c>, and deliberately non-commutative.
    /// </summary>
    private readonly struct FirstNonZero : IIdempotentMonoid<int>
    {
        public int Identity => 0;

        public int Combine(int left, int right) => left != 0 ? left : right;
    }


    // ---- compressed graph ----------------------------------------------------

    // ---- ancestry index ------------------------------------------------------

    // AncestryIndex is immutable, so the randomization is in the forest: a random node count that spans
    // several 64-position blocks of the range-minimum structure, a shape knob that runs from a near-path
    // (every pair blocks apart in preorder) to a bushy recursive tree, a few extra roots so the "different
    // trees" answers are reached, and ids shuffled so a parent's id is unrelated to its children's. Every
    // query is reconciled against the parent walk it exists to replace.
    private static void AncestryIndexCase(Random rng)
    {
        int count = rng.Next(0, 700);
        int reach = rng.Next(1, 12) == 1 ? int.MaxValue : rng.Next(1, 6);
        int[] topological = new int[count];
        for (int i = 0; i < count; i++)
        {
            topological[i] = i == 0 || rng.Next(40) == 0
                ? -1
                : i - 1 - rng.Next(Math.Min(i, reach));
        }

        int[] label = Enumerable.Range(0, count).ToArray();
        rng.Shuffle(label);
        int[] parents = new int[count];
        for (int i = 0; i < count; i++)
            parents[label[i]] = topological[i] < 0 ? -1 : label[topological[i]];

        var sut = new AncestryIndex(parents);

        int[] depth = new int[count];
        for (int v = 0; v < count; v++)
        {
            for (int u = parents[v]; u >= 0; u = parents[u])
                depth[v]++;
        }

        Check(sut.Count == count, "AncestryIndex Count disagreed");
        Check(sut.Height == (count == 0 ? 0 : depth.Max() + 1), "AncestryIndex Height disagreed");

        for (int v = 0; v < count; v++)
        {
            Check(sut.GetDepth(v) == depth[v], $"AncestryIndex GetDepth({v}) disagreed");
            Check(sut.GetParent(v) == parents[v], $"AncestryIndex GetParent({v}) disagreed");
            Check(sut.Preorder[sut.GetPreorderIndex(v)] == v, $"AncestryIndex preorder position of {v} disagreed");
        }

        for (int trial = 0; trial < 300 && count > 0; trial++)
        {
            int a = rng.Next(count);
            int b = rng.Next(count);

            var above = new HashSet<int>();
            for (int v = a; v >= 0; v = parents[v])
                above.Add(v);

            int lca = -1;
            for (int v = b; v >= 0; v = parents[v])
            {
                if (above.Contains(v))
                {
                    lca = v;
                    break;
                }
            }

            Check(sut.LowestCommonAncestor(a, b) == lca, $"AncestryIndex LowestCommonAncestor({a}, {b}) disagreed");
            Check(sut.IsAncestor(a, b) == (lca == a) && sut.IsAncestor(b, a) == above.Contains(b),
                $"AncestryIndex IsAncestor({a}, {b}) disagreed");
            Check(sut.Distance(a, b) == (lca < 0 ? -1 : depth[a] + depth[b] - 2 * depth[lca]),
                $"AncestryIndex Distance({a}, {b}) disagreed");

            int levels = rng.Next(depth[a] + 2);
            int climbed = a;
            for (int k = 0; k < levels && climbed >= 0; k++)
                climbed = parents[climbed];

            Check(sut.GetAncestor(a, levels) == climbed, $"AncestryIndex GetAncestor({a}, {levels}) disagreed");

            int size = 0;
            foreach (int u in sut.GetSubtree(a))
            {
                size++;
                int w = u;
                while (w >= 0 && w != a)
                    w = parents[w];

                Check(w == a, $"AncestryIndex GetSubtree({a}) held a non-descendant");
            }

            int expectedSize = 0;
            for (int u = 0; u < count; u++)
            {
                int w = u;
                while (w >= 0 && w != a)
                    w = parents[w];

                if (w == a)
                    expectedSize++;
            }

            Check(size == expectedSize && sut.GetSubtreeSize(a) == expectedSize,
                $"AncestryIndex subtree size of {a} disagreed");
        }
    }

    // What is on trial is the window: an insertion that contradicts the order searches only the positions
    // between its endpoints, so a bound off by one either accepts an edge that closes a cycle or leaves an edge
    // pointing backwards. Every cycle decision is checked as it is made, and the end state in full: the order,
    // the positions, and both adjacency directions.
    private static void IncrementalTopologicalOrderCase(Random rng)
    {
        int vertexCount = rng.Next(1, 60);
        int operationCount = rng.Next(0, 400);
        int removePercent = rng.Next(0, 30);

        var sut = new IncrementalTopologicalOrder(vertexCount);

        // The oracle is the hand-roll the type replaces: successor sets, and a fresh depth-first search from
        // the target for the source before every insertion.
        var oracle = new List<HashSet<int>>();
        for (int v = 0; v < vertexCount; v++)
            oracle.Add(new HashSet<int>());
        int edgeCount = 0;

        bool Reaches(int start, int goal)
        {
            var visited = new HashSet<int> { start };
            var stack = new Stack<int>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                int vertex = stack.Pop();
                if (vertex == goal)
                    return true;
                foreach (int next in oracle[vertex])
                {
                    if (visited.Add(next))
                        stack.Push(next);
                }
            }

            return false;
        }

        for (int op = 0; op < operationCount; op++)
        {
            int roll = rng.Next(100);
            if (roll < 3)
            {
                oracle.Add(new HashSet<int>());
                Check(sut.AddVertex() == oracle.Count - 1, "IncrementalTopologicalOrder AddVertex id disagreed");
                continue;
            }

            int from = rng.Next(oracle.Count);
            int to = rng.Next(oracle.Count);
            if (roll < 3 + removePercent)
            {
                bool removed = oracle[from].Remove(to);
                if (removed)
                    edgeCount--;
                Check(sut.RemoveEdge(from, to) == removed, "IncrementalTopologicalOrder RemoveEdge disagreed");
            }
            else
            {
                bool accepted = !Reaches(to, from);
                if (accepted && oracle[from].Add(to))
                    edgeCount++;
                Check(sut.TryAddEdge(from, to) == accepted, "IncrementalTopologicalOrder cycle decision disagreed");
            }
        }

        int n = oracle.Count;
        Check(sut.VertexCount == n, "IncrementalTopologicalOrder VertexCount disagreed");
        Check(sut.EdgeCount == edgeCount, "IncrementalTopologicalOrder EdgeCount disagreed");

        ReadOnlySpan<int> order = sut.Order;
        var seen = new bool[n];
        for (int p = 0; p < n; p++)
        {
            Check(!seen[order[p]], "IncrementalTopologicalOrder order repeated a vertex");
            seen[order[p]] = true;
            Check(sut.PositionOf(order[p]) == p, "IncrementalTopologicalOrder PositionOf did not invert Order");
        }

        var inDegree = new int[n];
        for (int v = 0; v < n; v++)
        {
            ReadOnlySpan<int> successors = sut.Successors(v);
            Check(successors.Length == oracle[v].Count, "IncrementalTopologicalOrder out-degree disagreed");
            foreach (int target in successors)
            {
                Check(oracle[v].Contains(target), "IncrementalTopologicalOrder successors disagreed");
                Check(sut.PositionOf(v) < sut.PositionOf(target), "IncrementalTopologicalOrder edge points backwards");
                Check(sut.ContainsEdge(v, target), "IncrementalTopologicalOrder ContainsEdge missed an edge");
                inDegree[target]++;
            }
        }

        for (int v = 0; v < n; v++)
        {
            Check(sut.Predecessors(v).Length == inDegree[v], "IncrementalTopologicalOrder in-degree disagreed");
            foreach (int source in sut.Predecessors(v))
                Check(oracle[source].Contains(v), "IncrementalTopologicalOrder predecessors disagreed");
        }
    }

    // The oracle is the adjacency map the type replaces. What is on trial is the compressed layout: every
    // answer is a slice of one shared array, so a build that misplaces an offset — by a duplicate collapsed,
    // an isolated vertex skipped, a scatter cursor not shifted back — returns some *other* vertex's
    // neighbours, which is a plausible-looking answer of the right shape rather than an obvious failure. The
    // generated shape therefore mixes duplicate edges, self-loops, isolated vertices and graphs declared
    // wider than their edges reach, and a third of the cases are acyclic so the topological order is checked
    // where it succeeds and not only where it reports a cycle.
    private static void CompressedGraphCase(Random rng)
    {
        int vertexCount = rng.Next(1, 90);
        int edgeCount = rng.Next(0, 260);

        // The choice is made once for the whole graph, not per edge: orienting only *some* edges forward
        // leaves the rest free to close a cycle, so a dense case would almost never reach a completed
        // topological order and that half of the check would go unexercised. One vertex is excluded because
        // the only edge it admits is a self-loop, which is a cycle — there is no acyclic graph to generate.
        bool acyclic = vertexCount >= 2 && rng.Next(0, 3) == 0;

        var edges = new GraphEdge[edgeCount];
        for (int i = 0; i < edgeCount; i++)
        {
            int a = rng.Next(vertexCount);
            int b = rng.Next(vertexCount);
            if (!acyclic)
            {
                edges[i] = new GraphEdge(a, b);
                continue;
            }

            // Equal endpoints would fall through as a self-loop and quietly make the "acyclic" case cyclic,
            // which is the failure this whole branch exists to avoid. Two or more vertices, so this ends.
            while (a == b)
                b = rng.Next(vertexCount);

            edges[i] = new GraphEdge(Math.Min(a, b), Math.Max(a, b));
        }

        var sut = new CompressedGraph(vertexCount, edges);

        // The oracle is the adjacency map a caller writes instead, with the same edge-set semantics.
        var oracle = new SortedSet<int>[vertexCount];
        for (int v = 0; v < vertexCount; v++)
            oracle[v] = new SortedSet<int>();

        foreach (GraphEdge edge in edges)
            oracle[edge.Source].Add(edge.Target);

        int distinct = 0;
        for (int v = 0; v < vertexCount; v++)
            distinct += oracle[v].Count;

        Check(sut.VertexCount == vertexCount, "CompressedGraph VertexCount disagreed");
        Check(sut.EdgeCount == distinct, "CompressedGraph EdgeCount disagreed");

        var flattened = new List<GraphEdge>();
        for (int v = 0; v < vertexCount; v++)
        {
            int[] targets = sut.Neighbors(v).ToArray();
            Check(targets.Length == sut.Degree(v), "CompressedGraph Degree disagreed with Neighbors");
            Check(targets.Length == oracle[v].Count, "CompressedGraph out-degree disagreed");

            int j = 0;
            foreach (int expected in oracle[v])
            {
                Check(targets[j] == expected, "CompressedGraph neighbours disagreed with the adjacency map");
                flattened.Add(new GraphEdge(v, expected));
                j++;
            }

            for (int t = 0; t < vertexCount; t++)
                Check(sut.ContainsEdge(v, t) == oracle[v].Contains(t), "CompressedGraph ContainsEdge disagreed");
        }

        // The indexer recovers the source by binary search, which is a different path over the same data.
        for (int i = 0; i < flattened.Count; i++)
            Check(sut[i] == flattened[i], "CompressedGraph indexer disagreed with the adjacency order");

        // The transpose must hold exactly the reversed edge set.
        CompressedGraph reversed = sut.Reverse();
        Check(reversed.EdgeCount == sut.EdgeCount, "CompressedGraph transpose lost edges");
        foreach (GraphEdge edge in flattened)
            Check(reversed.ContainsEdge(edge.Target, edge.Source), "CompressedGraph transpose dropped an edge");

        for (int v = 0; v < vertexCount; v++)
        {
            foreach (int t in reversed.Neighbors(v).ToArray())
                Check(oracle[t].Contains(v), "CompressedGraph transpose invented an edge");
        }

        int source = rng.Next(vertexCount);
        var order = new int[vertexCount];
        int reached = sut.CopyBreadthFirstOrder(source, order);
        Check(reached >= 1 && order[0] == source, "CompressedGraph traversal did not start at the source");

        var seen = new bool[vertexCount];
        for (int i = 0; i < reached; i++)
        {
            Check(!seen[order[i]], "CompressedGraph traversal visited a vertex twice");
            seen[order[i]] = true;
        }

        // Every visited vertex past the source must be a target of one visited earlier, and no unvisited
        // vertex may hang off a visited one — together that is exactly "the reachable set".
        for (int i = 0; i < reached; i++)
        {
            foreach (int t in sut.Neighbors(order[i]).ToArray())
                Check(seen[t], "CompressedGraph traversal missed a reachable vertex");
        }

        Check(sut.GetBreadthFirstOrder(source).Length == reached, "CompressedGraph traversal tiers disagreed");

        if (sut.TryGetTopologicalOrder(out int[] topological))
        {
            Check(topological.Length == vertexCount, "CompressedGraph topological order is the wrong length");

            var position = new int[vertexCount];
            var present = new bool[vertexCount];
            for (int i = 0; i < topological.Length; i++)
            {
                Check(!present[topological[i]], "CompressedGraph topological order repeated a vertex");
                present[topological[i]] = true;
                position[topological[i]] = i;
            }

            foreach (GraphEdge edge in flattened)
                Check(position[edge.Source] < position[edge.Target], "CompressedGraph topological order violated an edge");
        }
        else
        {
            // A rejection has to be justified: peeling zero-in-degree vertices must leave something behind.
            Check(HasCycle(oracle, vertexCount), "CompressedGraph reported a cycle in an acyclic graph");
        }
    }

    private static bool HasCycle(SortedSet<int>[] oracle, int vertexCount)
    {
        var state = new byte[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            if (state[v] == 0 && HasCycleFrom(oracle, state, v))
                return true;
        }

        return false;
    }

    private static bool HasCycleFrom(SortedSet<int>[] oracle, byte[] state, int vertex)
    {
        state[vertex] = 1;
        foreach (int target in oracle[vertex])
        {
            if (state[target] == 1)
                return true;

            if (state[target] == 0 && HasCycleFrom(oracle, state, target))
                return true;
        }

        state[vertex] = 2;
        return false;
    }

    // ---- suffix array --------------------------------------------------------

    // SuffixArray against the naive answers: the suffixes sorted as strings, the longest common prefixes
    // measured character by character, and every query resolved by comparing the pattern at every position.
    //
    // The alphabet is deliberately tiny. Prefix doubling reaches its answer through log n rounds of counting
    // sort over the previous round's ranks, and the way that goes wrong is not a crash but a plausible order
    // with a handful of suffixes one position out — which only shows up when suffixes agree for long stretches
    // and part late. A two- or three-letter alphabet makes that the common case rather than a rarity.
    private static void SuffixArrayCase(Random rng)
    {
        int length = rng.Next(0, 200);
        int alphabet = rng.Next(1, 5);

        var text = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            text.Append((char)('a' + rng.Next(alphabet)));

        string source = text.ToString();
        var sut = new SuffixArray(source);

        Check(sut.Length == length, "SuffixArray Length disagreed with the text");
        Check(sut.Text.ToString() == source, "SuffixArray did not hold the text it was given");

        int[] expectedOrder = [.. Enumerable.Range(0, length).OrderBy(start => source[start..], StringComparer.Ordinal)];
        for (int rank = 0; rank < length; rank++)
            Check(sut[rank] == expectedOrder[rank], "SuffixArray order disagreed with the sorted suffixes");

        for (int rank = 1; rank < length; rank++)
        {
            int shared = CommonPrefixLength(source, expectedOrder[rank - 1], expectedOrder[rank]);
            Check(sut.LongestCommonPrefixes[rank] == shared, "SuffixArray LCP disagreed with a direct comparison");
        }

        Check(length == 0 || sut.LongestCommonPrefixes[0] == 0, "SuffixArray LCP did not start at zero");

        // Substrings of the text (present at whatever frequency they occur), plus one that cannot be there.
        for (int probe = 0; probe < 12; probe++)
        {
            string pattern;
            if (length == 0 || rng.Next(0, 4) == 0)
            {
                pattern = probe % 2 == 0 ? string.Empty : "#";
            }
            else
            {
                int start = rng.Next(length);
                pattern = source.Substring(start, Math.Min(rng.Next(1, 7), length - start));
            }

            int[] expected = NaiveOccurrences(source, pattern);

            Check(sut.CountOccurrences(pattern) == expected.Length, "SuffixArray CountOccurrences disagreed");
            Check(sut.Contains(pattern) == expected.Length > 0, "SuffixArray Contains disagreed");
            Check(sut.IndexOf(pattern) == (expected.Length > 0 ? expected[0] : -1), "SuffixArray IndexOf disagreed");

            int[] positions = sut.GetOccurrences(pattern);
            Check(positions.Length == expected.Length, "SuffixArray GetOccurrences returned the wrong count");
            for (int i = 0; i < expected.Length; i++)
                Check(positions[i] == expected[i], "SuffixArray GetOccurrences disagreed on a position");

            bool any = sut.TryGetOccurrences(pattern, out ReadOnlySpan<int> slice);
            Check(any == expected.Length > 0, "SuffixArray TryGetOccurrences disagreed on presence");
            Check(slice.Length == expected.Length, "SuffixArray TryGetOccurrences returned the wrong width");

            var copied = new int[expected.Length];
            Check(sut.CopyOccurrences(pattern, copied) == expected.Length, "SuffixArray CopyOccurrences disagreed");
            for (int i = 0; i < expected.Length; i++)
                Check(copied[i] == expected[i], "SuffixArray CopyOccurrences disagreed on a position");
        }

        // The longest repeat, against the quadratic answer it exists to avoid.
        int longest = 0;
        for (int a = 0; a < length; a++)
        {
            for (int b = a + 1; b < length; b++)
                longest = Math.Max(longest, CommonPrefixLength(source, a, b));
        }

        bool repeated = sut.TryGetLongestRepeatedSubstring(out int repeatStart, out int repeatLength);
        Check(repeated == longest > 0, "SuffixArray TryGetLongestRepeatedSubstring disagreed on presence");
        Check(repeatLength == longest, "SuffixArray longest repeat disagreed on length");
        Check(!repeated || sut.CountOccurrences(source.AsSpan(repeatStart, repeatLength)) >= 2,
            "SuffixArray longest repeat does not actually repeat");
    }

    // ---- aho-corasick --------------------------------------------------------

    // AhoCorasick against the loop it replaces: every pattern tested at every position, then ordered the way
    // the automaton documents — ascending end position, longest first among matches ending together.
    //
    // The alphabet is deliberately tiny and the patterns deliberately short, for the reason the failure links
    // exist. An automaton whose links are wrong still finds every pattern that begins where the scan happens to
    // be at the root; what it loses is the patterns that begin *inside* a partial match of another one. Over a
    // wide alphabet that case barely arises, and a run of a million iterations would agree with the oracle
    // while the automaton was broken. Over {a, b, c} nearly every pattern is a suffix of some prefix of
    // another, so the case is the norm rather than the exception.
    private static void AhoCorasickCase(Random rng)
    {
        int alphabet = rng.Next(1, 4);
        int patternCount = rng.Next(0, 12);

        var patterns = new string[patternCount];
        for (int i = 0; i < patternCount; i++)
        {
            int length = rng.Next(1, 7);
            var pattern = new StringBuilder(length);
            for (int c = 0; c < length; c++)
                pattern.Append((char)('a' + rng.Next(alphabet)));

            patterns[i] = pattern.ToString();
        }

        int textLength = rng.Next(0, 200);
        var text = new StringBuilder(textLength);
        for (int i = 0; i < textLength; i++)
            text.Append((char)('a' + rng.Next(alphabet)));

        string source = text.ToString();
        var sut = new AhoCorasick(patterns);

        string[] distinct = [.. patterns.Distinct(StringComparer.Ordinal)];
        Check(sut.Count == distinct.Length, "AhoCorasick did not collapse the duplicate patterns");
        for (int id = 0; id < distinct.Length; id++)
            Check(sut[id] == distinct[id], "AhoCorasick did not keep the pattern ids in first-appearance order");

        var expected = new List<PatternMatch>();
        for (int id = 0; id < distinct.Length; id++)
        {
            foreach (int position in NaiveOccurrences(source, distinct[id]))
                expected.Add(new PatternMatch(id, position, distinct[id].Length));
        }

        PatternMatch[] oracle = [.. expected.OrderBy(match => match.End).ThenByDescending(match => match.Length)];
        PatternMatch[] found = sut.FindAll(source);

        Check(found.Length == oracle.Length, "AhoCorasick FindAll returned the wrong number of matches");
        for (int i = 0; i < oracle.Length; i++)
            Check(found[i] == oracle[i], "AhoCorasick FindAll disagreed on a match");

        Check(sut.CountMatches(source) == oracle.Length, "AhoCorasick CountMatches disagreed");
        Check(sut.ContainsAny(source) == oracle.Length > 0, "AhoCorasick ContainsAny disagreed");

        bool any = sut.TryFindFirst(source, out PatternMatch first);
        Check(any == oracle.Length > 0, "AhoCorasick TryFindFirst disagreed on presence");
        Check(!any || first == oracle[0], "AhoCorasick TryFindFirst did not return the first match in order");

        var copied = new PatternMatch[oracle.Length];
        Check(sut.CopyMatches(source, copied) == oracle.Length, "AhoCorasick CopyMatches disagreed on the count");
        for (int i = 0; i < oracle.Length; i++)
            Check(copied[i] == oracle[i], "AhoCorasick CopyMatches disagreed on a match");

        // Every reported range has to actually hold its pattern, which the comparison above would miss if the
        // oracle and the automaton agreed on a wrong length.
        foreach (PatternMatch match in found)
        {
            Check(match.Length == sut[match.PatternId].Length, "AhoCorasick reported a match of the wrong length");
            Check(string.CompareOrdinal(source, match.Start, sut[match.PatternId], 0, match.Length) == 0,
                "AhoCorasick reported a match over text that does not hold the pattern");
        }
    }

    private static int[] NaiveOccurrences(string text, string pattern)
    {
        var found = new List<int>();
        if (pattern.Length == 0)
        {
            for (int position = 0; position < text.Length; position++)
                found.Add(position);

            return [.. found];
        }

        for (int position = 0; position + pattern.Length <= text.Length; position++)
        {
            if (string.CompareOrdinal(text, position, pattern, 0, pattern.Length) == 0)
                found.Add(position);
        }

        return [.. found];
    }

    private static int CommonPrefixLength(string text, int first, int second)
    {
        int matched = 0;
        while (first + matched < text.Length && second + matched < text.Length &&
               text[first + matched] == text[second + matched])
        {
            matched++;
        }

        return matched;
    }

    // ---- edit-distance index -------------------------------------------------

    // EditDistanceIndex against the scan it replaces: the full, unbounded Levenshtein distance to every word,
    // then filtered and ordered the way the index documents — ascending distance, then ascending id — with the
    // nearest word the first entry of that order.
    //
    // The alphabet is tiny and the words short for the same reason as AhoCorasick's: what the index can get
    // wrong is a word it never names as a candidate, and that happens when the deletion walk skips a subset of
    // positions or a lookup misses part of a hash's postings. Over {a, b, c} nearly every word is within a few
    // edits of nearly every query, repeated letters make variants coincide (which the build's deduplication
    // has to survive), and the empty word and the empty query both arise. Every distance from 0 to the index's
    // MaxDistance is asked of every query, because asking for fewer deletions than were indexed is a separate
    // exactness argument from asking for all of them.
    private static void EditDistanceIndexCase(Random rng)
    {
        int alphabet = rng.Next(1, 4);
        int wordCount = rng.Next(0, 16);
        int maxDistance = rng.Next(0, 4);

        var words = new string[wordCount];
        for (int i = 0; i < wordCount; i++)
            words[i] = RandomWord(rng, alphabet, rng.Next(0, 8));

        var sut = new EditDistanceIndex(words, maxDistance);

        string[] distinct = [.. words.Distinct(StringComparer.Ordinal)];
        Check(sut.Count == distinct.Length, "EditDistanceIndex did not collapse the duplicate words");
        Check(sut.MaxDistance == maxDistance, "EditDistanceIndex reported the wrong MaxDistance");
        for (int id = 0; id < distinct.Length; id++)
        {
            Check(sut[id] == distinct[id] && sut.Words[id] == distinct[id],
                "EditDistanceIndex did not keep the word ids in first-appearance order");
        }

        // Every word posts at least itself, and at most one posting per distinct deletion variant — fewer only
        // when two of its variants share a 32-bit hash.
        long variants = 0;
        foreach (string word in distinct)
            variants += DeletionVariants(word, maxDistance).Count;

        Check(sut.PostingCount >= distinct.Length && sut.PostingCount <= variants,
            "EditDistanceIndex PostingCount is outside what the deletion variants allow");

        int queryCount = rng.Next(1, 9);
        for (int q = 0; q < queryCount; q++)
        {
            // Half the queries are a word of the set with a few random edits, so near matches are the norm;
            // the rest are random strings, some of them longer than any word.
            string query = distinct.Length > 0 && rng.Next(2) == 0
                ? Perturb(rng, distinct[rng.Next(distinct.Length)], alphabet, rng.Next(0, 4))
                : RandomWord(rng, alphabet, rng.Next(0, 10));

            var distances = new int[distinct.Length];
            for (int id = 0; id < distinct.Length; id++)
                distances[id] = Levenshtein(query, distinct[id]);

            for (int d = 0; d <= maxDistance; d++)
            {
                FuzzyMatch[] oracle =
                [
                    .. Enumerable.Range(0, distinct.Length)
                        .Where(id => distances[id] <= d)
                        .Select(id => new FuzzyMatch(id, distances[id]))
                        .OrderBy(match => match.Distance)
                        .ThenBy(match => match.WordId),
                ];

                FuzzyMatch[] found = sut.FindWithin(query, d);
                Check(found.Length == oracle.Length, "EditDistanceIndex FindWithin returned the wrong number of matches");
                for (int i = 0; i < oracle.Length; i++)
                    Check(found[i] == oracle[i], "EditDistanceIndex FindWithin disagreed on a match or its order");

                Check(sut.CountWithin(query, d) == oracle.Length, "EditDistanceIndex CountWithin disagreed");
                Check(sut.ContainsWithin(query, d) == oracle.Length > 0, "EditDistanceIndex ContainsWithin disagreed");

                bool any = sut.TryFindNearest(query, d, out FuzzyMatch nearest);
                Check(any == oracle.Length > 0, "EditDistanceIndex TryFindNearest disagreed on presence");
                Check(any ? nearest == oracle[0] : nearest == default,
                    "EditDistanceIndex TryFindNearest did not return the closest, lowest-id word");

                // A buffer with room for only some of the matches, at an offset: the ones written must be the
                // closest, in order, and nothing outside the written range may be touched.
                int room = rng.Next(0, oracle.Length + 2);
                int offset = rng.Next(0, 3);
                var destination = new FuzzyMatch[offset + room + 1];
                var sentinel = new FuzzyMatch(-1, -1);
                Array.Fill(destination, sentinel);
                int written = sut.CopyWithin(query, d, destination, offset);
                Check(written == Math.Min(oracle.Length, room + 1),
                    "EditDistanceIndex CopyWithin wrote the wrong number of matches");
                for (int i = 0; i < offset; i++)
                    Check(destination[i] == sentinel, "EditDistanceIndex CopyWithin wrote before the destination index");
                for (int i = 0; i < written; i++)
                    Check(destination[offset + i] == oracle[i], "EditDistanceIndex CopyWithin did not write the closest matches in order");
                for (int i = offset + written; i < destination.Length; i++)
                    Check(destination[i] == sentinel, "EditDistanceIndex CopyWithin wrote past the matches it reported");
            }
        }
    }

    private static string RandomWord(Random rng, int alphabet, int length)
    {
        var word = new char[length];
        for (int i = 0; i < length; i++)
            word[i] = (char)('a' + rng.Next(alphabet));

        return new string(word);
    }

    // `edits` random insertions, deletions and substitutions, so the result is within `edits` of the source and
    // usually exactly that far.
    private static string Perturb(Random rng, string source, int alphabet, int edits)
    {
        var text = new StringBuilder(source);
        for (int e = 0; e < edits; e++)
        {
            int kind = text.Length == 0 ? 0 : rng.Next(3);
            char letter = (char)('a' + rng.Next(alphabet));
            switch (kind)
            {
                case 0:
                    text.Insert(rng.Next(text.Length + 1), letter);
                    break;
                case 1:
                    text.Remove(rng.Next(text.Length), 1);
                    break;
                default:
                    text[rng.Next(text.Length)] = letter;
                    break;
            }
        }

        return text.ToString();
    }

    // The textbook full-table Levenshtein distance, with no bound, no early exit and no prefix stripping — the
    // independent answer the index's bounded verifier is checked against.
    private static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
            previous[j] = j;

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    // Every distinct string reachable from `word` by deleting at most `deletions` characters, the word included.
    private static HashSet<string> DeletionVariants(string word, int deletions)
    {
        var all = new HashSet<string>(StringComparer.Ordinal) { word };
        var frontier = new List<string> { word };
        for (int level = 0; level < deletions; level++)
        {
            var next = new List<string>();
            foreach (string current in frontier)
            {
                for (int position = 0; position < current.Length; position++)
                {
                    string child = current.Remove(position, 1);
                    if (all.Add(child))
                        next.Add(child);
                }
            }

            frontier = next;
        }

        return all;
    }

    // ---- rope ----------------------------------------------------------------

    // Rope against the string it models. Its state is path-dependent in a way a fixture cannot reach: a
    // rebalance, a leaf split, or the amortized defragmenting rebuild goes wrong for a particular *history*
    // of edits, not for a particular content, and the wrong answer surfaces many operations later as a
    // character read from the wrong leaf. The B-trees and RankedSet restructure under mutation too; what is
    // specific to a rope is that the restructuring moves *characters between leaves*, so a misplaced boundary
    // silently changes the text rather than the order of keys that remain individually intact.
    //
    // The oracle is a plain string rebuilt after every step — quadratic, and deliberately so, because it
    // shares no code with the rope and has no state of its own to get wrong. Chunk sizes are drawn small
    // (MinChunkSize upwards) so that a case of a couple of hundred characters builds a tree several levels
    // deep and every edit lands near a leaf boundary; at the shipped 512-character default the same case
    // would never leave the root leaf.
    //
    // Split and AppendAndClear have no StringBuilder counterpart and are modelled as a slice and a
    // concatenation. They are the pair that rewires the tree wholesale rather than one path through it, and
    // the joined rope is kept as the case's subject afterwards so a later edit runs over a tree built by a
    // join rather than by insertion.
    private static void RopeCase(Random rng)
    {
        int chunkSize = rng.Next(Rope.MinChunkSize, Rope.MinChunkSize + 25);
        var sut = new Rope(chunkSize);
        string oracle = string.Empty;

        int operations = OpCount(rng);
        for (int op = 0; op < operations; op++)
        {
            // Every index is drawn over the whole valid range including both ends, and every length may be
            // zero, because the boundary arithmetic is where an off-by-one lands. Three of those boundaries
            // are documented no-ops — an empty insert, a zero-length remove, and Split(Length) — and the
            // others are the extreme cases rather than no-ops: an insert at Length appends, and Split(0)
            // moves the whole rope into the returned tail and leaves an empty one behind. This target does
            // not hold an
            // enumerator across an operation, so the *other* half of the no-op contract — that a Clear or a
            // TrimExcess which changes nothing must not bump the version and tear down live enumerators —
            // is not observable here; RopeEnumerationTests and ClearNoOpVersionTests pin that.
            int index = rng.Next(0, oracle.Length + 1);

            switch (rng.Next(0, 100))
            {
                case < 26:
                {
                    string text = RopeText(rng, chunkSize);
                    sut.Insert(index, text);
                    oracle = oracle.Insert(index, text);
                    break;
                }
                case < 40:
                {
                    char value = RopeChar(rng);
                    sut.Insert(index, value);
                    oracle = oracle.Insert(index, value.ToString());
                    break;
                }
                case < 54:
                {
                    string text = RopeText(rng, chunkSize);
                    sut.Append(text);
                    oracle += text;
                    break;
                }
                case < 78:
                {
                    // Bounded to a window rather than drawn over the whole tail: a remove that can take
                    // everything after `index` truncates instead of editing, and a case whose length keeps
                    // collapsing never builds a tree more than a level or two deep — which is the whole
                    // reason to fuzz this type. The window still spans the chunk size, so a remove can span
                    // several whole leaves and force a merge.
                    int count = rng.Next(0, Math.Min(oracle.Length - index, chunkSize * 3) + 1);
                    sut.Remove(index, count);
                    oracle = oracle.Remove(index, count);
                    break;
                }
                case < 84:
                {
                    // A split leaves the head behind and hands back the tail; rejoining them has to restore
                    // exactly the text that was there, so the pair is checked as a round trip before the tail
                    // is either dropped or put back.
                    Rope tail = sut.Split(index);
                    Check(tail.ToString() == oracle[index..], $"Split({index}) tail");
                    Check(sut.ToString() == oracle[..index], $"Split({index}) head");
                    Check(tail.ChunkSize == chunkSize, "Split did not carry the chunk size across");

                    // Both halves, here rather than at the bottom of the loop. A split rebalances two trees
                    // and the loop's guard only ever sees `sut` — so an over-deep tail that is dropped below,
                    // or rejoined into a tree the join then rebalances, would never be inspected at all.
                    Check(sut.Depth <= RopeMaxDepth, $"Split({index}) left an over-deep head");
                    Check(tail.Depth <= RopeMaxDepth, $"Split({index}) produced an over-deep tail");

                    // Rejoining is the common case for the same reason the remove above is bounded: dropping
                    // the tail truncates, and a case that keeps truncating never gets deep.
                    if (rng.Next(0, 4) != 0)
                    {
                        sut.AppendAndClear(tail);
                        Check(tail.Length == 0, "AppendAndClear left the source non-empty");
                    }
                    else
                    {
                        oracle = oracle[..index];
                    }

                    break;
                }
                case < 90:
                {
                    // A join whose source was built independently, so the adopted leaves are not ones this
                    // tree ever laid out — the case the equal-chunk-size rule exists to make safe.
                    string text = RopeText(rng, chunkSize);
                    var source = new Rope(text, chunkSize);
                    Check(source.Depth <= RopeMaxDepth, "the bulk constructor built an over-deep rope");
                    sut.AppendAndClear(source);
                    oracle += text;
                    Check(source.Length == 0, "AppendAndClear left the source non-empty");
                    break;
                }
                case < 98:
                    // Forces the defragmenting rebuild mid-session rather than only at the amortized
                    // threshold, so a later edit runs over a tree the rebuild laid out.
                    sut.TrimExcess();
                    break;
                default:
                    sut.Clear();
                    oracle = string.Empty;
                    break;
            }

            // The depth bound goes first, before any read that walks a LeafCursor. The cursor holds its
            // root-to-leaf path in a fixed-size inline array with no runtime guard, so on a tree one level
            // too deep it writes past the buffer rather than throwing — and a guard that runs after the
            // traversal it protects is not a guard. IndexOf below and the enumerators at the end both go
            // through the cursor; ToString (CopyRange) and the indexer (FindLeaf) do not.
            Check(sut.Depth <= RopeMaxDepth, $"Depth {sut.Depth} exceeded the enumerators' path buffer");

            // Content is then reconciled every step, not only at the end. Checking length alone would let a
            // same-length divergence — a rotation that swaps two leaves, a split that copies the right
            // characters to the wrong offset — survive until a later Clear or a dropped split tail erased it,
            // and the case would pass with the bug still in the tree. This costs an O(n) comparison per
            // operation, which the string oracle is already paying to rebuild itself.
            Check(sut.Length == oracle.Length, $"Length {sut.Length} != {oracle.Length}");
            Check(sut.ToString() == oracle, $"content diverged after operation {op}");

            // ToString walks the tree through CopyRange; the indexer descends through FindLeaf and IndexOf
            // through LeafCursor.Seek. Three independent traversals, so a bug in either cursor is invisible
            // to the content check above — and, like a content divergence, would be erased by a later Clear
            // or dropped split tail if it were only checked once the run finished. Both ends plus one
            // generated interior position keep this O(log n) per step; the exhaustive sweep still runs at
            // the end.
            if (oracle.Length > 0)
            {
                int probe = rng.Next(0, oracle.Length);
                Check(sut[0] == oracle[0], $"[0] diverged after operation {op}");
                Check(sut[oracle.Length - 1] == oracle[^1], $"[^1] diverged after operation {op}");
                Check(sut[probe] == oracle[probe], $"[{probe}] diverged after operation {op}");

                char sought = RopeChar(rng);
                Check(sut.IndexOf(sought, probe) == oracle.IndexOf(sought, probe),
                    $"IndexOf({sought}, {probe}) diverged after operation {op}");
            }
        }

        Check(sut.ToString() == oracle, "ToString diverged from the model");

        // Two independent descents plus the cursor, over the same tree. The indexer goes through FindLeaf and
        // ToString through CopyRange, so those two really are separate; the character enumerator and
        // GetChunks both drive a LeafCursor, so they share a traversal and a cursor-ordering bug would move
        // them together. They are still worth checking separately — they differ in what they hand back, and
        // GetChunks exposes the leaf buffers directly — but not as three independent votes.
        for (int i = 0; i < oracle.Length; i++)
            Check(sut[i] == oracle[i], $"[{i}]");

        CheckSameSequence(sut.Select(c => (int)c), oracle.Select(c => (int)c), "enumeration");

        var chunked = new StringBuilder(oracle.Length);
        foreach (ReadOnlySpan<char> chunk in sut.GetChunks())
        {
            Check(chunk.Length > 0, "GetChunks yielded an empty chunk");
            Check(chunk.Length <= chunkSize, "GetChunks yielded a chunk wider than the chunk size");
            chunked.Append(chunk);
        }

        Check(chunked.ToString() == oracle, "GetChunks diverged from the model");

        // Sampled rather than exhaustive: IndexOf is O(n) per call, so checking every start would make the
        // case quadratic in a length a long run lets reach thousands, and cost the soak the case rate that
        // is the whole point of it. Both ends are always included, since those are the boundary cases.
        int stride = (oracle.Length / 16) + 1;
        for (int start = 0; start <= oracle.Length; start += stride)
        {
            char value = RopeChar(rng);
            Check(sut.IndexOf(value, start) == oracle.IndexOf(value, start), $"IndexOf({value}, {start})");
        }

        Check(sut.IndexOf(RopeChar(rng), oracle.Length) == -1, "IndexOf past the last character");

        if (oracle.Length > 0)
        {
            int index = rng.Next(0, oracle.Length);
            int count = rng.Next(0, oracle.Length - index + 1);
            Check(sut.ToString(index, count) == oracle.Substring(index, count), $"ToString({index}, {count})");

            var copied = new char[count];
            sut.CopyTo(index, copied, count);
            Check(copied.AsSpan().SequenceEqual(oracle.AsSpan(index, count)), $"CopyTo({index}, {count})");
        }
    }

    // Matches Rope's own MaxDepth, which is private: the deepest an AVL tree of leaves can be inside an
    // int-length document, with headroom. A case that trips this has found a rebalance bug, not a deep rope.
    private const int RopeMaxDepth = 48;

    // A three-letter alphabet, for the same reason the text structures above use one: it makes long runs of
    // equal characters the norm, so IndexOf and the leaf-boundary arithmetic are exercised where a wide
    // alphabet would make every position distinguishable.
    private static char RopeChar(Random rng) => (char)('a' + rng.Next(3));

    private static string RopeText(Random rng, int chunkSize)
    {
        // Spanning the chunk size on both sides is the point: a shorter insert fits inside one leaf, an insert
        // of exactly the chunk size fills one, and a longer one has to be laid out across several.
        int length = rng.Next(0, (chunkSize * 2) + 1);
        var text = new StringBuilder(length);
        for (int i = 0; i < length; i++)
            text.Append(RopeChar(rng));

        return text.ToString();
    }

    // ---- positional B+ tree list --------------------------------------------

    // BTreeList against the List<int> it replaces. Like the rope, its state is path-dependent: a leaf split
    // that puts its cut in the wrong place, a borrow that moves elements but not the parent's count, or a merge
    // that drops the leaf chain link all leave every element individually intact and surface many edits later
    // as a read from the wrong position. So every edit is followed by reads around the position it touched,
    // and the whole sequence is reconciled through all three read paths (indexer descent, leaf-chain
    // enumeration, ToArray / CopyTo) on a schedule and at the end.
    //
    // Positions are skewed to both ends, because the split point follows the edit (an append keeps the left
    // leaf three quarters full, a prepend keeps the right one so) and the first and last leaves are where a
    // borrow has only one neighbour to take from. One case in eight starts large enough to need a third level
    // — more than 64 leaves of 128 — built either bottom-up by the bulk constructor, by Add, or by prepending,
    // and then edits it; the rest start small and run long, so splits, borrows, merges and root collapses all
    // happen near the root where they are cheapest to reach.
    private static void BTreeListCase(Random rng)
    {
        bool large = rng.Next(0, 8) == 0;
        int initial = large ? rng.Next(8200, 20_001) : rng.Next(0, 600);
        var oracle = new List<int>(initial);
        for (int i = 0; i < initial; i++)
            oracle.Add(Value(rng));

        BTreeList<int> sut;
        switch (rng.Next(0, 3))
        {
            case 0:
                sut = new BTreeList<int>(oracle);
                break;
            case 1:
                sut = new BTreeList<int>();
                foreach (int value in oracle)
                    sut.Add(value);
                break;
            default:
                sut = new BTreeList<int>();
                for (int i = oracle.Count - 1; i >= 0; i--)
                    sut.Insert(0, oracle[i]);
                break;
        }

        // More than 64 leaves of at most 128 elements cannot fit under one internal node.
        if (large)
            Check(sut.Depth >= 3, $"BTreeList of {initial} built only {sut.Depth} levels");
        CheckBTreeList(sut, oracle, "BTreeList build");

        int operations = large ? rng.Next(0, 500) : rng.Next(0, 1500);
        int fullCheckEvery = large ? 125 : 40;

        for (int op = 0; op < operations; op++)
        {
            int touched;
            switch (rng.Next(0, 100))
            {
                case < 30:
                {
                    int index = BTreeListPosition(rng, oracle.Count + 1);
                    int value = Value(rng);
                    sut.Insert(index, value);
                    oracle.Insert(index, value);
                    touched = index;
                    break;
                }
                case < 40:
                {
                    int value = Value(rng);
                    sut.Add(value);
                    oracle.Add(value);
                    touched = oracle.Count - 1;
                    break;
                }
                case < 70:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int index = BTreeListPosition(rng, oracle.Count);
                    sut.RemoveAt(index);
                    oracle.RemoveAt(index);
                    touched = index;
                    break;
                }
                case < 82:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int index = BTreeListPosition(rng, oracle.Count);
                    int value = Value(rng);
                    sut[index] = value;
                    oracle[index] = value;
                    touched = index;
                    break;
                }
                case < 90:
                {
                    // A value drawn from the element domain, so most removes hit and some miss; both remove the
                    // first occurrence, so the oracle's IndexOf is also the position the tree edited.
                    int value = Value(rng);
                    touched = oracle.IndexOf(value);
                    Check(sut.IndexOf(value) == touched, $"BTreeList IndexOf({value}) disagreed");
                    Check(sut.Contains(value) == (touched >= 0), $"BTreeList Contains({value}) disagreed");
                    Check(sut.Remove(value) == oracle.Remove(value), $"BTreeList Remove({value}) disagreed");
                    if (touched < 0)
                        touched = 0;
                    break;
                }
                case < 99:
                {
                    // Enumerator invalidation: an in-place set must leave a live enumerator usable, and a
                    // structural edit must tear it down — the one rule this type deliberately does not share
                    // with List<T>, so it cannot be checked against the oracle and is checked directly.
                    var enumerator = sut.GetEnumerator();
                    if (oracle.Count > 0)
                    {
                        int index = BTreeListPosition(rng, oracle.Count);
                        sut[index] = oracle[index];
                        Check(enumerator.MoveNext() && enumerator.Current == oracle[0], "BTreeList set invalidated an enumerator");
                    }
                    int value = Value(rng);
                    sut.Add(value);
                    oracle.Add(value);
                    bool threw = false;
                    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
                    Check(threw, "BTreeList Add did not invalidate an enumerator");
                    touched = oracle.Count - 1;
                    break;
                }
                default:
                {
                    // Rare in a large case so the third level survives long enough to be edited.
                    if (!large || rng.Next(0, 4) == 0)
                    {
                        sut.Clear();
                        oracle.Clear();
                    }
                    touched = 0;
                    break;
                }
            }

            Check(sut.Count == oracle.Count, $"BTreeList count diverged after op {op}");
            for (int i = Math.Max(0, touched - 2); i < Math.Min(oracle.Count, touched + 3); i++)
                Check(sut[i] == oracle[i], $"BTreeList indexer diverged at {i} next to an edit at {touched}");
            if (oracle.Count > 0)
            {
                Check(sut[0] == oracle[0] && sut[^1] == oracle[^1], "BTreeList ends diverged");
                int probe = rng.Next(0, oracle.Count);
                Check(sut[probe] == oracle[probe], $"BTreeList indexer diverged at {probe}");
            }

            if (op % fullCheckEvery == fullCheckEvery - 1)
                CheckBTreeList(sut, oracle, $"BTreeList after op {op}");
        }

        CheckBTreeList(sut, oracle, "BTreeList final");
        CheckBTreeList(new BTreeList<int>(sut), oracle, "BTreeList rebuilt from itself");
    }

    // Two thirds of positions land within a few slots of either end — the first and last leaves, and the
    // append / prepend split rule — and the rest are uniform. `bound` is exclusive.
    private static int BTreeListPosition(Random rng, int bound) => rng.Next(0, 3) switch
    {
        0 => rng.Next(0, Math.Min(bound, 4)),
        1 => bound - 1 - rng.Next(0, Math.Min(bound, 4)),
        _ => rng.Next(0, bound),
    };

    // Reconciles the indexer, the enumerator and both bulk copies, then checks the depth against the fewest
    // elements a tree that deep can hold: every non-root node is at least a quarter full (32 of 128 in a leaf,
    // 16 of 64 children in an internal node) and a root above a leaf has at least two children. A tree deeper
    // than its count allows means a merge or root collapse was skipped.
    private static void CheckBTreeList(BTreeList<int> actual, List<int> expected, string label)
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");

        for (int i = 0; i < expected.Count; i++)
            Check(actual[i] == expected[i], $"{label} indexer diverged at {i}");

        int position = 0;
        foreach (int value in actual)
        {
            Check(position < expected.Count && value == expected[position], $"{label} enumeration diverged at {position}");
            position++;
        }
        Check(position == expected.Count, $"{label} enumeration length diverged");

        Check(actual.ToArray().AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(expected)), $"{label} ToArray diverged");

        var copy = new int[expected.Count + 2];
        actual.CopyTo(copy, 1);
        Check(copy.AsSpan(1, expected.Count).SequenceEqual(CollectionsMarshal.AsSpan(expected)) && copy[0] == 0 && copy[^1] == 0,
            $"{label} CopyTo diverged");

        long minimum = 0;
        if (actual.Depth >= 2)
        {
            minimum = 2 * 32;
            for (int level = 3; level <= actual.Depth; level++)
                minimum *= 16;
        }
        Check(expected.Count >= minimum, $"{label} is {actual.Depth} levels deep at only {expected.Count} elements");
    }

    // ---- compressed time series ---------------------------------------------

    // CompressedTimeSeries against the List<(long, double)> it compresses. Its correctness lives in the encoding:
    // every delta-of-delta bucket, every value storage mode (unchanged, verbatim, erased at a decimal-place count,
    // and the transitions between them), the XOR window being reused or replaced, and the block boundaries
    // where the encoder resets. So the value stream mixes integers, short decimals at several scales, raw random
    // bits (NaNs, infinities, subnormals) and repeats; the timestamp stream mixes regular intervals, jitter at
    // each bucket's scale, repeats and the occasional jump across the long range; and the block size is drawn
    // small enough that most cases cross many boundaries. Appends are interleaved with full and range
    // enumerations, Clear (refilling from an arbitrary timestamp), and TrimExcess.
    private static void CompressedTimeSeriesCase(Random rng)
    {
        int pointsPerBlock = rng.Next(0, 4) == 0 ? CompressedTimeSeries.DefaultPointsPerBlock : rng.Next(1, 40);
        var sut = new CompressedTimeSeries(pointsPerBlock);
        var oracle = new List<(long Timestamp, double Value)>();
        long timestamp = rng.NextInt64(long.MinValue / 2, long.MaxValue / 2);
        long interval = 1L << rng.Next(0, 34);
        double walk = Math.Round(rng.NextDouble() * 1000, rng.Next(0, 6));
        int operations = rng.Next(0, 3000);

        for (int op = 0; op < operations; op++)
        {
            switch (rng.Next(0, 1000))
            {
                case < 940:
                {
                    if (oracle.Count > 0)
                    {
                        long step = rng.Next(0, 10) switch
                        {
                            0 => 0,
                            1 => rng.NextInt64(0, 128),
                            2 => interval + rng.NextInt64(-2048, 2049),
                            3 => interval + rng.NextInt64(-(1L << 31), 1L << 31),
                            4 when rng.Next(0, 50) == 0 => rng.NextInt64(0, long.MaxValue),
                            _ => interval,
                        };
                        if (step < 0)
                            step = 0;
                        timestamp = timestamp > long.MaxValue - step ? long.MaxValue : timestamp + step; // step >= 0, so no overflow
                    }

                    double value = rng.Next(0, 10) switch
                    {
                        0 or 1 or 2 => walk,
                        3 or 4 => walk = Math.Round(walk + (rng.NextDouble() - 0.5), rng.Next(0, 4)),
                        5 => walk = Math.Round(walk + rng.Next(-5, 6), 0),
                        6 => Math.Round(rng.NextDouble() * Math.Pow(10, rng.Next(-8, 16)), rng.Next(0, 15)),
                        7 => BitConverter.Int64BitsToDouble(rng.NextInt64(long.MinValue, long.MaxValue)),
                        8 => rng.Next(0, 6) switch
                        {
                            0 => double.NaN,
                            1 => double.PositiveInfinity,
                            2 => double.Epsilon * rng.Next(1, 1000),
                            3 => -0.0,
                            4 => 0.0,
                            _ => double.MaxValue,
                        },
                        _ => -walk,
                    };

                    sut.Append(timestamp, value);
                    oracle.Add((timestamp, value));
                    break;
                }
                case < 960:
                {
                    if (oracle.Count == 0)
                        break;
                    long from = oracle[rng.Next(oracle.Count)].Timestamp + rng.Next(-1, 2);
                    long to = oracle[rng.Next(oracle.Count)].Timestamp + rng.Next(-1, 2);
                    if (rng.Next(0, 4) != 0 && from > to)
                        (from, to) = (to, from);
                    var expected = oracle.Where(p => p.Timestamp >= from && p.Timestamp <= to).ToList();
                    CheckTimeSeries(sut.GetRange(from, to).ToList(), expected, $"CompressedTimeSeries range [{from}, {to}]");
                    break;
                }
                case < 975:
                    CheckTimeSeries(sut.ToList(), oracle, "CompressedTimeSeries enumeration");
                    break;
                case < 990:
                    sut.TrimExcess();
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    timestamp = rng.NextInt64(long.MinValue / 2, long.MaxValue / 2);
                    break;
            }

            Check(sut.Count == oracle.Count, $"CompressedTimeSeries count {sut.Count} != {oracle.Count}");
        }

        CheckTimeSeries(sut.ToList(), oracle, "CompressedTimeSeries final");
        Check(sut.TryGetFirst(out TimeSeriesPoint first) == oracle.Count > 0, "CompressedTimeSeries TryGetFirst result");
        Check(sut.TryGetLast(out TimeSeriesPoint last) == oracle.Count > 0, "CompressedTimeSeries TryGetLast result");
        if (oracle.Count > 0)
        {
            CheckTimeSeries([first], [oracle[0]], "CompressedTimeSeries first");
            CheckTimeSeries([last], [oracle[^1]], "CompressedTimeSeries last");
        }
    }

    private static void CheckTimeSeries(List<TimeSeriesPoint> actual, List<(long Timestamp, double Value)> expected, string label)
    {
        Check(actual.Count == expected.Count, $"{label}: {actual.Count} points, expected {expected.Count}");
        for (int i = 0; i < expected.Count; i++)
        {
            Check(
                actual[i].Timestamp == expected[i].Timestamp
                    && BitConverter.DoubleToInt64Bits(actual[i].Value) == BitConverter.DoubleToInt64Bits(expected[i].Value),
                $"{label}: point {i} is {actual[i]}, expected ({expected[i].Timestamp}, {expected[i].Value})");
        }
    }

    // ---- segmented list -----------------------------------------------------

    // SegmentedList against the List<int> it replaces. Its correctness lives at the segment boundaries: an
    // Insert or RemoveAt carries one element across every boundary between the edit and the end, an Add past a
    // full segment opens the next one, the first segment doubles from 4 up to SegmentLength before a second
    // exists, and a Clear or a drain keeps segments that a later Add must reuse rather than reallocate. A
    // boundary carry that drops or duplicates one element leaves every other element intact, so every edit is
    // followed by reads around the position it touched and on both sides of the nearest boundary, and the
    // whole sequence is reconciled through the indexer, the enumerator, GetSegment, ToArray and CopyTo on a
    // schedule and at the end.
    //
    // One case in four starts across two to four segments of 16,384 ints, so the boundary carries are real;
    // the rest start small and run long, so the first segment's doubling and its hand-off to the second are
    // reached by Add. Positions are skewed to both ends and to segment boundaries.
    private static void SegmentedListCase(Random rng)
    {
        const int SegmentInts = 16_384;
        bool large = rng.Next(0, 4) == 0;
        int initial = large
            ? SegmentInts * rng.Next(1, 4) + rng.Next(-3, 4)
            : rng.Next(0, 600);
        var oracle = new List<int>(initial);
        for (int i = 0; i < initial; i++)
            oracle.Add(Value(rng));

        SegmentedList<int> sut;
        switch (rng.Next(0, 5))
        {
            case 0:
                sut = new SegmentedList<int>(oracle);
                break;
            case 1:
                sut = new SegmentedList<int>();
                foreach (int value in oracle)
                    sut.Add(value);
                break;
            case 2:
                // A lazy sequence takes the one-at-a-time AddRange path; a pre-sized list must still report it.
                sut = new SegmentedList<int>(rng.Next(0, initial + 2));
                sut.AddRange(oracle.Select(v => v));
                break;
            case 3:
                // Built from another segmented list, which copies segment by segment.
                sut = new SegmentedList<int>(new SegmentedList<int>(oracle.ToArray()));
                break;
            default:
                sut = new SegmentedList<int>();
                for (int i = oracle.Count - 1; i >= 0; i--)
                    sut.Insert(0, oracle[i]);
                break;
        }

        Check(sut.SegmentLength == SegmentInts, $"SegmentedList<int> segment length is {sut.SegmentLength}");
        CheckSegmentedList(sut, oracle, "SegmentedList build");

        int operations = large ? rng.Next(0, 300) : rng.Next(0, 1500);
        int fullCheckEvery = large ? 60 : 40;

        for (int op = 0; op < operations; op++)
        {
            int touched;
            switch (rng.Next(0, 100))
            {
                case < 22:
                {
                    int index = SegmentedListPosition(rng, oracle.Count + 1);
                    int value = Value(rng);
                    sut.Insert(index, value);
                    oracle.Insert(index, value);
                    touched = index;
                    break;
                }
                case < 42:
                {
                    int value = Value(rng);
                    sut.Add(value);
                    oracle.Add(value);
                    touched = oracle.Count - 1;
                    break;
                }
                case < 47:
                {
                    // AddRange from each source shape, including the list itself.
                    int length = rng.Next(0, large ? 20_000 : 80);
                    var batch = new int[length];
                    for (int i = 0; i < length; i++)
                        batch[i] = Value(rng);
                    touched = oracle.Count;
                    switch (rng.Next(0, 5))
                    {
                        case 0: sut.AddRange(batch); oracle.AddRange(batch); break;
                        case 1: sut.AddRange(new List<int>(batch)); oracle.AddRange(batch); break;
                        case 2: sut.AddRange(new SegmentedList<int>(batch)); oracle.AddRange(batch); break;
                        case 3: sut.AddRange(new HashSet<int>(batch)); oracle.AddRange(new HashSet<int>(batch)); break;
                        default:
                            if (oracle.Count <= 40_000)
                            {
                                sut.AddRange(sut);
                                oracle.AddRange(oracle.ToArray());
                            }
                            break;
                    }
                    break;
                }
                case < 69:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int index = SegmentedListPosition(rng, oracle.Count);
                    sut.RemoveAt(index);
                    oracle.RemoveAt(index);
                    touched = index;
                    break;
                }
                case < 79:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int index = SegmentedListPosition(rng, oracle.Count);
                    int value = Value(rng);
                    sut[index] = value;
                    oracle[index] = value;
                    touched = index;
                    break;
                }
                case < 86:
                {
                    // Most removes hit and some miss; both remove the first occurrence.
                    int value = Value(rng);
                    touched = oracle.IndexOf(value);
                    Check(sut.IndexOf(value) == touched, $"SegmentedList IndexOf({value}) disagreed");
                    Check(sut.Contains(value) == (touched >= 0), $"SegmentedList Contains({value}) disagreed");
                    Check(sut.Remove(value) == oracle.Remove(value), $"SegmentedList Remove({value}) disagreed");
                    if (touched < 0)
                        touched = 0;
                    break;
                }
                case < 92:
                {
                    // Capacity: EnsureCapacity must report at least what was asked and never lose elements;
                    // TrimExcess must keep every element and leave no more than one partly empty segment.
                    if (rng.Next(0, 2) == 0)
                    {
                        int want = oracle.Count + rng.Next(0, large ? 40_000 : 2_000);
                        int got = sut.EnsureCapacity(want);
                        Check(got >= want && got == sut.Capacity, $"SegmentedList EnsureCapacity({want}) returned {got}");
                    }
                    else
                    {
                        sut.TrimExcess();
                        int bound = oracle.Count <= SegmentInts ? oracle.Count : sut.SegmentCount * SegmentInts;
                        Check(sut.Capacity == bound, $"SegmentedList TrimExcess left capacity {sut.Capacity} at {oracle.Count}");
                    }
                    Check(sut.Capacity >= oracle.Count, "SegmentedList capacity fell below its count");
                    touched = oracle.Count == 0 ? 0 : oracle.Count - 1;
                    break;
                }
                case < 99:
                {
                    // Enumerator invalidation: an in-place set leaves a live enumerator usable and a structural
                    // edit tears it down — the rule this type deliberately does not share with List<T>.
                    var enumerator = sut.GetEnumerator();
                    if (oracle.Count > 0)
                    {
                        int index = SegmentedListPosition(rng, oracle.Count);
                        sut[index] = oracle[index];
                        Check(enumerator.MoveNext() && enumerator.Current == oracle[0], "SegmentedList set invalidated an enumerator");
                    }
                    int value = Value(rng);
                    sut.Add(value);
                    oracle.Add(value);
                    bool threw = false;
                    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
                    Check(threw, "SegmentedList Add did not invalidate an enumerator");
                    touched = oracle.Count - 1;
                    break;
                }
                default:
                {
                    // Clear keeps the allocated segments, which the Adds that follow must reuse.
                    int capacity = sut.Capacity;
                    sut.Clear();
                    oracle.Clear();
                    Check(sut.Capacity == capacity && sut.SegmentCount == 0, "SegmentedList Clear changed its capacity");
                    touched = 0;
                    break;
                }
            }

            Check(sut.Count == oracle.Count, $"SegmentedList count diverged after op {op}");
            for (int i = Math.Max(0, touched - 2); i < Math.Min(oracle.Count, touched + 3); i++)
                Check(sut[i] == oracle[i], $"SegmentedList indexer diverged at {i} next to an edit at {touched}");
            if (oracle.Count > 0)
            {
                Check(sut[0] == oracle[0] && sut[^1] == oracle[^1], "SegmentedList ends diverged");
                int boundary = (rng.Next(0, oracle.Count) / SegmentInts) * SegmentInts;
                for (int i = Math.Max(0, boundary - 1); i < Math.Min(oracle.Count, boundary + 1); i++)
                    Check(sut[i] == oracle[i], $"SegmentedList indexer diverged at {i} across a segment boundary");
                int probe = rng.Next(0, oracle.Count);
                Check(sut[probe] == oracle[probe], $"SegmentedList indexer diverged at {probe}");
            }

            if (op % fullCheckEvery == fullCheckEvery - 1)
                CheckSegmentedList(sut, oracle, $"SegmentedList after op {op}");
        }

        CheckSegmentedList(sut, oracle, "SegmentedList final");
        CheckSegmentedList(new SegmentedList<int>(sut), oracle, "SegmentedList rebuilt from itself");
    }

    // A third of positions land within a few slots of either end, a third within a few slots of a segment
    // boundary, and the rest are uniform. `bound` is exclusive.
    private static int SegmentedListPosition(Random rng, int bound) => rng.Next(0, 4) switch
    {
        0 => rng.Next(0, Math.Min(bound, 4)),
        1 => bound - 1 - rng.Next(0, Math.Min(bound, 4)),
        2 => Math.Clamp((rng.Next(0, bound) / 16_384) * 16_384 + rng.Next(-2, 3), 0, bound - 1),
        _ => rng.Next(0, bound),
    };

    // Reconciles the indexer, the enumerator, the segment spans and both bulk copies, then checks the segment
    // accounting: SegmentCount covers exactly Count, every segment but the last is full, and the capacity
    // holds at least Count.
    private static void CheckSegmentedList(SegmentedList<int> actual, List<int> expected, string label)
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");
        Check(actual.Capacity >= expected.Count, $"{label} capacity {actual.Capacity} below count {expected.Count}");

        for (int i = 0; i < expected.Count; i++)
            Check(actual[i] == expected[i], $"{label} indexer diverged at {i}");

        int position = 0;
        foreach (int value in actual)
        {
            Check(position < expected.Count && value == expected[position], $"{label} enumeration diverged at {position}");
            position++;
        }
        Check(position == expected.Count, $"{label} enumeration length diverged");

        int segmentLength = actual.SegmentLength;
        int segments = actual.SegmentCount;
        Check(segments == (expected.Count + segmentLength - 1) / segmentLength, $"{label} SegmentCount {segments} for {expected.Count}");
        int start = 0;
        for (int s = 0; s < segments; s++)
        {
            ReadOnlySpan<int> span = actual.GetSegment(s);
            Check(s == segments - 1 || span.Length == segmentLength, $"{label} segment {s} holds {span.Length}");
            Check(span.SequenceEqual(CollectionsMarshal.AsSpan(expected).Slice(start, span.Length)), $"{label} GetSegment({s}) diverged");
            start += span.Length;
        }
        Check(start == expected.Count, $"{label} segments cover {start} of {expected.Count}");

        Check(actual.ToArray().AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(expected)), $"{label} ToArray diverged");

        var copy = new int[expected.Count + 2];
        actual.CopyTo(copy, 1);
        Check(copy.AsSpan(1, expected.Count).SequenceEqual(CollectionsMarshal.AsSpan(expected)) && copy[0] == 0 && copy[^1] == 0,
            $"{label} CopyTo diverged");
    }

    // ---- gap buffer ----------------------------------------------------------

    // GapBuffer against the List<T> it replaces. Every element is in one of two runs either side of a movable
    // gap, so what is on trial is the bookkeeping that moves it: a gap move that copies one element too few, a
    // growth that reopens the gap at the wrong position, or a range removal that absorbs the wrong side all
    // leave the count right and surface as a read from the wrong slot. Positions are therefore skewed to sit
    // next to GapPosition (the O(1) cursor edits the type exists for, and the boundary the position mapping
    // pivots on), to both ends, and uniform; every edit is followed by reads around the position it touched,
    // and the whole sequence is reconciled through every read path — indexer, enumerator, ToArray, CopyTo and
    // the GetSpans halves — on a schedule and at the end.
    //
    // The documented GapPosition contract (an insert leaves the gap just after what it inserted, a removal
    // leaves it at the removed position, EnsureCapacity and TrimExcess keep it) is checked directly, since the
    // oracle has no gap. One case in four runs over strings, so the slot-clearing paths a reference type
    // takes are reached too; InsertRange is fed spans over the buffer's own storage, which the type promises
    // to handle.
    private static void GapBufferCase(Random rng)
    {
        if (rng.Next(0, 4) == 0)
            GapBufferRun(rng, static v => v.ToString());
        else
            GapBufferRun(rng, static v => v);
    }

    private static void GapBufferRun<T>(Random rng, Func<int, T> make)
    {
        var comparer = EqualityComparer<T>.Default;
        int initial = rng.Next(0, 8) == 0 ? rng.Next(600, 5_001) : rng.Next(0, 200);
        var oracle = new List<T>(initial);
        for (int i = 0; i < initial; i++)
            oracle.Add(make(Value(rng)));

        GapBuffer<T> sut;
        switch (rng.Next(0, 5))
        {
            case 0:
                sut = new GapBuffer<T>(oracle);
                break;
            case 1:
                sut = new GapBuffer<T>(oracle.Select(static v => v));
                break;
            case 2:
                sut = new GapBuffer<T>(rng.Next(0, 2 * initial + 2));
                sut.InsertRange(0, CollectionsMarshal.AsSpan(oracle));
                break;
            case 3:
                sut = new GapBuffer<T>();
                foreach (T value in oracle)
                    sut.Add(value);
                break;
            default:
                sut = new GapBuffer<T>();
                for (int i = oracle.Count - 1; i >= 0; i--)
                    sut.Insert(0, oracle[i]);
                break;
        }
        CheckGapBuffer(sut, oracle, "GapBuffer build");

        int operations = rng.Next(0, 1500);
        int fullCheckEvery = 40;

        for (int op = 0; op < operations; op++)
        {
            int touched;
            switch (rng.Next(0, 100))
            {
                case < 25:
                {
                    int index = GapBufferPosition(rng, sut.GapPosition, oracle.Count + 1);
                    T value = make(Value(rng));
                    sut.Insert(index, value);
                    oracle.Insert(index, value);
                    Check(sut.GapPosition == index + 1, $"GapBuffer Insert({index}) left the gap at {sut.GapPosition}");
                    touched = index;
                    break;
                }
                case < 32:
                {
                    T value = make(Value(rng));
                    sut.Add(value);
                    oracle.Add(value);
                    Check(sut.GapPosition == oracle.Count, $"GapBuffer Add left the gap at {sut.GapPosition}");
                    touched = oracle.Count - 1;
                    break;
                }
                case < 54:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int index = GapBufferPosition(rng, sut.GapPosition, oracle.Count);
                    sut.RemoveAt(index);
                    oracle.RemoveAt(index);
                    Check(sut.GapPosition == index, $"GapBuffer RemoveAt({index}) left the gap at {sut.GapPosition}");
                    touched = index;
                    break;
                }
                case < 60:
                {
                    // Ranges that sit wholly before the gap, wholly after it, touch it, or straddle it — the four
                    // shapes RemoveCore resolves differently — fall out of a start near the gap and a short length.
                    int index = GapBufferPosition(rng, sut.GapPosition, oracle.Count + 1);
                    int count = rng.Next(0, Math.Min(oracle.Count - index, 12) + 1);
                    if (rng.Next(0, 16) == 0)
                        count = oracle.Count - index;
                    int gapBefore = sut.GapPosition;
                    sut.RemoveRange(index, count);
                    oracle.RemoveRange(index, count);
                    int expectedGap = count == 0 ? gapBefore : index;
                    Check(sut.GapPosition == expectedGap,
                        $"GapBuffer RemoveRange({index}, {count}) left the gap at {sut.GapPosition}, expected {expectedGap}");
                    touched = index;
                    break;
                }
                case < 67:
                {
                    // A fresh run, sometimes longer than the gap so InsertRange has to grow.
                    int index = GapBufferPosition(rng, sut.GapPosition, oracle.Count + 1);
                    var run = new T[rng.Next(0, rng.Next(0, 4) == 0 ? 64 : 6)];
                    for (int i = 0; i < run.Length; i++)
                        run[i] = make(Value(rng));
                    int gapBefore = sut.GapPosition;
                    sut.InsertRange(index, run);
                    oracle.InsertRange(index, run);
                    int expectedGap = run.Length == 0 ? gapBefore : index + run.Length;
                    Check(sut.GapPosition == expectedGap,
                        $"GapBuffer InsertRange({index}, {run.Length}) left the gap at {sut.GapPosition}, expected {expectedGap}");
                    touched = index;
                    break;
                }
                case < 72:
                {
                    // A run over the buffer's own storage: a slice of either GetSpans half, inserted anywhere. The
                    // gap move or growth that precedes the copy rewrites that storage, so the type must have read
                    // the span out first. The slice is capped so repeated self-inserts cannot grow a case
                    // geometrically.
                    sut.GetSpans(out ReadOnlySpan<T> beforeGap, out ReadOnlySpan<T> afterGap);
                    int gap = sut.GapPosition;
                    bool fromAfter = rng.Next(0, 2) == 0;
                    ReadOnlySpan<T> half = fromAfter ? afterGap : beforeGap;
                    int start = rng.Next(0, half.Length + 1);
                    int length = rng.Next(0, Math.Min(half.Length - start, 64) + 1);
                    ReadOnlySpan<T> slice = half.Slice(start, length);
                    T[] expectedRun = oracle.GetRange((fromAfter ? gap : 0) + start, length).ToArray();
                    Check(slice.SequenceEqual(expectedRun, comparer), "GapBuffer GetSpans slice disagreed before a self-insert");

                    int index = GapBufferPosition(rng, gap, oracle.Count + 1);
                    sut.InsertRange(index, slice);
                    oracle.InsertRange(index, expectedRun);
                    int expectedGap = length == 0 ? gap : index + length;
                    Check(sut.GapPosition == expectedGap,
                        $"GapBuffer self-InsertRange({index}, {length}) left the gap at {sut.GapPosition}, expected {expectedGap}");
                    touched = index;
                    break;
                }
                case < 80:
                {
                    if (oracle.Count == 0)
                    {
                        touched = 0;
                        break;
                    }
                    int gapBefore = sut.GapPosition;
                    int index = GapBufferPosition(rng, gapBefore, oracle.Count);
                    T value = make(Value(rng));
                    sut[index] = value;
                    oracle[index] = value;
                    Check(sut.GapPosition == gapBefore, "GapBuffer indexer set moved the gap");
                    touched = index;
                    break;
                }
                case < 86:
                {
                    // A value drawn from the element domain, so most removes hit and some miss; both remove the
                    // first occurrence, so the oracle's IndexOf is also the position the buffer edited.
                    T value = make(Value(rng));
                    int gapBefore = sut.GapPosition;
                    touched = oracle.IndexOf(value);
                    Check(sut.IndexOf(value) == touched, $"GapBuffer IndexOf({value}) disagreed");
                    Check(sut.Contains(value) == (touched >= 0), $"GapBuffer Contains({value}) disagreed");
                    Check(sut.GapPosition == gapBefore, "GapBuffer IndexOf / Contains moved the gap");
                    Check(sut.Remove(value) == oracle.Remove(value), $"GapBuffer Remove({value}) disagreed");
                    Check(sut.GapPosition == (touched >= 0 ? touched : gapBefore),
                        $"GapBuffer Remove({value}) left the gap at {sut.GapPosition}");
                    if (touched < 0)
                        touched = 0;
                    break;
                }
                case < 91:
                {
                    int gapBefore = sut.GapPosition;
                    int requested = rng.Next(0, 3) == 0 ? rng.Next(0, sut.Capacity + 1) : sut.Count + rng.Next(0, 300);
                    int capacity = sut.EnsureCapacity(requested);
                    Check(capacity == sut.Capacity && capacity >= requested && capacity >= sut.Count,
                        $"GapBuffer EnsureCapacity({requested}) returned {capacity} with capacity {sut.Capacity}");
                    Check(sut.GapPosition == gapBefore, "GapBuffer EnsureCapacity moved the gap");
                    touched = gapBefore;
                    break;
                }
                case < 94:
                {
                    int gapBefore = sut.GapPosition;
                    sut.TrimExcess();
                    Check(sut.Capacity == oracle.Count, $"GapBuffer TrimExcess left capacity {sut.Capacity} at {oracle.Count}");
                    Check(sut.GapPosition == gapBefore, "GapBuffer TrimExcess moved the gap");
                    touched = gapBefore;
                    break;
                }
                case < 99:
                {
                    // Enumerator invalidation: an in-place set, and every edit documented as changing nothing,
                    // must leave a live enumerator usable; a structural edit must tear it down. The set rule is
                    // the one this type deliberately does not share with List<T>, so it is checked directly.
                    var enumerator = sut.GetEnumerator();
                    if (oracle.Count > 0)
                    {
                        int index = GapBufferPosition(rng, sut.GapPosition, oracle.Count);
                        sut[index] = oracle[index];
                    }
                    sut.InsertRange(GapBufferPosition(rng, sut.GapPosition, oracle.Count + 1), ReadOnlySpan<T>.Empty);
                    sut.RemoveRange(rng.Next(0, oracle.Count + 1), 0);
                    sut.EnsureCapacity(rng.Next(0, sut.Capacity + 1));
                    if (sut.Count == sut.Capacity)
                        sut.TrimExcess();
                    if (oracle.Count == 0)
                        sut.Clear();
                    T missing = make(-1);
                    Check(!sut.Remove(missing), "GapBuffer removed a value outside the element domain");
                    if (oracle.Count > 0)
                        Check(enumerator.MoveNext() && comparer.Equals(enumerator.Current, oracle[0]),
                            "GapBuffer no-op edit invalidated an enumerator");

                    int at = GapBufferPosition(rng, sut.GapPosition, oracle.Count + 1);
                    T value = make(Value(rng));
                    sut.Insert(at, value);
                    oracle.Insert(at, value);
                    bool threw = false;
                    try { enumerator.MoveNext(); } catch (InvalidOperationException) { threw = true; }
                    Check(threw, "GapBuffer Insert did not invalidate an enumerator");
                    touched = at;
                    break;
                }
                default:
                {
                    sut.Clear();
                    oracle.Clear();
                    Check(sut.GapPosition == 0, "GapBuffer Clear left the gap off position 0");
                    touched = 0;
                    break;
                }
            }

            Check(sut.Count == oracle.Count, $"GapBuffer count diverged after op {op}");
            Check(sut.GapPosition >= 0 && sut.GapPosition <= sut.Count && sut.Capacity >= sut.Count,
                $"GapBuffer gap {sut.GapPosition} / capacity {sut.Capacity} out of range at count {sut.Count}");
            for (int i = Math.Max(0, touched - 2); i < Math.Min(oracle.Count, touched + 3); i++)
                Check(comparer.Equals(sut[i], oracle[i]), $"GapBuffer indexer diverged at {i} next to an edit at {touched}");
            if (oracle.Count > 0)
            {
                int gap = sut.GapPosition;
                Check(comparer.Equals(sut[0], oracle[0]) && comparer.Equals(sut[^1], oracle[^1]), "GapBuffer ends diverged");
                if (gap > 0)
                    Check(comparer.Equals(sut[gap - 1], oracle[gap - 1]), $"GapBuffer diverged just before the gap at {gap}");
                if (gap < oracle.Count)
                    Check(comparer.Equals(sut[gap], oracle[gap]), $"GapBuffer diverged just after the gap at {gap}");
                int probe = rng.Next(0, oracle.Count);
                Check(comparer.Equals(sut[probe], oracle[probe]), $"GapBuffer indexer diverged at {probe}");
            }

            if (op % fullCheckEvery == fullCheckEvery - 1)
                CheckGapBuffer(sut, oracle, $"GapBuffer after op {op}");
        }

        CheckGapBuffer(sut, oracle, "GapBuffer final");
        CheckGapBuffer(new GapBuffer<T>(sut), oracle, "GapBuffer rebuilt from itself");
    }

    // A quarter of positions land within a few slots of the gap, a quarter within a few of either end, and the
    // rest are uniform. `bound` is exclusive and at least 1.
    private static int GapBufferPosition(Random rng, int gap, int bound) => rng.Next(0, 4) switch
    {
        0 => Math.Clamp(gap + rng.Next(-3, 4), 0, bound - 1),
        1 => rng.Next(0, Math.Min(bound, 3)),
        2 => bound - 1 - rng.Next(0, Math.Min(bound, 3)),
        _ => rng.Next(0, bound),
    };

    // Reconciles every read path against the oracle. None of them depends on where the gap is, which is the
    // point: the same elements must come back whatever the edit history left the gap at.
    private static void CheckGapBuffer<T>(GapBuffer<T> actual, List<T> expected, string label)
    {
        var comparer = EqualityComparer<T>.Default;
        ReadOnlySpan<T> oracle = CollectionsMarshal.AsSpan(expected);
        Check(actual.Count == expected.Count, $"{label} count diverged");

        for (int i = 0; i < expected.Count; i++)
            Check(comparer.Equals(actual[i], expected[i]), $"{label} indexer diverged at {i}");

        int position = 0;
        foreach (T value in actual)
        {
            Check(position < expected.Count && comparer.Equals(value, expected[position]), $"{label} enumeration diverged at {position}");
            position++;
        }
        Check(position == expected.Count, $"{label} enumeration length diverged");

        position = 0;
        foreach (T value in (IEnumerable<T>)actual)
        {
            Check(position < expected.Count && comparer.Equals(value, expected[position]), $"{label} interface enumeration diverged at {position}");
            position++;
        }
        Check(position == expected.Count, $"{label} interface enumeration length diverged");

        Check(actual.ToArray().AsSpan().SequenceEqual(oracle, comparer), $"{label} ToArray diverged");

        var copy = new T[expected.Count + 2];
        actual.CopyTo(copy, 1);
        Check(copy.AsSpan(1, expected.Count).SequenceEqual(oracle, comparer)
                && comparer.Equals(copy[0], default) && comparer.Equals(copy[^1], default),
            $"{label} CopyTo diverged");

        actual.GetSpans(out ReadOnlySpan<T> beforeGap, out ReadOnlySpan<T> afterGap);
        Check(beforeGap.Length == actual.GapPosition, $"{label} GetSpans before-gap length {beforeGap.Length} is not GapPosition {actual.GapPosition}");
        Check(beforeGap.Length + afterGap.Length == expected.Count, $"{label} GetSpans lengths do not add up to Count");
        Check(beforeGap.SequenceEqual(oracle[..beforeGap.Length], comparer)
                && afterGap.SequenceEqual(oracle[beforeGap.Length..], comparer),
            $"{label} GetSpans halves diverged");
    }

    // ---- interval tree -------------------------------------------------------

    // The oracle is the linear scan the type replaces: filter every interval by the overlap predicate. What
    // is on trial is the pruning, which is invisible to a fixture — a bound that skips too much drops matches
    // a small example is unlikely to hold, and one that skips too little only costs time. The generated shape
    // therefore mixes long spans (which no bound over the sorted starts can constrain), tight clusters (which
    // pile many matches on one point), empty intervals (which must never match) and duplicates, and the query
    // domain runs past both ends of the interval domain so the fully-pruned cases are reached too.
    private static void IntervalTreeCase(Random rng)
    {
        int domain = rng.Next(2, 120);
        int count = rng.Next(0, 200);

        var intervals = new Interval<int, int>[count];
        for (int i = 0; i < count; i++)
        {
            int start = rng.Next(0, domain);
            int length = rng.Next(0, 10) switch
            {
                0 => 0,
                < 4 => rng.Next(0, domain),
                _ => rng.Next(0, 5),
            };

            intervals[i] = new Interval<int, int>(start, start + length, i);
        }

        var sut = new IntervalTree<int, int>(intervals);
        Check(sut.Count == count, "IntervalTree Count disagreed");

        for (int i = 1; i < sut.Count; i++)
            Check(sut[i - 1].Start <= sut[i].Start, "IntervalTree entries are not in start order");

        int queries = rng.Next(1, 60);
        for (int q = 0; q < queries; q++)
        {
            int point = rng.Next(-5, domain + 5);
            CheckIntervalMatches(sut.GetContaining(point), intervals, point, point, isPoint: true);
            Check(sut.CountContaining(point) == sut.GetContaining(point).Length, "CountContaining disagreed");
            Check(sut.ContainsPoint(point) == (sut.GetContaining(point).Length > 0), "ContainsPoint disagreed");

            int start = rng.Next(-5, domain + 5);
            int end = start + rng.Next(0, domain);
            CheckIntervalMatches(sut.GetOverlapping(start, end), intervals, start, end, isPoint: false);
            Check(sut.CountOverlapping(start, end) == sut.GetOverlapping(start, end).Length, "CountOverlapping disagreed");
            Check(sut.Overlaps(start, end) == (sut.GetOverlapping(start, end).Length > 0), "Overlaps disagreed");

            // The allocation-free tier has to agree with the convenience one it is the fast path for.
            var buffer = new Interval<int, int>[intervals.Length];
            Check(sut.CopyOverlapping(start, end, buffer) == sut.GetOverlapping(start, end).Length,
                "CopyOverlapping disagreed with GetOverlapping");
        }
    }

    private static void CheckIntervalMatches(Interval<int, int>[] actual, Interval<int, int>[] oracle, int start, int end, bool isPoint)
    {
        var expected = new HashSet<int>();
        foreach (var interval in oracle)
        {
            bool matches = isPoint
                ? interval.Start <= start && start < interval.End
                : start < end && interval.Start < end && start < interval.End && interval.Start < interval.End;

            if (matches)
                expected.Add(interval.Value);
        }

        Check(actual.Length == expected.Count, $"interval match count disagreed for [{start}, {end})");
        foreach (var match in actual)
            Check(expected.Contains(match.Value), $"unexpected match {match.Value} for [{start}, {end})");
    }

    // ---- min-max heap -------------------------------------------------------

    // MinMaxHeap — double-ended priority queue. The oracle is a sorted list of the live priorities (each
    // element is its own priority, so a returned element is checked directly). Both ends are drained and
    // the fused push-pops are interleaved over a narrow priority range, so ties are constant; occasionally
    // the heap is rebuilt through the O(n) heapify constructor from the oracle's contents. Half the cases
    // order the heap by a caller's comparer, which runs other code than the default comparer over a
    // primitive does, and make some of its comparisons throw: the heap must then be as it was. Cases start
    // with up to 200 entries and rarely clear them, since a walk that trades twice needs a deep heap.
    private static void MinMaxHeapCase(Random rng)
    {
        if (rng.Next(0, 2) == 0)
        {
            MinMaxHeapCase<DefaultComparer<int>>(rng, default, fuse: null);
        }
        else
        {
            var fuse = new ComparerFuse();
            MinMaxHeapCase(rng, new FusedComparer(fuse), fuse);
        }
    }

    private static void MinMaxHeapCase<TComparer>(Random rng, TComparer comparer, ComparerFuse? fuse)
        where TComparer : struct, IComparer<int>
    {
        int range = rng.Next(1, 64);
        var sut = new MinMaxHeap<int, int, TComparer>(rng.Next(0, 4), comparer);
        var model = new List<int>();
        for (int entries = rng.Next(0, 200); entries > 0; entries--)
        {
            int p = rng.Next(0, range);
            sut.Enqueue(p, p);
            Insert(model, p);
        }

        int ops = OrderedOpCount(rng);
        for (int op = 0; op < ops; op++)
        {
            if (fuse is not null && rng.Next(0, 4) == 0)
            {
                (int, int)[] entries = sut.ToArray();
                int[] priorities = model.ToArray();
                fuse.Remaining = rng.Next(1, 16);
                try
                {
                    Step();
                }
                catch (ComparerFuseException)
                {
                    Check(entries.AsSpan().SequenceEqual(sut.ToArray()), "MinMaxHeap changed although its comparer threw");
                    model.Clear();
                    model.AddRange(priorities);
                }

                fuse.Remaining = 0;
            }
            else
            {
                Step();
            }

            Check(sut.Count == model.Count, "MinMaxHeap Count disagreed");
            if (model.Count > 0)
                Check(sut.PeekMin() == model[0] && sut.PeekMax() == model[^1], "MinMaxHeap Peek disagreed");
        }

        void Step()
        {
            int p = rng.Next(0, range);
            switch (rng.Next(0, 20))
            {
                case < 8:
                    sut.Enqueue(p, p);
                    Insert(model, p);
                    break;
                case < 11:
                    if (sut.TryDequeueMin(out int lo, out int loPriority))
                    {
                        Check(model.Count > 0 && lo == model[0] && loPriority == lo, "MinMaxHeap DequeueMin disagreed");
                        model.RemoveAt(0);
                    }
                    else
                    {
                        Check(model.Count == 0, "MinMaxHeap TryDequeueMin failed on a non-empty heap");
                    }

                    break;
                case < 14:
                    if (sut.TryDequeueMax(out int hi, out int hiPriority))
                    {
                        Check(model.Count > 0 && hi == model[^1] && hiPriority == hi, "MinMaxHeap DequeueMax disagreed");
                        model.RemoveAt(model.Count - 1);
                    }
                    else
                    {
                        Check(model.Count == 0, "MinMaxHeap TryDequeueMax failed on a non-empty heap");
                    }

                    break;
                case < 16:
                    Insert(model, p);
                    Check(sut.EnqueueDequeueMin(p, p) == model[0], "MinMaxHeap EnqueueDequeueMin disagreed");
                    model.RemoveAt(0);
                    break;
                case < 18:
                    Insert(model, p);
                    Check(sut.EnqueueDequeueMax(p, p) == model[^1], "MinMaxHeap EnqueueDequeueMax disagreed");
                    model.RemoveAt(model.Count - 1);
                    break;
                case < 19:
                    var entries = new (int, int)[model.Count];
                    for (int k = 0; k < model.Count; k++)
                        entries[k] = (model[k], model[k]);
                    rng.Shuffle(entries);
                    sut = new MinMaxHeap<int, int, TComparer>(entries, comparer);
                    break;
                default:
                    if (rng.Next(0, 10) == 0)
                    {
                        sut.Clear();
                        model.Clear();
                    }

                    break;
            }
        }

        static void Insert(List<int> sorted, int value)
        {
            int at = sorted.BinarySearch(value);
            sorted.Insert(at < 0 ? ~at : at, value);
        }
    }

    // Which comparison from now on throws: 1 fails the next. 0 never throws.
    private sealed class ComparerFuse
    {
        public int Remaining;
    }

    private sealed class ComparerFuseException : Exception;

    private readonly struct FusedComparer(ComparerFuse fuse) : IComparer<int>
    {
        public int Compare(int x, int y)
        {
            if (fuse.Remaining > 0 && --fuse.Remaining == 0)
                throw new ComparerFuseException();

            return x.CompareTo(y);
        }
    }

    // ---- radix heap ---------------------------------------------------------

    // RadixHeap — monotone priority queue over ulong priorities. The oracle is a sorted list of the live
    // (priority, element) pairs, with every element a unique id, so a dequeued pair is checked for both the
    // minimum priority and payload integrity (ties come out in any order, so any live pair at the minimum
    // passes), and Floor is tracked alongside it. Enqueued priorities are Floor plus an offset drawn from a
    // per-case mix of zero (ties at the floor), narrow, wide and near-ulong.MaxValue spreads, so every bucket
    // from 0 to 64 is reached and the top bit's redistribution runs. Below-floor enqueues must be rejected
    // without a change; the seeded constructor rebuilds from the oracle and resets Floor to 0.
    private static void RadixHeapCase(Random rng)
    {
        var sut = new RadixHeap<int>();
        var model = new List<(ulong Priority, int Element)>();
        ulong floor = 0;
        int nextId = 0;
        int spread = rng.Next(0, 4);

        int ops = OrderedOpCount(rng);
        for (int op = 0; op < ops; op++)
        {
            switch (rng.Next(0, 40))
            {
                case < 16:
                {
                    ulong priority = floor + Offset(rng, ulong.MaxValue - floor, spread);
                    int id = nextId++;
                    sut.Enqueue(id, priority);
                    Insert(model, (priority, id));
                    break;
                }
                case < 23:
                    if (sut.TryDequeue(out int element, out ulong priority1))
                    {
                        Check(model.Count > 0 && priority1 == model[0].Priority, "RadixHeap TryDequeue priority disagreed");
                        Check(sut.Floor == priority1, "RadixHeap TryDequeue did not raise Floor to the dequeued priority");
                        Take(model, (priority1, element), "RadixHeap TryDequeue returned an entry not queued");
                        floor = priority1;
                    }
                    else
                    {
                        Check(model.Count == 0, "RadixHeap TryDequeue failed on a non-empty heap");
                    }

                    break;
                case < 27:
                    if (model.Count > 0)
                    {
                        int element2 = sut.Dequeue();
                        Check(sut.Floor == model[0].Priority, "RadixHeap Dequeue did not take the minimum");
                        floor = sut.Floor;
                        Take(model, (floor, element2), "RadixHeap Dequeue returned an entry not queued");
                    }
                    else
                    {
                        bool threw = false;
                        try { sut.Dequeue(); }
                        catch (InvalidOperationException) { threw = true; }
                        Check(threw, "RadixHeap Dequeue on an empty heap did not throw");
                    }

                    break;
                case < 31:
                    if (sut.TryPeek(out int peeked, out ulong peekedPriority))
                    {
                        Check(model.Count > 0 && peekedPriority == model[0].Priority, "RadixHeap TryPeek priority disagreed");
                        Check(model.BinarySearch((peekedPriority, peeked)) >= 0, "RadixHeap TryPeek returned an entry not queued");
                        int again = sut.Peek();
                        Check(model.BinarySearch((peekedPriority, again)) >= 0, "RadixHeap Peek returned an entry not at the minimum");
                    }
                    else
                    {
                        Check(model.Count == 0, "RadixHeap TryPeek failed on a non-empty heap");
                    }

                    Check(sut.Floor == floor, "RadixHeap Peek changed Floor");
                    break;
                case < 33:
                    if (floor > 0)
                    {
                        ulong below = floor - 1 - (ulong)rng.NextInt64() % floor;
                        bool rejected = false;
                        try { sut.Enqueue(nextId, below); }
                        catch (ArgumentOutOfRangeException) { rejected = true; }
                        Check(rejected, $"RadixHeap accepted priority {below} below Floor {floor}");
                    }

                    break;
                case < 35:
                    CheckEntries(sut, model);
                    break;
                case < 37:
                    sut.TrimExcess();
                    break;
                case < 39:
                {
                    var entries = new (int, ulong)[model.Count];
                    for (int k = 0; k < model.Count; k++)
                        entries[k] = (model[k].Element, model[k].Priority);
                    rng.Shuffle(entries);
                    sut = new RadixHeap<int>(entries);
                    floor = 0;
                    break;
                }
                default:
                    sut.Clear();
                    model.Clear();
                    floor = 0;
                    break;
            }

            Check(sut.Count == model.Count, "RadixHeap Count disagreed");
            Check(sut.Floor == floor, "RadixHeap Floor disagreed");
        }

        CheckEntries(sut, model);
        for (int k = 0; k < model.Count; k++)
        {
            Check(sut.TryDequeue(out _, out ulong p) && p == model[k].Priority, "RadixHeap final drain out of order");
            Check(sut.Floor == p, "RadixHeap final drain did not raise Floor");
        }

        Check(sut.Count == 0 && !sut.TryDequeue(out _, out _), "RadixHeap final drain left entries behind");

        // An offset in [0, room]: zero (a tie at the floor), narrow, wide, a uniformly random 64-bit value, or
        // one within a few of the top — never overflowing Floor + offset.
        static ulong Offset(Random rng, ulong room, int spread)
        {
            ulong raw = rng.Next(0, 8 + spread * 4) switch
            {
                < 2 => 0,
                < 6 => (ulong)rng.Next(0, 64),
                < 9 => (ulong)rng.Next(0, 1 << 24),
                < 12 => (ulong)rng.NextInt64() ^ ((ulong)rng.NextInt64() << 1),
                _ => room - (ulong)rng.Next(0, 4),
            };

            return room == ulong.MaxValue ? raw : raw % (room + 1);
        }

        static void Insert(List<(ulong, int)> sorted, (ulong, int) entry)
        {
            int at = sorted.BinarySearch(entry);
            sorted.Insert(at < 0 ? ~at : at, entry);
        }

        static void Take(List<(ulong, int)> sorted, (ulong, int) entry, string message)
        {
            int at = sorted.BinarySearch(entry);
            Check(at >= 0, message);
            sorted.RemoveAt(at);
        }

        static void CheckEntries(RadixHeap<int> sut, List<(ulong Priority, int Element)> model)
        {
            var seen = new List<(ulong, int)>(sut.Count);
            foreach ((int element, ulong priority) in sut)
                seen.Add((priority, element));
            seen.Sort();
            Check(seen.Count == model.Count, "RadixHeap enumeration count disagreed");
            for (int k = 0; k < seen.Count; k++)
                Check(seen[k] == model[k], "RadixHeap enumeration multiset disagreed");
        }
    }

    // ---- range map ----------------------------------------------------------

    // RangeMap against a dense array holding the value at every key — the one model that makes none of the
    // decisions under test. An assignment writes each covered cell and a removal clears it, and the maximal runs
    // of equal values are read off the array afterwards; the map's stored ranges must be exactly those runs,
    // which checks the straddler splits, the equal-neighbour merges and the canonical form in one comparison.
    // The domain is wide enough, and the run long enough, to grow the backing B-tree past a single node.
    private static void RangeMapCase(Random rng)
    {
        int domain = rng.Next(1, 600);
        int values = rng.Next(1, 6);
        var sut = new RangeMap<int, int>();
        var model = new int?[domain];

        int ops = rng.Next(1, 400);
        for (int op = 0; op < ops; op++)
        {
            int start = rng.Next(0, domain);
            int width = rng.Next(0, 8) == 0 ? rng.Next(0, domain + 1) : rng.Next(0, 10);
            int end = Math.Min(start + width, domain);

            switch (rng.Next(0, 20))
            {
                case < 12:
                    int value = rng.Next(0, values);
                    sut.Set(start, end, value);
                    for (int k = start; k < end; k++)
                        model[k] = value;

                    break;
                case < 19:
                    bool anyMapped = false;
                    for (int k = start; k < end; k++)
                    {
                        anyMapped |= model[k].HasValue;
                        model[k] = null;
                    }

                    Check(sut.Remove(start, end) == anyMapped, $"RangeMap Remove({start}, {end}) disagreed");
                    break;
                default:
                    sut.Clear();
                    Array.Clear(model);
                    break;
            }
        }

        var runs = new List<Interval<int, int>>();
        for (int i = 0; i < domain;)
        {
            if (!model[i].HasValue)
            {
                i++;
                continue;
            }

            int j = i + 1;
            while (j < domain && model[j] == model[i])
                j++;

            runs.Add(new Interval<int, int>(i, j, model[i]!.Value));
            i = j;
        }

        Check(sut.Count == runs.Count, $"RangeMap Count {sut.Count} != {runs.Count} runs");
        int index = 0;
        foreach (Interval<int, int> range in sut)
        {
            Check(range.Start == runs[index].Start && range.End == runs[index].End && range.Value == runs[index].Value,
                $"RangeMap range {index} was {range}, expected {runs[index]}");
            index++;
        }

        for (int k = -1; k <= domain; k++)
        {
            int? expected = k >= 0 && k < domain ? model[k] : null;
            bool found = sut.TryGetValue(k, out int actual);
            Check(found == expected.HasValue && (!found || actual == expected), $"RangeMap lookup({k}) disagreed");
        }

        for (int q = 0; q < 20; q++)
        {
            int start = rng.Next(-1, domain + 1);
            int end = Math.Min(start + rng.Next(0, 30), domain + 1);
            int expectedCount = 0;
            foreach (Interval<int, int> run in runs)
            {
                if (start < end && run.Start < end && start < run.End)
                    expectedCount++;
            }

            int actualCount = 0;
            foreach (Interval<int, int> _ in sut.EnumerateOverlapping(start, end))
                actualCount++;

            Check(actualCount == expectedCount, $"RangeMap EnumerateOverlapping({start}, {end}) disagreed");
            Check(sut.Overlaps(start, end) == (expectedCount > 0), $"RangeMap Overlaps({start}, {end}) disagreed");
        }
    }

    // ---- succinct trie ------------------------------------------------------

    // SuccinctTrie against the pointer-based Trie it freezes, which reaches every one of the same answers
    // through an unrelated representation: node objects and child arrays against a LOUDS bit vector, a label
    // array and two rank/select indexes. Nothing is shared between them but the contract, so an agreement is
    // real evidence and a disagreement localizes to one of the two. Keys come off a narrow alphabet with
    // short lengths, so heavy prefix sharing, keys that are prefixes of other keys, duplicates and the empty
    // key are all common rather than rare — the shapes in which a child block that starts one bit early
    // still answers plausibly.
    private static void SuccinctTrieCase(Random rng)
    {
        int alphabet = rng.Next(1, 5);
        int maxLength = rng.Next(1, 9);
        int count = rng.Next(0, 80);

        var oracle = new Trie<int>();
        var entries = new List<KeyValuePair<string, int>>(count);
        var probes = new List<string> { string.Empty };

        var builder = new StringBuilder(maxLength);
        for (int i = 0; i < count; i++)
        {
            builder.Clear();
            int length = rng.Next(0, maxLength + 1);
            for (int c = 0; c < length; c++)
                builder.Append((char)('a' + rng.Next(alphabet)));

            string key = builder.ToString();
            entries.Add(new KeyValuePair<string, int>(key, i));
            oracle[key] = i;   // the indexer is last-one-wins, matching the succinct constructor

            probes.Add(key);
            probes.Add(key + (char)('a' + rng.Next(alphabet + 1)));
            if (key.Length > 1)
                probes.Add(key[..rng.Next(1, key.Length)]);
        }

        var sut = new SuccinctTrie<int>(entries);

        Check(sut.Count == oracle.Count, "SuccinctTrie Count disagreed");
        Check(sut.NodeCount >= 1, "SuccinctTrie NodeCount is below the root");
        Check(sut.IndexSizeInBytes > 0, "SuccinctTrie IndexSizeInBytes is not positive");

        // Enumeration order and content, against the trie that orders by walking sorted child arrays.
        List<KeyValuePair<string, int>> expectedEntries = oracle.Select(p => new KeyValuePair<string, int>(p.Key, p.Value)).ToList();
        List<KeyValuePair<string, int>> actualEntries = sut.Select(p => new KeyValuePair<string, int>(p.Key, p.Value)).ToList();
        Check(actualEntries.Count == expectedEntries.Count, "SuccinctTrie enumeration length disagreed");
        for (int i = 0; i < actualEntries.Count; i++)
        {
            Check(actualEntries[i].Key == expectedEntries[i].Key, $"SuccinctTrie key at {i} disagreed");
            Check(actualEntries[i].Value == expectedEntries[i].Value, $"SuccinctTrie value at {i} disagreed");
        }

        foreach (string probe in probes)
        {
            bool expectedHit = oracle.TryGetValue(probe, out int expectedValue);
            bool actualHit = sut.TryGetValue(probe, out int actualValue);
            Check(actualHit == expectedHit, $"SuccinctTrie TryGetValue('{probe}') disagreed");
            Check(actualValue == expectedValue, $"SuccinctTrie value for '{probe}' disagreed");
            Check(sut.ContainsKey(probe) == oracle.ContainsKey(probe), $"SuccinctTrie ContainsKey('{probe}') disagreed");
            Check(sut.ContainsPrefix(probe) == oracle.ContainsPrefix(probe), $"SuccinctTrie ContainsPrefix('{probe}') disagreed");

            // The span overloads must be indistinguishable from the string ones.
            Check(sut.ContainsKey(probe.AsSpan()) == expectedHit, $"SuccinctTrie span ContainsKey('{probe}') disagreed");
            Check(sut.ContainsPrefix(probe.AsSpan()) == oracle.ContainsPrefix(probe), $"SuccinctTrie span ContainsPrefix('{probe}') disagreed");

            List<string> expectedMatches = oracle.GetKeysWithPrefix(probe).ToList();
            List<string> actualMatches = sut.GetKeysWithPrefix(probe).ToList();
            Check(actualMatches.Count == expectedMatches.Count, $"SuccinctTrie prefix match count for '{probe}' disagreed");
            for (int i = 0; i < actualMatches.Count; i++)
                Check(actualMatches[i] == expectedMatches[i], $"SuccinctTrie prefix match {i} for '{probe}' disagreed");

            bool expectedLongest = oracle.TryGetLongestPrefix(probe, out string? expectedKey, out int expectedLongestValue);
            bool actualLongest = sut.TryGetLongestPrefix(probe, out string? actualKey, out int actualLongestValue);
            Check(actualLongest == expectedLongest, $"SuccinctTrie TryGetLongestPrefix('{probe}') disagreed");
            Check(actualKey == expectedKey, $"SuccinctTrie longest-prefix key for '{probe}' disagreed");
            Check(actualLongestValue == expectedLongestValue, $"SuccinctTrie longest-prefix value for '{probe}' disagreed");
        }

        // And the snapshot constructor must reach the same structure as the entry sequence did.
        var snapshot = new SuccinctTrie<int>(oracle);
        Check(snapshot.Count == sut.Count, "SuccinctTrie snapshot Count disagreed");
        Check(snapshot.NodeCount == sut.NodeCount, "SuccinctTrie snapshot NodeCount disagreed");
        Check(snapshot.Keys.SequenceEqual(sut.Keys), "SuccinctTrie snapshot keys disagreed");
    }

    // ---- SIMD bulk integer codec ---------------------------------------------

    // StreamVByte against a one-value-at-a-time reference encoder written from the format: control bytes, then
    // each value (or its wrapping difference from the one before) in its shortest little-endian width. Widths
    // are drawn per value, the destination is sized exactly half the time (the byte-at-a-time write path), and
    // the decoder reads both the exact block and a buffer with junk after it, so both vector-loop exits run.
    // A truncated block must throw before writing anything.
    private static void StreamVByteCase(Random rng)
    {
        int count = rng.Next(0, 600);
        var values = new uint[count];
        for (int i = 0; i < count; i++)
            values[i] = (uint)rng.NextInt64(0, 1L << 32) >> rng.Next(0, 32);

        bool delta = rng.Next(2) == 0;
        uint initial = delta ? (uint)rng.NextInt64(0, 1L << 32) : 0;

        var control = new byte[(count + 3) / 4];
        var data = new List<byte>();
        uint previous = initial;
        for (int i = 0; i < count; i++)
        {
            uint x = delta ? values[i] - previous : values[i];
            previous = values[i];
            int length = x < 1u << 8 ? 1 : x < 1u << 16 ? 2 : x < 1u << 24 ? 3 : 4;
            control[i / 4] |= (byte)((length - 1) << (2 * (i % 4)));
            for (int b = 0; b < length; b++)
                data.Add((byte)(x >> (8 * b)));
        }

        byte[] expected = [.. control, .. data];
        int junk = rng.Next(0, 24);
        byte[] buffer = new byte[rng.Next(2) == 0 ? expected.Length : StreamVByte.GetMaxEncodedLength(count) + junk];
        rng.NextBytes(buffer);

        int written = delta ? StreamVByte.EncodeDelta(values, buffer, initial) : StreamVByte.Encode(values, buffer);
        Check(written == expected.Length, "StreamVByte wrote the wrong number of bytes");
        Check(buffer.AsSpan(0, written).SequenceEqual(expected), "StreamVByte bytes disagree with the reference encoder");
        Check(StreamVByte.GetStreamLength(buffer, count) == written, "StreamVByte.GetStreamLength disagreed");

        var decoded = new uint[count];
        foreach (byte[] source in new[] { buffer, expected })
        {
            Array.Clear(decoded);
            int read = delta ? StreamVByte.DecodeDelta(source, decoded, initial) : StreamVByte.Decode(source, decoded);
            Check(read == written, "StreamVByte decode consumed the wrong number of bytes");
            Check(decoded.AsSpan().SequenceEqual(values), "StreamVByte decode did not recover the values");
        }

        if (written > 0)
        {
            Array.Fill(decoded, 0xDEADBEEFu);
            bool threw = false;
            try { _ = StreamVByte.Decode(expected.AsSpan(0, rng.Next(0, written)), decoded); }
            catch (ArgumentException) { threw = true; }
            Check(threw, "StreamVByte accepted a truncated block");
            Check(Array.TrueForAll(decoded, v => v == 0xDEADBEEFu), "StreamVByte wrote before rejecting a truncated block");
        }
    }

    // ---- edit distance -------------------------------------------------------

    // EditDistance against the textbook table. Lengths reach past several 64-row strips; the letters are 1 or 128
    // apart, the latter putting them all in one slot of the pattern's table; and the second text is an edited copy
    // of the first two times in three, since the band only matters when the distance is small for the length.
    private static void EditDistanceCase(Random rng)
    {
        int alphabet = rng.Next(1, 30);
        int spacing = rng.Next(2) == 0 ? 1 : 128;
        int longest = rng.Next(4) == 0 ? 300 : 80;
        char Letter() => (char)('a' + rng.Next(alphabet) * spacing);

        var first = new List<char>();
        for (int i = rng.Next(longest); i > 0; i--)
            first.Add(Letter());

        var second = new List<char>();
        if (rng.Next(3) == 0)
        {
            for (int i = rng.Next(longest); i > 0; i--)
                second.Add(Letter());
        }
        else
        {
            second.AddRange(first);
            for (int edits = rng.Next(20); edits > 0; edits--)
            {
                int position = rng.Next(second.Count + 1);
                if (position == second.Count || rng.Next(3) == 0)
                    second.Insert(position, Letter());
                else if (rng.Next(2) == 0)
                    second.RemoveAt(position);
                else
                    second[position] = Letter();
            }
        }

        string a = new(first.ToArray());
        string b = new(second.ToArray());
        int expected = Levenshtein(a, b);
        Check(EditDistance.Levenshtein(a, b) == expected, "EditDistance.Levenshtein disagreed with the table");
        Check(EditDistance.Levenshtein(b, a) == expected, "EditDistance.Levenshtein is not symmetric");

        foreach (int limit in new[] { expected - 1, expected, rng.Next(longest) })
        {
            if (limit < 0)
                continue;

            bool within = EditDistance.TryLevenshtein(a, b, limit, out int distance);
            Check(within == (expected <= limit), "EditDistance.TryLevenshtein judged the limit wrongly");
            Check(distance == (within ? expected : -1), "EditDistance.TryLevenshtein reported the wrong distance");
        }

        if (spacing == 1)
        {
            byte[] aBytes = Array.ConvertAll(a.ToCharArray(), c => (byte)c);
            byte[] bBytes = Array.ConvertAll(b.ToCharArray(), c => (byte)c);
            Check(EditDistance.Levenshtein(aBytes, bBytes) == expected, "EditDistance.Levenshtein over bytes disagreed");
        }
    }

    // ---- sequence diff ------------------------------------------------------

    // SequenceDiff against the longest-common-subsequence table: the changes must turn one sequence into the other
    // and touch no more elements than the table says are needed. Which of several equally short scripts comes back is
    // unspecified. One case in twenty is long enough to pass the direct search and the smallest matrix, and the
    // second sequence is an edited copy of the first two times in three.
    private static void SequenceDiffCase(Random rng)
    {
        int longest = rng.Next(20) == 0 ? 900 : 60;
        int alphabet = 1 << rng.Next(0, 9);

        var first = new List<int>();
        for (int i = rng.Next(longest); i > 0; i--)
            first.Add(rng.Next(alphabet));

        var second = new List<int>();
        if (rng.Next(3) == 0)
        {
            for (int i = rng.Next(longest); i > 0; i--)
                second.Add(rng.Next(alphabet));
        }
        else
        {
            second.AddRange(first);
            for (int edits = rng.Next(longest / 3); edits > 0; edits--)
            {
                int position = rng.Next(second.Count + 1);
                if (position == second.Count || rng.Next(3) == 0)
                    second.Insert(position, rng.Next(alphabet));
                else if (rng.Next(2) == 0)
                    second.RemoveAt(position);
                else
                    second[position] = rng.Next(alphabet);
            }
        }

        int[] a = [.. first];
        int[] b = [.. second];
        SequenceChange[] changes = SequenceDiff.Compute<int>(a, b);

        var rebuilt = new List<int>();
        int x = 0;
        int touched = 0;
        for (int c = 0; c < changes.Length; c++)
        {
            SequenceChange change = changes[c];
            Check(change.FirstLength + change.SecondLength > 0, "SequenceDiff reported an empty change");
            Check(change.FirstStart >= (c == 0 ? 0 : x + 1), "SequenceDiff's changes overlap or touch");
            rebuilt.AddRange(a[x..change.FirstStart]);
            Check(rebuilt.Count == change.SecondStart, "SequenceDiff reported the wrong SecondStart");
            rebuilt.AddRange(b.AsSpan(change.SecondStart, change.SecondLength));
            x = change.FirstStart + change.FirstLength;
            touched += change.FirstLength + change.SecondLength;
        }

        rebuilt.AddRange(a[x..]);
        Check(rebuilt.SequenceEqual(b), "SequenceDiff's changes do not turn the first sequence into the second");

        var row = new int[b.Length + 1];
        foreach (int item in a)
        {
            int diagonal = 0;
            for (int j = 0; j < b.Length; j++)
            {
                int above = row[j + 1];
                row[j + 1] = item == b[j] ? diagonal + 1 : Math.Max(above, row[j]);
                diagonal = above;
            }
        }

        Check(touched == a.Length + b.Length - 2 * row[b.Length], "SequenceDiff's changes are not minimal");
    }

    // ---- sorted-span set algebra --------------------------------------------

    // SortedSpan is not a collection but the same differential shape applies: two sorted samples
    // against the set algebra a HashSet computes over the same values. The generated shape is the
    // point — a narrow domain against a long span forces heavy duplication (the collapsing paths),
    // and independent lengths swing the ratio between the two sides across the 32x threshold at
    // which the implementation abandons the linear merge for galloping. Each pair is checked in
    // both argument orders, so both galloping directions are reached.
    private static void SortedSpanCase(Random rng)
    {
        int domain = rng.Next(2, 500);
        int[] a = SortedSample(rng, rng.Next(0, 300), domain);
        int[] b = SortedSample(rng, rng.Next(0, 300), domain);

        CheckSortedSpan(a, b);
        CheckSortedSpan(b, a);
    }

    private static void CheckSortedSpan(int[] a, int[] b)
    {
        var setA = new HashSet<int>(a);
        var setB = new HashSet<int>(b);
        int[] expectedIntersect = setA.Intersect(setB).OrderBy(x => x).ToArray();
        int[] expectedUnion = setA.Union(setB).OrderBy(x => x).ToArray();
        int[] expectedExcept = setA.Except(setB).OrderBy(x => x).ToArray();

        var destination = new int[a.Length + b.Length];

        int written = SortedSpan.Intersect<int>(a, b, destination);
        Check(destination.AsSpan(0, written).SequenceEqual(expectedIntersect), "Intersect disagreed");

        written = SortedSpan.Union<int>(a, b, destination);
        Check(destination.AsSpan(0, written).SequenceEqual(expectedUnion), "Union disagreed");

        written = SortedSpan.Except<int>(a, b, destination);
        Check(destination.AsSpan(0, written).SequenceEqual(expectedExcept), "Except disagreed");

        Check(SortedSpan.IntersectCount<int>(a, b) == expectedIntersect.Length, "IntersectCount disagreed");
        Check(SortedSpan.Overlaps<int>(a, b) == (expectedIntersect.Length != 0), "Overlaps disagreed");
    }

    private static int[] SortedSample(Random rng, int count, int domain)
    {
        var values = new int[count];
        for (int i = 0; i < count; i++)
            values[i] = rng.Next(0, domain);

        Array.Sort(values);
        return values;
    }

    // ---- stack-then-pooled list builder --------------------------------------

    // ValueListBuilder against a List<string> oracle over a random operation stream. The element type is a
    // reference type so every slot-clearing arm runs, and the stream includes AddRange of the builder's own
    // contents, which reads from the storage the growth path is about to hand back to the pool. A scratch
    // length from 0 to 8 means the first growth starts from no storage, a full scratch, or a rental.
    private static void ValueListBuilderCase(Random rng)
    {
        var oracle = new List<string>();
        var builder = new ValueListBuilder<string>(new string[rng.Next(0, 9)]);
        int next = 0;
        try
        {
            int steps = rng.Next(0, 300);
            for (int step = 0; step < steps; step++)
            {
                switch (rng.Next(7))
                {
                    case 0:
                    case 1:
                        builder.Add("v" + next);
                        oracle.Add("v" + next++);
                        break;
                    case 2:
                        // Doubles the list, so it only runs while the list is short.
                        if (oracle.Count > 64)
                            break;

                        string[] self = oracle.ToArray();
                        builder.AddRange(builder.AsSpan());
                        oracle.AddRange(self);
                        break;
                    case 3:
                        int at = rng.Next(0, oracle.Count + 1);
                        builder.Insert(at, "i" + next);
                        oracle.Insert(at, "i" + next++);
                        break;
                    case 4:
                        if (oracle.Count > 0)
                        {
                            int index = rng.Next(0, oracle.Count);
                            builder.RemoveAt(index);
                            oracle.RemoveAt(index);
                        }

                        break;
                    case 5:
                        bool popped = builder.TryPop(out string? item);
                        Check(popped == (oracle.Count > 0) && (!popped || item == oracle[^1]), "TryPop disagreed");
                        if (popped)
                            oracle.RemoveAt(oracle.Count - 1);

                        break;
                    default:
                        if (oracle.Count > 64)
                        {
                            builder.Clear();
                            oracle.Clear();
                        }

                        break;
                }

                Check(builder.Count == oracle.Count, "Count disagreed");
                Check(builder.AsSpan().SequenceEqual(oracle.ToArray()), "contents disagreed");
            }
        }
        finally
        {
            builder.Dispose();
        }
    }

    // ---- cardinality estimator ----------------------------------------------

    // HyperLogLog estimates a distinct count, so the oracle is a HashSet whose exact
    // Count is the ground truth. The tiny key domain (<= 33 distinct values) sits deep
    // in the linear-counting regime of a precision-14 estimator, where the estimate is
    // exact apart from the rare register collision that can undercount by a register —
    // so the estimate must equal the exact count within a small slack (never an
    // overcount beyond rounding). A *collision-free* hasher (Murmur3's bijective fmix32)
    // is required here: the estimator counts distinct hash values, so the naive xor-fold
    // hasher — which maps distinct keys in this domain to the same code — would
    // legitimately undercount, unlike the dictionaries that tolerate any hasher.
    private static void HyperLogLogCase(Random rng)
    {
        var sut = new HyperLogLog<int, Int32Murmur3Hasher>();
        var oracle = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 9: sut.Add(item); oracle.Add(item); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        long estimate = sut.EstimateCardinality();
        int exact = oracle.Count;
        Check(estimate >= exact - 3 && estimate <= exact + 1,
            $"cardinality estimate {estimate} not within slack of exact {exact}");
    }

    // ---- frequency estimator (one-directional) ------------------------------

    // A Count-Min sketch never underestimates a frequency (collisions only inflate
    // counters), so the oracle check is one-directional: every element's estimate must
    // be at least its exact count in a Dictionary frequency table. Overestimates are not
    // reconciled (a collision may legitimately inflate an estimate). Counts (including
    // weighted Adds) accumulate, and Clear resets both.
    private static void CountMinSketchCase(Random rng)
    {
        var sut = new CountMinSketch<int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 10))
            {
                case < 7:
                    sut.Add(item);
                    oracle[item] = oracle.GetValueOrDefault(item) + 1;
                    break;
                case < 9:
                    long w = rng.Next(1, 10);
                    sut.Add(item, w);
                    oracle[item] = oracle.GetValueOrDefault(item) + w;
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        foreach (var (k, count) in oracle)
            Check(sut.EstimateCount(k) >= count, $"underestimate for {k}: {sut.EstimateCount(k)} < {count}");
    }

    // ---- probabilistic merges (UnionWith) -----------------------------------

    // The probabilistic types each merge two equally-parameterised siblings with UnionWith
    // (ThetaSketch's pair may differ in precision). The merge is the least-exercised
    // correctness path — it touches the raw bit/counter/register state directly rather than
    // going through Add — so each case builds two independent filters from separate random
    // streams, merges, and checks the type's defining invariant survives the merge: a merged
    // Bloom filter, for example, must report everything either operand held, exactly as a
    // single filter fed both streams would.

    // Bloom: merge is a bitwise OR, so the no-false-negative guarantee extends to the union —
    // every element added to either filter must still test present in the merged filter.
    private static void BloomFilterMergeCase(Random rng)
    {
        var a = new BloomFilter<int, Int32WangNaiveHasher>(256);
        var b = new BloomFilter<int, Int32WangNaiveHasher>(256);
        var inA = new HashSet<int>();
        var inB = new HashSet<int>();

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); inA.Add(k); }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); inB.Add(k); }

        long expectedCount = a.Count + (long)b.Count;
        a.UnionWith(b);

        foreach (int k in inA) Check(a.Contains(k), $"false negative for {k} (from A) after merge");
        foreach (int k in inB) Check(a.Contains(k), $"false negative for {k} (from B) after merge");
        Check(a.Count == expectedCount, $"merged Count {a.Count} != {expectedCount}");
    }

    // Cuckoo: merge re-homes every stored fingerprint into the destination. The destination's
    // own elements are never lost even when the merge overflows (it throws part-way), so their
    // presence is checked unconditionally; the source's elements are guaranteed present only on
    // a merge that ran to completion. Inserts go through TryAdd so the presence sets only record
    // fingerprints the filter actually stored (it can refuse once a hot bucket pair saturates).
    private static void CuckooFilterMergeCase(Random rng)
    {
        var a = new CuckooFilter<int, Int32WangNaiveHasher>(512);
        var b = new CuckooFilter<int, Int32WangNaiveHasher>(512);
        var inA = new HashSet<int>();
        var inB = new HashSet<int>();

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++) { int k = Key(rng); if (a.TryAdd(k)) inA.Add(k); }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++) { int k = Key(rng); if (b.TryAdd(k)) inB.Add(k); }

        bool completed;
        try { a.UnionWith(b); completed = true; }
        catch (InvalidOperationException) { completed = false; }

        foreach (int k in inA) Check(a.Contains(k), $"false negative for {k} (from A) after merge");
        if (completed)
            foreach (int k in inB) Check(a.Contains(k), $"false negative for {k} (from B) after merge");
    }

    // ---- similarity sketch ----------------------------------------------------

    // MinHash estimates a Jaccard similarity, which is approximate in general. With a bijective
    // hasher (Murmur3's fmix32, then the bijective SplitMix64 widening) two registers hold equal
    // values only when they saw the same element, so the exact relations are checkable: a
    // sketch equals the sketch rebuilt from its oracle's contents, emptiness tracks the oracle,
    // the estimate is symmetric and in [0, 1], equal sets estimate exactly 1 and disjoint sets
    // exactly 0.
    private static void MinHashSketchCase(Random rng)
    {
        var a = new MinHashSketch<int, Int32Murmur3Hasher>(6);
        var b = new MinHashSketch<int, Int32Murmur3Hasher>(6);
        var setA = new HashSet<int>();
        var setB = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = Key(rng);
            switch (rng.Next(0, 20))
            {
                case < 9: a.Add(item); setA.Add(item); break;
                case < 18: b.Add(item); setB.Add(item); break;
                case 18: a.Clear(); setA.Clear(); break;
                default: b.Clear(); setB.Clear(); break;
            }
        }

        Check(a.IsEmpty == (setA.Count == 0), "IsEmpty disagrees with the oracle");
        Check(a.EstimateJaccard(new MinHashSketch<int, Int32Murmur3Hasher>(setA, 6)) == 1d,
            "sketch differs from the sketch of its own contents");

        double estimate = a.EstimateJaccard(b);
        Check(estimate == b.EstimateJaccard(a), "estimate is not symmetric");
        Check(estimate >= 0d && estimate <= 1d, $"estimate {estimate} outside [0, 1]");
        if (setA.SetEquals(setB))
            Check(estimate == 1d, $"equal sets estimated {estimate}, not 1");
        else if (!setA.Overlaps(setB))
            Check(estimate == 0d, $"disjoint sets estimated {estimate}, not 0");
    }

    // ThetaSketch keeps the smallest hash values of a set, and with a bijective hasher (Murmur3's
    // fmix32, then the bijective SplitMix64 widening) every retained value is exactly one real
    // element, so several relations are exact: a sketch that is not sampling counts its oracle
    // exactly, an empty oracle is an empty sketch, and every set expression keeps no more values
    // than the exact expression has elements (and exactly that many when both operands are
    // exact). Precision 4 (k = 16) over a 64-value domain crosses into sampling routinely.
    private static void ThetaSketchCase(Random rng)
    {
        var a = new ThetaSketch<int, Int32Murmur3Hasher>(4);
        var b = new ThetaSketch<int, Int32Murmur3Hasher>(4);
        var setA = new HashSet<int>();
        var setB = new HashSet<int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int item = rng.Next(-32, 32);
            switch (rng.Next(0, 20))
            {
                case < 9: a.Add(item); setA.Add(item); break;
                case < 18: b.Add(item); setB.Add(item); break;
                case 18: a.Clear(); setA.Clear(); break;
                default: b.Clear(); setB.Clear(); break;
            }
        }

        foreach (var (sketch, set) in new[] { (a, setA), (b, setB) })
        {
            Check(sketch.IsEmpty == (set.Count == 0), "IsEmpty disagrees with the oracle");
            Check(sketch.RetainedCount <= Math.Min(set.Count, 24), $"retained {sketch.RetainedCount} of {set.Count}");
            if (!sketch.IsEstimationMode)
                Check(sketch.EstimateCardinality() == set.Count, $"exact sketch estimated {sketch.EstimateCardinality()}, not {set.Count}");
        }

        CompactThetaSketch<int, Int32Murmur3Hasher> ca = a.Compact(), cb = b.Compact();
        bool exact = !a.IsEstimationMode && !b.IsEstimationMode;
        void Expect(CompactThetaSketch<int, Int32Murmur3Hasher> result, int truth, string op)
        {
            Check(result.RetainedCount <= truth, $"{op} kept {result.RetainedCount} values of {truth}");
            if (exact)
                Check(result.EstimateCardinality() == truth, $"exact {op} estimated {result.EstimateCardinality()}, not {truth}");
        }

        Expect(CompactThetaSketch<int, Int32Murmur3Hasher>.Union(ca, cb), setA.Union(setB).Count(), "union");
        Expect(CompactThetaSketch<int, Int32Murmur3Hasher>.Intersect(ca, cb), setA.Intersect(setB).Count(), "intersection");
        Expect(CompactThetaSketch<int, Int32Murmur3Hasher>.Except(ca, cb), setA.Except(setB).Count(), "difference");
    }

    // MinHashLshIndex returns candidates, which are approximate in general, but with a bijective
    // hasher three relations are exact: a stored set equal to the query (its sketch estimates 1)
    // shares every band and must be returned; a non-empty stored set disjoint from a non-empty
    // query shares no register value, even after densification, which only copies a set's own
    // values, so it must not be; and the empty set matches exactly the stored empty sets. Keys,
    // count and enumeration track a dictionary model, each candidate is returned once, and the
    // band layout is drawn per case so one-row and many-row bands are both exercised.
    private static void MinHashLshIndexCase(Random rng)
    {
        const int Precision = 6;
        int bands = 1 << rng.Next(0, 7);
        int rows = rng.Next(1, (1 << Precision) / bands + 1);
        var index = new MinHashLshIndex<int, int, Int32Murmur3Hasher>(bands, rows, Precision);
        var model = new Dictionary<int, HashSet<int>>();
        int ops = OpCount(rng);

        HashSet<int> RandomSet()
        {
            var set = new HashSet<int>();
            int size = rng.Next(0, 5) == 0 ? 0 : rng.Next(1, 12);
            while (set.Count < size)
                set.Add(Key(rng));
            return set;
        }

        MinHashSketch<int, Int32Murmur3Hasher> SketchOf(HashSet<int> set) => new(set, Precision);

        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(0, 16);
            switch (rng.Next(0, 100))
            {
                case < 40:
                {
                    HashSet<int> set = RandomSet();
                    bool added = index.TryAdd(key, SketchOf(set));
                    Check(added == model.TryAdd(key, set), $"TryAdd({key}) returned {added}");
                    break;
                }

                case < 55:
                    Check(index.Remove(key) == model.Remove(key), $"Remove({key}) disagrees with the model");
                    break;

                case < 99:
                {
                    HashSet<int> query = model.Count > 0 && rng.Next(0, 2) == 0
                        ? model.Values.ElementAt(rng.Next(0, model.Count))
                        : RandomSet();
                    var results = new List<int>();
                    int returned = index.Query(SketchOf(query), results);
                    Check(returned == results.Count, "Query's count differs from what it appended");
                    Check(results.Distinct().Count() == results.Count, "Query returned a key twice");
                    foreach (int candidate in results)
                        Check(model.ContainsKey(candidate), $"Query returned absent key {candidate}");

                    foreach (var (stored, set) in model)
                    {
                        bool returnedIt = results.Contains(stored);
                        if (set.SetEquals(query))
                            Check(returnedIt, $"an equal set ({stored}) was not returned");
                        else if (set.Count == 0 || query.Count == 0 || !set.Overlaps(query))
                            Check(!returnedIt, $"a disjoint set ({stored}) was returned");
                    }

                    break;
                }

                default:
                    index.Clear();
                    model.Clear();
                    break;
            }

            Check(index.Count == model.Count, $"Count {index.Count}, model {model.Count}");
        }

        Check(index.OrderBy(k => k).SequenceEqual(model.Keys.OrderBy(k => k)), "enumeration differs from the model");
    }

    // InvertibleBloomFilter: two overlapping sets over a domain wide enough that their difference ranges
    // from empty to hundreds of keys, a random hash count and seed, and a table sized anywhere from far too
    // small to generous. Subtraction must equal the filter of the two one-sided differences byte for byte
    // at every size; a decode must either list exactly the oracle's difference or fail and leave both
    // outputs alone, and an empty difference must always decode.
    private static void InvertibleBloomFilterCase(Random rng)
    {
        int domain = rng.Next(1, 2_000);
        var inA = new HashSet<ulong>();
        var inB = new HashSet<ulong>();
        int ops = OrderedOpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            ulong k = (ulong)rng.Next(domain);
            switch (rng.Next(3))
            {
                case 0: inA.Add(k); break;
                case 1: inB.Add(k); break;
                default: inA.Add(k); inB.Add(k); break;
            }
        }

        var onlyInA = inA.Except(inB).ToList();
        var onlyInB = inB.Except(inA).ToList();
        int hashCount = rng.Next(InvertibleBloomFilter.MinHashCount, InvertibleBloomFilter.MaxHashCount + 1);
        ulong seed = (ulong)rng.NextInt64();
        int recommended = InvertibleBloomFilter.RecommendedCellCount(onlyInA.Count + onlyInB.Count, hashCount);
        bool generous = rng.Next(2) == 0;
        int cells = generous ? recommended * 2 : rng.Next(hashCount, recommended * 2);

        var a = new InvertibleBloomFilter(inA, cells, hashCount, seed);
        a.Subtract(new InvertibleBloomFilter(inB, cells, hashCount, seed));

        var direct = new InvertibleBloomFilter(onlyInA, cells, hashCount, seed);
        foreach (ulong k in onlyInB)
            direct.Remove(k);
        Check(a.ToArray().AsSpan().SequenceEqual(direct.ToArray()), "subtracted filter differs from the filter of the difference");
        Check(a.IsEmpty == (onlyInA.Count + onlyInB.Count == 0), "IsEmpty disagrees with the oracle's difference");

        var plus = new List<ulong> { ulong.MaxValue };
        var minus = new List<ulong> { ulong.MaxValue };
        if (!a.TryDecode(plus, minus))
        {
            Check(plus.Count == 1 && minus.Count == 1, "a failed decode modified its outputs");
            Check(onlyInA.Count + onlyInB.Count > 0, "an empty difference failed to decode");
            return;
        }

        Check(plus.Skip(1).Order().SequenceEqual(onlyInA.Order()), "decoded keys only in A differ from the oracle");
        Check(minus.Skip(1).Order().SequenceEqual(onlyInB.Order()), "decoded keys only in B differ from the oracle");
    }

    // InvertibleBloomFilter's wire format: a round trip preserves every byte, and a body with random bytes
    // flipped still reads (the reader validates the shape, not the cells) and decodes to an answer or a
    // failure in bounded time. A tampered table can hold a cycle no honest filter produces, so this is
    // the case that would hang if the peel bound regressed.
    private static void InvertibleBloomFilterWireCase(Random rng)
    {
        int hashCount = rng.Next(InvertibleBloomFilter.MinHashCount, InvertibleBloomFilter.MaxHashCount + 1);
        var filter = new InvertibleBloomFilter(rng.Next(hashCount, 64), hashCount, (ulong)rng.Next(4));
        var net = new Dictionary<ulong, int>();
        int ops = OpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            ulong k = (ulong)(Key(rng) - MinKey);
            bool add = rng.Next(2) == 0;
            if (add) filter.Add(k); else filter.Remove(k);
            net[k] = net.GetValueOrDefault(k) + (add ? 1 : -1);
        }

        // The adds and removes are unclamped, so keys sit at any net count, misuse included, and the small
        // tables make keys share every cell. Against a signed-count oracle, IsEmpty holds exactly when every
        // count is zero, and a decode that succeeds implies every count is -1, 0 or +1 and lists exactly the
        // keys at +1 and -1: a key at ±2 or beyond must fail the decode rather than hide another key.
        Check(filter.IsEmpty == net.Values.All(n => n == 0), "IsEmpty disagrees with the net counts");
        var netPlus = new List<ulong>();
        var netMinus = new List<ulong>();
        if (filter.TryDecode(netPlus, netMinus))
        {
            Check(net.Values.All(n => n is >= -1 and <= 1), "a filter holding a key at a net count beyond ±1 decoded");
            Check(netPlus.Order().SequenceEqual(net.Where(p => p.Value == 1).Select(p => p.Key).Order()),
                "decoded keys at +1 differ from the net counts");
            Check(netMinus.Order().SequenceEqual(net.Where(p => p.Value == -1).Select(p => p.Key).Order()),
                "decoded keys at -1 differ from the net counts");
        }
        else
        {
            Check(netPlus.Count == 0 && netMinus.Count == 0, "a failed decode modified its outputs");
        }

        byte[] bytes = filter.ToArray();
        Check(InvertibleBloomFilter.ReadFrom(bytes).ToArray().AsSpan().SequenceEqual(bytes), "round trip changed the bytes");

        int flips = rng.Next(0, 6);
        for (int i = 0; i < flips; i++)
        {
            int at = rng.Next(InvertibleBloomFilter.HeaderSize, bytes.Length);
            bytes[at] = rng.Next(3) == 0 ? (byte)0 : (byte)rng.Next(256);
        }

        var tampered = InvertibleBloomFilter.ReadFrom(bytes);
        var plus = new List<ulong>();
        var minus = new List<ulong>();
        if (!tampered.TryDecode(plus, minus))
            Check(plus.Count == 0 && minus.Count == 0, "a failed decode of a tampered filter modified its outputs");
        else
            Check(plus.Count + minus.Count <= tampered.CellCount, "a decode listed more keys than the table has cells");
    }

    // MinHash: merge takes the per-register minimum, which is exactly the register state the
    // combined stream would have produced, so the merged sketch must compare as identical to one
    // built directly from the union.
    private static void MinHashSketchMergeCase(Random rng)
    {
        var a = new MinHashSketch<int, Int32Murmur3Hasher>(6);
        var b = new MinHashSketch<int, Int32Murmur3Hasher>(6);
        var union = new HashSet<int>();

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); union.Add(k); }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); union.Add(k); }

        a.UnionWith(b);

        Check(a.EstimateJaccard(new MinHashSketch<int, Int32Murmur3Hasher>(union, 6)) == 1d,
            "merged sketch differs from the sketch of the union");
    }

    // ThetaSketch: a merge lowers the threshold to the smaller of the two and keeps every value of
    // either operand at or below it (trimmed to k with a rebuild), so the merged sketch holds
    // exactly the values the union of the two compact snapshots holds below its threshold, and
    // counts the union exactly while it is not sampling.
    private static void ThetaSketchMergeCase(Random rng)
    {
        var a = new ThetaSketch<int, Int32Murmur3Hasher>(4);
        var b = new ThetaSketch<int, Int32Murmur3Hasher>(rng.Next(4, 6));
        var union = new HashSet<int>();

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++) { int k = rng.Next(-32, 32); a.Add(k); union.Add(k); }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++) { int k = rng.Next(-32, 32); b.Add(k); union.Add(k); }

        CompactThetaSketch<int, Int32Murmur3Hasher> expected = CompactThetaSketch<int, Int32Murmur3Hasher>.Union(a.Compact(), b.Compact());
        a.UnionWith(b);
        CompactThetaSketch<int, Int32Murmur3Hasher> merged = a.Compact();

        Check(CompactThetaSketch<int, Int32Murmur3Hasher>.Except(merged, expected).RetainedCount == 0, "merged sketch holds a value neither operand did");
        Check(CompactThetaSketch<int, Int32Murmur3Hasher>.Except(expected, merged).RetainedCount == 0, "merged sketch dropped a value below its threshold");
        if (!a.IsEstimationMode)
            Check(a.EstimateCardinality() == union.Count, $"exact merge estimated {a.EstimateCardinality()}, not {union.Count}");
    }

    // SlidingHyperLogLog routes and estimates through HyperLogLog's own code, so its oracle is exact: for
    // every window, a HyperLogLog of the same precision fed only the in-window events must give the same
    // integer. Low precision forces register collisions, the narrow time range forces equal and
    // out-of-order timestamps, and a random split exercises UnionWith against the same oracle.
    private static void SlidingHyperLogLogCase(Random rng)
    {
        int precision = rng.Next(4, 11);
        var left = new SlidingHyperLogLog<int, Int32Murmur3Hasher>(precision);
        var right = new SlidingHyperLogLog<int, Int32Murmur3Hasher>(precision);
        var events = new List<(int Key, long Time)>();

        int ops = OrderedOpCount(rng);
        for (int i = 0; i < ops; i++)
        {
            int k = OrderedKey(rng);
            long t = rng.Next(-40, 41);
            events.Add((k, t));
            (rng.Next(2) == 0 ? left : right).Add(k, t);
        }

        left.UnionWith(right);

        for (long since = -41; since <= 41; since += rng.Next(1, 12))
        {
            var oracle = new HyperLogLog<int, Int32Murmur3Hasher>(precision);
            foreach (var (k, t) in events)
            {
                if (t >= since)
                    oracle.Add(k);
            }

            long expected = oracle.EstimateCardinality();
            long actual = left.EstimateCardinality(since);
            Check(expected == actual, $"SlidingHyperLogLog(p={precision}) since {since}: estimate {actual}, oracle {expected}");
        }

        Check(left.EstimateCardinality(long.MinValue) == left.EstimateCardinality(),
            "SlidingHyperLogLog: EstimateCardinality() differs from EstimateCardinality(long.MinValue)");
    }

    // HyperLogLog: merge takes the per-register maximum, which is exactly the register state the
    // combined stream would have produced, so the merged estimate must sit within the same small
    // linear-counting slack of the exact union cardinality as a single estimator does. The tiny
    // key domain (<= 33 distinct values) keeps the union deep in the linear-counting regime, and
    // the collision-free Murmur3 hasher (as in the single-estimator case) keeps the estimate exact
    // apart from the rare register collision that can undercount by a register.
    private static void HyperLogLogMergeCase(Random rng)
    {
        var a = new HyperLogLog<int, Int32Murmur3Hasher>();
        var b = new HyperLogLog<int, Int32Murmur3Hasher>();
        var union = new HashSet<int>();

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++) { int k = Key(rng); a.Add(k); union.Add(k); }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++) { int k = Key(rng); b.Add(k); union.Add(k); }

        a.UnionWith(b);

        long estimate = a.EstimateCardinality();
        int exact = union.Count;
        Check(estimate >= exact - 3 && estimate <= exact + 1,
            $"merged cardinality estimate {estimate} not within slack of exact {exact}");
    }

    // Count-Min: merge adds counters elementwise, so the never-underestimate guarantee extends to
    // the combined stream — every element's merged estimate must be at least its summed exact
    // frequency — and the total count is exactly the sum of the two operands' totals.
    private static void CountMinSketchMergeCase(Random rng)
    {
        var a = new CountMinSketch<int, Int32WangNaiveHasher>();
        var b = new CountMinSketch<int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, long>();
        long totalA = 0, totalB = 0;

        int opsA = OpCount(rng);
        for (int i = 0; i < opsA; i++)
        {
            int k = Key(rng);
            long w = rng.Next(1, 10);
            a.Add(k, w);
            oracle[k] = oracle.GetValueOrDefault(k) + w;
            totalA += w;
        }
        int opsB = OpCount(rng);
        for (int i = 0; i < opsB; i++)
        {
            int k = Key(rng);
            long w = rng.Next(1, 10);
            b.Add(k, w);
            oracle[k] = oracle.GetValueOrDefault(k) + w;
            totalB += w;
        }

        a.UnionWith(b);

        foreach (var (k, count) in oracle)
            Check(a.EstimateCount(k) >= count, $"underestimate for {k} after merge: {a.EstimateCount(k)} < {count}");
        Check(a.TotalCount == totalA + totalB, $"merged TotalCount {a.TotalCount} != {totalA + totalB}");
    }

    // ---- multi-map ----------------------------------------------------------

    private static void CelerityMultiMapCase(Random rng)
    {
        var sut = new CelerityMultiMap<int, int, Int32WangNaiveHasher>();
        var oracle = new Dictionary<int, List<int>>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            int key = rng.Next(-4, 13);
            switch (rng.Next(0, 10))
            {
                case < 6:
                    int v = rng.Next(0, 30);
                    sut.Add(key, v);
                    if (!oracle.TryGetValue(key, out var list))
                        oracle[key] = list = new List<int>();
                    list.Add(v);
                    break;
                case < 9:
                    int rv = rng.Next(0, 30);
                    bool expected = oracle.TryGetValue(key, out var l) && l.Remove(rv);
                    if (expected && oracle[key].Count == 0)
                        oracle.Remove(key);
                    Check(sut.Remove(key, rv) == expected, $"Remove({key},{rv})");
                    break;
                default:
                    Check(sut.RemoveAll(key) == oracle.Remove(key), $"RemoveAll({key})");
                    break;
            }
        }

        Check(sut.Count == oracle.Count, $"Count {sut.Count} != {oracle.Count}");
        int valueCount = oracle.Values.Sum(x => x.Count);
        Check(sut.ValueCount == valueCount, $"ValueCount {sut.ValueCount} != {valueCount}");
        for (int k = -4; k <= 12; k++)
        {
            bool present = oracle.TryGetValue(k, out var expectedList);
            Check(sut.ContainsKey(k) == present, $"ContainsKey({k})");
            int[] actual = [.. sut[k]];
            int[] want = present ? expectedList!.ToArray() : [];
            Check(actual.Length == want.Length, $"group[{k}] length {actual.Length} != {want.Length}");
            for (int j = 0; j < want.Length; j++)
                Check(actual[j] == want[j], $"group[{k}][{j}] {actual[j]} != {want[j]}");
        }
    }

    // ---- frozen (build-once) ------------------------------------------------

    private static void FrozenCase(Random rng)
    {
        // Mostly a small key universe, which the build places perfectly. One case in eight draws
        // 110 to 334 distinct keys, where the build runs the perfect-hash search and usually falls
        // back after it; another draws hundreds to thousands, past the 333 where it stops searching.
        // Both put the half-full linear-probing layout and its occupied-slot enumeration under the
        // same checks.
        int band = rng.Next(8);
        int universe = band switch { 0 => 3000, 1 => 100_000, _ => 60 };
        var oracle = new Dictionary<string, int>();
        int entries = band switch { 0 => rng.Next(400, 2000), 1 => rng.Next(110, 335), _ => rng.Next(0, 40) };
        for (int i = 0; i < entries; i++)
            oracle[$"key_{rng.Next(0, universe)}"] = Value(rng); // last write wins -> unique keys

        var frozen = new FrozenCelerityDictionary<int>(oracle);

        Check(frozen.Count == oracle.Count, $"Count {frozen.Count} != {oracle.Count}");
        foreach (var kv in oracle)
            Check(frozen.TryGetValue(kv.Key, out int av) && av == kv.Value, $"lookup({kv.Key}) missing/wrong");
        for (int k = universe; k <= universe + 10; k++)
            Check(!frozen.ContainsKey($"key_{k}"), $"absent key_{k} reported present");
        for (int i = 0; i < 4; i++)
        {
            int v = Value(rng);
            Check(frozen.ContainsValue(v) == oracle.ContainsValue(v), $"ContainsValue({v}) disagrees");
        }

        int seen = 0;
        foreach (var kv in frozen)
        {
            Check(oracle.TryGetValue(kv.Key, out int ov) && ov == kv.Value, $"enumeration wrong for {kv.Key}");
            seen++;
        }
        Check(seen == oracle.Count, $"enumeration count {seen} != {oracle.Count}");
    }

    private static void StringInternTableCase(Random rng)
    {
        // A tiny, duplicate-rich token universe so hits dominate misses and probe chains stay
        // dense; the table starts undersized so the run drives several resizes.
        var table = new StringInternTable(capacity: 2);

        // The oracle maps a token's contents to the canonical instance first handed out.
        var oracle = new Dictionary<string, string>(StringComparer.Ordinal);

        int steps = rng.Next(0, 400);
        for (int i = 0; i < steps; i++)
        {
            string token = $"tok_{rng.Next(0, 30)}";
            int op = rng.Next(100);

            if (op < 50)
            {
                // Intern from a span carved out of a larger buffer — the parser shape. Only a
                // miss may materialize a string; a hit must return the instance already held.
                string padded = $"<<{token}>>";
                string interned = table.GetOrAdd(padded.AsSpan(2, token.Length));

                Check(interned == token, $"GetOrAdd(span) returned {interned} for {token}");
                if (oracle.TryGetValue(token, out string? canonical))
                    Check(ReferenceEquals(canonical, interned), $"GetOrAdd(span) re-allocated {token}");
                else
                    oracle[token] = interned;
            }
            else if (op < 70)
            {
                string supplied = new string(token.ToCharArray());
                string interned = table.GetOrAdd(supplied);

                if (oracle.TryGetValue(token, out string? canonical))
                    Check(ReferenceEquals(canonical, interned), $"GetOrAdd(string) re-allocated {token}");
                else
                {
                    Check(ReferenceEquals(supplied, interned), $"GetOrAdd(string) did not adopt {token}");
                    oracle[token] = interned;
                }
            }
            else if (op < 90)
            {
                bool expected = oracle.TryGetValue(token, out string? canonical);
                bool actual = table.TryGet(token.AsSpan(), out string? found);
                Check(expected == actual, $"TryGet({token}) {actual} != {expected}");
                Check(!expected || ReferenceEquals(canonical, found), $"TryGet({token}) returned a non-canonical instance");
                Check(table.Contains(token.AsSpan()) == expected, $"Contains(span {token}) != {expected}");
                Check(table.Contains(token) == expected, $"Contains(string {token}) != {expected}");
            }
            else
            {
                int seen = 0;
                foreach (string s in table)
                {
                    Check(oracle.TryGetValue(s, out string? canonical) && ReferenceEquals(canonical, s),
                        $"enumeration yielded a non-canonical or absent {s}");
                    seen++;
                }
                Check(seen == oracle.Count, $"enumeration count {seen} != {oracle.Count}");
            }

            Check(table.Count == oracle.Count, $"Count {table.Count} != {oracle.Count}");
        }
    }

    private static void FrozenSetCase(Random rng)
    {
        // A deliberately tiny, duplicate-rich element universe so the build's dedupe fires
        // densely; such sets are placed perfectly. One case in eight draws 110 to 334 distinct
        // elements instead, where the build runs the perfect-hash search and usually falls back
        // after it, and another hundreds to thousands, past the 333 where it stops searching. Both
        // put the half-full linear-probing layout and its occupied-slot enumeration under the same
        // checks.
        int band = rng.Next(8);
        int universe = band switch { 0 => 3000, 1 => 100_000, _ => 30 };
        var sourceList = new List<string>();
        var oracle = new HashSet<string>();
        int entries = band switch { 0 => rng.Next(400, 3000), 1 => rng.Next(110, 335), _ => rng.Next(0, 50) };
        for (int i = 0; i < entries; i++)
        {
            string item = $"item_{rng.Next(0, universe)}";
            sourceList.Add(item); // duplicates allowed in the source
            oracle.Add(item);
        }

        var frozen = new FrozenCeleritySet(sourceList);

        Check(frozen.Count == oracle.Count, $"Count {frozen.Count} != {oracle.Count}");
        foreach (string item in oracle)
            Check(frozen.Contains(item), $"Contains({item}) missing");
        for (int k = universe; k <= universe + 10; k++)
            Check(!frozen.Contains($"item_{k}"), $"absent item_{k} reported present");

        int seen = 0;
        foreach (string item in frozen)
        {
            Check(oracle.Contains(item), $"enumeration yielded absent {item}");
            seen++;
        }
        Check(seen == oracle.Count, $"enumeration count {seen} != {oracle.Count}");

        // Set-algebra parity against the BCL oracle.
        Check(frozen.SetEquals(oracle) == oracle.SetEquals(oracle), "SetEquals(self)");
        Check(frozen.IsSupersetOf(oracle) == oracle.IsSupersetOf(oracle), "IsSupersetOf(self)");
    }

    // Spreads a small int across the 64-bit space so the long collections see
    // high-bit-only differences, not just sign-extended small ints.
    private static long Spread(int k) => (long)k << 33 | (uint)k;

    /// <summary>Formats a one-line summary of the registered targets.</summary>
    public static string TargetList()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < All.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(All[i].Name);
        }
        return sb.ToString();
    }

    // ---- the IHashProvider64 path on six sketches (one-directional) --------

    // These six sketches take a hasher's 64-bit surface when it provides one (#304), which is a
    // *different* code path from the widened 32-bit one the cases above drive: the hash is the
    // hasher's own ulong rather than a SplitMix64 / fmix64 avalanche of a 32-bit code, so the
    // fingerprint, bucket-index and register-rank derivations all see different bits. These cases
    // mirror their 32-bit siblings over `long` keys with Int64WangHasher (which implements
    // IHashProvider64<long>) so the new path is reconciled against the same BCL oracles.

    private const long MinKey64 = -8L;
    private const long MaxKey64 = 24L;

    private static long Key64(Random rng) => rng.NextInt64(MinKey64, MaxKey64 + 1);

    private static void BloomFilterHash64Case(Random rng)
    {
        var sut = new BloomFilter<long, Int64WangHasher>(64);
        var oracle = new HashSet<long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = Key64(rng);
            switch (rng.Next(0, 10))
            {
                case < 9: sut.Add(item); oracle.Add(item); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        foreach (long k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");
    }

    private static void CuckooFilterHash64Case(Random rng)
    {
        var sut = new CuckooFilter<long, Int64WangHasher>(512);
        var oracle = new Dictionary<long, int>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = Key64(rng);
            switch (rng.Next(0, 10))
            {
                case < 7:
                    if (sut.TryAdd(item))
                        oracle[item] = oracle.TryGetValue(item, out int c) ? c + 1 : 1;
                    break;
                case < 9:
                    if (oracle.TryGetValue(item, out int n) && n > 0)
                    {
                        Check(sut.Remove(item), $"present element {item} failed to remove");
                        if (n == 1) oracle.Remove(item);
                        else oracle[item] = n - 1;
                    }
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        foreach (var kv in oracle)
            if (kv.Value > 0)
                Check(sut.Contains(kv.Key), $"false negative for {kv.Key}");
    }

    private static void XorFilterHash64Case(Random rng)
    {
        var oracle = new HashSet<long>();
        int size = OpCount(rng);
        for (int i = 0; i < size; i++)
            oracle.Add(Key64(rng));

        var sut = new XorFilter<long, Int64WangHasher>(oracle);

        // hash64shift is a bijection on 64 bits, so unlike the naive-hasher case above no two
        // distinct longs can share a key: the distinct count must match the oracle exactly.
        Check(sut.Count == oracle.Count, $"distinct count {sut.Count} != oracle {oracle.Count}");

        foreach (long k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");

        if (oracle.Count == 0)
            for (long k = MinKey64; k <= MaxKey64; k++)
                Check(!sut.Contains(k), $"empty xor filter reported {k} present");
    }

    private static void BinaryFuseFilterHash64Case(Random rng)
    {
        var oracle = new HashSet<long>();
        int size = OpCount(rng);
        for (int i = 0; i < size; i++)
            oracle.Add(Key64(rng));

        var sut = new BinaryFuseFilter<long, Int64WangHasher>(oracle);

        // A bijective 64-bit hasher: no two distinct longs share a key, so the count is exact.
        Check(sut.Count == oracle.Count, $"distinct count {sut.Count} != oracle {oracle.Count}");

        foreach (long k in oracle)
            Check(sut.Contains(k), $"false negative for {k}");

        if (oracle.Count == 0)
            for (long k = MinKey64; k <= MaxKey64; k++)
                Check(!sut.Contains(k), $"empty binary fuse filter reported {k} present");
    }

    private static void HyperLogLogHash64Case(Random rng)
    {
        var sut = new HyperLogLog<long, Int64WangHasher>();
        var oracle = new HashSet<long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = Key64(rng);
            switch (rng.Next(0, 10))
            {
                case < 9: sut.Add(item); oracle.Add(item); break;
                default: sut.Clear(); oracle.Clear(); break;
            }
        }

        long estimate = sut.EstimateCardinality();
        int exact = oracle.Count;
        Check(estimate >= exact - 3 && estimate <= exact + 1,
            $"cardinality estimate {estimate} not within slack of exact {exact}");
    }

    private static void CountMinSketchHash64Case(Random rng)
    {
        var sut = new CountMinSketch<long, Int64WangHasher>();
        var oracle = new Dictionary<long, long>();
        int ops = OpCount(rng);

        for (int i = 0; i < ops; i++)
        {
            long item = Key64(rng);
            switch (rng.Next(0, 10))
            {
                case < 7:
                    sut.Add(item);
                    oracle[item] = oracle.TryGetValue(item, out long c) ? c + 1 : 1;
                    break;
                case < 9:
                    int weight = rng.Next(1, 20);
                    sut.Add(item, weight);
                    oracle[item] = oracle.TryGetValue(item, out long w) ? w + weight : weight;
                    break;
                default:
                    sut.Clear();
                    oracle.Clear();
                    break;
            }
        }

        foreach (var kv in oracle)
            Check(sut.EstimateCount(kv.Key) >= kv.Value,
                $"underestimate for {kv.Key}: {sut.EstimateCount(kv.Key)} < {kv.Value}");
    }

    // ---- Celerity.Sorting ---------------------------------------------------------------------
    //
    // The sorters hold no long-lived state, so a case is one randomized span reconciled against
    // Array.Sort rather than an operation sequence. What this de-risks is the key transform: the
    // signed and IEEE-754 orderings are the part of a radix sort that fails silently, producing a
    // plausible-looking but wrongly ordered block instead of a crash. Key domains are deliberately
    // mixed - narrow (only the low digit differs), full-width, and duplicate-heavy.

    private static void RadixSortCase(Random rng)
    {
        int length = rng.Next(0, 400);
        int shape = rng.Next(0, 3);

        int[] keys = new int[length];
        for (int i = 0; i < length; i++)
        {
            keys[i] = shape switch
            {
                0 => rng.Next(0, 200),                      // one digit differs: most passes skip
                1 => rng.Next(-6, 7),                       // duplicate-heavy, both signs
                _ => rng.Next(int.MinValue, int.MaxValue),  // full width
            };
        }

        int[] payload = new int[length];
        for (int i = 0; i < length; i++)
            payload[i] = i;

        int[] expectedKeys = (int[])keys.Clone();
        Array.Sort(expectedKeys);

        int[] actualKeys = (int[])keys.Clone();
        RadixSort.Sort(actualKeys.AsSpan());
        Check(actualKeys.AsSpan().SequenceEqual(expectedKeys), "RadixSort key order diverged from Array.Sort");

        // Key+payload: the keys must match, and equal keys must keep their input order - which
        // Array.Sort does not promise, so stability is checked directly rather than against it.
        int[] pairKeys = (int[])keys.Clone();
        int[] pairValues = (int[])payload.Clone();
        RadixSort.Sort<int>(pairKeys.AsSpan(), pairValues.AsSpan());
        Check(pairKeys.AsSpan().SequenceEqual(expectedKeys), "RadixSort key+payload key order diverged");
        for (int i = 1; i < length; i++)
        {
            Check(pairKeys[i] != pairKeys[i - 1] || pairValues[i] > pairValues[i - 1],
                $"RadixSort key+payload was not stable at {i}");
        }

        // ArgSort must leave the keys alone and rank them into the same order as a permutation.
        int[] indices = new int[length];
        RadixSort.ArgSort(keys, indices.AsSpan());
        for (int i = 0; i < length; i++)
            Check(keys[indices[i]] == expectedKeys[i], $"RadixSort.ArgSort disagreed at {i}");

        // Doubles, where the sign/exponent transform is the risky part. NaN is excluded on purpose:
        // this type orders NaN by bit pattern where Array.Sort moves every NaN to the front.
        double[] reals = new double[length];
        for (int i = 0; i < length; i++)
        {
            reals[i] = rng.Next(0, 8) switch
            {
                0 => 0d,
                1 => -0d,
                2 => double.PositiveInfinity,
                3 => double.NegativeInfinity,
                _ => (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-30, 30)),
            };
        }

        double[] expectedReals = (double[])reals.Clone();
        Array.Sort(expectedReals);
        RadixSort.Sort(reals.AsSpan());
        for (int i = 0; i < length; i++)
            Check(reals[i] == expectedReals[i], $"RadixSort double order diverged from Array.Sort at {i}");
    }

    // StringSort's risky part is the packed four-character window: a string that ends inside it and
    // a string holding U+0000 there pack the same, and the split between them is where a wrong
    // branch yields a plausible order with one block misplaced. So the alphabets make those
    // collisions common: a tiny one with NUL, the full code-unit range weighted to U+0000 and
    // U+FFFF, and shared-prefix keys long enough to take many windows. The oracle is LINQ's stable
    // OrderBy with the ordinal comparer, which is the exact order all three entry points promise.
    private static void StringSortCase(Random rng)
    {
        int length = rng.Next(0, 600);
        int shape = rng.Next(0, 4);

        string?[] keys = new string?[length];
        for (int i = 0; i < length; i++)
        {
            keys[i] = shape switch
            {
                0 => RandomString(rng, rng.Next(0, 13), "\0ab"),
                1 => RandomCodeUnits(rng, rng.Next(0, 10)),
                2 => "https://api.example.com/v2/" + RandomString(rng, rng.Next(0, 12), "ab/"),
                _ => rng.Next(0, 6) == 0 ? null : RandomString(rng, rng.Next(0, 6), "abc"),
            };
        }

        int[] expected = Enumerable.Range(0, length).OrderBy(i => keys[i], StringComparer.Ordinal).ToArray();

        string?[] sorted = (string?[])keys.Clone();
        StringSort.Sort(sorted.AsSpan()!);
        for (int i = 0; i < length; i++)
            Check(ReferenceEquals(sorted[i], keys[expected[i]]), $"StringSort keys diverged from a stable ordinal sort at {i}");

        string?[] pairKeys = (string?[])keys.Clone();
        int[] pairValues = Enumerable.Range(0, length).ToArray();
        StringSort.Sort(pairKeys.AsSpan()!, pairValues.AsSpan());
        for (int i = 0; i < length; i++)
        {
            Check(pairValues[i] == expected[i], $"StringSort key+payload diverged at {i}");
            Check(ReferenceEquals(pairKeys[i], keys[expected[i]]), $"StringSort key+payload keys diverged at {i}");
        }

        int[] indices = new int[length];
        StringSort.ArgSort(keys!, indices.AsSpan());
        for (int i = 0; i < length; i++)
            Check(indices[i] == expected[i], $"StringSort.ArgSort diverged at {i}");

        static string RandomString(Random rng, int length, string alphabet)
        {
            char[] chars = new char[length];
            for (int i = 0; i < length; i++)
                chars[i] = alphabet[rng.Next(alphabet.Length)];
            return new string(chars);
        }

        static string RandomCodeUnits(Random rng, int length)
        {
            char[] chars = new char[length];
            for (int i = 0; i < length; i++)
            {
                int pick = rng.Next(0, 8);
                chars[i] = pick == 0 ? '\0' : pick == 1 ? '\uFFFF' : (char)rng.Next(0, 0x10000);
            }

            return new string(chars);
        }
    }

    private static void CountingSortCase(Random rng)
    {
        int length = rng.Next(0, 400);
        int min = rng.Next(-50, 50);
        int max = min + rng.Next(0, 60);

        int[] keys = new int[length];
        int[] payload = new int[length];
        for (int i = 0; i < length; i++)
        {
            keys[i] = rng.Next(min, max + 1);
            payload[i] = i;
        }

        int[] expected = (int[])keys.Clone();
        Array.Sort(expected);

        int[] actual = (int[])keys.Clone();
        CountingSort.Sort(actual.AsSpan(), min, max);
        Check(actual.AsSpan().SequenceEqual(expected), "CountingSort key order diverged from Array.Sort");

        int[] pairKeys = (int[])keys.Clone();
        int[] pairValues = (int[])payload.Clone();
        CountingSort.Sort<int>(pairKeys.AsSpan(), pairValues.AsSpan(), min, max);
        Check(pairKeys.AsSpan().SequenceEqual(expected), "CountingSort key+payload key order diverged");
        for (int i = 1; i < length; i++)
        {
            Check(pairKeys[i] != pairKeys[i - 1] || pairValues[i] > pairValues[i - 1],
                $"CountingSort key+payload was not stable at {i}");
        }

        // The byte-keyed form over the same data, shifted into range.
        byte[] bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)(keys[i] - min);

        byte[] expectedBytes = (byte[])bytes.Clone();
        Array.Sort(expectedBytes);
        CountingSort.Sort(bytes.AsSpan());
        Check(bytes.AsSpan().SequenceEqual(expectedBytes), "CountingSort byte order diverged from Array.Sort");
    }

    private static void PartialSortCase(Random rng)
    {
        int length = rng.Next(0, 400);
        int count = length == 0 ? 0 : rng.Next(0, length + 1);

        int[] values = new int[length];
        for (int i = 0; i < length; i++)
        {
            // Half the cases are duplicate-heavy, which is what the three-way partition exists for.
            values[i] = rng.Next(2) == 0 ? rng.Next(-4, 5) : rng.Next();
        }

        int[] sorted = (int[])values.Clone();
        Array.Sort(sorted);

        int[] selected = (int[])values.Clone();
        PartialSort.Select(selected.AsSpan(), count);
        int[] prefix = selected.Take(count).ToArray();
        Array.Sort(prefix);
        Check(prefix.AsSpan().SequenceEqual(sorted.AsSpan(0, count)),
            "PartialSort.Select did not bring the smallest count elements to the front");

        int[] wholeSelected = (int[])selected.Clone();
        Array.Sort(wholeSelected);
        Check(wholeSelected.AsSpan().SequenceEqual(sorted), "PartialSort.Select did not preserve the multiset");

        int[] partiallySorted = (int[])values.Clone();
        PartialSort.Sort(partiallySorted.AsSpan(), count);
        Check(partiallySorted.AsSpan(0, count).SequenceEqual(sorted.AsSpan(0, count)),
            "PartialSort.Sort did not order the smallest count elements");

        // Snapshot before the call, and compare element-for-element afterwards: comparing sorted
        // copies would only prove the multiset survived, which an in-place reordering also does.
        int[] before = (int[])values.Clone();

        int k = Math.Min(length, rng.Next(0, 40));
        int[] top = new int[k];
        int written = PartialSort.TopK<int>(values, top.AsSpan());
        Check(written == k, $"PartialSort.TopK wrote {written} of {k}");
        for (int i = 0; i < k; i++)
            Check(top[i] == sorted[length - 1 - i], $"PartialSort.TopK disagreed at {i}");

        Check(values.AsSpan().SequenceEqual(before), "PartialSort.TopK modified its source");
    }

    // KWayMerge against a stable LINQ OrderBy of the concatenated runs. Elements carry a tag the comparer
    // ignores, so the check is of stability as well as order; run counts reach past the 128-run stack limit.
    private static void KWayMergeCase(Random rng)
    {
        int runCount = rng.Next(0, 4) switch { 0 => rng.Next(0, 3), 1 => rng.Next(3, 17), 2 => rng.Next(17, 129), _ => rng.Next(129, 400) };
        int keyRange = rng.Next(1, 1_000);
        var runs = new (int Key, int Tag)[runCount][];
        int tag = 0;
        for (int r = 0; r < runCount; r++)
        {
            var run = new (int Key, int Tag)[rng.Next(4) == 0 ? 0 : rng.Next(1, 30)];
            for (int i = 0; i < run.Length; i++)
                run[i] = (rng.Next(keyRange), tag++);
            runs[r] = run.OrderBy(e => e.Key).ToArray();
        }

        var source = runs.SelectMany(r => r).ToArray();
        var expected = source.OrderBy(e => e.Key).ToArray();

        var destination = new (int Key, int Tag)[source.Length];
        KWayMerge.Merge(source, runs.Select(r => r.Length).ToArray(), destination.AsSpan(), default(TupleKeyComparer));
        Check(destination.AsSpan().SequenceEqual(expected), "KWayMerge.Merge diverged from a stable sort");

        var lazy = KWayMerge.Merge(runs, default(TupleKeyComparer)).ToArray();
        Check(lazy.AsSpan().SequenceEqual(expected), "KWayMerge lazy merge diverged from a stable sort");
    }

    // StableSort against a stable LINQ OrderBy. Elements carry a tag the comparer ignores, so the check is
    // of stability as well as order. The input is built from runs of random lengths, each left as drawn,
    // sorted ascending or sorted descending, so the run finder, the reversal and every merge shape are hit;
    // the key+payload form is checked against the same oracle.
    private static void StableSortCase(Random rng)
    {
        int length = rng.Next(0, 4) switch { 0 => rng.Next(0, 17), 1 => rng.Next(17, 100), 2 => rng.Next(100, 1_000), _ => rng.Next(1_000, 5_000) };
        int keyRange = rng.Next(1, 1_000);
        var items = new (int Key, int Tag)[length];
        for (int start = 0; start < length;)
        {
            int runLength = Math.Min(length - start, rng.Next(1, 200));
            for (int i = start; i < start + runLength; i++)
                items[i] = (rng.Next(keyRange), i);

            int shape = rng.Next(3);
            if (shape > 0)
            {
                Array.Sort(items, start, runLength, Comparer<(int Key, int Tag)>.Create((x, y) => x.Key.CompareTo(y.Key)));
                if (shape == 2)
                    Array.Reverse(items, start, runLength);

                // Re-tag in position order so the tags still record the input order the sort must keep.
                for (int i = start; i < start + runLength; i++)
                    items[i].Tag = i;
            }

            start += runLength;
        }

        var expected = items.OrderBy(e => e.Key).ToArray();

        var keysOnly = ((int Key, int Tag)[])items.Clone();
        StableSort.Sort(keysOnly.AsSpan(), default(TupleKeyComparer));
        Check(keysOnly.AsSpan().SequenceEqual(expected), "StableSort.Sort diverged from a stable sort");

        int[] keys = items.Select(e => e.Key).ToArray();
        int[] tags = items.Select(e => e.Tag).ToArray();
        StableSort.Sort(keys.AsSpan(), tags.AsSpan());
        Check(keys.AsSpan().SequenceEqual(expected.Select(e => e.Key).ToArray()), "StableSort key+payload keys diverged");
        Check(tags.AsSpan().SequenceEqual(expected.Select(e => e.Tag).ToArray()), "StableSort key+payload payload diverged from a stable sort");
    }

    private readonly struct TupleKeyComparer : IComparer<(int Key, int Tag)>
    {
        public int Compare((int Key, int Tag) x, (int Key, int Tag) y) => x.Key.CompareTo(y.Key);
    }

    // MortonCurve / HilbertCurve against a bit-by-bit interleave and the properties each curve promises.
    // The oracle here is not a BCL type — the BCL has no bit-interleave at all, which is why these ship —
    // so it is the slow, literal definition of the encoding, written out one bit at a time.
    private static void SpaceFillingCurveCase(Random rng)
    {
        uint x = NextCoordinate(rng, uint.MaxValue);
        uint y = NextCoordinate(rng, uint.MaxValue);

        ulong morton = MortonCurve.Encode2D(x, y);
        Check(morton == NaiveInterleave2D(x, y), $"MortonCurve.Encode2D({x}, {y}) diverged from a bit-by-bit interleave");
        Check(MortonCurve.Decode2D(morton) == (x, y), $"MortonCurve.Decode2D did not recover ({x}, {y})");

        ulong hilbert = HilbertCurve.Encode2D(x, y);
        Check(HilbertCurve.Decode2D(hilbert) == (x, y), $"HilbertCurve.Decode2D did not recover ({x}, {y})");

        // Both 2-D forms fill the 64-bit key exactly, so an arbitrary key must survive the other direction too.
        ulong key = ((ulong)(uint)rng.Next() << 32) | (uint)rng.Next();
        var (mx, my) = MortonCurve.Decode2D(key);
        Check(MortonCurve.Encode2D(mx, my) == key, $"MortonCurve is not a bijection at {key}");
        var (hx, hy) = HilbertCurve.Decode2D(key);
        Check(HilbertCurve.Encode2D(hx, hy) == key, $"HilbertCurve is not a bijection at {key}");

        // Adjacency is the property Hilbert exists for: stepping the index moves one cell along one axis.
        AssertHilbertRun2D(key & ~0xFFUL);

        uint x3 = NextCoordinate(rng, MortonCurve.MaxCoordinate3D);
        uint y3 = NextCoordinate(rng, MortonCurve.MaxCoordinate3D);
        uint z3 = NextCoordinate(rng, MortonCurve.MaxCoordinate3D);

        ulong morton3 = MortonCurve.Encode3D(x3, y3, z3);
        Check(morton3 == NaiveInterleave3D(x3, y3, z3), $"MortonCurve.Encode3D({x3}, {y3}, {z3}) diverged from a bit-by-bit interleave");
        Check(morton3 < 1UL << 63, "MortonCurve.Encode3D set the unused top bit");
        Check(MortonCurve.Decode3D(morton3) == (x3, y3, z3), $"MortonCurve.Decode3D did not recover ({x3}, {y3}, {z3})");

        ulong hilbert3 = HilbertCurve.Encode3D(x3, y3, z3);
        Check(hilbert3 < 1UL << 63, "HilbertCurve.Encode3D set the unused top bit");
        Check(HilbertCurve.Decode3D(hilbert3) == (x3, y3, z3), $"HilbertCurve.Decode3D did not recover ({x3}, {y3}, {z3})");

        AssertHilbertRun3D(hilbert3 & ~0xFFUL);
    }

    // Half the draws hug a power-of-two boundary, where a bit-spread that is off by one lane shows up.
    private static uint NextCoordinate(Random rng, uint max)
    {
        if (rng.Next(2) == 0)
        {
            int bit = rng.Next(0, 32);
            return (uint)Math.Clamp((1L << bit) + rng.Next(-1, 2), 0, max);
        }

        return (uint)rng.NextInt64(0, (long)max + 1);
    }

    private static void AssertHilbertRun2D(ulong start)
    {
        var (x, y) = HilbertCurve.Decode2D(start);
        for (ulong i = 1; i <= 64; i++)
        {
            var (nx, ny) = HilbertCurve.Decode2D(start + i);
            long step = Math.Abs((long)nx - x) + Math.Abs((long)ny - y);
            Check(step == 1, $"HilbertCurve 2-D adjacency broke stepping to index {start + i}");
            (x, y) = (nx, ny);
        }
    }

    private static void AssertHilbertRun3D(ulong start)
    {
        var (x, y, z) = HilbertCurve.Decode3D(start);
        for (ulong i = 1; i <= 64; i++)
        {
            var (nx, ny, nz) = HilbertCurve.Decode3D(start + i);
            long step = Math.Abs((long)nx - x) + Math.Abs((long)ny - y) + Math.Abs((long)nz - z);
            Check(step == 1, $"HilbertCurve 3-D adjacency broke stepping to index {start + i}");
            (x, y, z) = (nx, ny, nz);
        }
    }

    private static ulong NaiveInterleave2D(uint x, uint y)
    {
        ulong code = 0;
        for (int bit = 0; bit < 32; bit++)
        {
            code |= (ulong)((x >> bit) & 1) << (2 * bit);
            code |= (ulong)((y >> bit) & 1) << ((2 * bit) + 1);
        }

        return code;
    }

    private static ulong NaiveInterleave3D(uint x, uint y, uint z)
    {
        ulong code = 0;
        for (int bit = 0; bit < 21; bit++)
        {
            code |= (ulong)((x >> bit) & 1) << (3 * bit);
            code |= (ulong)((y >> bit) & 1) << ((3 * bit) + 1);
            code |= (ulong)((z >> bit) & 1) << ((3 * bit) + 2);
        }

        return code;
    }

    // ---- Celerity.Statistics ------------------------------------------------------------------

    /// <summary>
    /// Reconciles <see cref="DDSketch"/> against the exact answer: every value it consumed, sorted.
    /// The bin budget is far wider than the value range the case generates, so nothing collapses and
    /// the relative-accuracy guarantee is claimed everywhere it is checked.
    /// </summary>
    private static void DDSketchCase(Random rng)
    {
        double accuracy = rng.Next(3) switch
        {
            0 => 0.01,
            1 => 0.05,
            _ => 0.2,
        };

        int length = rng.Next(1, 400);
        double[] values = new double[length];
        for (int i = 0; i < length; i++)
        {
            // Magnitudes inside [1e-3, 1e3], with a share of negatives and of exact zeros, so both
            // ladders and the zero counter are exercised.
            double magnitude = Math.Pow(10, (rng.NextDouble() * 6) - 3);
            values[i] = rng.Next(8) switch
            {
                0 => 0d,
                1 or 2 => -magnitude,
                _ => magnitude,
            };
        }

        var sketch = new DDSketch(accuracy, 16384);
        foreach (double value in values)
            sketch.Add(value);

        Check(!sketch.HasCollapsed, "DDSketch collapsed on a range its budget was sized for");
        Check(sketch.Count == length, "DDSketch lost values");
        Check(sketch.Min == values.Min(), "DDSketch reported the wrong minimum");
        Check(sketch.Max == values.Max(), "DDSketch reported the wrong maximum");

        double[] sorted = (double[])values.Clone();
        Array.Sort(sorted);

        foreach (double quantile in new[] { 0d, 0.1, 0.25, 0.5, 0.75, 0.9, 1d })
        {
            double expected = sorted[(int)(quantile * (sorted.Length - 1))];
            double actual = sketch.GetQuantile(quantile);
            double magnitude = Math.Abs(expected);

            // The bound is attained with equality for a value sitting on a bucket boundary, so the
            // comparison carries a few ulps of slack.
            Check(
                Math.Abs(actual - expected) <= (accuracy * magnitude) + (magnitude * 1e-12),
                FormattableString.Invariant($"DDSketch q={quantile} reported {actual}, outside {accuracy} of {expected}"));
        }

        // Sharding the same stream must produce bucket-identical state, so every quantile matches
        // exactly rather than approximately.
        var merged = new DDSketch(accuracy, 16384);
        var shardA = new DDSketch(accuracy, 16384);
        var shardB = new DDSketch(accuracy, 16384);
        for (int i = 0; i < length; i++)
            ((i % 2 == 0) ? shardA : shardB).Add(values[i]);

        merged.Merge(shardA);
        merged.Merge(shardB);

        Check(merged.Count == sketch.Count, "DDSketch merge lost values");
        foreach (double quantile in new[] { 0d, 0.5, 1d })
        {
            Check(
                merged.GetQuantile(quantile) == sketch.GetQuantile(quantile),
                FormattableString.Invariant($"DDSketch merge diverged from a whole-stream sketch at q={quantile}"));
        }
    }

    /// <summary>
    /// Reconciles <see cref="RunningStatistics"/> against a two-pass computation of the same
    /// moments, and its merge against a single pass over the whole stream.
    /// </summary>
    private static void RunningStatisticsCase(Random rng)
    {
        int length = rng.Next(4, 400);
        double offset = rng.Next(4) switch
        {
            0 => 0d,
            1 => 1e6,
            2 => -1e5,
            _ => 1e9,
        };

        double[] values = new double[length];
        for (int i = 0; i < length; i++)
            values[i] = offset + ((rng.NextDouble() * 200) - 100);

        var stats = new RunningStatistics(values);

        // The reference mean is summed in a shifted frame with Kahan compensation. A plain sum of
        // 1e9-scale values loses enough of the mean for the reference m3 to be wrong by more than
        // the accumulator being checked — which is the whole reason this type exists.
        double shift = values[0];
        double sum = 0;
        double compensation = 0;
        foreach (double value in values)
        {
            double y = (value - shift) - compensation;
            double t = sum + y;
            compensation = (t - sum) - y;
            sum = t;
        }

        double mean = shift + (sum / length);

        double m2 = 0;
        double m3 = 0;
        foreach (double value in values)
        {
            double d = value - mean;
            m2 += d * d;
            m3 += d * d * d;
        }

        m2 /= length;
        m3 /= length;

        Check(stats.Count == length, "RunningStatistics lost values");
        Check(Close(stats.Mean, mean, 1e-9), "RunningStatistics diverged on the mean");
        Check(Close(stats.PopulationVariance, m2, 1e-7), "RunningStatistics diverged on the variance");
        Check(stats.Min == values.Min(), "RunningStatistics reported the wrong minimum");
        Check(stats.Max == values.Max(), "RunningStatistics reported the wrong maximum");

        if (m2 > 0)
        {
            // Skewness is a ratio whose numerator is an almost total cancellation, so both sides
            // of this comparison carry real absolute error even though neither is wrong. The
            // floor is set for a dimensionless quantity: a mis-derived recurrence is off by
            // order one, not by a nanosecond of rounding.
            double skewness = m3 / Math.Pow(m2, 1.5);
            Check(
                Math.Abs(stats.Skewness - skewness) <= 1e-6 + (Math.Abs(skewness) * 1e-5),
                "RunningStatistics diverged on the skewness");
        }

        // An uneven split, because Chan's formulas weight each side by its own count.
        int cut = rng.Next(1, length);
        var merged = new RunningStatistics(values.AsSpan(0, cut));
        merged.Merge(new RunningStatistics(values.AsSpan(cut)));

        Check(merged.Count == length, "RunningStatistics merge lost values");
        Check(Close(merged.Mean, stats.Mean, 1e-9), "RunningStatistics merge diverged on the mean");
        Check(Close(merged.PopulationVariance, stats.PopulationVariance, 1e-7),
            "RunningStatistics merge diverged on the variance");
    }

    /// <summary>
    /// Reconciles <see cref="RunningCovariance"/> against a shifted two-pass computation of the
    /// same co-moments, its blocked span overload against per-pair adds, and its merge against a
    /// single pass over the whole stream.
    /// </summary>
    private static void RunningCovarianceCase(Random rng)
    {
        int length = rng.Next(2, 1_100);
        double offset = rng.Next(4) switch
        {
            0 => 0d,
            1 => 1e6,
            2 => -1e5,
            _ => 1e9,
        };

        // Sometimes one coordinate is constant, sometimes a repeated value with no exact mean,
        // so the zero-spread contract is fuzzed alongside the ordinary case.
        int shape = rng.Next(4);
        double slope = (rng.NextDouble() * 6) - 3;
        double[] xs = new double[length];
        double[] ys = new double[length];
        for (int i = 0; i < length; i++)
        {
            xs[i] = shape == 0 ? offset + 0.1 : offset + ((rng.NextDouble() * 200) - 100);
            ys[i] = shape == 1 ? 0.3 : (slope * (xs[i] - offset)) + ((rng.NextDouble() * 50) - 25);
        }

        var span = new RunningCovariance(xs, ys);
        var perPair = new RunningCovariance();
        for (int i = 0; i < length; i++)
            perPair.Add(xs[i], ys[i]);

        // The reference works in a frame shifted by the first pair, which keeps the reference
        // itself out of the cancellation the accumulator is being checked for.
        double shiftX = xs[0];
        double shiftY = ys[0];
        double meanDX = 0;
        double meanDY = 0;
        for (int i = 0; i < length; i++)
        {
            meanDX += xs[i] - shiftX;
            meanDY += ys[i] - shiftY;
        }

        meanDX /= length;
        meanDY /= length;

        double sxx = 0;
        double syy = 0;
        double sxy = 0;
        for (int i = 0; i < length; i++)
        {
            double dx = (xs[i] - shiftX) - meanDX;
            double dy = (ys[i] - shiftY) - meanDY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        double spread = Math.Sqrt(sxx * syy) / length;

        foreach (RunningCovariance fit in new[] { span, perPair })
        {
            Check(fit.Count == length, "RunningCovariance lost pairs");
            Check(Close(fit.MeanX, shiftX + meanDX, 1e-9), "RunningCovariance diverged on the x mean");
            Check(Close(fit.MeanY, shiftY + meanDY, 1e-9), "RunningCovariance diverged on the y mean");
            Check(Close(fit.PopulationVarianceX, sxx / length, 1e-7), "RunningCovariance diverged on the x variance");
            Check(Close(fit.PopulationVarianceY, syy / length, 1e-7), "RunningCovariance diverged on the y variance");
            Check(
                Math.Abs(fit.PopulationCovariance - (sxy / length)) <= 1e-7 * (spread + 1),
                "RunningCovariance diverged on the covariance");
            Check((shape == 0) == (fit.PopulationVarianceX == 0), "RunningCovariance misreported a constant x");
            Check((shape == 1) == (fit.PopulationVarianceY == 0), "RunningCovariance misreported a constant y");
            Check(double.IsNaN(fit.Slope) == (shape == 0), "RunningCovariance slope contract");

            double r = fit.Correlation;
            Check(shape <= 1 ? double.IsNaN(r) : r >= -1 && r <= 1, "RunningCovariance correlation out of range");
        }

        // An uneven split, mixing the two entry points across the cut.
        int cut = rng.Next(1, length);
        var merged = new RunningCovariance(xs.AsSpan(0, cut), ys.AsSpan(0, cut));
        var tail = new RunningCovariance();
        for (int i = cut; i < length; i++)
            tail.Add(xs[i], ys[i]);
        merged.Merge(tail);

        Check(merged.Count == length, "RunningCovariance merge lost pairs");
        Check(Close(merged.MeanX, span.MeanX, 1e-9), "RunningCovariance merge diverged on the x mean");
        Check(Close(merged.PopulationVarianceY, span.PopulationVarianceY, 1e-7),
            "RunningCovariance merge diverged on the y variance");
        Check(
            Math.Abs(merged.PopulationCovariance - span.PopulationCovariance) <= 1e-7 * (spread + 1),
            "RunningCovariance merge diverged on the covariance");
    }

    /// <summary>
    /// Invariant fuzzing, not a differential check — unlike the other two statistics targets this
    /// one has no exact oracle to reconcile against.
    /// </summary>
    /// <remarks>
    /// It asserts what must hold whatever the draws are: exactly <c>min(seen, capacity)</c> items
    /// retained, every one of them from the stream and appearing once, and a stream no longer than
    /// the reservoir kept whole and in order. What it deliberately cannot see is a biased
    /// replacement probability — the sampler's defining property — because that is distributional
    /// and no single case can measure it. That check lives in
    /// <c>ReservoirSamplerTests.Add_ShouldProduceAUniformSample_OverManyIndependentRuns</c>, which
    /// aggregates 5,000 seeded runs and bounds every item's retention frequency.
    /// </remarks>
    private static void ReservoirSamplerCase(Random rng)
    {
        int capacity = rng.Next(1, 40);
        int length = rng.Next(0, 500);

        var sampler = new ReservoirSampler<int>(capacity, (ulong)rng.NextInt64());
        for (int i = 0; i < length; i++)
            sampler.Add(i);

        Check(sampler.TotalSeen == length, "ReservoirSampler miscounted the stream");
        Check(sampler.Count == Math.Min(length, capacity), "ReservoirSampler retained the wrong number of items");
        Check(sampler.IsFull == (length >= capacity), "ReservoirSampler misreported fullness");

        var retained = new HashSet<int>();
        foreach (int item in sampler.Sample.ToArray())
        {
            Check(item >= 0 && item < length, "ReservoirSampler retained an item that was never added");
            Check(retained.Add(item), "ReservoirSampler retained the same item twice");
        }

        if (length <= capacity)
        {
            for (int i = 0; i < length; i++)
                Check(sampler[i] == i, "ReservoirSampler reordered an unfilled reservoir");
        }
    }

    /// <summary>
    /// Invariant fuzzing for the weighted sampler, as for <see cref="ReservoirSamplerCase"/>: there is no
    /// exact oracle for a random sample, so it asserts what must hold whatever the draws are.
    /// </summary>
    /// <remarks>
    /// Weights mix zeros (counted, never retained), tiny (<c>1e-300</c>) and huge (<c>1e300</c>) values,
    /// which push the log-space keys to both ends of their range, with ordinary ones. The stream is fed in
    /// runs alternating between the per-item <c>Add</c> and the span overload, so the batch path's
    /// in-locals countdown and the per-item path hand the jump back and forth. Then a second, independently
    /// seeded sampler takes a split of a stream and is merged in. The checks: <c>TotalSeen</c> and
    /// <c>TotalWeight</c> match the stream, exactly <c>min(capacity, positive-weight items)</c> are retained,
    /// each was offered with a positive weight and appears once, and a stream with no more positive items
    /// than the capacity is kept whole. The weighted inclusion probabilities are distributional and live
    /// in the unit tests.
    /// </remarks>
    private static void WeightedReservoirSamplerCase(Random rng)
    {
        int capacity = rng.Next(1, 40);

        var left = new WeightedReservoirSampler<int>(capacity, (ulong)rng.NextInt64());
        var right = new WeightedReservoirSampler<int>(capacity, (ulong)rng.NextInt64());

        // One stream of ids, split at a random point: [0, split) goes to left, [split, length) to right.
        int length = rng.Next(0, 500);
        int split = rng.Next(0, length + 1);
        var weights = new double[length];
        for (int i = 0; i < length; i++)
        {
            weights[i] = rng.Next(8) switch
            {
                0 or 1 => 0d,
                2 => 1e-300,
                3 => 1e300,
                4 => double.Epsilon,
                _ => rng.NextDouble() * 100d,
            };
        }

        FeedWeighted(rng, left, weights, 0, split);
        CheckWeightedSampler(left, capacity, weights, 0, split, sequentialTotal: true, "WeightedReservoirSampler");

        FeedWeighted(rng, right, weights, split, length);
        CheckWeightedSampler(right, capacity, weights, split, length, sequentialTotal: true, "WeightedReservoirSampler (second shard)");

        double expectedTotal = left.TotalWeight + right.TotalWeight;
        left.Merge(right);
        Check(left.TotalWeight == expectedTotal, "WeightedReservoirSampler.Merge did not sum the weight totals");
        CheckWeightedSampler(left, capacity, weights, 0, length, sequentialTotal: false, "WeightedReservoirSampler.Merge");
        CheckWeightedSampler(right, capacity, weights, split, length, sequentialTotal: true, "WeightedReservoirSampler.Merge changed its argument");
    }

    // Feeds ids [from, to) with their weights, in runs that alternate between per-item Add and the span Add.
    private static void FeedWeighted(Random rng, WeightedReservoirSampler<int> sampler, double[] weights, int from, int to)
    {
        int i = from;
        while (i < to)
        {
            int run = Math.Min(to - i, rng.Next(1, 64));
            if (rng.Next(2) == 0)
            {
                for (int j = i; j < i + run; j++)
                    Check(sampler.Add(j, weights[j]) == false || weights[j] > 0d, "WeightedReservoirSampler retained a zero-weight item");
            }
            else
            {
                var ids = new int[run];
                for (int j = 0; j < run; j++)
                    ids[j] = i + j;
                sampler.Add(ids, weights.AsSpan(i, run));
            }

            i += run;
        }
    }

    private static void CheckWeightedSampler(WeightedReservoirSampler<int> sampler, int capacity, double[] weights, int from, int to, bool sequentialTotal, string label)
    {
        int positives = 0;
        double total = 0d;
        for (int i = from; i < to; i++)
        {
            if (weights[i] > 0d)
                positives++;
            total += weights[i];
        }

        Check(sampler.TotalSeen == to - from, $"{label} miscounted the stream");
        Check(sampler.Count == Math.Min(capacity, positives), $"{label} retained the wrong number of items");
        Check(sampler.IsFull == (positives >= capacity), $"{label} misreported fullness");

        // A merged total is (left + right), not the left-to-right running sum, so only an unmerged
        // sampler's total is compared bit-for-bit here; the merge's is checked by its caller.
        if (sequentialTotal)
            Check(sampler.TotalWeight == total, $"{label} misreported the weight total");

        var retained = new HashSet<int>();
        foreach (int item in sampler.Sample.ToArray())
        {
            Check(item >= from && item < to, $"{label} retained an item that was never added");
            Check(weights[item] > 0d, $"{label} retained a zero-weight item");
            Check(retained.Add(item), $"{label} retained the same item twice");
        }

        if (positives <= capacity)
        {
            for (int i = from; i < to; i++)
                Check(retained.Contains(i) == (weights[i] > 0d), $"{label} dropped a positive-weight item from an unfilled reservoir");
        }
    }

    // RollingQuantile — the exact sliding-window quantile, against a queue of the window sorted after every
    // value. The nightly value over the in-repo suite is length and width: windows up to a few hundred values
    // slid for thousands of steps, so every slot is evicted many times over and the position index that finds
    // the expiring value is exercised at every heap depth the window reaches. The quantile is drawn from the
    // whole unit interval and the value range is narrow or wide, so ties at the boundary come and go. Add moves
    // values while it compares if a comparison cannot throw, as for int, and afterwards if it might, so half the
    // seeds go to a type of each kind.
    private static void RollingQuantileCase(Random rng)
    {
        if (rng.Next(2) == 0)
            CheckRollingQuantile(rng, value => value);
        else
            CheckRollingQuantile(rng, value => new RollingValue(value));
    }

    private readonly record struct RollingValue(int Value) : IComparable<RollingValue>
    {
        public int CompareTo(RollingValue other) => Value.CompareTo(other.Value);
    }

    private static void CheckRollingQuantile<T>(Random rng, Func<int, T> create) where T : IComparable<T>
    {
        int window = rng.Next(1, 300);
        double quantile = rng.Next(4) switch { 0 => 0d, 1 => 1d, 2 => 0.5d, _ => rng.NextDouble() };
        int range = rng.Next(2) == 0 ? 8 : int.MaxValue;
        int length = rng.Next(0, 4_000);

        var sut = new RollingQuantile<T>(window, quantile);
        var oracle = new Queue<int>();
        for (int i = 0; i < length; i++)
        {
            int value = rng.Next(range);
            sut.Add(create(value));
            oracle.Enqueue(value);
            if (oracle.Count > window)
                oracle.Dequeue();

            Check(sut.Count == oracle.Count, "RollingQuantile Count disagreed");
            if (i % 7 == 0 || i == length - 1)
            {
                int[] sorted = oracle.ToArray();
                Array.Sort(sorted);
                T expected = create(sorted[(int)(quantile * (sorted.Length - 1))]);
                Check(EqualityComparer<T>.Default.Equals(sut.Value, expected), "RollingQuantile Value disagreed");
            }

            if (rng.Next(500) == 0)
            {
                sut.Clear();
                oracle.Clear();
                Check(!sut.TryGetValue(out _), "RollingQuantile reported a value after Clear");
            }
        }
    }

    // AliasTable — the weighted sampler, against the weights it was built from. The oracle drives the table
    // with an evenly spaced sweep of 64-bit generator outputs instead of random ones, so each outcome's
    // frequency is its exact probability up to the sweep's spacing and there is no sampling noise to budget.
    // The nightly value over the in-repo suite is breadth: up to a few thousand outcomes with clustered zeros,
    // ties and magnitudes over sixty orders, so Vose's two stacks trade outcomes back and forth many times
    // and the rounding remainder lands on every kind of maximum.
    private static void AliasTableCase(Random rng)
    {
        const int SweepBits = 18;
        const int Points = 1 << SweepBits;

        int n = rng.Next(1, 3_000);
        var weights = new double[n];
        for (int i = 0; i < n; i++)
        {
            weights[i] = rng.Next(5) switch
            {
                0 => 0d,
                1 => 1d,
                2 => rng.Next(1, 4),
                3 => rng.NextDouble(),
                _ => Math.Pow(10d, rng.Next(-30, 31)),
            };
        }

        weights[rng.Next(n)] = rng.NextDouble() + 1e-6d;

        // Half the cases scale every weight by one common factor, so the maximum
        // the build normalizes by takes every magnitude a double can hold, including the tiny-but-normal
        // range that once overflowed the share scale.
        if (rng.Next(2) == 0)
        {
            // A third of those aim the largest weight just above the subnormal boundary, a window too narrow
            // for a uniform exponent to land in by chance.
            double magnitude = rng.Next(3) == 0
                ? Math.Pow(10d, rng.Next(-308, -298)) / weights.Max()
                : Math.Pow(10d, rng.Next(-323, 308));
            for (int i = 0; i < n; i++)
            {
                double scaled = weights[i] * magnitude;
                weights[i] = double.IsFinite(scaled) ? scaled : double.MaxValue;
            }

            if (!weights.Any(w => w > 0d))
                weights[rng.Next(n)] = 1d;
        }

        var sut = new AliasTable(weights);
        Check(sut.Count == n, "AliasTable Count disagreed");

        var counts = new int[n];
        for (int k = 0; k < Points; k++)
        {
            var point = new FixedRandom((ulong)k << (64 - SweepBits));
            counts[sut.Sample(ref point)]++;
        }

        double max = weights.Max();
        double total = 0d;
        foreach (double w in weights)
            total += w / max;

        double tolerance = (2d * n / Points) + 1e-9d;
        for (int i = 0; i < n; i++)
        {
            double expected = weights[i] / max / total;
            Check(Math.Abs(((double)counts[i] / Points) - expected) <= tolerance, "AliasTable frequency disagreed with the weights");
            Check(weights[i] != 0d || counts[i] == 0, "AliasTable drew a zero weight");
        }

        var random = new Pcg32((ulong)rng.NextInt64());
        Span<int> drawn = stackalloc int[64];
        sut.Sample(ref random, drawn);
        foreach (int index in drawn)
            Check((uint)index < (uint)n && weights[index] != 0d, "AliasTable drew an index outside the support");
    }

    // DynamicWeightedSampler — the sum tree, over a long random sequence of weight updates. Two oracles: a
    // double[] of the assigned weights, which the indexer and the sweep frequencies must match, and a sampler
    // rebuilt in one pass from that array, which the updated one must match bit for bit in its total and in
    // every slice boundary probed, since no node is ever patched by a delta. The nightly value over the in-repo
    // suite is length: thousands of updates over trees up to a few thousand leaves, so whole subtrees empty
    // out and refill and rounding has every chance to push a descent toward a zero-weight subtree.
    private static void DynamicWeightedSamplerCase(Random rng)
    {
        const int SweepBits = 16;
        const int Points = 1 << SweepBits;

        int n = rng.Next(1, 3_000);
        var sut = new DynamicWeightedSampler(n);
        var weights = new double[n];
        int updates = rng.Next(0, 20_000);
        for (int step = 0; step < updates; step++)
        {
            int index = rng.Next(n);
            double w = rng.Next(5) switch
            {
                0 => 0d,
                1 => 1d,
                2 => rng.Next(1, 4),
                3 => rng.NextDouble(),
                _ => Math.Pow(10d, rng.Next(-30, 31)),
            };
            sut[index] = w;
            weights[index] = w;
        }

        Check(sut.Count == n, "DynamicWeightedSampler Count disagreed");
        for (int i = 0; i < n; i++)
            Check(sut[i] == weights[i], "DynamicWeightedSampler weight disagreed");

        var rebuilt = new DynamicWeightedSampler(weights);
        Check(rebuilt.TotalWeight == sut.TotalWeight, "DynamicWeightedSampler total drifted from a rebuild");
        if (sut.TotalWeight == 0d)
            return;

        var counts = new int[n];
        double scale = sut.TotalWeight / Points;
        for (int k = 0; k < Points; k++)
        {
            var point = new FixedRandom((ulong)k << (64 - SweepBits));
            int drawn = sut.Sample(ref point);
            counts[drawn]++;
            Check(weights[drawn] > 0d, "DynamicWeightedSampler drew a zero weight");

            double position = k * scale;
            if (position < sut.TotalWeight)
                Check(sut.Select(position) == rebuilt.Select(position), "DynamicWeightedSampler slice disagreed with a rebuild");
        }

        double max = weights.Max();
        double total = 0d;
        foreach (double w in weights)
            total += w / max;

        double tolerance = (2d / Points) + 1e-9d;
        for (int i = 0; i < n; i++)
        {
            double expected = weights[i] / max / total;
            Check(Math.Abs(((double)counts[i] / Points) - expected) <= tolerance, "DynamicWeightedSampler frequency disagreed with the weights");
        }
    }

    private readonly struct FixedRandom(ulong value) : IRandomSource
    {
        public ulong NextUInt64() => value;
    }

    // KllSketch — the rank-error quantile sketch, against every value it consumed, sorted. The nightly value
    // over the in-repo suite is breadth: K from the floor to a few hundred, streams long enough to stack a
    // dozen levels, narrow value ranges where ties span thousands of ranks, and the stream split across shards
    // of differing K and merged back. The rank bound is twice the worst error a 3,000-case sweep of exactly
    // this generator produced (3.4 / K, taken against the smallest K involved), so a breach is a defect rather
    // than an unlucky coin; the exact invariants hold on every draw.
    private static void KllSketchCase(Random rng)
    {
        int k = rng.Next(KllSketch<int>.MinK, 300);
        int length = rng.Next(0, 30_000);
        int range = rng.Next(2) == 0 ? 10 : int.MaxValue;
        var values = new int[length];
        for (int i = 0; i < length; i++)
        {
            values[i] = rng.Next(range);
        }

        var sut = new KllSketch<int>(k, (ulong)rng.NextInt64());
        int smallestK = k;
        int shards = rng.Next(1, 5);
        int position = 0;
        for (int shard = 0; shard < shards; shard++)
        {
            int end = shard == shards - 1 ? length : rng.Next(position, length + 1);
            int shardK = rng.Next(KllSketch<int>.MinK, 300);
            smallestK = Math.Min(smallestK, shardK);
            var part = new KllSketch<int>(shardK, (ulong)rng.NextInt64());
            part.Add(values.AsSpan(position, end - position));
            sut.Merge(part);
            position = end;
        }

        Check(sut.Count == length, "KllSketch Count disagreed");
        if (length == 0)
        {
            Check(sut.IsEmpty, "KllSketch reported values it was never given");
            return;
        }

        int[] sorted = (int[])values.Clone();
        Array.Sort(sorted);
        Check(sut.Min == sorted[0] && sut.Max == sorted[^1], "KllSketch reported the wrong extremes");

        double bound = 8d / smallestK;
        int previous = int.MinValue;
        for (int i = 0; i <= 100; i++)
        {
            double quantile = i / 100d;
            int reported = sut.GetQuantile(quantile);
            Check(reported >= previous, "KllSketch quantiles were not monotone");
            previous = reported;

            int below = LowerBoundOf(sorted, reported);
            int atOrBelow = LowerBoundOf(sorted, reported + 1L);
            Check(atOrBelow > below, "KllSketch reported a value it was never given");
            // The sketch answers rank ⌊q · (Count − 1)⌋; measuring against the unfloored product would charge
            // a short exact stream up to a whole rank of error, which at eleven values is 9% of the stream.
            double target = Math.Floor(quantile * (length - 1));
            double error = target < below ? below - target : target > atOrBelow - 1 ? target - (atOrBelow - 1) : 0d;
            Check(
                error / length <= bound,
                FormattableString.Invariant($"KllSketch q={quantile} was {error / length:P2} of the stream off at K={smallestK}"));
        }
    }

    // The first index whose value is at least `value`; a long probe so that int.MaxValue + 1 is representable.
    private static int LowerBoundOf(int[] sorted, long value)
    {
        int lo = 0;
        int hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (sorted[mid] < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static bool Close(double actual, double expected, double relative)
        => Math.Abs(actual - expected) <= (Math.Abs(expected) * relative) + 1e-9;


    // PersistentVector — the immutable indexed sequence, against a List<T> oracle. The nightly value over
    // the in-repo suite is depth: a case here runs long enough to build the second trie level and collapse
    // it again, and it re-checks every snapshot it took on the way, so a path copy that wrote through into
    // storage an *earlier* vector still holds fails here rather than agreeing with the current answer.
    private static void PersistentVectorCase(Random rng)
    {
        var sut = PersistentVector<int>.Empty;
        var oracle = new List<int>();
        var snapshots = new List<(PersistentVector<int> Vector, int[] Oracle)>();

        int removeWeight = rng.Next(0, 46);
        int updateWeight = rng.Next(0, 41);
        int operations = rng.Next(0, 2500);

        for (int op = 0; op < operations; op++)
        {
            int roll = rng.Next(0, 100);

            if (roll < removeWeight && oracle.Count > 0)
            {
                sut = sut.RemoveLast();
                oracle.RemoveAt(oracle.Count - 1);
            }
            else if (roll < removeWeight + updateWeight && oracle.Count > 0)
            {
                int index = rng.Next(0, oracle.Count);
                int value = Value(rng);
                sut = sut.SetItem(index, value);
                oracle[index] = value;
            }
            else
            {
                int value = Value(rng);
                sut = sut.Add(value);
                oracle.Add(value);
            }

            Check(sut.Count == oracle.Count, "PersistentVector count diverged");
            Check(sut.IsEmpty == (oracle.Count == 0), "PersistentVector IsEmpty diverged");

            if (op % 64 == 0)
                snapshots.Add((sut, oracle.ToArray()));
        }

        CheckSequence(sut, oracle.ToArray(), "PersistentVector");

        foreach ((PersistentVector<int> snapshot, int[] expected) in snapshots)
            CheckSequence(snapshot, expected, "PersistentVector snapshot");
    }

    // Reconciles all three read surfaces at once: the indexer descends the trie, the enumerator walks whole
    // leaf arrays, and CopyTo bulk-copies them.
    private static void CheckSequence(PersistentVector<int> actual, int[] expected, string label)
    {
        Check(actual.Count == expected.Length, $"{label} length diverged");

        for (int i = 0; i < expected.Length; i++)
            Check(actual[i] == expected[i], $"{label} indexer diverged at {i}");

        int position = 0;
        foreach (int value in actual)
        {
            Check(position < expected.Length && value == expected[position], $"{label} enumeration diverged at {position}");
            position++;
        }

        Check(position == expected.Length, $"{label} enumeration length diverged");

        int[] copied = actual.ToArray();
        for (int i = 0; i < expected.Length; i++)
            Check(copied[i] == expected[i], $"{label} ToArray diverged at {i}");
    }

    // PersistentHashMap — the immutable CHAMP map, against a Dictionary<int, int> oracle. Two things are
    // worth the nightly budget over the in-repo suite. The first is depth: a case here runs long enough to
    // build several trie levels and dissolve them again, so the inline-a-single-entry-back-up rule is
    // exercised on shapes a bounded run never reaches. The second is that half the cases run under a hasher
    // that keeps only a few bits, which forces collision nodes — the one shape in the structure that is not
    // a bitmap node, and the one every operation has a separate path for.
    //
    // Snapshots are re-checked at the end for the reason they are in the vector case: a path copy that wrote
    // through into storage an *earlier* map still holds agrees with the oracle on the map you are holding.
    private struct FuzzLowBitsHasher : IHashProvider<int>
    {
        public int Hash(int key) => key & 31;
    }

    private static void PersistentHashMapCase(Random rng)
    {
        if (rng.Next(0, 2) == 0)
            PersistentHashMapRun<Int32WangNaiveHasher>(rng);
        else
            PersistentHashMapRun<FuzzLowBitsHasher>(rng);
    }

    private static void PersistentHashMapRun<THasher>(Random rng)
        where THasher : struct, IHashProvider<int>
    {
        var sut = PersistentHashMap<int, int, THasher>.Empty;

        // The builder is driven through the *same* operation sequence, not merely handed the final state.
        // That is what puts the ownership token on trial: each ToImmutable below publishes a map and then the
        // run keeps writing, so a node the builder edits in place after having handed it out shows up as a
        // corrupted earlier snapshot rather than as a wrong current answer.
        var builder = new PersistentHashMap<int, int, THasher>.Builder();

        var oracle = new Dictionary<int, int>();
        var snapshots = new List<(PersistentHashMap<int, int, THasher> Map, Dictionary<int, int> Oracle)>();
        var builderSnapshots =
            new List<(PersistentHashMap<int, int, THasher> Map, Dictionary<int, int> Oracle)>();

        int removeWeight = rng.Next(0, 51);
        int keySpace = rng.Next(1, 2000);
        int operations = rng.Next(0, 2500);

        for (int op = 0; op < operations; op++)
        {
            int key = rng.Next(0, keySpace);

            if (rng.Next(0, 100) < removeWeight)
            {
                var before = sut;
                sut = sut.Remove(key);
                bool inOracle = oracle.Remove(key);

                if (!inOracle)
                    Check(ReferenceEquals(before, sut), "PersistentHashMap Remove of an absent key allocated");

                Check(builder.Remove(key) == inOracle, "PersistentHashMap builder Remove diverged");
            }
            else
            {
                int value = Value(rng);
                sut = sut.SetItem(key, value);
                builder[key] = value;
                oracle[key] = value;
            }

            Check(sut.Count == oracle.Count, "PersistentHashMap count diverged");
            Check(sut.IsEmpty == (oracle.Count == 0), "PersistentHashMap IsEmpty diverged");
            Check(builder.Count == oracle.Count, "PersistentHashMap builder count diverged");

            if (op % 64 == 0)
            {
                snapshots.Add((sut, new Dictionary<int, int>(oracle)));
                builderSnapshots.Add((builder.ToImmutable(), new Dictionary<int, int>(oracle)));
            }
        }

        CheckEntries(sut, oracle, "PersistentHashMap");
        CheckEntries(builder.ToImmutable(), oracle, "PersistentHashMap builder");

        foreach ((PersistentHashMap<int, int, THasher> snapshot, Dictionary<int, int> expected) in snapshots)
            CheckEntries(snapshot, expected, "PersistentHashMap snapshot");

        foreach ((PersistentHashMap<int, int, THasher> snapshot, Dictionary<int, int> expected) in builderSnapshots)
            CheckEntries(snapshot, expected, "PersistentHashMap builder snapshot");
    }

    // Reconciles both read surfaces at once: TryGetValue descends the trie, and enumeration walks it.
    private static void CheckEntries<THasher>(
        PersistentHashMap<int, int, THasher> actual, Dictionary<int, int> expected, string label)
        where THasher : struct, IHashProvider<int>
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");

        foreach (KeyValuePair<int, int> entry in expected)
        {
            Check(actual.TryGetValue(entry.Key, out int value), $"{label} lost key {entry.Key}");
            Check(value == entry.Value, $"{label} value diverged at key {entry.Key}");
        }

        int seen = 0;
        foreach (KeyValuePair<int, int> entry in actual)
        {
            Check(expected.TryGetValue(entry.Key, out int want), $"{label} enumerated an unknown key {entry.Key}");
            Check(want == entry.Value, $"{label} enumeration value diverged at key {entry.Key}");
            seen++;
        }

        Check(seen == expected.Count, $"{label} enumeration length diverged");
    }

    // PersistentSortedMap — the immutable B+ tree, against a SortedDictionary<int, int> oracle. It carries
    // the PersistentHashMap case's two concerns — a builder driven through the same sequence, and snapshots
    // re-checked at the end so a path copy that wrote into an earlier map's storage is caught — and adds the
    // B-tree one: the enumerated *sequence* and the ordered queries must agree, because a tree that has
    // dropped a separator in a split, borrow or merge can still answer exact lookups correctly. Keys span
    // negative values and zero, which this type stores inline rather than in an out-of-band slot.
    private static void PersistentSortedMapCase(Random rng)
    {
        var sut = PersistentSortedMap<int, int, DefaultComparer<int>>.Empty;
        var builder = new PersistentSortedMap<int, int, DefaultComparer<int>>.Builder();

        var oracle = new SortedDictionary<int, int>();
        var snapshots =
            new List<(PersistentSortedMap<int, int, DefaultComparer<int>> Map, SortedDictionary<int, int> Oracle)>();
        var builderSnapshots =
            new List<(PersistentSortedMap<int, int, DefaultComparer<int>> Map, SortedDictionary<int, int> Oracle)>();

        int removeWeight = rng.Next(0, 51);

        // A key space of a few thousand builds three levels at fan-out 32; a small one keeps the root a leaf
        // and churns it. The offset puts zero and negative keys in play.
        int keySpace = rng.Next(1, 4000);
        int keyOffset = rng.Next(-keySpace, 1);
        int operations = rng.Next(0, 2500);

        for (int op = 0; op < operations; op++)
        {
            int key = keyOffset + rng.Next(0, keySpace);
            int roll = rng.Next(0, 100);

            if (roll < removeWeight)
            {
                var before = sut;
                sut = sut.Remove(key);
                bool inOracle = oracle.Remove(key);

                if (!inOracle)
                    Check(ReferenceEquals(before, sut), "PersistentSortedMap Remove of an absent key allocated");

                Check(builder.Remove(key) == inOracle, "PersistentSortedMap builder Remove diverged");
            }
            else if (roll < removeWeight + 5)
            {
                // The batch paths run through an internal builder seeded from the receiver, a third route into
                // the tree. Later entries in a batch win, as they do when replayed into the oracle in order.
                var batch = new List<KeyValuePair<int, int>>();
                int batchSize = rng.Next(0, 40);
                for (int i = 0; i < batchSize; i++)
                    batch.Add(new KeyValuePair<int, int>(keyOffset + rng.Next(0, keySpace), Value(rng)));

                bool removeBatch = rng.Next(0, 2) == 0;
                var before = sut;
                bool changed = false;

                if (removeBatch)
                {
                    sut = sut.RemoveRange(batch.Select(entry => entry.Key));
                    foreach (KeyValuePair<int, int> entry in batch)
                    {
                        changed |= oracle.Remove(entry.Key);
                        builder.Remove(entry.Key);
                    }
                }
                else
                {
                    sut = sut.SetItems(batch);
                    foreach (KeyValuePair<int, int> entry in batch)
                    {
                        changed |= !oracle.TryGetValue(entry.Key, out int old) || old != entry.Value;
                        oracle[entry.Key] = entry.Value;
                        builder[entry.Key] = entry.Value;
                    }
                }

                if (!changed)
                    Check(ReferenceEquals(before, sut), "PersistentSortedMap no-op batch allocated");
            }
            else
            {
                int value = Value(rng);
                sut = sut.SetItem(key, value);
                builder[key] = value;
                oracle[key] = value;
            }

            Check(sut.Count == oracle.Count, "PersistentSortedMap count diverged");
            Check(sut.IsEmpty == (oracle.Count == 0), "PersistentSortedMap IsEmpty diverged");
            Check(builder.Count == oracle.Count, "PersistentSortedMap builder count diverged");

            if (op % 64 == 0)
            {
                snapshots.Add((sut, new SortedDictionary<int, int>(oracle)));
                builderSnapshots.Add((builder.ToImmutable(), new SortedDictionary<int, int>(oracle)));
            }
        }

        CheckSortedEntries(sut, oracle, keyOffset, keySpace, rng, "PersistentSortedMap");
        CheckSortedEntries(builder.ToImmutable(), oracle, keyOffset, keySpace, rng, "PersistentSortedMap builder");

        foreach ((PersistentSortedMap<int, int, DefaultComparer<int>> snapshot, SortedDictionary<int, int> expected) in snapshots)
            CheckSortedEntries(snapshot, expected, keyOffset, keySpace, rng, "PersistentSortedMap snapshot");

        foreach ((PersistentSortedMap<int, int, DefaultComparer<int>> snapshot, SortedDictionary<int, int> expected) in builderSnapshots)
            CheckSortedEntries(snapshot, expected, keyOffset, keySpace, rng, "PersistentSortedMap builder snapshot");
    }

    // PersistentSortedSet — the immutable B+ tree without values, against a SortedSet<int> oracle. The same
    // three concerns as the map case — a builder replaying the run, snapshots re-checked at the end, and the
    // enumerated sequence plus the ordered queries — and the set algebra as a fourth route into the tree, each
    // operation reconciled against SortedSet's in-place counterpart.
    private static void PersistentSortedSetCase(Random rng)
    {
        var sut = PersistentSortedSet<int, DefaultComparer<int>>.Empty;
        var builder = new PersistentSortedSet<int, DefaultComparer<int>>.Builder();

        var oracle = new SortedSet<int>();
        var snapshots = new List<(PersistentSortedSet<int, DefaultComparer<int>> Set, SortedSet<int> Oracle)>();

        int removeWeight = rng.Next(0, 51);
        int space = rng.Next(1, 4000);
        int offset = rng.Next(-space, 1);
        int operations = rng.Next(0, 2500);

        for (int op = 0; op < operations; op++)
        {
            int item = offset + rng.Next(0, space);
            int roll = rng.Next(0, 100);
            var before = sut;

            if (roll < removeWeight)
            {
                sut = sut.Remove(item);
                bool inOracle = oracle.Remove(item);
                if (!inOracle)
                    Check(ReferenceEquals(before, sut), "PersistentSortedSet Remove of an absent element allocated");

                Check(builder.Remove(item) == inOracle, "PersistentSortedSet builder Remove diverged");
            }
            else if (roll < removeWeight + 5)
            {
                var other = new List<int>();
                int size = rng.Next(0, 40);
                for (int i = 0; i < size; i++)
                    other.Add(offset + rng.Next(0, space));

                switch (rng.Next(0, 4))
                {
                    case 0: sut = sut.Union(other); oracle.UnionWith(other); break;
                    case 1: sut = sut.Except(other); oracle.ExceptWith(other); break;
                    case 2: sut = sut.Intersect(other); oracle.IntersectWith(other); break;
                    default: sut = sut.SymmetricExcept(other); oracle.SymmetricExceptWith(other); break;
                }

                Check(sut.SetEquals(oracle), "PersistentSortedSet set algebra diverged");
                if (oracle.SetEquals(before))
                    Check(ReferenceEquals(before, sut), "PersistentSortedSet no-op set operation allocated");

                // The queries use a HashSet oracle: on .NET 10, SortedSet<T>.IsSubsetOf can answer true for an
                // operand with duplicates that lacks one of the set's elements. For int the two equalities agree.
                var queryOracle = new HashSet<int>(oracle);
                Check(sut.IsSubsetOf(other) == queryOracle.IsSubsetOf(other), "PersistentSortedSet IsSubsetOf diverged");
                Check(sut.IsProperSupersetOf(other) == queryOracle.IsProperSupersetOf(other), "PersistentSortedSet IsProperSupersetOf diverged");
                Check(sut.Overlaps(other) == queryOracle.Overlaps(other), "PersistentSortedSet Overlaps diverged");

                // Re-seed the builder from the result so it keeps tracking the same contents; seeding from a
                // set that shares nodes with earlier snapshots is itself an ownership-token check.
                builder = sut.ToBuilder();
            }
            else
            {
                sut = sut.Add(item);
                bool added = oracle.Add(item);
                if (!added)
                    Check(ReferenceEquals(before, sut), "PersistentSortedSet Add of a present element allocated");

                Check(builder.Add(item) == added, "PersistentSortedSet builder Add diverged");
            }

            Check(sut.Count == oracle.Count, "PersistentSortedSet count diverged");
            Check(builder.Count == oracle.Count, "PersistentSortedSet builder count diverged");

            if (op % 64 == 0)
                snapshots.Add((sut, new SortedSet<int>(oracle)));
        }

        CheckSortedElements(sut, oracle, offset, space, rng, "PersistentSortedSet");
        CheckSortedElements(builder.ToImmutable(), oracle, offset, space, rng, "PersistentSortedSet builder");

        foreach ((PersistentSortedSet<int, DefaultComparer<int>> snapshot, SortedSet<int> expected) in snapshots)
            CheckSortedElements(snapshot, expected, offset, space, rng, "PersistentSortedSet snapshot");
    }

    private static void CheckSortedElements(
        PersistentSortedSet<int, DefaultComparer<int>> actual,
        SortedSet<int> expected,
        int offset,
        int space,
        Random rng,
        string label)
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");
        CheckSameSequence(actual, expected, $"{label} order");

        int[] items = expected.ToArray();
        for (int probe = 0; probe < 64; probe++)
        {
            int k = probe switch
            {
                0 => offset - 1,
                1 => offset,
                2 => offset + space - 1,
                3 => offset + space,
                _ => offset + rng.Next(0, space),
            };

            int at = Array.BinarySearch(items, k);
            bool exact = at >= 0;
            int ceiling = exact ? at : ~at;
            int higher = exact ? at + 1 : ceiling;
            int floor = exact ? at : ceiling - 1;

            Check(actual.Contains(k) == exact, $"{label} Contains({k}) diverged");
            CheckElementSeek(actual.TryGetLowerBound(k, out int e), e, items, ceiling, $"{label} lower({k})");
            CheckElementSeek(actual.TryGetUpperBound(k, out e), e, items, higher, $"{label} upper({k})");
            CheckElementSeek(actual.TryGetFloor(k, out e), e, items, floor, $"{label} floor({k})");
            CheckElementSeek(actual.TryGetPredecessor(k, out e), e, items, ceiling - 1, $"{label} predecessor({k})");
        }

        int from = offset + rng.Next(-2, space + 2);
        int to = from + rng.Next(0, 200);
        CheckSameSequence(actual.EnumerateRange(from, to), expected.Where(x => x >= from && x < to), $"{label} range[{from},{to})");

        static void CheckElementSeek(bool found, int item, int[] items, int index, string what)
        {
            bool expectedFound = index >= 0 && index < items.Length;
            Check(found == expectedFound, $"{what} found={found}, expected {expectedFound}");
            if (expectedFound)
                Check(item == items[index], $"{what} returned {item}, expected {items[index]}");
        }
    }

    // Reconciles every read surface: TryGetValue and the four seeks descend the tree, while enumeration and
    // EnumerateRange walk the leaves. The seeks are probed against a binary search over the oracle's keys, at
    // a sample of points that includes both ends of the key space and one past each.
    private static void CheckSortedEntries(
        PersistentSortedMap<int, int, DefaultComparer<int>> actual,
        SortedDictionary<int, int> expected,
        int keyOffset,
        int keySpace,
        Random rng,
        string label)
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");

        foreach (KeyValuePair<int, int> entry in expected)
        {
            Check(actual.TryGetValue(entry.Key, out int value), $"{label} lost key {entry.Key}");
            Check(value == entry.Value, $"{label} value diverged at key {entry.Key}");
        }

        CheckSameSequence(actual.Keys, expected.Keys, $"{label} key order");
        CheckSameSequence(actual.Values, expected.Values, $"{label} value order");

        int[] keys = expected.Keys.ToArray();

        Check(actual.TryGetMin(out KeyValuePair<int, int> min) == (keys.Length > 0), $"{label} TryGetMin diverged");
        Check(actual.TryGetMax(out KeyValuePair<int, int> max) == (keys.Length > 0), $"{label} TryGetMax diverged");
        if (keys.Length > 0)
        {
            Check(min.Key == keys[0], $"{label} Min {min.Key} != {keys[0]}");
            Check(max.Key == keys[^1], $"{label} Max {max.Key} != {keys[^1]}");
        }

        for (int probe = 0; probe < 64; probe++)
        {
            int k = probe switch
            {
                0 => keyOffset - 1,
                1 => keyOffset,
                2 => keyOffset + keySpace - 1,
                3 => keyOffset + keySpace,
                _ => keyOffset + rng.Next(0, keySpace),
            };

            // Index of the first key >= k; the other three bounds follow from it.
            int at = Array.BinarySearch(keys, k);
            bool exact = at >= 0;
            int ceiling = exact ? at : ~at;
            int higher = exact ? at + 1 : ceiling;
            int floor = exact ? at : ceiling - 1;
            int lower = ceiling - 1;

            CheckSeek(actual.TryGetLowerBound(k, out KeyValuePair<int, int> e), e, keys, ceiling, $"{label} lower({k})");
            CheckSeek(actual.TryGetUpperBound(k, out e), e, keys, higher, $"{label} upper({k})");
            CheckSeek(actual.TryGetFloor(k, out e), e, keys, floor, $"{label} floor({k})");
            CheckSeek(actual.TryGetPredecessor(k, out e), e, keys, lower, $"{label} predecessor({k})");
        }

        int from = keyOffset + rng.Next(-2, keySpace + 2);
        int to = from + rng.Next(0, 200);
        CheckSameSequence(
            actual.EnumerateRange(from, to).Select(entry => entry.Key),
            expected.Keys.Where(key => key >= from && key < to),
            $"{label} range[{from},{to})");

        static void CheckSeek(bool found, KeyValuePair<int, int> entry, int[] keys, int index, string what)
        {
            bool expectFound = index >= 0 && index < keys.Length;
            Check(found == expectFound, $"{what} found {found} != {expectFound}");
            if (expectFound)
                Check(entry.Key == keys[index], $"{what} key {entry.Key} != {keys[index]}");
        }
    }

    // PersistentHashSet — the set half of the same trie, against a HashSet<int> oracle. The nightly value is
    // the same as the map's: persistence is on trial rather than the last answer, so both the persistent
    // results and the builder's ToImmutable snapshots are re-checked at the end. It adds a third route into
    // the trie the map does not have — the set-algebra methods, which seed a builder from the receiver — and
    // interleaves them with single-element edits so their results are edited further before being checked.
    private static void PersistentHashSetCase(Random rng)
    {
        if (rng.Next(0, 2) == 0)
            PersistentHashSetRun<Int32WangNaiveHasher>(rng);
        else
            PersistentHashSetRun<FuzzLowBitsHasher>(rng);
    }

    private static void PersistentHashSetRun<THasher>(Random rng)
        where THasher : struct, IHashProvider<int>
    {
        var sut = PersistentHashSet<int, THasher>.Empty;
        var builder = new PersistentHashSet<int, THasher>.Builder();

        var oracle = new HashSet<int>();
        var snapshots = new List<(PersistentHashSet<int, THasher> Set, HashSet<int> Oracle)>();
        var builderSnapshots = new List<(PersistentHashSet<int, THasher> Set, HashSet<int> Oracle)>();

        int removeWeight = rng.Next(0, 51);
        int keySpace = rng.Next(1, 2000);
        int operations = rng.Next(0, 2500);

        for (int op = 0; op < operations; op++)
        {
            int key = rng.Next(0, keySpace);
            int roll = rng.Next(0, 100);
            var before = sut;

            if (roll < 4)
            {
                // A set-algebra step with a small operand that may repeat itself. The builder is brought along
                // by replaying the oracle's own difference, so it stays an independent route to the same state.
                int[] other = new int[rng.Next(0, 24)];
                for (int i = 0; i < other.Length; i++)
                    other[i] = rng.Next(0, keySpace);

                var previous = new HashSet<int>(oracle);
                switch (rng.Next(0, 4))
                {
                    case 0: sut = sut.Union(other); oracle.UnionWith(other); break;
                    case 1: sut = sut.Except(other); oracle.ExceptWith(other); break;
                    case 2: sut = sut.Intersect(other); oracle.IntersectWith(other); break;
                    default: sut = sut.SymmetricExcept(other); oracle.SymmetricExceptWith(other); break;
                }

                if (oracle.SetEquals(previous))
                    Check(ReferenceEquals(before, sut), "PersistentHashSet set-algebra no-op allocated");

                foreach (int gone in previous)
                {
                    if (!oracle.Contains(gone))
                        Check(builder.Remove(gone), "PersistentHashSet builder lost track of a removal");
                }

                foreach (int added in oracle)
                {
                    if (!previous.Contains(added))
                        Check(builder.Add(added), "PersistentHashSet builder lost track of an addition");
                }
            }
            else if (roll < 4 + removeWeight)
            {
                sut = sut.Remove(key);
                bool inOracle = oracle.Remove(key);

                if (!inOracle)
                    Check(ReferenceEquals(before, sut), "PersistentHashSet Remove of an absent element allocated");

                Check(builder.Remove(key) == inOracle, "PersistentHashSet builder Remove diverged");
            }
            else
            {
                sut = sut.Add(key);
                bool added = oracle.Add(key);

                if (!added)
                    Check(ReferenceEquals(before, sut), "PersistentHashSet Add of a present element allocated");

                Check(builder.Add(key) == added, "PersistentHashSet builder Add diverged");
            }

            Check(sut.Count == oracle.Count, "PersistentHashSet count diverged");
            Check(sut.IsEmpty == (oracle.Count == 0), "PersistentHashSet IsEmpty diverged");
            Check(builder.Count == oracle.Count, "PersistentHashSet builder count diverged");

            if (op % 64 == 0)
            {
                snapshots.Add((sut, new HashSet<int>(oracle)));
                builderSnapshots.Add((builder.ToImmutable(), new HashSet<int>(oracle)));
            }
        }

        CheckElements(sut, oracle, "PersistentHashSet");
        CheckElements(builder.ToImmutable(), oracle, "PersistentHashSet builder");

        foreach ((PersistentHashSet<int, THasher> snapshot, HashSet<int> expected) in snapshots)
            CheckElements(snapshot, expected, "PersistentHashSet snapshot");

        foreach ((PersistentHashSet<int, THasher> snapshot, HashSet<int> expected) in builderSnapshots)
            CheckElements(snapshot, expected, "PersistentHashSet builder snapshot");
    }

    // Reconciles both read surfaces at once: Contains descends the trie, and enumeration walks it.
    private static void CheckElements<THasher>(
        PersistentHashSet<int, THasher> actual, HashSet<int> expected, string label)
        where THasher : struct, IHashProvider<int>
    {
        Check(actual.Count == expected.Count, $"{label} count diverged");

        foreach (int item in expected)
            Check(actual.Contains(item), $"{label} lost element {item}");

        int seen = 0;
        foreach (int item in actual)
        {
            Check(expected.Contains(item), $"{label} enumerated an unknown element {item}");
            seen++;
        }

        Check(seen == expected.Count, $"{label} enumeration length diverged");
    }
}
