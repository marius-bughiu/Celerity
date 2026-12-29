# Migration Guide — from BCL collections to Celerity

Celerity is designed to be a near drop-in for the parts of the BCL collection API that most code actually uses. This guide maps each standard .NET collection to its Celerity counterpart, shows the mechanical edits, and calls out the behavioural differences you must account for before switching.

> **Before you migrate:** Celerity wins on *specific shapes* — `int`/`long`-keyed tables, build-once string lookups, one-to-many maps, single-threaded hot paths. It is **not** a universal replacement for `Dictionary<,>`. If a collection isn't on the [decision table](choosing-a-collection.md), staying on the BCL type is the right call. See [non-goals](#what-not-to-migrate).

## Type mapping at a glance

| BCL type | Celerity replacement | Notes |
|---|---|---|
| `Dictionary<int, V>` | `IntDictionary<V>` | No hasher needed; defaults to `Int32WangNaiveHasher`. |
| `Dictionary<long, V>` | `LongDictionary<V>` | Defaults to `Int64WangNaiveHasher`. |
| `Dictionary<K, V>` (other keys) | `CelerityDictionary<K, V, THasher>` | Pick a struct hasher for `K`. |
| `FrozenDictionary<string, V>` | `FrozenCelerityDictionary<V>` | Build-once, read-many; slower lookups, a faster build of large key sets. |
| `HashSet<int>` | `IntSet` | Full `ISet<int>` / `IReadOnlySet<int>`. |
| `HashSet<long>` | `LongSet` | Full `ISet<long>` / `IReadOnlySet<long>`. |
| `HashSet<T>` (other) | `CeleritySet<T, THasher>` | Pick a struct hasher for `T`. |
| `ILookup<K, V>` / `IEnumerable.ToLookup` | `CelerityMultiMap<K, V, THasher>` | One key → many values; mutable. |
| `ConcurrentDictionary<,>` | *(stay on BCL)* | Celerity is single-threaded. |

## The two differences that affect every migration

The mutable dictionaries implement both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>`, with the few exceptions listed under [Dictionaries](collections.md#dictionaries). The mutable sets implement both `ISet<T>` and `IReadOnlySet<T>`. Check how your code handles dictionary values and iteration order before switching.

<a id="1-values-are-nullable-tvalue"></a>

### 1. Missing keys and stored nulls

`TryGetValue` returns `true` when the key exists, even if the stored value is `null`. Check the Boolean first, then check the value before dereferencing it.

The concrete `IntDictionary<string>` indexer is declared as `string`. Its `IDictionary<int, string?>` view accepts `null`, and both views read the same storage. A concrete indexer read can therefore return `null` for a present key. A missing key throws `KeyNotFoundException` on either indexer.

If your console project already references `Celerity.Collections`, use `dotnet list package` to check the resolved version. Otherwise [install the package for your target framework](getting-started.md#install).

Replace `Program.cs` with this example and run `dotnet run`. If you're adding it to the [ID counter](performance.md#3-pre-size-the-table-capacity), append only the lines from `var map` onward.

```csharp
#nullable enable
using System;
using System.Collections.Generic;
using Celerity.Collections;

var map = new IntDictionary<string>();
IDictionary<int, string?> writable = map;
writable[42] = null;
map[7] = "ok";

foreach (int key in new[] { 42, 7, 9 })
{
    if (!map.TryGetValue(key, out string? value))
        Console.WriteLine($"{key} is missing");
    else if (value is null)
        Console.WriteLine($"{key} stores null");
    else
        Console.WriteLine($"{key} stores {value} (length {value.Length})");
}

