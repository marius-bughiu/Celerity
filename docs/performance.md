# Performance Tuning Guide

Celerity is not magic — it is a set of deliberate tradeoffs. A Celerity collection that is mis-sized, paired with the wrong hasher, or used through a boxing interface can be *slower* than the BCL `Dictionary<,>` it replaced. This guide walks through the knobs that actually move the needle, roughly in the order they matter.

If you only read one section, read [Pick the right collection](#1-pick-the-right-collection) and [Pre-size the table](#3-pre-size-the-table-capacity). Those two decisions dominate everything else.

## TL;DR

| Knob | Default | When to change it |
|---|---|---|
| Collection type | — | Match the key type and access pattern — see the [decision table](choosing-a-collection.md). |
| `capacity` | `16` | For `IntDictionary`, the constructor takes table slots. Use [`EnsureCapacity(n)`](#3-pre-size-the-table-capacity) for `n` distinct keys. |
| `loadFactor` | `0.75f` | Lower (e.g. `0.6`) to trade memory for fewer collisions; raise (e.g. `0.85`) to trade speed for density. |
| Hasher | per-type default | Escalate only when profiling shows clustering or you face adversarial keys. |
| Enumeration | struct `foreach` | Avoid the boxed `IReadOnlyDictionary<,>`/LINQ path on hot loops. |

## 1. Pick the right collection

Match the collection to your keys and access pattern. For integer keys, consider `IntDictionary`, `LongDictionary`, `IntSet` or `LongSet`. The [latest 100,000-item comparison](https://marius-bughiu.github.io/Celerity/dev/bench/#int-dictionary) pairs `IntDictionary<int>` with `Dictionary<int, int>` in one run. Lookup measures hits on prefilled maps, while Insert includes construction and growth. If you know the final size, also measure with [pre-sized maps](#3-pre-size-the-table-capacity).

| Access pattern | Use |
|---|---|
| `int` / `long` keyed, read + write | `IntDictionary<TValue>` / `LongDictionary<TValue>` |
| Any other key type, read + write | `CelerityDictionary<TKey, TValue, THasher>` |
| Built once, read many, `string` keys | `FrozenDictionary<string, TValue>` for the fastest reads; `FrozenCelerityDictionary<TValue>` for a hasher you choose or a faster build of a large table |
| One key → many values | `CelerityMultiMap<TKey, TValue, THasher>` |
| Membership only | `IntSet` / `LongSet` / `CeleritySet<T, THasher>` |

See the full [decision table](choosing-a-collection.md), with rationale. If your workload isn't on it, the BCL collection is usually the right starting point.

### Reference-type keys: cache the hash

Celerity's open-addressed tables store keys and nothing else, so a lookup **recomputes the hash of the probe key once and compares the key itself at every slot it visits**. For an `int` key both are near-free. For a `string` key the comparison is a full ordinal string compare, and the BCL `Dictionary<string, TValue>` sidesteps most of them by storing a 32-bit hash code per entry and rejecting a slot on an `int` compare first. On string keys that BCL structure wins:

| Workload (100k identifier-shaped `string` keys) | vs `Dictionary<string, int>` |
|---|---|
| `CelerityDictionary<string, int, StringXxHash3Hasher>` lookup (hit) | 1.33× slower |
| `CelerityDictionary<string, int, StringXxHash3Hasher>` lookup (miss) | 1.60× slower |
| `HashCachingDictionary<string, int, StringXxHash3Hasher>` lookup (hit) | 1.18× slower |
| `HashCachingDictionary<string, int, StringXxHash3Hasher>` lookup (miss) | **0.94× — faster** |

`HashCachingDictionary<TKey, TValue, THasher>` / `HashCachingSet<T, THasher>` keep the same per-slot hash code the BCL does, which is what closes the gap — most of it on the miss path, where a probe walks the whole cluster to the first vacant slot. **If your keys are strings (or any reference type with a non-trivial `Equals`), reach for the hash-caching variants, not the plain ones.** The tradeoff is one extra `int` per slot.

These rows are tracked continuously as the **String-keyed probe** card on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) (`StringKeyProbeBenchmark`); numbers above are from a local `--job medium` run and will differ on your hardware.

## 2. Use the struct fast paths, not the boxed interface

Every Celerity dictionary ships a **struct** `Enumerator` and struct `KeyCollection` / `ValueCollection` views. A plain `foreach` binds to the struct enumerator and allocates nothing:

```csharp
foreach (var kvp in dict)          // struct enumerator — zero allocation
    Sum += kvp.Value;
```

The moment you go through `IReadOnlyDictionary<TKey, TValue?>`, `IEnumerable<>`, or most LINQ operators, the enumerator is **boxed once per enumeration** and you pay interface dispatch on every `MoveNext`. That is the same cost model as the BCL, but it erases Celerity's edge:

```csharp
IReadOnlyDictionary<int, string> boxed = dict;
foreach (var kvp in boxed) { ... }   // enumerator boxed once; dispatch per item

dict.Count(kvp => kvp.Value is null) // LINQ → boxed enumerator
```

Keep hot loops on the concrete type. Reach for the interface only at API boundaries where you genuinely need polymorphism.

## 3. Pre-size the table (capacity)

If you expect **`n` distinct IDs**, pass `n` to the BCL constructor `new Dictionary<int, int>(n)`. If you [choose `IntDictionary` for integer keys](choosing-a-collection.md), call `counts.EnsureCapacity(n)` before filling it.

The `IntDictionary` constructor takes a number of **table slots** and rounds it up to a power of two. At the default load factor of `0.75`, `capacity: 1024` gives a resize threshold of `1024 × 0.75 = 768` entries. Inserting IDs 0 through 999 in order grows the table on the 769th insertion (ID 768).

`EnsureCapacity(n)` accounts for the load factor and returns the number of **entries** the table can hold before growing. Construction and reservation can allocate. Filling those `n` entries should leave that capacity unchanged. Read it again with `counts.EnsureCapacity(0)` to check.

Paste this into `Program.cs` in a .NET 10 console project with [`Celerity.Collections` installed](getting-started.md#install). It counts each shuffled ID twice, including key `0`, then looks up the same IDs with a deliberate miss every fifth probe.

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Celerity.Collections;

foreach (int n in new[] { 1_000, 100_000 })
{
    int[] ids = Enumerable.Range(0, n).ToArray();
    new Random(42).Shuffle(ids);

    // Build both frequency tables from the same input.
    var baseline = new Dictionary<int, int>(n);
    var counts = new IntDictionary<int>();
    int reserved = counts.EnsureCapacity(n);
    for (int pass = 0; pass < 2; pass++)
    {
        foreach (int id in ids)
        {
            // On the first visit, TryGetValue writes zero to the out parameter.
            baseline.TryGetValue(id, out int previous);
            baseline[id] = previous + 1;
            counts.TryGetValue(id, out int count);
            counts[id] = count + 1;
        }
    }

    if (reserved < n || counts.EnsureCapacity(0) != reserved)
        throw new InvalidOperationException("Insufficient reservation or growth during fill.");
    if (counts.Count != n || baseline.Count != n)
        throw new InvalidOperationException("Wrong number of distinct IDs.");

    // Check every key independently of dictionary enumeration order.
    for (int id = 0; id < n; id++)
        if (counts[id] != 2 || baseline[id] != 2)
            throw new InvalidOperationException($"Wrong count for ID {id}.");

    // Query the completed tables. Adding n puts the key outside [0, n).
    int hits = 0, sum = 0;
    for (int i = 0; i < n; i++)
    {
        int key = ids[i];
        if ((i + 1) % 5 == 0)
            key += n;

        bool found = counts.TryGetValue(key, out int value);
        bool bclFound = baseline.TryGetValue(key, out int bclValue);
        if (found != bclFound || found != (key < n) || value != bclValue)
            throw new InvalidOperationException($"Lookup mismatch for ID {key}.");
        if (found)
        {
            hits++;
            sum += value;
        }
    }

    int expectedHits = n - n / 5;
    if (hits != expectedHits || sum != 2 * expectedHits)
        throw new InvalidOperationException("Unexpected lookup totals.");
    Console.WriteLine($"{n} IDs, {hits} hits, sum {sum}, reserved {reserved} entries");
}
```

Each hit contributes 2 to the sum. Expect **800 hits and a sum of 1,600** for 1,000 IDs, and **80,000 hits and a sum of 160,000** for 100,000 IDs.

This example checks correctness. Measure construction and queries separately on your workload. Keep the BCL `Dictionary<int, int>` if you see no measured benefit.

**Already have key/value pairs?** When the source implements `ICollection<KeyValuePair<int, TValue>>`, [the source constructor](getting-started.md#constructing-from-an-existing-collection) uses its `Count` and the load factor to size the table. For a generator with an estimated distinct count, reserve that many entries before inserting the pairs.

## 4. Tune the load factor

`loadFactor` (default `0.75`, valid range `0 < loadFactor < 1`) is the fill ratio at which the table grows. It is a classic space-vs-time dial for open addressing:

- **Lower it (e.g. `0.6`)** to keep the table sparser. Fewer probe collisions → faster lookups and inserts, at the cost of more memory and earlier resizes.
- **Raise it (e.g. `0.85`)** to pack the table denser and save memory, accepting longer probe chains (more cache misses per lookup) as it fills.

```csharp
var sparse = new CelerityDictionary<string, int, StringFnV1AHasher>(
    capacity: 4096, loadFactor: 0.6f);   // latency-sensitive, memory-tolerant
```

`0.75` is a sound default; only move it with a benchmark in front of you. With linear probing, lookup cost climbs sharply as the load factor approaches 1, so values above ~0.9 are rarely worth it.

## 5. Choose the hasher deliberately

Hashers are `struct`s supplied as a generic constraint, so the JIT devirtualizes and inlines `Hash()` onto the probe path — the abstraction itself is free. What is *not* free is a hasher that clusters your keys: collisions lengthen probe chains and cost cache misses on every lookup.

The convenience types already pick sensible defaults — `Int32WangNaiveHasher` for `int`, `Int64WangNaiveHasher` for `long`, `StringFnV1AHasher` for `FrozenCelerityDictionary`. **Don't escalate without evidence.** A stronger hasher costs more per call; it only pays off if it removes enough collisions to offset that. (Speed is a different question for long `string` keys: FNV-1a folds one character per step, so a block hasher such as `StringCityHash64Hasher` or `StringXxHash32Hasher` can be both stronger and faster. Which one is fastest depends on the key length and the CPU — see [the `FrozenCelerityDictionary<TValue, THasher>` reference](api/collections.md#frozenceleritydictionarytvalue-thasher) for measurements by key length.)

Escalation ladders (cheap → strong avalanche):

- **`int`:** `Int32WangNaiveHasher` → `Int32WangHasher` → `Int32Murmur3Hasher`
- **`long`:** `Int64WangNaiveHasher` → `Int64WangHasher` → `Int64Murmur3Hasher`
- **`string` (ASCII identifiers):** `StringFnV1AHasher` → `StringJenkinsOaatHasher` → `StringMurmur3Hasher` / `StringXxHash3Hasher`
- **`string`, untrusted/adversarial keys:** step to a keyed PRF — `StringHalfSipHash24Hasher`, `StringSipHash13Hasher`, or `StringSipHash24Hasher`.

The full hasher matrix, with the cost/avalanche rationale for every option, lives in [Choosing a hasher](choosing-a-hasher.md) and [`docs/api/hashing.md`](api/hashing.md).

### Measure distribution before you commit

Don't guess whether a hasher clusters *your* keys — measure it offline with `HashQualityEvaluator`:

```csharp
using Celerity.Hashing;

string[] keys = LoadRepresentativeKeys();
HashQualityReport report =
    HashQualityEvaluator.Evaluate<string, StringFnV1AHasher>(keys);

Console.WriteLine(report.CollisionRate);       // lower is better
Console.WriteLine(report.MaxBucketLoad);       // worst-case probe length driver
Console.WriteLine(report.DistributionScore);   // 1.0 == ideal uniform
```

Compare two candidate hashers on the same key sample and pick the one with the better distribution score *and* acceptable throughput — a fast hasher that clusters is not a win. For `SwissDictionary` and `SwissSet` the score is no guide: they [need a hasher that mixes](api/hashing.md#end-to-end-probe-analysis). See [hash quality evaluation](api/hashing.md#hash-quality-evaluation).

### Measure probe length, not just `Hash()` speed

`HashQualityEvaluator` scores the *distribution* of the codes; `ProbeStatisticsEvaluator` goes one step further and reports what a lookup actually pays inside Celerity's **open-addressed, linearly-probed** tables ([which ones](api/hashing.md#end-to-end-probe-analysis)) — the **average and worst-case probe length** — by replaying the real placement (`index = hash & mask`, then linear probe on a collision). `IntDictionary`, `IntSet`, `LongDictionary` and `LongSet` [spread the codes of their default hasher](api/collections.md#key-placement) first, so there it does not describe the default:

```csharp
using Celerity.Hashing;

int[] keys = LoadRepresentativeKeys();
ProbeStatistics stats = ProbeStatisticsEvaluator.Evaluate<int, Int32WangNaiveHasher>(keys);

Console.WriteLine(stats.AverageProbeLength); // ~1.0 is ideal; higher means clustering
Console.WriteLine(stats.MaxProbeLength);     // the tail-latency driver
Console.WriteLine(stats.CollisionRate);      // fraction of keys not in their natural slot
```

This is the metric that explains the throughput numbers: an isolated `Hash()` microbench says a mixing hasher can never beat identity (for `int`, `GetHashCode()` is identity — zero work), yet on clustered or adversarial keys the cheap hasher's probe chains blow up and the strong finalizer wins *end-to-end*. The `Celerity.Benchmarks` project makes both halves visible:

```bash
cd src/Celerity.Benchmarks
dotnet run -c Release -- --probe-analysis              # deterministic probe table (no timing)
dotnet run -c Release -- --filter "*HasherEndToEnd*"   # the same hashers timed through the dictionary
```

The probe table is deterministic (it does not depend on timing or CI hardware), so it is stable enough to cite directly. A representative run over 10,000 `int` keys at the default 0.75 load factor — each cell is **average (worst-case)** probe length, `1.00 (1)` is ideal:

| Key shape | `Int32IdentityHasher` | `Int32WangNaiveHasher` | `Int32WangHasher` | `Int32Murmur3Hasher` |
|---|---|---|---|---|
| Uniform | 1.78 (29) | 1.76 (35) | 1.78 (39) | 1.78 (25) |
| Sequential | **1.00 (1)** | **1.00 (1)** | 1.78 (31) | 1.78 (31) |
| Clustered | 4891 (9892) | 103.6 (374) | **1.74 (33)** | 1.78 (36) |
| Adversarial | 1.00 (1) † | 5000 (10000) | 1.78 (35) | 1.73 (38) |

The story the numbers tell:

- On **uniform** keys every hasher behaves the same (~1.78 avg) — the input already carries entropy, so mixing changes nothing. Pick the cheapest.
- On **sequential** keys `Int32IdentityHasher` and `Int32WangNaiveHasher` are *perfect* (1.00 avg, 1 max — contiguous keys map to contiguous slots), while the strong finalizers **scatter** them and *add* collisions. These are the probes of a **hit**, so identity/naive is the right choice only when lookups rarely miss: the keys also form one solid run, which [a miss walks to its end](api/hashing.md#hits-and-misses). The Swiss tables [need a hasher that mixes](api/hashing.md#end-to-end-probe-analysis) for sequential keys in any case.
- On **clustered** keys the cheap hashers fall apart (the naive fold to a 103-avg / 374-max chain, identity to a catastrophic 4891-avg) while `Int32WangHasher` / `Int32Murmur3Hasher` stay near 1.75 — this is where escalating earns its cost.
- On **adversarial** keys the naive fold collapses completely (5000 avg, the whole table walked) and only the full finalizers survive.

> † The adversarial set is hand-built to defeat the *naive XOR-fold specifically*, so `Int32IdentityHasher` happens to pass it through cleanly — that is an artifact of this construction, **not** evidence that identity resists adversarial input. A fixed identity (or any fixed-seed) hasher is not a HashDoS defence; an attacker who knows the hasher can craft keys for *it*.

This is exactly why an isolated `Hash()` microbench is misleading: it would rank these hashers by raw speed (identity fastest, Murmur3 slowest), yet end-to-end the ranking *inverts* on clustered/adversarial keys. See [end-to-end probe analysis](api/hashing.md#end-to-end-probe-analysis).

## 6. Build-once, read-many → freeze it

If a `string`-keyed table is constructed once and then read for the rest of the process (route tables, config maps, interned vocabularies, lookup dictionaries), freeze it. Two types fit, and they trade differently:

- **`FrozenDictionary<string, TValue>`** (BCL) has the faster lookups: at build time it finds a short substring that tells the keys apart and hashes only that. Take it when reads dominate.
- **`FrozenCelerityDictionary<TValue>`** looks up 3.5–5.6x slower at 1,000 to 100,000 keys and builds about 1.8x faster there; below 334 keys its build is usually slower, because it searches for a perfect table. Every lookup hashes the whole key with a hasher you choose through `FrozenCelerityDictionary<TValue, THasher>`; it also allows a `null` key and rejects duplicate keys.

```csharp
var routes = new FrozenCelerityDictionary<int>(pairs);
Console.WriteLine(routes.IsPerfectlyHashed);  // True only for a small key set
```

`IsPerfectlyHashed` reports the layout. A set of up to about 100 keys gets a perfect, collision-free table, where every lookup is a single hash, a single array index and a single equality check. Larger sets mostly get a linear-probing table at most half full, where a hit inspects at most about 1.5 slots; past 333 keys that is always the case, whatever the hasher, because a single seeded hash cannot place that many keys without a collision. Lookups are correct either way.

## 7. Benchmark on your own machine

The [live dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) tracks every collection against its BCL counterpart on each merge to `main` that can move a number; to measure a branch before it merges, run the workflow by hand (see [CONTRIBUTING](../CONTRIBUTING.md#ci)). It runs on hosted CI runners, which are **noisier than your laptop** — treat the dashboard as a trend and regression guard, not as the absolute number you will see in production.

For high-precision local numbers, run the BenchmarkDotNet suite in Release:

```bash
cd src/Celerity.Benchmarks
dotnet run -c Release
```

Filter to the comparison you care about:

```bash
# Just the string hasher throughput sweep (short-ASCII, long-ASCII, non-ASCII shapes), one table
dotnet run -c Release -- --filter "String*HasherBenchmark*" --join
```

These hasher sweeps are a **raw-mixing-cost diagnostic**, not the headline metric — each is bracketed by two baselines, the direct `GetHashCode()` and `EqualityComparer<T>.Default.GetHashCode()` (the per-probe call a BCL `Dictionary<,>` makes, i.e. the realistic thing you replace), so you can see both the absolute floor and the cost you actually pay today. Read hasher throughput numbers **alongside** the `HashQualityReport` distribution metrics *and* the end-to-end probe length below — the right hasher is the one that is both fast *and* uniform on your key shape, and the isolated `Hash()` number alone is misleading (for `int`, `GetHashCode()` is identity, so no mixer can beat it). When you change `capacity`, `loadFactor`, or the hasher in production code, re-run the relevant benchmark; the documented numbers are the contract, and a local benchmark is how you confirm a tuning change actually helped.

## Extended benchmark suite

The CI dashboard runs a deliberately **lean core suite** on each merge to `main` whose diff can actually move a number — a documentation or comment-only commit is skipped — so the tracked series stays fast and low-variance. A second, heavier set of benchmarks lives in the same project but is **excluded from the per-merge CI run** — it exists to answer the questions a single random-key measurement can't, and you run it on demand. Each is a `*Benchmark` class you can target with `--filter`:

| Benchmark | Filter | What it measures |
|---|---|---|
| `DistributionBenchmark` | `*Distribution*` | Insert, lookup and **lookup of absent keys** across **uniform / sequential / clustered** key shapes (1k + 100k). A shape can be ideal for hits and bad for misses; this is where you check *your* shape. |
| `AdversarialHasherBenchmark` | `*Adversarial*` | Keys engineered to collide under the naive hasher. Shows the probe chain degrading toward **O(n)** in `CelerityDictionary` with `Int32WangNaiveHasher` and snapping back to O(1) with `Int32Murmur3Hasher` — the empirical case for choosing the right hasher. |
| `HasherEndToEndBenchmark` | `*HasherEndToEnd*` | Each integer hasher (identity / naive / Wang / Murmur3) driven **through the dictionary** for insert + lookup across **all four** key shapes (uniform / sequential / clustered / adversarial), vs the BCL `Dictionary<int,int>`. The honest companion to the isolated-`Hash()` `IntegerHasherBenchmark`: it measures what users feel (probe length + cache behaviour), so the cheap hashers win on uniform/sequential keys while only the strong finalizers survive the adversarial shape. |
| `LargeDatasetBenchmark` | `*LargeDataset*` | 1M and 5M items, where the working set spills out of cache and memory traffic dominates. |
| `MemoryAllocationBenchmark` | `*MemoryAllocation*` | Allocated bytes + GC counts for **grow-from-empty** vs **pre-sized** construction — the cost of *not* passing a capacity. |
| `ConcurrentAccessBenchmark` | `*ConcurrentAccess*` | Read scaling at 1/4/8 threads against `ConcurrentDictionary<,>`. Concurrent **reads** of a built-once, never-mutated Celerity map are safe and skip the concurrent-collection tax. |
| `CacheLocalityBenchmark` | `*CacheLocality*` | Same keys probed **in order** vs **shuffled** — isolates the cache-miss penalty and contrasts the parallel-array layout against the BCL entry-struct layout. |
| `LibraryComparisonBenchmark` | `*LibraryComparison*` | Lookups vs the BCL `FrozenDictionary<,>`, the strongest in-box read-optimized peer. (FASTER/Tsavorite is intentionally excluded — it's a log-structured store, not a drop-in dictionary.) |
| `RealWorldWorkloadBenchmark` | `*RealWorldWorkload*` | A mixed **~80% read / ~12% write / ~8% remove** stream with a hot 10% of keys — closer to a real cache than any single-op micro-benchmark. |

```bash
cd src/Celerity.Benchmarks
dotnet run -c Release -- --filter "*Distribution*"     # one class
dotnet run -c Release -- --filter "*Adversarial*" "*CacheLocality*"   # several
```

The adversarial and large-dataset benchmarks are intentionally slow (they demonstrate degradation and out-of-cache behaviour respectively); expect them to take minutes.

In CI, the extended suite runs **weekly** (and on demand via *Run workflow*) through [`benchmarks-extended.yml`](../.github/workflows/benchmarks-extended.yml), which invokes `dotnet run -c Release -- --ci-extended` and publishes the results to a **separate dashboard** at [`dev/bench-extended`](https://marius-bughiu.github.io/Celerity/dev/bench-extended/) (linked as **Extended** in the site nav). It is kept apart from the per-commit core dashboard on purpose: the extended numbers are a noisier, exploratory trend and never mix with the tracked core series. A manual run against a branch other than `main` measures and keeps its report as a run artifact without publishing it.

## Checklist

1. ☐ Using the type that matches the key (`IntDictionary` for `int`, etc.)?
2. ☐ Called `EnsureCapacity(n)` before filling a table with `n` known distinct keys?
3. ☐ Building from an `ICollection` source so it self-sizes?
4. ☐ Hot loops on the concrete struct type, not the boxed interface or LINQ?
5. ☐ Default hasher confirmed (or escalated) against a real key sample via `HashQualityEvaluator`?
6. ☐ Read-many `string` table frozen, with `IsPerfectlyHashed == true`?
7. ☐ Tuning change validated with a local Release benchmark?

## See also

- [Choosing a collection](choosing-a-collection.md) — the decision table.
- [Hashing API reference](api/hashing.md) — every built-in hasher and the quality evaluator.
- [Migration guide](migration.md) — moving from BCL collections.
- [Troubleshooting](troubleshooting.md) and [FAQ](faq.md).
