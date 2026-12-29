using System.Reflection;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;

internal class Program
{
    // ── CI-tracked core suite ───────────────────────────────────────────────────
    // The lean, fast, low-variance set that the `--ci` path runs on merges to main
    // and publishes to gh-pages for continuous regression tracking (an on-demand run
    // can measure any ref, but only main publishes). Keep this list tight: it is the
    // most expensive thing in CI even sharded across a parallel matrix, so additions
    // here directly lengthen every post-merge run.
    private static readonly Type[] CoreBenchmarks =
    {
        typeof(CelerityDictionaryBenchmark),
        typeof(RobinHoodDictionaryBenchmark),
        typeof(SwissDictionaryBenchmark),
        typeof(HashCachingDictionaryBenchmark),
        typeof(PooledCelerityDictionaryBenchmark),
        typeof(LinkedDictionaryBenchmark),
        typeof(BiDictionaryBenchmark),
        typeof(IntDictionaryBenchmark),
        typeof(LongDictionaryBenchmark),
        typeof(FrozenCelerityDictionaryBenchmark),
        typeof(CelerityMultiMapBenchmark),
        typeof(CelerityMultiSetBenchmark),
        typeof(SmallDictionaryBenchmark),
        typeof(EnumMapBenchmark),
        typeof(CeleritySetBenchmark),
        typeof(SwissSetBenchmark),
        typeof(LinkedSetBenchmark),
        typeof(RobinHoodSetBenchmark),
        typeof(HashCachingSetBenchmark),
        typeof(PooledCeleritySetBenchmark),
        typeof(FrozenCeleritySetBenchmark),
        typeof(IntSetBenchmark),
        typeof(LongSetBenchmark),
        typeof(SmallSetBenchmark),
        typeof(EnumSetBenchmark),
        typeof(SparseSetBenchmark),
        typeof(HierarchicalBitSetBenchmark),
        typeof(SparseMapBenchmark),
        typeof(SlotMapBenchmark),
        typeof(CompressedIntSetBenchmark),
        typeof(CompressedLongSetBenchmark),
        typeof(BloomFilterBenchmark),
        typeof(CuckooFilterBenchmark),
        typeof(XorFilterBenchmark),
        typeof(BinaryFuseFilterBenchmark),
        typeof(MinimalPerfectHashBenchmark),
        typeof(RangeFilterBenchmark),
        typeof(BitSetBenchmark),
        typeof(RankSelectBitVectorBenchmark),
        typeof(HyperLogLogBenchmark),
        typeof(SlidingHyperLogLogBenchmark),
        typeof(MinHashSketchBenchmark),
        typeof(InvertibleBloomFilterBenchmark),
        typeof(MinHashLshIndexBenchmark),
        typeof(ThetaSketchBenchmark),
        typeof(HnswIndexBenchmark),
        typeof(HammingIndexBenchmark),
        typeof(CountMinSketchBenchmark),
        typeof(TopKSketchBenchmark),
        typeof(LruCacheBenchmark),
        typeof(LfuCacheBenchmark),
        typeof(SieveCacheBenchmark),
        typeof(TinyLfuCacheBenchmark),
        typeof(TtlCacheBenchmark),
        typeof(DequeBenchmark),
        typeof(PersistentVectorBenchmark),
        typeof(PersistentHashMapBenchmark),
        typeof(PersistentSortedMapBenchmark),
        typeof(PersistentHashSetBenchmark),
        typeof(PersistentSortedSetBenchmark),
        typeof(DisjointSetBenchmark),
        typeof(IndexedPriorityQueueBenchmark),
        typeof(MinMaxHeapBenchmark),
        typeof(RadixHeapBenchmark),
        typeof(TimerWheelBenchmark),
        typeof(TrieBenchmark),
        typeof(SuccinctTrieBenchmark),
        typeof(StringInternTableBenchmark),
        typeof(SuffixArrayBenchmark),
        typeof(AhoCorasickBenchmark),
        typeof(EditDistanceIndexBenchmark),
        typeof(SequenceDiffBenchmark),
        typeof(RopeBenchmark),
        typeof(FenwickTreeBenchmark),
        typeof(SegmentTreeBenchmark),
        typeof(LazySegmentTreeBenchmark),
        typeof(AggregatingQueueBenchmark),
        typeof(SparseTableBenchmark),
        typeof(KdTreeBenchmark),
        typeof(SpatialGridBenchmark),
        typeof(RTreeBenchmark),
        typeof(IntervalTreeBenchmark),
        typeof(RangeMapBenchmark),
        typeof(IpPrefixTableBenchmark),
        typeof(CompressedGraphBenchmark),
        typeof(IncrementalTopologicalOrderBenchmark),
        typeof(AncestryIndexBenchmark),
        typeof(BTreeDictionaryBenchmark),
        typeof(BTreeSetBenchmark),
        typeof(RankedSetBenchmark),
        typeof(RankedDictionaryBenchmark),
        typeof(RankedMultiSetBenchmark),
        typeof(WaveletTreeBenchmark),
        typeof(EliasFanoSequenceBenchmark),
        typeof(CompressedTimeSeriesBenchmark),
        typeof(FrozenSortedSetBenchmark),
        typeof(FrozenSortedMapBenchmark),
        typeof(BitPackedArrayBenchmark),
        typeof(BTreeListBenchmark),
        typeof(GapBufferBenchmark),
        typeof(SegmentedListBenchmark),
        typeof(RadixSortBenchmark),
        typeof(StringSortBenchmark),
        typeof(CountingSortBenchmark),
        typeof(PartialSortBenchmark),
        typeof(KWayMergeBenchmark),
        typeof(StableSortBenchmark),
        typeof(StringKeyProbeBenchmark),
        typeof(SortedSpanBenchmark),
        typeof(ValueListBuilderBenchmark),
        typeof(StreamVByteBenchmark),
        typeof(EditDistanceBenchmark),
        typeof(DDSketchBenchmark),
        typeof(ReservoirSamplerBenchmark),
        typeof(WeightedReservoirSamplerBenchmark),
        typeof(KllSketchBenchmark),
        typeof(RollingQuantileBenchmark),
        typeof(AliasTableBenchmark),
        typeof(DynamicWeightedSamplerBenchmark),
        typeof(RunningStatisticsBenchmark),
        typeof(RunningCovarianceBenchmark),
        // Celerity.Ring's charted sweep: Maglev's one-load lookup and its rebuild cost against a hand-rolled
        // ring. The package's other benchmark (RingBenchmark) stays in the extended suite.
        typeof(MaglevHashBenchmark),
        // AnchorHash's sweep against the same hand-rolled ring: its few-step lookup and its cheap membership change.
        typeof(AnchorHashBenchmark),
        // One comparison split by hasher family so the shard packer can spread it; see
        // StringHasherBenchmarkBase.
        typeof(StringHasherBenchmark),
        typeof(StringFnvHasherBenchmark),
        typeof(StringThroughputHasherBenchmark),
        typeof(StringKeyedHasherBenchmark),
        typeof(IntegerHasherBenchmark),
    };