var scores = new IntDictionary<int> { [7] = 0 };
foreach (int key in new[] { 7, 9 })
{
    bool found = scores.TryGetValue(key, out int count);
    Console.WriteLine($"{key} found={found}, count={count}");
}
```

For `IntDictionary<int>`, the output is an `int`. The `TValue?` annotation on the unconstrained type parameter does not wrap it in `Nullable<int>`. Key 7 returns `true` with a stored zero. Key 9 returns `false` with the same zero because a miss sets the output to `default(int)`.

Use `value!` only after a hit and only if you know independently that every write path excludes nulls. The operator suppresses a compiler warning without checking the value at runtime.

### 2. No guaranteed iteration order — except `LinkedDictionary` and `LinkedSet`

BCL `Dictionary<,>` has an *incidental* insertion-ish order that people sometimes rely on. The iteration order of Celerity's hash dictionaries and sets is **unspecified and may change between versions** (it reflects the probe layout). If you depend on order, sort explicitly:

```csharp
foreach (var kvp in dict.OrderBy(k => k.Key)) { ... }   // make the order explicit
```

If the order you depend on is **insertion order**, switch to [`LinkedDictionary<TKey, TValue, THasher>`](api/collections.md#linkeddictionarytkey-tvalue-thasher) or [`LinkedSet<T, THasher>`](api/collections.md#linkedsett-thasher). They are hash-based and guarantee insertion order, even through removals, which the BCL `Dictionary<,>` does not. For sorted order, use `BTreeDictionary` / `BTreeSet`.

## `Dictionary<int, V>` → `IntDictionary<V>`

The closest mapping in the library. The API surface matches the parts of `Dictionary<,>` people reach for:

```csharp
// Before
var counts = new Dictionary<int, int>();
counts[42] = 1;
counts[42]++;
counts.TryAdd(7, 100);
counts.Add(8, 200);                 // throws if 8 present
if (counts.TryGetValue(42, out int hits)) { ... }
counts.Remove(7);
foreach (var kvp in counts) { ... }

// After
var counts = new IntDictionary<int>();
counts[42] = 1;
counts[42]++;
counts.TryAdd(7, 100);
counts.Add(8, 200);                 // same throw-on-duplicate semantics
if (counts.TryGetValue(42, out int hits)) { ... }
counts.Remove(7);
foreach (var kvp in counts) { ... } // struct enumerator, zero allocation
```

The key `0` is a legitimate key (stored out-of-band so it never collides with the empty-slot sentinel) — `counts[0]` round-trips correctly. `LongDictionary<V>` is the identical migration for `long` keys.

**Constructor differences:** Celerity takes `(int capacity = 16, float loadFactor = 0.75f)`. There is no `IEqualityComparer<TKey>` parameter — equality is `==` for the integer types, or the supplied struct hasher for `CelerityDictionary`. To replicate a custom comparer's hashing, write a struct hasher (see below).

## `Dictionary<K, V>` (other key types) → `CelerityDictionary<K, V, THasher>`

You must name a struct hasher as the third type argument. Pick from `Celerity.Hashing` or write your own:

```csharp
// Before
var byId   = new Dictionary<Guid, string>();
var byName = new Dictionary<string, int>();

// After
var byId   = new CelerityDictionary<Guid, string, GuidHasher>();
var byName = new CelerityDictionary<string, int, StringFnV1AHasher>();
```

For a key type with no built-in hasher, `DefaultHasher<T>` delegates to `EqualityComparer<T>.Default.GetHashCode()` and works for anything:

```csharp
var byDate = new CelerityDictionary<DateOnly, string, DefaultHasher<DateOnly>>();
```

### Replacing a custom `IEqualityComparer<TKey>`

If your BCL dictionary used a custom comparer purely for hashing, port the `GetHashCode` logic into a struct hasher:

```csharp
// Before
class MyComparer : IEqualityComparer<MyKey> {
    public bool Equals(MyKey a, MyKey b) => a.Id == b.Id;
    public int GetHashCode(MyKey k) => k.Id;
}
var d = new Dictionary<MyKey, V>(new MyComparer());

