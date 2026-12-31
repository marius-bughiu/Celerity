# FAQ

Conceptual questions about Celerity — the "why does it work this way" behind the design. For error messages and fixes, see [Troubleshooting](troubleshooting.md). For tuning, see the [Performance guide](performance.md).

## General

### What is Celerity, in one sentence?

A .NET library of specialized high-performance collections that beat the BCL on specific key shapes and access patterns by trading away generality (thread safety, a stable iteration order on most of the hash collections, custom equality comparers).

### Is it really faster than `Dictionary<,>`?

On the shapes it targets, yes — **up to 2.4× faster than `Dictionary<int, int>`** on lookups, with zero allocations, tracked on the [live benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) against the BCL on each merge to `main` that can move a number. It is **not** universally faster: used through the boxed interface, mis-sized, or paired with a clustering hasher, it can be slower. See the [performance guide](performance.md).

### Is Celerity a drop-in replacement for `Dictionary<,>`?

Almost, for the common API surface (indexer, `TryGetValue`, `Add`, `TryAdd`, `Remove`, `Clear`, `Count`, `Keys`, `Values`, enumeration). It implements both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>`. The differences that bite: values surface as `TValue?`, and iteration order is unspecified (except on `LinkedDictionary`, which keeps insertion order). The [migration guide](migration.md) covers each.

### Which collection should I use?

See the [decision table](choosing-a-collection.md). Short version: `IntDictionary`/`LongDictionary` for integer keys, `CelerityDictionary` for other keys (with a struct hasher), `FrozenCelerityDictionary` for build-once string lookups, `CelerityMultiMap` for one-to-many, `LinkedDictionary` / `LinkedSet` when you need insertion order, and the `*Set` types for membership and set algebra.

## Thread safety

### Are Celerity collections thread-safe?

**No.** They are single-threaded by design — that's part of how they stay fast and allocation-free. Concurrent reads *and* writes will corrupt state.

### How do I use one across threads?

Either wrap it in your own lock, or use a BCL `ConcurrentDictionary<,>` for that workload. Concurrent multi-threaded access is an explicit [non-goal](../ROADMAP.md#non-goals). Many read-only-after-build scenarios are naturally safe: build the collection on one thread, publish it (e.g. via a `volatile` field or `FrozenCelerityDictionary`), then read from many threads — concurrent reads with no writer are fine.

## Behaviour

### Why is the iteration order different from `Dictionary<,>`, and is it stable?

On the hash collections, order reflects the probe layout, so it differs from the BCL and is **unspecified**. It can change across versions or after a resize. Never depend on it; sort explicitly if you need a stable order. Two hash-based exceptions guarantee **insertion order**, even through removals: `LinkedDictionary` and `LinkedSet`. The sorted containers (`BTreeDictionary`, `BTreeSet`, `Trie`) enumerate in key order.

### Why are values typed `TValue?` everywhere?

Because the public dictionary interfaces are `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>`. `TryGetValue` returns `default` (i.e. `null` for reference types) on a miss, and the nullable annotation makes that explicit. Once `TryGetValue` returns `true`, the value is present — assert with `!` or a null check.

### Does the zero key / `null` key / `Guid.Empty` work?

Yes. `default(TKey)` would normally collide with the empty-slot sentinel used during probing, so the open-addressed tables store it **out-of-band** in a dedicated slot. The chained tables (`LinkedDictionary`, `LinkedSet`, `BiDictionary`) have no empty-slot sentinel, so they store it in the table like any other key, without passing it to the hasher. In `LinkedDictionary` and `LinkedSet` it therefore keeps its place in insertion order. `dict[0]`, `dict[null]`, and `dict[Guid.Empty]` round-trip correctly and appear in enumeration. This is one of the most-tested areas of the library.

### What happens when I `Add` a duplicate key?

`Add` throws `ArgumentException` (BCL parity). Use `TryAdd` (returns `false`, no overwrite) or the indexer set (overwrites) when duplicates are expected. The `IEnumerable` constructor also throws on duplicate keys in the source.

### Does `Remove` leave tombstones that degrade performance?

Only in `SwissDictionary` and `SwissSet`. A removal there can leave a tombstone, which lookups step over until an add reuses the slot or rehashes the table. Removals never rehash, so after a bulk removal call `TrimExcess()`, which drops every tombstone, as `Clear()` does.

No other table leaves any. The linear-probing ones use **backward-shift deletion**: the following entries in the probe chain are shifted into the freed slot. The chained ones (`LinkedDictionary`, `LinkedSet`, `BiDictionary` and the caches) unlink the entry. Their lookups don't degrade after many removals, and they need no periodic rehash.

## Hashers

### Why must hashers be structs?

So the JIT can **devirtualize and inline** the `Hash()` call. The constraint is `where THasher : struct, IHashProvider<T>`; calling through a generic type parameter constrained to a value type lets the JIT resolve the concrete method and inline it onto the probe path, eliminating virtual dispatch. A class hasher would reintroduce that per-probe cost. This is a hard design rule, not an incidental choice.

### Do I have to pick a hasher?

For `int` / `long` keys, no — `IntDictionary<TValue>`, `LongDictionary<TValue>`, `IntSet`, and `LongSet` default to a sensible naive Wang hasher. For other key types via `CelerityDictionary` / `CeleritySet` / `CelerityMultiMap`, yes — pass one from `Celerity.Hashing` (e.g. `GuidHasher`, `StringFnV1AHasher`) or `DefaultHasher<T>` for arbitrary types.

### Which string hasher should I use?

`StringFnV1AHasher` is the fast default for ASCII identifiers. Escalate only with evidence of clustering. For untrusted/adversarial keys, use a keyed PRF (`StringSipHash13Hasher` / `StringSipHash24Hasher` / `StringHalfSipHash24Hasher`). For non-ASCII keys, use a full-character-fold hasher like `StringFnV1AFullHasher`. The full matrix with rationale is in [Choosing a hasher](choosing-a-hasher.md) and [`hashing.md`](api/hashing.md).

### How do I know if my hasher is good for my keys?

Run a representative key sample through `HashQualityEvaluator.Evaluate<T, THasher>(keys)` offline. It returns a `HashQualityReport` with collision rate, max bucket load, chi-squared, and a normalized distribution score (`1.0` = ideal uniform). Compare candidates and pick the one that's both uniform and fast. For `SwissDictionary` and `SwissSet` the score is no guide: they [need a hasher that mixes](api/hashing.md#end-to-end-probe-analysis). Nor does it show what a miss costs: sequential IDs score `1.0` or lower, as well as random keys or better, under a hasher that does not mix, but in `CelerityDictionary` and the tables that place keys like it, [a lookup for an absent key then takes `O(n)`](api/hashing.md#hits-and-misses). See [hash quality evaluation](api/hashing.md#hash-quality-evaluation).

### Can I bring my own hash function?

Yes — implement `IHashProvider<T>` as a `struct` and pass it as the hasher type argument:

```csharp
using System.Runtime.CompilerServices;
using Celerity.Hashing;