    // ── Extended suite (weekly CI / local) ──────────────────────────────────────
    // Heavier, more exploratory benchmarks: multi-distribution sweeps, million-item
    // scale tests, concurrency fan-out, allocation profiling, and mixed workloads.
    // These are too slow and/or too noisy for the core regression run, so they are
    // NOT part of the `--ci` joined run; benchmarks-extended.yml runs them weekly via
    // `--ci-extended`. Run them locally via the interactive switcher or a filter, e.g.:
    //   dotnet run -c Release -- --filter '*LargeDataset*'
    //   dotnet run -c Release -- --filter '*Distribution*'
    private static readonly Type[] ExtendedBenchmarks =
    {
        typeof(DistributionBenchmark),
        typeof(AdversarialHasherBenchmark),
        typeof(HasherEndToEndBenchmark),
        typeof(LargeDatasetBenchmark),
        typeof(MemoryAllocationBenchmark),
        typeof(ConcurrentAccessBenchmark),
        typeof(CacheLocalityBenchmark),
        typeof(LibraryComparisonBenchmark),
        typeof(RealWorldWorkloadBenchmark),
        typeof(FastModBenchmark),
        typeof(PrngBenchmark),
        typeof(VarIntBenchmark),
        typeof(BitPackingBenchmark),
        typeof(CountDigitsBenchmark),
        typeof(GuidBenchmark),
        typeof(SpanBitsBenchmark),
        typeof(SimdReductionsBenchmark),
        typeof(BranchlessBenchmark),
        typeof(SpaceFillingCurveBenchmark),
        typeof(SpaceFillingCurveLocalityBenchmark),
        typeof(EnsureCapacityBenchmark),
        typeof(KdTreeShapeBenchmark),
        typeof(SpatialGridShapeBenchmark),
        typeof(RTreeShapeBenchmark),
        // The O(n²) OrderedDictionary drain LinkedDictionaryBenchmark's Remove card cannot afford at 100,000 keys.
        typeof(OrderedDictionaryRemoveBenchmark),
        // StringInternTableBenchmark's probe swept across token lengths, behind the length claims in its docs.
        typeof(StringInternTableTokenLengthBenchmark),
        // HammingIndexBenchmark's count at distances 10, 12, 14 and 15, behind the scan crossover its docs quote.
        typeof(HammingIndexDistanceBenchmark),
        // The string hashers' raw cost at fixed key lengths up to 512 characters, past the core hasher classes' 80.
        typeof(StringHasherKeyLengthBenchmark),

        // "Built with Celerity" showcase packages (separate NuGet packages built on the core family):
        // isolated perf demos, so they ride the extended suite alongside the primitive benchmarks.
        typeof(RingBenchmark),
        typeof(MaglevVsRingBenchmark),
        typeof(SentinelBenchmark),
        typeof(StripedSentinelBenchmark),
        typeof(CardinalityBenchmark),
    };