// After
struct MyKeyHasher : IHashProvider<MyKey> {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Hash(MyKey k) => k.Id;
}
var d = new CelerityDictionary<MyKey, V, MyKeyHasher>();
```

Note: equality of *keys* themselves still uses `EqualityComparer<TKey>.Default` inside `CelerityDictionary`. If your custom comparer changed **equality semantics** (not just hashing), Celerity can't reproduce that today — keep the BCL `Dictionary<,>` with its comparer.

## `FrozenDictionary<string, V>` → `FrozenCelerityDictionary<V>`

Both are immutable, build-once, read-many tables, but the swap is not a speedup for reads: `FrozenDictionary` looks keys up 3.5–5.6x faster at 1,000 to 100,000 keys, because it hashes only a short substring that tells the keys apart. Celerity's builds about 1.8x faster at those sizes (slower for most sets below 334 keys) and is tunable via `IHashProvider<T>`. Migrate for the hasher, or for the build time of a large table, not for the lookups:

```csharp
// Before
var routes = pairs.ToFrozenDictionary();

// After
var routes = new FrozenCelerityDictionary<int>(pairs);
Console.WriteLine(routes.IsPerfectlyHashed);   // True only for a small key set
```

No `Add` / `Remove` (same as `FrozenDictionary`). Duplicate keys in the source throw `ArgumentException`, where `ToFrozenDictionary` silently keeps the last value — de-duplicate first if your source can repeat a key. For non-ASCII keys or to restore a perfect layout when the default collides, use `FrozenCelerityDictionary<V, StringFnV1AFullHasher>`. See the [performance guide](performance.md#6-build-once-read-many--freeze-it).

## `HashSet<T>` → `IntSet` / `LongSet` / `CeleritySet<T, THasher>`

```csharp
// Before
var seen = new HashSet<int>();
seen.Add(1);
bool isNew = seen.Add(2);     // false if already present
seen.Contains(1);
seen.Remove(2);

// After
var seen = new IntSet();
seen.Add(1);
bool isNew = seen.TryAdd(2);  // returns true on first add, false on duplicate
seen.Contains(1);
seen.Remove(2);
```

**Gotcha:** Celerity sets expose `Add` (insert) and `TryAdd` (returns the BCL `HashSet.Add` boolean). Where you used `HashSet<T>.Add`'s return value to detect first-insertion, switch to `TryAdd`. The `ISet<T>` set algebra (`UnionWith`, `IntersectWith`, `IsSubsetOf`, …) follows `HashSet<T>` semantics, with one exception: `s.ExceptWith(s.Where(...))` throws `InvalidOperationException` on every mutable Celerity set, because `Remove` invalidates the enumerator the lazy view is reading, while `HashSet<T>` completes. Materialize the view first: `s.ExceptWith(s.Where(...).ToList())`.

## `ILookup<K, V>` / `ToLookup` → `CelerityMultiMap<K, V, THasher>`

`ToLookup` produces an **immutable** `ILookup<,>`; `CelerityMultiMap` is a **mutable** one-to-many map that also implements `ILookup<TKey, TValue?>`, so it flows through the same LINQ code:

```csharp
// Before
ILookup<string, string> subs = events.ToLookup(e => e.Topic, e => e.Handler);
foreach (var handler in subs["orders"]) { ... }