struct MyHasher : IHashProvider<int> {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Hash(int key) {
        uint product = unchecked((uint)key * 2654435761);     // Knuth multiplicative
        return unchecked((int)(product ^ (product >> 16)));   // the low bits pick the slot, so fold the high ones in
    }
}
```

The dictionary masks the result to the table size, so negative returns are fine. See [custom hashing](choosing-a-hasher.md#custom-hashing).

## FrozenCelerityDictionary

### When should I use `FrozenCelerityDictionary`?

When a `string`-keyed table is built once and read many times for the rest of the process — route tables, config maps, interned vocabularies — and you want a hasher you choose, a `null` key, or a cheaper build of a large key set than `FrozenDictionary`'s. A set of up to about 100 keys gets a perfect (collision-free) table, so each lookup is single-probe; larger sets mostly get a linear-probing table at most half full. It's immutable: no `Add` / `Remove`.

### `IsPerfectlyHashed` is `false` — is that a problem?

No — lookups are always correct, and a hit in the fallback table inspects at most about 1.5 slots instead of one. It is `false` for any set past 333 keys, and often from about 110 keys up (the odds depend on where the count falls between powers of two), because a single seeded hash cannot place that many keys without a collision; for a small set it can also mean two keys share a raw hash code, which a stronger/wider hasher (e.g. `StringFnV1AFullHasher`) fixes. See [performance §6](performance.md#6-build-once-read-many--freeze-it).

### How is it different from `System.Collections.Frozen.FrozenDictionary`?

Same build-once, read-many spirit. `FrozenDictionary` looks keys up faster, because it hashes only a short substring that tells the keys apart; Celerity's builds faster for large key sets (slower for most small ones), hashes the whole key with a hasher you choose via `IHashProvider<T>`, allows a `null` key and rejects duplicate keys. If reads dominate, or you're already standardized on `FrozenDictionary`, there's no reason to switch.

## CelerityMultiMap

### How is it different from `ILookup<,>` / `ToLookup`?

`ToLookup` produces an *immutable* `ILookup<,>`. `CelerityMultiMap` is a *mutable* one-to-many map (`Add` appends, `Remove(key, value)` / `RemoveAll(key)` remove) that **also** implements `ILookup<TKey, TValue?>`, so it drops into the same LINQ code while letting you mutate.

### Why does indexing an absent key not throw?

By design — the indexer returns an empty `ValueGroup` for any absent key, so `foreach (var v in map[key])` over a missing key simply iterates nothing. `Count` is the number of distinct keys; `ValueCount` is the total number of values across all keys.

## Platform & packaging

### Does Celerity support Native AOT and trimming?

Yes — every package in the family sets `<IsAotCompatible>true</IsAotCompatible>`, carries no reflection / runtime codegen / dynamic loading, and produces **no** trim or AOT warnings. CI runs the trim/AOT analyzers on every build and publishes a Native AOT smoke-test binary — once per shipped target framework — that exercises the collections, hashers, primitives, sorts and streaming statistics. See [`docs/aot.md`](aot.md).

### What target frameworks are supported?

All eight packages target **`net10.0`** (LTS). Install with `dotnet add package Celerity.Collections` (it transitively pulls in `Celerity.Hashing` and `Celerity.Primitives`); `Celerity.Sorting`, `Celerity.Statistics` and the showcase-tier packages are separate installs. On .NET 8 or 9, use the 3.6.x line: 3.6.0 is the last release built for `net8.0` and `net9.0`, and security fixes for it ship from the `support/net8` branch.

### Is it one package or several?

Eight, in two tiers. The split into `Celerity.Collections` / `Celerity.Hashing` / `Celerity.Primitives` shipped in **v2.0.0** (2026-06-21), and five more packages have shipped since.

The **core** five are layered, so `dotnet add package Celerity.Collections` transitively brings the lower two:

- **`Celerity.Collections`** — dictionaries, sets, frozen/perfect-hash collections, streaming sketches.
- **`Celerity.Hashing`** — `IHashProvider<T>` / `IHashProvider64<T>`, the struct hashers, `HashQualityEvaluator`.
- **`Celerity.Primitives`** — `FastUtils`, struct PRNGs, `VarInt`, `StreamVByte`, `EditDistance`, `FastGuid`, `SortedSpan`, `ValueListBuilder`, `MortonCurve` / `HilbertCurve`.
- **`Celerity.Sorting`** (v2.6.0) — `RadixSort`, `CountingSort`, `PartialSort`: non-comparison sorts and selection over primitive keys; `StringSort`: a stable ordinal string sort; `KWayMerge`: a stable k-way merge of already-sorted runs; `StableSort`: a stable, run-adaptive comparison sort.
- **`Celerity.Statistics`** (v2.7.0) — `DDSketch`, `KllSketch`, `ReservoirSampler`, `WeightedReservoirSampler`, `RunningStatistics`, `RunningCovariance`, `RollingQuantile`, `AliasTable`, `DynamicWeightedSampler`: streaming quantiles, uniform and weighted sampling, moments and two-variable correlation / regression in bounded memory, exact quantiles over a sliding window, `O(1)` weighted random sampling from fixed weights, and `O(log n)` sampling from weights that change between draws.

`Celerity.Sorting` and `Celerity.Statistics` sit *alongside* the collections rather than under them — both depend only on `Celerity.Primitives` — so add either one explicitly.

The **showcase tier** is three standalone libraries built *on top of* `Celerity.Collections`, all shipped in v2.3.0. They depend on the core, but you don't get them by installing it — reach for one only when its problem is yours:

- **`Celerity.Ring`** — consistent-hash, rendezvous (HRW), Maglev and AnchorHash routing for sharding and request routing, with byte-identical node assignment across OS / architecture / runtime.
- **`Celerity.Sentinel`** — streaming abuse / heavy-hitter detection in a footprint that stays fixed however many distinct keys arrive.
- **`Celerity.Cardinality`** — mergeable approximate `COUNT(DISTINCT)` and windowed dedup over unbounded streams.

Namespaces are unchanged from 1.x except `FastUtils`, which moved from `Celerity` to `Celerity.Primitives`; the [migration guide](migration.md#200--the-package-split) covers the split.

## Contributing & roadmap

### Something's missing / I found a bug. Where do I go?

Open an issue or PR on the [GitHub tracker](https://github.com/marius-bughiu/Celerity/issues). See [`CONTRIBUTING.md`](../CONTRIBUTING.md) for build/test/PR conventions, and the [`ROADMAP.md`](../ROADMAP.md) for what has shipped and what the project will take. The planned milestones are complete, so new work is filed against the [rolling post-roadmap lane](../ROADMAP.md#rolling-post-roadmap-work--the-standing-lane) rather than a version.

### Will you add `<feature>`?

Celerity is narrowly scoped: a type ships only if it beats the BCL on at least one *documented* benchmark. Thread-safety, serialization formatters, and general-purpose data structures are explicit [non-goals](../ROADMAP.md#non-goals). If your idea fits the "measurably faster on a specific shape" bar, open an issue with the workload in mind.

## See also

- [Performance tuning guide](performance.md)
- [Migration guide](migration.md)
- [Troubleshooting](troubleshooting.md)
- [Collections](api/collections.md) and [Hashing](api/hashing.md) API references