    static void Main(string[] args)
    {
        if (args.Contains("--warmup-self-test"))
        {
            WarmupSelfTest.Run();
            return;
        }

        if (args.Contains("--hash-quality"))
        {
            // Offline distribution-quality report (deterministic; no BenchmarkDotNet run).
            // The throughput companion to this is the hasher benchmarks above.
            HashQualityReportRunner.Run();
            return;
        }

        if (args.Contains("--probe-analysis"))
        {
            // Offline end-to-end probe-length / collision report (deterministic; no BenchmarkDotNet
            // run). Drives each hasher through the real open-addressed linear-probing placement; the
            // throughput companion is HasherEndToEndBenchmark in the extended suite.
            ProbeAnalysisReportRunner.Run();
            return;
        }

        if (args.Contains("--ci-extended"))
        {
            // Weekly extended mode: run the heavy extended suite and emit a joined
            // JSON report for github-action-benchmark, published to the separate
            // dev/bench-extended dashboard. Driven by benchmarks-extended.yml on a
            // cron schedule — intentionally NOT part of the core --ci run.
            new BenchmarkSwitcher(ExtendedBenchmarks).RunAllJoined(new ExtendedCiConfig());
        }
        else if (args.Contains("--ci"))
        {
            // CI mode: run the core suite and emit a single joined JSON report
            // that github-action-benchmark can consume (BenchmarkRun-joined-report-full.json).
            //
            // Optional sharding for the parallel CI matrix: `--shard <total> <index>` runs
            // only this shard's slice of the core suite (balanced by estimated time), so
            // each runner measures a fraction of the suite at FULL accuracy (CiConfig is
            // unchanged) and the aggregate job merges the per-shard JSON reports. Without
            // `--shard` the whole suite runs in one process, exactly as before.
            var slice = SelectShard(CoreBenchmarks, args);

            // `--shard-classes-out <path>` records the slice this process resolved, and
            // `--shard-classes <path>` replays one. CI no longer uses either — it stopped
            // measuring a base when the suite moved to post-merge-only — but they are what
            // makes a hand-run A/B honest, so they stay. See SelectShard for why replaying
            // rather than re-packing is the thing that matters.
            WriteShardClasses(slice, args);

            // Resolve the slice and stop, without measuring anything. The shard packing is
            // otherwise only observable by running the suite for hours, which is what let
            // the head/base mismatch above go unnoticed for as long as it did. Keep the
            // original case counts separate from the estimates used for packing.
            if (args.Contains("--shard-dry-run"))
            {
                Console.WriteLine(
                    $"Shard resolves to {slice.Length} class(es), {slice.Sum(CaseCount)} case(s): " +
                    string.Join(", ", slice.Select(t => $"{t.Name} ({CaseCount(t)})")));
                long seconds = slice.Sum(ShardWeight);
                Console.WriteLine(
                    $"Estimated shard weight {seconds / 60} min {seconds % 60} s: " +
                    string.Join(", ", slice.Select(t => $"{t.Name} ({ShardWeight(t)} s)")));
                return;
            }

            if (slice.Length == 0)
            {
                Console.WriteLine("No benchmark classes selected for this shard — nothing to run.");
                return;
            }

            new BenchmarkSwitcher(slice).RunAllJoined(new CiConfig());
        }
        else
        {
            // Local mode: expose every benchmark (core + extended) to the switcher,
            // forwarding args (interactive prompt if none given).
            var all = CoreBenchmarks.Concat(ExtendedBenchmarks).ToArray();
            // A mutator preserves CLI-selected jobs/runtimes while giving local
            // iteration-setup benchmarks the same warmup policy as both CI suites.
            var localConfig = ManualConfig.Create(DefaultConfig.Instance)
                .AddJob(Job.Default.WithEngineFactory(new TieredPgoWarmupFactory()).AsMutator());
            new BenchmarkSwitcher(all).Run(args, localConfig);
        }
    }