// After
var subs = new CelerityMultiMap<string, string, StringFnV1AHasher>();
subs.Add("orders", "billing");
subs.Add("orders", "fulfilment");          // appends, does not overwrite
foreach (var handler in subs["orders"]) { ... }
subs.Remove("orders", "billing");          // drop one value
subs.RemoveAll("orders");                  // drop the whole key
```

The indexer returns an **empty group** for an absent key (it never throws — unlike indexing a `Dictionary<,>`). `Count` is distinct keys; `ValueCount` is total values.

## What *not* to migrate

Keep the BCL type when any of these hold — Celerity explicitly does not target them:

- **Concurrent access from multiple threads.** Celerity is single-threaded. Use `ConcurrentDictionary<,>` or your own locking around a BCL `Dictionary<,>`.
- **You depend on the BCL's incidental iteration order** and it is not insertion order (which `LinkedDictionary` / `LinkedSet` guarantee) or sorted order (which the B-trees give).
- **Custom *equality* semantics** (not just custom hashing) via `IEqualityComparer<TKey>`.
- **The collection isn't on a documented winning shape.** If Celerity doesn't beat the BCL on your workload, there's nothing to gain.

## Migration checklist

1. ☐ Confirm the workload is a shape Celerity wins on (see the [decision table](choosing-a-collection.md)).
2. ☐ Swap the type; for non-`int`/`long` keys, choose a struct hasher.
3. ☐ Check key presence separately from the value. Handle stored nulls on lookup and enumeration.
4. ☐ Replace any reliance on iteration order with an explicit sort, or with `LinkedDictionary` / `LinkedSet` if it is insertion order.
5. ☐ For sets, switch first-insertion checks from `Add` to `TryAdd`, and materialize a lazy view of the set before passing it to its own `ExceptWith`.
6. ☐ For `IntDictionary<TValue>`, [reserve space for the expected number of distinct keys](performance.md#3-pre-size-the-table-capacity) with `EnsureCapacity`. Validate the swap on your workload.

## 2.0.0 — the package split

Separate from migrating *off* the BCL, the **2.0.0 release splits the single `Celerity.Collections` assembly into three NuGet packages**. This is a packaging breaking change; it is *almost* source-compatible.

**The layered packages:**

| Package | Contains | Depends on |
|---|---|---|
| `Celerity.Primitives` | `FastUtils`, the struct PRNGs (`SplitMix64`, `Xoshiro256StarStar`, …), `VarInt`, `FastGuid`, `IRandomSource` | — |
| `Celerity.Hashing` | `IHashProvider<T>`, every built-in hasher, `DefaultHasher<T>`, `HashQualityEvaluator`, `ProbeStatisticsEvaluator` | `Celerity.Primitives` |
| `Celerity.Collections` | the dictionaries, sets, frozen/perfect-hash collections, and streaming sketches | `Celerity.Hashing`, `Celerity.Primitives` |

**If you reference `Celerity.Collections`, you don't have to do anything.** It declares NuGet dependencies on the other two, so they are restored transitively — you keep using the hashers with no new package references or `using`s. Already-compiled binaries also keep working: every type that moved out of `Celerity.dll` is re-exported via `[TypeForwardedTo]`, so old assemblies that bound `Celerity.Hashing.*` in the single assembly still resolve. You only need to add an explicit `<PackageReference>` if you want to depend on `Celerity.Hashing` or `Celerity.Primitives` *without* the collections.

**The one source change:** `FastUtils` moved from the root `Celerity` namespace to `Celerity.Primitives` (so all primitives share one namespace). If you call `FastUtils.FastMod` / `FastDiv` / `CountDigits` / `Log10` / `NextPowerOfTwo`:

```csharp
// Before (≤ 1.x)
using Celerity;
int slots = FastUtils.NextPowerOfTwo(n);

// After (2.0.0)
using Celerity.Primitives;
int slots = FastUtils.NextPowerOfTwo(n);
```

Everything else — the hashers, `VarInt`, `FastGuid`, the PRNGs — keeps its namespace, so no other `using` changes are required.

## `UInt32Hasher` / `UInt64Hasher` → the algorithm-named types

The two bare-named unsigned hashers were renamed so every integer hasher says which tier of the escalation ladder it is, the way the signed families always have. The old names shipped as `[Obsolete]` aliases from v2.7.0 through v3.0.0 and **no longer exist**, so a call site that still names one is now a compile error rather than a warning. The replacement is a find-and-replace with **no change to any hash value**:

| Old name | New name | What it always was |
|---|---|---|
| `UInt32Hasher` | `UInt32WangNaiveHasher` | the **cheap** XOR-fold, `key ^ (key >> 16)` |
| `UInt64Hasher` | `UInt64Murmur3Hasher` | the **strong** Murmur3 `fmix64` finalizer |

```csharp
// Before
var d32 = new CelerityDictionary<uint, string, UInt32Hasher>();
var d64 = new CelerityDictionary<ulong, string, UInt64Hasher>();

