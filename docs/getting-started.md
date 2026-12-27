# Getting started

The guides on `main` track development and can include unreleased APIs. Already installed Celerity? [Find the docs for your version](#docs-for-your-version).

## Install

Check `TargetFramework` in your `.csproj` file and run the matching command in the project directory.

**.NET 10 (`net10.0`)**

```bash
dotnet add package Celerity.Collections
```

**.NET 8 or 9 (`net8.0` or `net9.0`)** — [stay on 3.6.x](migration.md#net80--net90--net100--after-36x) with `--version '3.6.*'`.

```bash
dotnet add package Celerity.Collections --version '3.6.*'
```

In 4.x, all eight packages (including the [showcase packages](README.md#built-with-celerity)) target `net10.0`. Security fixes for 3.6.x ship from [`support/net8`](https://github.com/marius-bughiu/Celerity/tree/support/net8).

## Docs for your version

After restore, run `dotnet list package` and look for the **Resolved** version of `Celerity.Collections` under your target framework.

In the [repository](https://github.com/marius-bughiu/Celerity), open the branch selector, choose **Tags** and select `v` followed by that version. Start with the tagged README. For example, see the [v3.6.0 quick start](https://github.com/marius-bughiu/Celerity/blob/v3.6.0/README.md#quick-start) or [v4.4.0 first steps](https://github.com/marius-bughiu/Celerity/blob/v4.4.0/docs/getting-started.md#first-steps). Keep the install command above even if an older README omits the version.

## Packages

**`Celerity.Collections` pulls in `Celerity.Hashing` and `Celerity.Primitives` transitively.** Add the lower packages directly only if you want the hashers or primitives *without* the collections. `Celerity.Sorting` and `Celerity.Statistics` are siblings rather than dependencies of the collections: add them when you want the sorts or the streaming summaries.

| Package | What it adds | Depends on |
|---|---|---|
| [`Celerity.Collections`](https://www.nuget.org/packages/Celerity.Collections/) | dictionaries, sets, frozen/perfect-hash collections, streaming sketches | `Celerity.Hashing`, `Celerity.Primitives` |
| [`Celerity.Hashing`](https://www.nuget.org/packages/Celerity.Hashing/) | `IHashProvider<T>` / `IHashProvider64<T>`, the struct hashers, `HashQualityEvaluator` | `Celerity.Primitives` |
| [`Celerity.Primitives`](https://www.nuget.org/packages/Celerity.Primitives/) | `FastUtils`, struct PRNGs, `VarInt`, `StreamVByte`, `EditDistance`, `FastGuid`, `SortedSpan`, `ValueListBuilder`, `MortonCurve` / `HilbertCurve` | — |
| [`Celerity.Sorting`](https://www.nuget.org/packages/Celerity.Sorting/) | `RadixSort`, `CountingSort`, `PartialSort` — non-comparison sorts and selection over primitive keys; `StringSort` — a stable ordinal string sort; `KWayMerge` — a stable k-way merge of sorted runs; `StableSort` — a stable, run-adaptive comparison sort | `Celerity.Primitives` |
| [`Celerity.Statistics`](https://www.nuget.org/packages/Celerity.Statistics/) | `DDSketch`, `KllSketch`, `ReservoirSampler`, `WeightedReservoirSampler`, `RunningStatistics`, `RunningCovariance`, `RollingQuantile`, `AliasTable`, `DynamicWeightedSampler` — streaming quantiles (relative-error and rank-error), uniform and weighted sampling, moments and two-variable correlation / regression in bounded memory, exact sliding-window quantiles, `O(1)` weighted random sampling from fixed weights and `O(log n)` from weights that change | `Celerity.Primitives` |

> **Upgrading from 1.x?** Namespaces are unchanged except `FastUtils`, which moved from `Celerity` to `Celerity.Primitives`. See the [migration guide](migration.md#200--the-package-split).

## First steps

Two examples cover the common surface. The [collections guide](collections.md) walks through each family, and the [API reference](api/collections.md) documents every type.

`IntDictionary<TValue>` defaults to `Int32WangNaiveHasher`, so most callers don't pick a hasher:

```csharp
using Celerity.Collections;

var counts = new IntDictionary<int>();
counts[42] = 1;
counts[42]++;            // indexer get/set
counts.TryAdd(7, 100);   // false if present, no overwrite
counts.Add(8, 200);      // throws if present

if (counts.TryGetValue(42, out var hits))
    Console.WriteLine(hits); // 2

counts.Remove(7);
foreach (var kvp in counts) // allocation-free struct enumerator
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");
```

The zero key is a legitimate value, not the sentinel — `counts[0] = 99` round-trips. `LongDictionary<TValue>` is the same surface for `long` keys.

For non-`int`/`long` keys, pick a hasher from `Celerity.Hashing` (or supply your own); `DefaultHasher<T>` falls back to `EqualityComparer<T>.Default`:

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var byId = new CelerityDictionary<Guid, string, GuidHasher>();
byId[Guid.NewGuid()] = "alice";

var byName = new CelerityDictionary<string, int, StringFnV1AHasher>();
byName["bob"] = 1;
```

The hasher is a `struct` generic constraint, so the JIT devirtualizes and inlines `Hash()` on the probe path.

## Constructing from an existing collection

The dictionaries accept any `IEnumerable<KeyValuePair<TKey, TValue>>`; an `ICollection<T>` source is used to pre-size the backing storage so the bulk fill avoids resizes. Duplicate keys (including duplicate `default(TKey)`) throw `ArgumentException`, matching BCL `Dictionary<,>`.

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var bcl = new Dictionary<int, string> { [1] = "a", [2] = "b", [3] = "c" };
var fast = new IntDictionary<string>(bcl);

var fromKvps = new CelerityDictionary<string, int, StringFnV1AHasher>(new[]
{
    new KeyValuePair<string, int>("alice", 1),
    new KeyValuePair<string, int>("bob",   2),
});
```

## API at a glance

The dictionaries mirror the parts of `Dictionary<TKey, TValue>` most callers reach for: indexer get/set, `ContainsKey`, `TryGetValue`, `Add`, `TryAdd`, `Remove` (both overloads), `Clear`, `EnsureCapacity` / `TrimExcess`, `Count`, `Keys`, `Values`, `GetEnumerator()`. The string-keyed types listed under [span-keyed lookups](api/collections.md#span-keyed-lookups) additionally take a `ReadOnlySpan<char>` on `TryGetValue` / `ContainsKey` / `Contains`, so a caller holding a slice of a buffer never allocates a `string` to probe. Most of the mutable ones implement `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>` ([Dictionaries](collections.md#dictionaries) lists the exceptions: `SlotMap`, `CelerityMultiMap`, `CelerityMultiSet`, and `BiDictionary`'s `<TKey, TValue>`) — the `Keys` / `Values` views widen to read-only `ICollection<T>`s through the mutable interface, whose mutators throw `NotSupportedException` exactly as `Dictionary<,>.KeyCollection` does — and accept an `IEnumerable<KeyValuePair<TKey, TValue>>` at construction. The sets expose `Add`, `TryAdd`, `Contains`, `Remove`, `Clear`, `EnsureCapacity` / `TrimExcess`, `Count`, and a struct enumerator. `EnsureCapacity(n)` pre-grows the table once for a known-size bulk insert (no incremental rehashes); `TrimExcess()` rehashes back down to fit `Count`. The open-addressed tables store the zero / `default(TKey)` key (or element) out-of-band so it never collides with the empty-slot sentinel; the chained `LinkedDictionary` / `LinkedSet` / `BiDictionary` keep it in the table like any other key.

Full constructors, signatures, exceptions, and per-type examples: **[API reference](README.md#api-reference)**.

## Where next

- [Collections guide](collections.md) — every collection family, the tradeoff each type buys, and worked examples.
- [Choosing a collection](choosing-a-collection.md) — find your workload in the decision table and get the type for it.
- [Choosing a hasher](choosing-a-hasher.md) — the struct hasher for your key shape, and how to write your own.
- [Performance tuning](performance.md) — capacity, load factor, and the struct fast paths.
- [Migration from BCL collections](migration.md) — `Dictionary<,>`, `HashSet<>`, `ILookup<,>` and `FrozenDictionary<,>` to their Celerity counterparts.
- [Documentation index](README.md) — every guide and the full API reference.