    // Select this shard's slice of the suite for the parallel CI matrix. `--shard
    // <total> <index>` partitions the suite across `total` runners; without it the
    // whole suite is returned. Partitioning is by benchmark class (never by case), so
    // all of a class's cases, its baseline included, run on the one shard runner and
    // its ratios never mix hardware. A hand-run A/B relies on the same property to
    // measure each class on both refs on one runner (see `--shard-classes` below).
    private static Type[] SelectShard(Type[] benchmarks, string[] args)
    {
        // `--shard-classes <path>` replays a slice resolved by an earlier process instead
        // of packing one. Greedy bin-packing is a function of the whole class list, so two
        // revisions that differ by a benchmark class pack *differently*, and shard `i` is
        // then not the same slice on the two sides. That let a job draw a light slice on one
        // side and a heavy one on the other and overrun its budget even when every
        // individual slice was well inside it. Replaying the first side's slice makes the
        // second a subset of it by construction, so the pair is bounded by twice that slice
        // and shard `i` compares like with like. Only a hand-run A/B does this now.
        string? replayPath = ArgumentValue(args, "--shard-classes");
        if (replayPath is not null)
        {
            // Walk the file in order rather than filtering the suite by a set of names: the
            // head wrote its classes in the order the packer produced, and running the base
            // in a different order would reintroduce, in miniature, the systematic head/base
            // difference this whole handoff exists to remove.
            var byName = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var type in benchmarks)
            {
                byName[type.Name] = type;
            }

            var replayed = new List<Type>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in File.ReadLines(replayPath).Select(line => line.Trim()).Where(line => line.Length > 0))
            {
                if (!seen.Add(name))
                {
                    continue;
                }

                // A class the replaying side does not have is simply absent — one only the
                // other ref has in its core suite, which this run does not measure, so an A/B
                // of the two has no delta for it.
                if (byName.TryGetValue(name, out var type))
                {
                    replayed.Add(type);
                }
                else
                {
                    Console.WriteLine($"Shard class '{name}' is not in this side's core suite — skipping it.");
                }
            }