// After
var d32 = new CelerityDictionary<uint, string, UInt32WangNaiveHasher>();
var d64 = new CelerityDictionary<ulong, string, UInt64Murmur3Hasher>();
```

Worth a second look while you are in there: the same bare name meant the *cheapest* mixer for `uint` and the *strongest* one for `ulong`, so code that picked both by analogy may not have been asking for what it thought. If your `uint` keys are clustered, `UInt32WangHasher` / `UInt32Murmur3Hasher` are the escalation; if your `ulong` keys are already uniform, `UInt64WangHasher` / `UInt64WangNaiveHasher` are cheaper. `UInt64Murmur3Hasher` implements `IHashProvider64<ulong>` exactly as the alias did, so a sketch parameterized on it does not lose its 64-bit path.

This is also a **binary** break, not only a source one: `Celerity.dll` no longer forwards the two type names either, so an assembly compiled against any release through v3.0.0 that binds `UInt32Hasher` or `UInt64Hasher` fails to resolve them and must be recompiled.

## `UPPER_CASE` constants -> `PascalCase`

Every public and protected constant that was spelled `UPPER_CASE` now has a `PascalCase` name. The values, the types and the meanings are unchanged; only the spelling moved, so this is a compiler-guided find-and-replace. The rule is mechanical — `DEFAULT_LOAD_FACTOR` becomes `DefaultLoadFactor` — and these are the distinct names affected:

| Old name | New name | Where |
|---|---|---|
| `DEFAULT_CAPACITY` | `DefaultCapacity` | the seventeen dictionaries, sets and tables that expose it, plus `TopKSketch` |
| `DEFAULT_LOAD_FACTOR` | `DefaultLoadFactor` | the same seventeen, less the two `Small*` types |
| `DEFAULT_FALSE_POSITIVE_RATE` | `DefaultFalsePositiveRate` | `BloomFilter`, `CuckooFilter` |
| `DEFAULT_EPSILON` / `DEFAULT_DELTA` | `DefaultEpsilon` / `DefaultDelta` | `CountMinSketch` |
| `DEFAULT_PRECISION` / `MIN_PRECISION` / `MAX_PRECISION` | `DefaultPrecision` / `MinPrecision` / `MaxPrecision` | `HyperLogLog` |
| `FINGERPRINT_BITS` | `FingerprintBits` | `XorFilter` |

Unlike the hasher rename above, there are no `[Obsolete]` aliases: a `const` is inlined into the calling assembly at compile time, so an already-compiled consumer that *reads* one keeps running against the new assembly, and carrying forty-one deprecated spellings forward would have made the surface harder to read than the migration is to perform.

The exception is reflection. The old fields are gone from metadata, not merely deprecated, so a lookup by name — `typeof(HyperLogLog<int, Int32Murmur3Hasher>).GetField("DEFAULT_PRECISION")` — now returns `null` where it used to return a field, and does so at run time rather than at compile time. If you enumerate or fetch these constants by name, that is the one place the rename can reach code you have already shipped.

**One member is gone rather than renamed.** `XorFilter<T, THasher>` had both a constant and an instance property naming the same fixed number, and once the constant is `FingerprintBits` the property cannot share the name. The constant is what remains, because the width is fixed at 8 for every instance:

```csharp
// Before
int bits = filter.FingerprintBits;