            return replayed.ToArray();
        }

        int i = Array.IndexOf(args, "--shard");
        if (i < 0)
        {
            return benchmarks;
        }

        if (i + 2 >= args.Length
            || !int.TryParse(args[i + 1], out int total)
            || !int.TryParse(args[i + 2], out int index)
            || total < 1 || index < 0 || index >= total)
        {
            throw new ArgumentException("--shard requires <total> <index> with total >= 1 and 0 <= index < total.");
        }

        // Greedy longest-processing-time bin-packing: place the heaviest classes first,
        // each onto the currently-lightest shard, so wall time is balanced across shards
        // (round-robin ignores class size, so it can stack the heaviest classes on one runner).
        // A class is never split, so the heaviest class is a floor under the heaviest shard:
        // keep every class well below the per-shard average, splitting one by family as the
        // string hashers were.
        var buckets = new List<Type>[total];
        for (int b = 0; b < total; b++)
        {
            buckets[b] = new List<Type>();
        }

        var loads = new long[total];
        // Stable sort preserves registration order on ties. Equal loads favor the first shard.
        var weighted = benchmarks.Select(type => (Type: type, Weight: ShardWeight(type)));
        foreach (var (type, weight) in weighted.OrderByDescending(item => item.Weight))
        {
            int lightest = 0;
            for (int b = 1; b < total; b++)
            {
                if (loads[b] < loads[lightest])
                {
                    lightest = b;
                }
            }

            buckets[lightest].Add(type);
            loads[lightest] += weight;
        }

        return buckets[index].ToArray();
    }

    // Record the resolved slice so the other side of a hand-run A/B can replay it verbatim.
    private static void WriteShardClasses(Type[] slice, string[] args)
    {
        string? path = ArgumentValue(args, "--shard-classes-out");
        if (path is null)
        {
            return;
        }

        File.WriteAllLines(path, slice.Select(t => t.Name));
        Console.WriteLine($"Wrote {slice.Length} shard class name(s) to {path}.");
    }

    // The value following a flag, or null when the flag is absent. Throws when the flag is
    // present with nothing after it, so a mistyped CI invocation fails loudly rather than
    // silently measuring the wrong slice.
    private static string? ArgumentValue(string[] args, string flag)
    {
        int i = Array.IndexOf(args, flag);
        if (i < 0)
        {
            return null;
        }

        if (i + 1 >= args.Length)
        {
            throw new ArgumentException($"{flag} requires a file path.");
        }

        return args[i + 1];
    }

    // Median seconds per estimated case from core shard summaries (see CONTRIBUTING).
    // Override the typical 40 s only for repeated outliers. Multiplying by the current
    // case count lets the weight grow with new methods and parameter values.
    private static readonly Dictionary<Type, int> EstimatedSecondsPerCase = new()
    {
        [typeof(BTreeListBenchmark)] = 22,
        [typeof(CompressedGraphBenchmark)] = 50,
        [typeof(CompressedIntSetBenchmark)] = 14,
        [typeof(CompressedLongSetBenchmark)] = 17,
        [typeof(DequeBenchmark)] = 17,
        [typeof(HammingIndexBenchmark)] = 61,
        [typeof(HnswIndexBenchmark)] = 158,
        [typeof(KdTreeBenchmark)] = 50,
        [typeof(PersistentHashSetBenchmark)] = 57,
        [typeof(PersistentSortedMapBenchmark)] = 53,
        [typeof(PersistentVectorBenchmark)] = 62,
        [typeof(SieveCacheBenchmark)] = 21,
        [typeof(SparseTableBenchmark)] = 62,
        [typeof(TimerWheelBenchmark)] = 12,
        [typeof(TinyLfuCacheBenchmark)] = 18,
        [typeof(TtlCacheBenchmark)] = 19,
    };

    private static long ShardWeight(Type type) =>
        (long)CaseCount(type) * EstimatedSecondsPerCase.GetValueOrDefault(type, 40);

    // Approximate number of benchmark cases a class contributes: [Benchmark] methods
    // times the product of its [Params] cardinalities. A heuristic for shard balancing,
    // not an exact schedule, so [Arguments]-driven cases are simply undercounted.
    private static int CaseCount(Type type)
    {
        int methods = type.GetMethods()
            .Count(m => m.GetCustomAttribute<BenchmarkAttribute>() != null);

        int combos = 1;
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance))
        {
            var p = member.GetCustomAttribute<ParamsAttribute>();
            if (p?.Values is { Length: > 0 })
            {
                combos *= p.Values.Length;
            }
        }

        return Math.Max(1, methods) * combos;
    }
}