// After
int bits = XorFilter<int, Int32WangNaiveHasher>.FingerprintBits;
```

This one **is** a binary break, unlike the constants above: an assembly compiled against 2.7.0 holds a reference to `get_FingerprintBits`, and calling it against the new `Celerity.dll` throws `MissingMethodException`. Recompiling after changing the call site is required, not optional.

`CuckooFilter.FingerprintBits` is untouched — its width really is chosen per filter, so it stays an instance property.

## `new RangeMap<TKey, TValue>(null)` → a typed argument

`RangeMap<TKey, TValue>` gained a `(IEqualityComparer<TValue>? valueComparer)` constructor beside its `(IEnumerable<Interval<TKey, TValue>> source)` one, so an untyped `null` or `default` argument now matches both and is a `CS0121` compile error. `Dictionary<TKey, TValue>` has the same trade-off between its comparer and source constructors. This is a **source** break only, and it is binary-compatible. It reaches two kinds of call:

- **An untyped `null` or `default`.** As a source, it always threw `ArgumentNullException`, so these calls could never succeed.
- **An argument whose static type implements both `IEnumerable<Interval<TKey, TValue>>` and `IEqualityComparer<TValue>`.** That used to select the source constructor and build a valid map, and it now matches both overloads. Cast it to `IEnumerable<Interval<TKey, TValue>>` to keep the old meaning.

Cast the argument to the overload you meant:

```csharp
// Before — compiled, then always threw ArgumentNullException
var map = new RangeMap<int, string>(null);

// After — an empty map merging by EqualityComparer<string>.Default
var map = new RangeMap<int, string>((IEqualityComparer<string>?)null);
```

## `net8.0` / `net9.0` → `net10.0` — after 3.6.x

Releases after the 3.6.x line target **`net10.0` only**. 3.6.0 is the last release built for `net8.0` and `net9.0`. No API changed with the targets, so this is a break in where the packages install, not in your code.

- **On .NET 10:** nothing to do. NuGet already restored the `net10.0` assembly.
- **On .NET 8 or 9:** keep the 3.6.x line, for example `<PackageReference Include="Celerity.Collections" Version="3.6.*" />`. A later version fails to restore with `NU1202` (not compatible with your target framework). Security fixes for 3.6.x ship as patch releases from the [`support/net8`](https://github.com/marius-bughiu/Celerity/tree/support/net8) branch.

## `StringInternTable`'s default hasher — after 3.6.x

The non-generic `StringInternTable` now derives from `StringInternTable<StringCityHash64Hasher>` instead of `StringInternTable<StringFnV1AFullHasher>`. On half-full tables probed in random order on Apple Silicon and x64, it is 1.01–1.11x faster on 3-character tokens, 1.82–2.35x faster on 16-character ones and 3.76–4.93x on 64-character ones. Hash values and the unspecified enumeration order change with it. This is a **source** break and a silent **binary** one:

- **Source.** Code that names the old base type for a non-generic table stops compiling: `StringInternTable<StringFnV1AFullHasher> table = new StringInternTable();`, or that spelling of its `Enumerator`. Use `StringInternTable`, `StringInternTable.Enumerator` or `var`. A cast or `is` test to the old type through `object` or an interface still compiles, and fails at run time.
- **Binary.** An assembly compiled against 3.6.x or earlier still calls the `StringFnV1AFullHasher` code on the table, and nothing fails at load or run time. A table it shares with code compiled against this version gives inconsistent answers. In a check, a library compiled against the old version found none of 1,000 tokens that the recompiled app had interned, and interned a second instance of a token the app already held. Recompile every assembly that uses `StringInternTable`, and do not share a table between assemblies built against different majors.
- **Keeping the old behaviour.** `new StringInternTable<StringFnV1AFullHasher>()` hashes and orders exactly as `StringInternTable` did. It measured slower than the new default at every token length measured, from 3 to 64 characters, on Apple Silicon and x64, though by only 1–2% at 3 characters on x64.
- **Pinning a hasher.** Code that depends on a particular hasher's hash values or speed should name it through `StringInternTable<THasher>`; the non-generic default can change again only in a major version, and then again as a source break and a silent binary one.

## See also

- [Choosing a collection](choosing-a-collection.md)
- [Performance tuning guide](performance.md)
- [Troubleshooting](troubleshooting.md) and [FAQ](faq.md)
- [Collections API reference](api/collections.md)
