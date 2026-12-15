# Collections API Reference

All collection types live in the `Celerity.Collections` namespace.

## The `CopyTo` argument contract

Every `CopyTo(T[] array, int arrayIndex)` in `Celerity.Collections` checks the same three things in
the same order and throws the same exception for each, so swapping one collection for another cannot
change how a caller's error handling behaves:

| Condition | Exception |
| --- | --- |
| `array` is `null` | `ArgumentNullException` |
| `arrayIndex` is negative, or greater than `array.Length` | `ArgumentOutOfRangeException` |
| `arrayIndex` is in range, but fewer than `Count` slots follow it | `ArgumentException` |

That is `Dictionary<TKey, TValue>.CopyTo`'s contract, and it is **stricter than
`HashSet<T>.CopyTo`**, which folds a past-the-end index into the insufficient-space case and reports
it as `ArgumentException`. The sets here follow the dictionary shape, so the whole library answers
alike. `arrayIndex == array.Length` is in range under both, so on a non-empty collection it is
insufficient space rather than a bad index.

## CelerityDictionary&lt;TKey, TValue, THasher&gt;

A high-performance generic dictionary parameterized on a custom hash provider. Uses open addressing with linear probing and power-of-two sizing for fast index computation. Implements both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>`.

```csharp
public class CelerityDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

### Why the struct constraint?

The `where THasher : struct, IHashProvider<TKey>` constraint lets the JIT devirtualize and inline the `Hash()` call. This is a deliberate design choice; passing hash providers as interfaces or classes would add a virtual-dispatch cost on every probe.

### Constructors

```csharp
public CelerityDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public CelerityDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Creates a new dictionary. `capacity` is rounded up to the next power of two. `loadFactor` controls the fill ratio before the internal arrays are resized.

The `IEnumerable<KeyValuePair<TKey, TValue>>` overload copies entries from `source`. When `source` implements `ICollection<T>`, its `Count` is used to size the backing storage so initial fills avoid resize work; for non-collection enumerables, the caller-supplied `capacity` parameter is used. The out-of-band `default(TKey)` slot is populated when the source contains an entry with `default(TKey)`.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).
- `ArgumentException` if `source` contains duplicate keys (enumerable overload).

### Properties

| Property | Type | Description |
|----------|------|-------------|
| `Count`  | `int` | Number of key/value pairs in the dictionary. |
| `Keys`   | `KeyCollection` | Allocation-free enumerable view over the keys. |
| `Values` | `ValueCollection` | Allocation-free enumerable view over the values. |

### Indexer

```csharp
public TValue this[TKey key] { get; set; }
```

**Get** returns the value associated with `key`, or throws `KeyNotFoundException` if the key is not present. **Set** inserts or overwrites the entry for `key`, resizing the internal arrays if the load factor threshold is exceeded.

### Methods

#### ContainsKey

```csharp
public bool ContainsKey(TKey key)
```

Returns `true` if `key` is present in the dictionary.

#### TryGetValue

```csharp
public bool TryGetValue(TKey key, out TValue? value)
```

If `key` is found, sets `value` and returns `true`. Otherwise sets `value` to `default` and returns `false`.

#### ContainsValue

```csharp
public bool ContainsValue(TValue? value)
```

Returns `true` if any entry's value equals `value` under `EqualityComparer<TValue?>.Default`, matching BCL `Dictionary<TKey, TValue>.ContainsValue(TValue)` semantics. The scan walks the probe table (skipping empty slots so the empty `default(TValue)` payload there is not mistaken for a real entry) and, when present, the out-of-band default-key slot.

This operation is `O(n)` in the dictionary's count. No allocation on the hot path beyond the cached `EqualityComparer<TValue?>.Default` access.

#### Add

```csharp
public void Add(TKey key, TValue value)
```

Inserts `key`/`value`. Throws `ArgumentException` if `key` already exists.

#### TryAdd

```csharp
public bool TryAdd(TKey key, TValue value)
```

Inserts `key`/`value` if the key is not already present. Returns `true` on success, `false` if the key already existed (the dictionary is not modified in that case).

#### Remove

```csharp
public bool Remove(TKey key)
public bool Remove(TKey key, out TValue? value)
```

Removes the entry for `key`. Returns `true` if the key was found and removed, `false` otherwise. After removal, the probe chain is repaired by back-shifting the following entries into the freed slot (backward-shift deletion), preserving lookup correctness without rehashing.

The capture overload sets `value` to the value that was associated with the key immediately before removal, or to `default(TValue)` if the key was not found. The out-of-band default-key slot is surfaced through this path identically to the regular probe table.

#### Clear

```csharp
public void Clear()
```

Removes all entries. The underlying array capacity is preserved.

#### EnsureCapacity

```csharp
public int EnsureCapacity(int capacity)
```

Grows the backing table in a single rehash so it can hold at least `capacity` entries without resizing, and returns the number of entries it can now hold before the next resize. Pre-sizing before a bulk insert of a known size avoids the `O(log n)` incremental rehashes an unsized dictionary pays as it doubles — matching BCL `Dictionary<TKey, TValue>.EnsureCapacity`. The dictionary is never shrunk by this call; if it already has room, no rehash occurs. Throws `ArgumentOutOfRangeException` if `capacity` is negative, or if even the largest table (2³⁰ slots) cannot hold it at the dictionary's load factor — checked before anything is allocated.

#### TrimExcess

```csharp
public void TrimExcess()
public void TrimExcess(int capacity)
```

Rehashes the entries into the smallest power-of-two table that still holds the current `Count` (the parameterless overload) or at least `capacity` entries (the parameterized overload), reclaiming memory after the dictionary has shrunk via `Remove` / `Clear`. The out-of-band default-key entry is preserved. `TrimExcess(capacity)` throws `ArgumentOutOfRangeException` if `capacity` is less than the current `Count`, or more than the largest table can hold at this load factor, as `EnsureCapacity` does.

#### GetEnumerator

```csharp
public Enumerator GetEnumerator()
```

Returns a struct enumerator that yields `KeyValuePair<TKey, TValue?>`. The out-of-band default-key entry is yielded first if present. *Structurally* mutating the dictionary during enumeration — adding a new key, removing a key, or `Clear` — throws `InvalidOperationException` from the next `MoveNext` / `Reset` call, matching BCL `Dictionary<,>` semantics. Overwriting the value of an existing key via the indexer (`dict[existingKey] = newValue`) is *not* a structural change and does not invalidate an active enumerator, so the common "iterate and update values in place" pattern is legal. Iteration order is unspecified and may change between versions.

### Span-keyed lookups (string keys)

When `TKey` is `string` and the hasher also implements `ISpanHashProvider` (every built-in `String*Hasher` does), `TryGetValue(ReadOnlySpan<char>, out TValue?)` and `ContainsKey(ReadOnlySpan<char>)` probe directly from a slice of a caller-held buffer — no `new string(span)` per lookup. See [span-keyed lookups](#span-keyed-lookups).

### IReadOnlyDictionary&lt;TKey, TValue?&gt;

`CelerityDictionary` implements `IReadOnlyDictionary<TKey, TValue?>` via thin explicit interface forwarders on top of the existing struct `KeyCollection` / `ValueCollection` / `Enumerator` types. The zero-allocation `foreach` fast path is preserved; the interface path boxes the enumerator exactly once per `GetEnumerator()` call, matching BCL `Dictionary<,>` behaviour. The out-of-band default-key entry is surfaced through every interface member.

### IDictionary&lt;TKey, TValue?&gt;

`CelerityDictionary` also implements the **mutable** BCL interface, so it can be passed to any existing API whose parameter is `IDictionary<TKey, TValue>` — the same drop-in goal as `IReadOnlyDictionary<,>`, one level up. `ISet<T>` does not derive from `IReadOnlySet<T>` and `IDictionary<,>` does not derive from `IReadOnlyDictionary<,>`, so the two have to be declared separately, exactly as BCL `Dictionary<,>` does.

Every member is an explicit-interface forwarder onto the existing public surface; no existing public signature changed, and the concrete indexer still returns the non-nullable `TValue`. The semantics worth knowing:

| Interface member | Behaviour |
| --- | --- |
| `IsReadOnly` | `false`. |
| `Add(TKey, TValue?)` | The **throwing** duplicate contract of `Dictionary<,>` — `ArgumentException` when the key is already present. `TryAdd` remains the non-throwing path on the concrete type. |
| `this[key]` (set) | Insert-or-overwrite, matching the concrete indexer. Overwriting an existing key is not a structural change and does not invalidate a live enumerator. |
| `Keys` / `Values` | The existing struct views, widened to `ICollection<TKey>` / `ICollection<TValue?>`. They are **read-only**: `Add`, `Clear` and `Remove` throw `NotSupportedException`, exactly as `Dictionary<,>.KeyCollection` does. |
| `Contains(KeyValuePair<,>)` | Matches on the **pair** — a present key carrying a different value reports `false`. |
| `Remove(KeyValuePair<,>)` | Same pair matching; a stale value must not delete the current entry. |
| `CopyTo` | Also exposed publicly as `CopyTo(KeyValuePair<TKey, TValue?>[], int)`. Throws `ArgumentNullException` for a null array, `ArgumentOutOfRangeException` for a negative index or one past the end, and `ArgumentException` when the destination has insufficient space. |

Because `IDictionary<,>` is invariant in its value type, the declared interface is `IDictionary<TKey, TValue?>` — matching the existing `IReadOnlyDictionary<TKey, TValue?>` declaration. For an unconstrained `TValue` the annotation is erased at the IL level, so a `CelerityDictionary<int, string, …>` is an `IDictionary<int, string?>`.

```csharp
// Any BCL-shaped API taking the mutable interface now accepts a Celerity dictionary.
static void Seed(IDictionary<int, string?> target)
{
    target.Add(1, "one");
    target[2] = "two";
}

var dict = new CelerityDictionary<int, string, Int32WangNaiveHasher>();
Seed(dict);

IDictionary<int, string?> view = dict;
view.Contains(new KeyValuePair<int, string?>(1, "one"));  // true
view.Contains(new KeyValuePair<int, string?>(1, "uno"));  // false — the pair must match
view.Keys.Add(3);                                         // throws NotSupportedException
```

### Default-key handling

`default(TKey)` (which is `null` for reference types, `0` for `int`, `Guid.Empty` for `Guid`, etc.) cannot be stored in the regular probe table because it doubles as the empty-slot sentinel. Celerity handles this transparently via a dedicated `_hasDefaultKey` flag and a separate value slot, so callers never need to worry about it.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var dict = new CelerityDictionary<int, string, Int32WangNaiveHasher>();
dict[42] = "hello";
dict[0]  = "zero is fine";

if (dict.TryGetValue(42, out var val))
    Console.WriteLine(val); // "hello"

// Zero-allocation enumeration (struct enumerator):
foreach (var kvp in dict)
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");

foreach (int key in dict.Keys) { /* ... */ }
foreach (var value in dict.Values) { /* ... */ }
```

---

## RobinHoodDictionary&lt;TKey, TValue, THasher&gt;

A drop-in peer of `CelerityDictionary` that resolves collisions with **Robin Hood** open addressing instead of plain linear probing. The public surface — constructors, indexer, `ContainsKey` / `ContainsValue` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>` — is identical to `CelerityDictionary`. Only the probing strategy differs.

```csharp
public class RobinHoodDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

### What Robin Hood probing does

For every occupied slot the table tracks how far the entry sits from its ideal (hash) slot — its **probe sequence length** (PSL). On insert, an incoming key that has travelled further than the key already occupying a slot *displaces* it ("robs from the rich"): the resident is evicted and re-inserted further along. This keeps probe-length variance low, so the worst-case probe is much closer to the average than under linear probing. Two consequences matter to callers:

- **Bounded tail latency on clustered keys.** Where linear probing grows a single long run and degrades a lookup toward `O(n)`, Robin Hood spreads the cost evenly. The PSL invariant also lets a *negative* lookup stop early — as soon as the probe distance exceeds the resident slot's PSL, the key cannot be present.
- **A small, predictable overhead.** Each slot carries an extra `int` of PSL bookkeeping, so the dictionary allocates more than `CelerityDictionary`, and inserts do a little extra work for the displacement swaps. On uniform key distributions Robin Hood is typically a wash or a slight loss versus linear probing.

### When to choose it over `CelerityDictionary`

Reach for `RobinHoodDictionary` when your keys are **clustered or adversarial** (hash codes that bunch up, attacker-influenced keys, or a weak/identity hasher) and you care about **worst-case lookup latency**, not just the average. For uniformly distributed keys with a good hasher, stay on `CelerityDictionary` — it has the smaller footprint and matches or beats Robin Hood there. Both are single-threaded and make no iteration-order guarantee.

### Constructors

```csharp
public RobinHoodDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public RobinHoodDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CelerityDictionary`.

### Default-key handling

Identical to `CelerityDictionary`: `default(TKey)` (`null` / `0` / `Guid.Empty` / …) doubles as the empty-slot sentinel, so it is stored out-of-band via a `_hasDefaultKey` flag and a dedicated value slot. Transparent to callers.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Clustered keys where linear probing would build long runs — Robin Hood
// keeps every lookup's probe length close to the average.
var dict = new RobinHoodDictionary<int, string, Int32WangNaiveHasher>();
dict[42] = "hello";
dict[0]  = "zero is fine";

if (dict.TryGetValue(42, out var val))
    Console.WriteLine(val); // "hello"

foreach (var kvp in dict)
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");
```

---

## PooledCelerityDictionary&lt;TKey, TValue, THasher&gt;

An allocation-conscious peer of `CelerityDictionary` whose backing arrays are **rented from [`ArrayPool<T>.Shared`](https://learn.microsoft.com/dotnet/api/system.buffers.arraypool-1)** instead of being allocated on the managed heap. The public surface is identical to `CelerityDictionary` — same indexer, `ContainsKey` / `ContainsValue` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>` — with one addition: it implements `IDisposable`.

```csharp
public class PooledCelerityDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>, IDisposable
    where THasher : struct, IHashProvider<TKey>
```

### Why pooled storage

In high-throughput code that builds and tears down many short-lived dictionaries (per request, per frame, per batch), the backing arrays are a steady source of Gen 0 garbage and, once they cross the [85 KB Large Object Heap threshold](https://learn.microsoft.com/dotnet/standard/garbage-collection/large-object-heap), of LOH pressure that a normal `Dictionary<,>` or `CelerityDictionary` cannot avoid. `PooledCelerityDictionary` borrows its key/value arrays from the shared pool and returns them on `Dispose` (and on every internal resize), so a build/use/dispose cycle reuses buffers across iterations rather than allocating fresh ones each time. The `PooledCelerityDictionaryBenchmark` reports the difference in its `Allocated` column.

### When to choose it over `CelerityDictionary`

Reach for the pooled variant when the dictionary is **short-lived and rebuilt frequently on a hot path**, GC pressure is a measured concern, and you can guarantee a `Dispose` (e.g. a `using` scope). For a long-lived dictionary that lives for the life of the process, the pooling buys nothing and the disposal contract is pure overhead — stay on `CelerityDictionary`. Like every Celerity collection it is **not thread-safe**.

### Lifecycle and pooling contract

- **Dispose returns the buffers.** Call `Dispose` (ideally via `using`) when finished so the arrays return to the pool for reuse. Disposal is idempotent, and after it every member that reads or writes the contents throws `ObjectDisposedException` — including `MoveNext` / `Reset` on an enumerator obtained before the `Dispose` call. `Dispose` itself, `IsReadOnly`, and an enumerator's `Current` / `Dispose` do not throw.
- **Not disposing is not a leak.** If you forget to dispose, the rented arrays are simply garbage-collected like any other managed array — you just forfeit the pooling benefit.
- **Pool exhaustion is handled for you.** `ArrayPool<T>.Shared` allocates a fresh buffer when it has none to hand out, so a "pool empty" condition never surfaces to the caller.
- **Reference types are cleared on return** so the pool does not keep your keys / values reachable after disposal (memory-leak prevention); value-type buffers skip the clear for speed.
- **Over-provisioned rents are handled.** `ArrayPool.Rent` may return an array larger than requested; the dictionary tracks its logical power-of-two capacity independently and only ever reads or writes the live region, so the (uncleared) tail of an oversized buffer never surfaces in `Count`, enumeration, or `ContainsValue`.

### Constructors

```csharp
public PooledCelerityDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public PooledCelerityDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CelerityDictionary`.

### Default-key handling

Identical to `CelerityDictionary`: `default(TKey)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band so it never collides with the empty-slot sentinel. Transparent to callers.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A dictionary built fresh on a hot path and thrown away each iteration —
// the rented buffers return to the pool instead of becoming GC garbage.
using (var dict = new PooledCelerityDictionary<int, string, Int32WangNaiveHasher>())
{
    dict[42] = "hello";
    dict[0]  = "zero is fine"; // out-of-band default key

    if (dict.TryGetValue(42, out var val))
        Console.WriteLine(val); // "hello"

    foreach (var kvp in dict)
        Console.WriteLine($"{kvp.Key} -> {kvp.Value}");
} // Dispose() returns the backing arrays to ArrayPool<T>.Shared here.
```

---

## SwissDictionary&lt;TKey, TValue, THasher&gt;

A drop-in peer of `CelerityDictionary` that resolves collisions with **SIMD-accelerated group probing** in the spirit of Google's Swiss Tables and Facebook's `F14`, instead of scalar linear probing. The public surface — constructors, indexer, `ContainsKey` / `ContainsValue` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>` — is identical to `CelerityDictionary`. Only the probing strategy differs.

```csharp
public class SwissDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

### What SIMD group probing does

The table keeps a parallel array of one-byte **control** tags — one per slot — separate from the key/value arrays. Each control byte is either `Empty`, `Deleted` (a tombstone), or, for an occupied slot, the low 7 bits of the key's hash (its *h2* fragment). Slots are grouped into aligned blocks of 16, so a single `Vector128<sbyte>` compare tests all 16 control bytes in a group at once: a lookup loads the 16 tags, compares them against the broadcast h2, and turns the result into a 16-bit candidate mask via `Vector128.ExtractMostSignificantBits`. Only the (usually one) candidate slots then pay a full key comparison; a group with any `Empty` slot ends the probe. Two consequences matter to callers:

- **One compare per group, not per slot.** The group compare amortizes the per-slot tag test across 16 slots, and the h2 tag filters out non-matching residents before any (potentially expensive) key comparison — so negative lookups and lookups on clustered keys stay cheap. The portable `Vector128` API JITs to SSE2 / AVX2 on x86, AdvSimd on Arm, and a scalar software fallback elsewhere, so the type is correct everywhere and fast where hardware SIMD is available.
- **A small, predictable overhead.** Each slot carries a one-byte control tag (so the dictionary allocates a little more than `CelerityDictionary`), and deletion uses tombstones that are reclaimed by a rehash once they accumulate, so a churn of insert/delete cycles cannot grow the table without bound.

### When to choose it over `CelerityDictionary`

Reach for `SwissDictionary` for **lookup-heavy** workloads where the group compare and h2 filtering pay off — large tables, many negative lookups, or clustered keys — and where one extra control byte per slot is an acceptable cost. For small tables or write-dominated workloads with a good hasher, `CelerityDictionary` has the smaller footprint and is competitive. Both are single-threaded and make no iteration-order guarantee.

### Constructors

```csharp
public SwissDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public SwissDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CelerityDictionary`. The backing table is always a power of two and at least one SIMD group (16 slots), so a requested capacity below 16 is rounded up.

### Default-key handling

Identical to `CelerityDictionary`: `default(TKey)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band via a `_hasDefaultKey` flag and a dedicated value slot, so the hasher is never invoked with it (string hashers throw on `null`). Transparent to callers. Note that, unlike linear-probing tables, the Swiss layout tracks occupancy in the control bytes rather than by sentinel key value — the out-of-band slot is kept purely to honour the hasher contract.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Lookup-heavy table: each probe tests a whole 16-slot group with one SIMD compare.
var dict = new SwissDictionary<int, string, Int32WangNaiveHasher>();
dict[42] = "hello";
dict[0]  = "zero is fine";

if (dict.TryGetValue(42, out var val))
    Console.WriteLine(val); // "hello"

foreach (var kvp in dict)
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");
```

---

## HashCachingDictionary&lt;TKey, TValue, THasher&gt;

A drop-in peer of `CelerityDictionary` that pushes the **struct-of-arrays layout** one step further: alongside the parallel `keys` / `values` arrays it keeps a dense side array of 32-bit hash **fingerprints**, one per slot. A probe scan touches only that compact metadata buffer — comparing the cached fingerprint before it ever reads a key — so cache-cold lookups and lookups with expensive key equality (long strings, large structs) short-circuit on a single integer compare. The public surface — constructors, indexer, `ContainsKey` / `ContainsValue` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>` — is identical to `CelerityDictionary`. Only the probe metadata differs.

```csharp
public class HashCachingDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

### What the cached-fingerprint side array does

The fingerprint of an occupied slot is the key's hash with its top bit forced set (`hash | 0x80000000`), which makes it always non-zero; an empty slot is the array default of `0`. The fingerprint array therefore doubles as the occupancy bitmap — probing, enumeration, and `ContainsValue` test it rather than comparing keys against `default(TKey)`. Two consequences matter to callers:

- **Metadata-only probe scans.** A linear probe walks the dense `int[]` fingerprint array and only dereferences a key (running the full, possibly expensive `EqualityComparer<TKey>` check) when the cached fingerprint matches. On a cache-cold table the probe stays inside one compact buffer, and on keys with costly equality the integer compare filters out almost every non-match — the win over scalar linear probing grows with key-equality cost and table size.
- **Rehash without re-hashing.** Because the forced occupied bit sits above every power-of-two table mask, the cached fingerprint also yields the slot index directly (`fingerprint & mask`). A resize re-homes every entry straight from its stored fingerprint without invoking the hasher once, and backward-shift deletion reads each candidate's natural slot from its fingerprint too.

### When to choose it over `CelerityDictionary`

Reach for `HashCachingDictionary` for **lookup-dominated** workloads, **expensive-equality keys** (long strings, large value-type keys), or large cache-cold tables where the metadata-only scan pays off, and where four bytes of metadata per slot is an acceptable cost. For small tables of cheap (e.g. `int`) keys, `CelerityDictionary` has the smaller footprint and is roughly a wash. It is complementary to `SwissDictionary`: both keep a metadata side array, but `HashCachingDictionary` is a scalar, wider-fingerprint design with backward-shift (tombstone-free) deletion, while `SwissDictionary` uses SIMD group probing over one-byte tags. Both are single-threaded and make no iteration-order guarantee.

`string` keys are the case worth calling out. The BCL `Dictionary<string, TValue>` already stores a hash code per entry, so `CelerityDictionary<string, …>` — which stores keys and nothing else — gives up a full ordinal string compare per probed slot and measures *behind* the BCL there. `HashCachingDictionary` restores that structure and the gap largely closes; on the negative-lookup path it turns into a win. See [reference-type keys: cache the hash](../performance.md#reference-type-keys-cache-the-hash) for the measured table.

### Constructors

```csharp
public HashCachingDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public HashCachingDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CelerityDictionary`. The backing table is always a power of two.

### Default-key handling

Identical to `CelerityDictionary`: `default(TKey)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band via a `_hasDefaultKey` flag and a dedicated value slot, so the hasher is never invoked with it (string hashers throw on `null`). Transparent to callers. The fingerprint array tracks occupancy, so the empty-slot sentinel (`0`) never collides with a real entry even when a key would hash to zero.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Lookup-heavy table of string keys: each probe compares cached hashes first,
// so the costly string equality only runs on a genuine fingerprint match.
var dict = new HashCachingDictionary<string, int, StringFnV1AHasher>();
dict["hello"] = 42;
dict[null!]   = 0; // null key stored out-of-band

if (dict.TryGetValue("hello", out var val))
    Console.WriteLine(val); // 42

foreach (var kvp in dict)
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");
```

---

## LinkedDictionary&lt;TKey, TValue, THasher&gt;

A hash dictionary that **remembers insertion order**. It enumerates its entries in the order their keys were first added and keeps that order through any number of removals, at `O(1)` per `Remove`. It can also move an entry to either end and read or remove the oldest and newest entries, all in `O(1)`. This is the shape of Java's `LinkedHashMap` and Python's `OrderedDict`. The rest of the public surface matches `CelerityDictionary`: constructors, indexer, `ContainsKey` / `ContainsValue` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue?>` and `IReadOnlyDictionary<TKey, TValue?>`.

```csharp
public class LinkedDictionary<TKey, TValue, THasher>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

### Why not `Dictionary` or `OrderedDictionary`

Each of the .NET types gives up half of what this one does:

- `Dictionary<TKey, TValue>` enumerates in insertion order only until the first `Remove`. The freed entry goes on a free list, and the next `Add` reuses it, so the new key appears where the removed one was. The order is not documented, so even before a removal it is an accident of the implementation.
- .NET 9's `OrderedDictionary<TKey, TValue>` keeps the order and adds index access (`GetAt`, `Insert`, `IndexOf`). It stores entries in one dense array, so `Remove` shifts every later entry down and costs `O(n)`. Draining or churning `n` keys costs `O(n²)`.

`LinkedDictionary` has `O(1)` removal and re-ordering, and **no index access**. If you need the `i`-th entry by position, use `OrderedDictionary`. If order does not matter at all, `CelerityDictionary` and `SwissDictionary` are smaller and faster.

### How it works

Entries live in one array of structs. Each entry holds the key, the value, the key's full hash, the next entry in the same hash bucket, and the previous and next entries in insertion order. Buckets are a power-of-two array of chain heads.

- A lookup hashes once and walks one bucket's chain, touching one entry per step. Reference keys compare the stored hash before calling `Equals`.
- A removal unlinks the entry from its chain and from the order list, then puts the slot on a free list. The next add reuses it, so a remove/add churn never grows the table.
- Enumeration follows the order list, so it costs `O(Count)` however many entries have been removed.
- Growth doubles the bucket count and copies the live entries **in order** into a fresh array. That compacts out every free slot. It also lays entries out sequentially, so enumeration after a resize walks memory front to back. A `TrimExcess` does the same only when it changes the table size; one that leaves the bucket count unchanged rebuilds nothing, so it neither compacts free slots nor restores sequential layout after moves. The hasher is not called again, because each entry keeps its hash.

### Performance

Measured locally on Apple Silicon (.NET 10, default BenchmarkDotNet job); the dashboard's CI series is the contract. The baseline is .NET 9's `OrderedDictionary<int, int>`, except for the last row. There it is the hand-roll a caller builds when removal must stay `O(1)`, a `Dictionary<TKey, LinkedListNode<…>>` beside a `LinkedList<…>`, because `OrderedDictionary` removes in `O(n)`.

| Operation, `int` keys | 1,000 | 100,000 |
|---|---|---|
| Insert every key, pre-sized | 1.04x faster, 2.0x the allocation | 1.06x slower, 2.7x the allocation |
| Lookup every key (hits) | 1.5x faster | 2.4x faster |
| Enumerate after removing half | **5.3x slower** | **5.3x slower** |
| Remove every key, shuffled order, against the hand-roll | 2.1x faster | 2.7x faster |

Against `OrderedDictionary` itself, removal is where the two part ways. Draining every key in shuffled order is `O(n²)` for it: about 370 µs against `LinkedDictionary`'s 2.9 µs at 1,000 keys (~127x), and about 36 ms against 36 µs at 10,000 (~1,000x). `OrderedDictionaryRemoveBenchmark` in the extended suite measures it. The gap grows with the table, and a drain of 100,000 keys takes seconds, which is why the dashboard's Remove card uses the hand-roll instead.

**Enumeration is the cost.** `OrderedDictionary` reads one dense array front to back. `LinkedDictionary` follows its order links, one dependent load per step, through an entry array that removals have left full of holes. Inserts are within 6% on time but allocate 2–2.7x as much: each entry carries two order links, and the table is sized for a 0.75 load factor and rounded up to a power of two, where `OrderedDictionary` sizes its arrays to the next prime at or above the requested capacity.

### Constructors

```csharp
public LinkedDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public LinkedDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Validation and exceptions are the same as for `CelerityDictionary`: a negative `capacity` or a `loadFactor` outside the open interval (0, 1), NaN included, throws `ArgumentOutOfRangeException`. A `null` source throws `ArgumentNullException` before either is checked. Duplicate keys in `source` throw `ArgumentException`. `capacity` is the number of hash buckets, rounded up to a power of two. The dictionary holds `capacity × loadFactor` entries (at least one) before it grows. The source constructor adds entries in the order `source` enumerates them, and it sizes the table from an `ICollection<T>` source's `Count` so the build never resizes.

### Ordered operations

```csharp
public bool MoveToEnd(TKey key)
public bool MoveToFront(TKey key)
public bool TryGetFirst(out TKey key, out TValue? value)
public bool TryGetLast(out TKey key, out TValue? value)
public bool TryRemoveFirst(out TKey key, out TValue? value)
public bool TryRemoveLast(out TKey key, out TValue? value)
```

- `MoveToEnd` / `MoveToFront` move an existing entry to the newest or oldest position, with its value unchanged, and return `false` for an absent key. Moving an entry to the end it is already at changes nothing and leaves active enumerators valid. Any real move invalidates them.
- `TryGetFirst` / `TryGetLast` read the oldest and newest entries. They return `false` when the dictionary is empty.
- `TryRemoveFirst` / `TryRemoveLast` remove and return them. A `TryRemoveFirst` loop drains the dictionary first-in, first-out, and a `TryRemoveLast` loop drains it last-in, first-out.

### Order semantics

- `Add`, `TryAdd`, and the indexer append a **new** key at the end.
- Setting the value of an **existing** key through the indexer keeps the key where it is, as `LinkedHashMap` and `OrderedDict` do. It is not a structural change, so active enumerators stay valid. To move the key as well, call `MoveToEnd`.
- A removed key that is added again goes to the end.
- `GetEnumerator`, `Keys`, `Values`, and every `CopyTo` yield oldest first.

### Default-key handling

Unlike the open-addressed dictionaries, `default(TKey)` (`0`, a `null` reference, a `Nullable<T>` with no value) is stored **in the table** like any other key, so it keeps its place in the order. It is still never passed to the hasher: the default key gets hash code `0` directly, so string hashers that throw on `null` are safe.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Pending jobs keyed by id, processed in arrival order; cancellations can come at any time.
var pending = new LinkedDictionary<int, string, Int32WangNaiveHasher>();
pending.Add(17, "resize image");
pending.Add(4, "send email");
pending.Add(9, "rebuild index");

pending.Remove(4);           // O(1), and 17 and 9 keep their order
pending.Add(4, "send email"); // a re-added key goes to the end

pending.MoveToFront(9);      // escalate one job

while (pending.TryRemoveFirst(out int id, out string? job))
    Console.WriteLine($"{id}: {job}"); // 9, 17, 4
```

---

## BiDictionary&lt;TKey, TValue, TKeyHasher, TValueHasher&gt;

A **one-to-one** hash dictionary that can be looked up by key and by value. Every key maps to exactly one value and every value belongs to exactly one key, so the value side gets the same `O(1)` hash lookups as the key side: `ContainsValue`, `TryGetKey`, `GetKey`, and `RemoveValue`. `Inverse` exposes the same table as a read-only `IReadOnlyDictionary<TValue, TKey>`. This is the shape of Guava's `HashBiMap` and Apache Commons' `BidiMap`. The rest of the public surface matches `CelerityDictionary`: constructors, indexer, `ContainsKey` / `TryGetValue` / `Add` / `TryAdd` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator` / `KeyCollection` / `ValueCollection`, and both `IDictionary<TKey, TValue>` and `IReadOnlyDictionary<TKey, TValue>`.

```csharp
public class BiDictionary<TKey, TValue, TKeyHasher, TValueHasher>
    : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>
    where TKeyHasher : struct, IHashProvider<TKey>
    where TValueHasher : struct, IHashProvider<TValue>
```

### Why not two `Dictionary` instances

.NET has no bidirectional dictionary. The usual hand-roll is a forward `Dictionary<TKey, TValue>` and an inverse `Dictionary<TValue, TKey>`, kept in sync by the caller:

- Every write has to touch both maps, and an overwrite has to remove the stale inverse entry first.
- Nothing enforces that values are unique unless the caller checks the inverse map before every write. A second `Add` that throws on a duplicate value leaves the two maps disagreeing unless the caller rolls the first one back.
- Every key and every value is stored twice, in two entry arrays, each with its own bucket array and a cached hash code per entry.

`BiDictionary` does that bookkeeping inside one table and refuses any write that would give a value a second key. Use it when both directions are read: id ↔ name tables, protocol code ↔ enum maps, handle ↔ object registries, column name ↔ ordinal maps. When only the forward direction is read, `CelerityDictionary` and `SwissDictionary` are faster to write.

### How it works

Entries live in one **dense** array of structs. Each entry holds the key, the value, and one link into each of two chain families. A key-bucket array chains entries by key hash, and a value-bucket array chains them by value hash. Both are power-of-two arrays of chain heads.

- Lookups in either direction hash once and walk one chain.
- No hash code is cached in the entry. That is what keeps an `int ↔ int` entry at 16 bytes, where the dictionary pair spends 32 bytes on its two entries. The cost shows up on churn: a removal re-hashes the removed entry's other side and the entry that fills the hole, and growth that adds buckets re-hashes every entry. A key or value type with an expensive hasher pays more for that than a `Dictionary` does.
- A removal unlinks the entry from both chains and moves the **last** entry into the hole, so the array never holds a gap and enumeration is a straight scan.
- The entry array is sized apart from the buckets. `EnsureCapacity(n)`, `TrimExcess(n)` and a sized source allocate exactly `n` entries rather than the buckets' full load-factor capacity. Growth doubles the entry array and re-buckets (re-hashing) only when the load factor needs more buckets.

### Performance

Measured locally on Apple Silicon (.NET 10), with `Int32WangNaiveHasher` on both sides and random distinct `int` keys. The baseline is the two-`Dictionary` hand-roll. The dashboard's CI series is the contract.

| Operation | 10,000 entries | 100,000 entries |
|---|---|---|
| Build (one `Add` vs the pair's two) | ~0.8x the time | ~0.65x |
| Forward hit lookup (vs one `Dictionary`) | ~0.95x | ~0.55–0.75x |
| Inverse hit lookup (vs the inverse `Dictionary`) | ~0.9x | ~0.7–0.75x |
| Remove by key (vs the pair's two `Remove`s) | ~0.53x | ~0.41x |

Retained `int ↔ int` memory, averaged over 47 sizes from 1,000 to 300,000: **~0.61x** of the pair when both grow unsized, and **~0.73x** when both are pre-sized (worst 1.08x, at a count just past a power-of-two bucket boundary).

For `string ↔ string`, retained memory was 0.59x of the pair at 10,000 entries and 0.74x at 100,000.

⚠️ **Dense integer ids want the identity hasher.** `Dictionary<int, …>` hashes an `int` to itself, so keys `0..n` fill its buckets in order. A mixing hasher such as `Int32WangHasher` scatters them, and with keys `0..100,000` lookups measured about 2.2x slower than `Dictionary`. With `Int32IdentityHasher` on both sides the same workload was faster than the pair in every row above.

### Constructors

```csharp
public BiDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public BiDictionary(
    IEnumerable<KeyValuePair<TKey, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Validation and exceptions are the same as for `CelerityDictionary`: a negative `capacity` or a `loadFactor` outside the open interval (0, 1), NaN included, throws `ArgumentOutOfRangeException`. A `null` source throws `ArgumentNullException` before either is checked. `capacity` is the number of hash buckets in each direction, rounded up to a power of two. The dictionary holds `capacity × loadFactor` entries (at least one) before it grows. A duplicate key in `source`, or two keys with the same value, throws `ArgumentException`.

### One-to-one writes

```csharp
public TValue this[TKey key] { get; set; }
public void Add(TKey key, TValue value)
public bool TryAdd(TKey key, TValue value)
public bool ForceSet(TKey key, TValue value)
```

- `Add` throws `ArgumentException` when the key exists (`ParamName` `"key"`) or when the value already belongs to another key (`ParamName` `"value"`). `TryAdd` returns `false` in both cases. Either way the dictionary is unchanged.
- The indexer setter re-points an existing key at a new value, or adds a new key. It throws `ArgumentException` when the value already belongs to a **different** key. Setting a key to the value it already has does nothing.
- `ForceSet` is Guava's `forcePut`. Where the indexer refuses, it removes whichever entry held the value, then sets the key. It returns `true` when it removed another key's entry.

### Value-side lookups and the inverse view

```csharp
public bool ContainsValue(TValue value)
public bool TryGetKey(TValue value, out TKey key)
public TKey GetKey(TValue value)
public bool RemoveValue(TValue value)
public bool RemoveValue(TValue value, out TKey key)
public InverseView Inverse { get; }
```

All of these are `O(1)` hash lookups. `GetKey` throws `KeyNotFoundException` for an absent value. `Values.Contains` is `O(1)` too.

`Inverse` is a `readonly struct` implementing `IReadOnlyDictionary<TValue, TKey>`. It is a view of the same table, not a copy, so it reflects every later change. Its indexer, `ContainsKey`, `TryGetValue`, and its struct enumerator do not allocate. Its `Keys` are the dictionary's `Values`, and its `Values` are the dictionary's `Keys`.

### Enumeration order and versioning

Enumeration, `Keys`, `Values`, `Inverse`, and every `CopyTo` follow the entry array. That is insertion order until the first removal. A removal moves the last live entry in the array into the removed entry's place, so that entry is enumerated there from then on. After earlier removals, that entry is not necessarily the newest insertion: with keys 1–4 inserted, removing 1 moves 4 into its slot, and then removing 2 moves 3. If the order must survive removals, use `LinkedDictionary`.

Re-pointing a key at a new value, through the indexer or a `ForceSet` that removes nothing, is not a structural change, so active enumerators stay valid, as with BCL `Dictionary`. Every add, removal, `Clear`, and rebuild invalidates them.

### Default-key and default-value handling

`default(TKey)` and `default(TValue)` (`0`, a `null` reference, a `Nullable<T>` with no value) are stored **in the table** like any other key or value. Neither is ever passed to its hasher: each gets hash code `0` directly, so string hashers that throw on `null` are safe on both sides. Keys are compared with `EqualityComparer<TKey>.Default` and values with `EqualityComparer<TValue>.Default`, and each hasher must agree with its comparer.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Interned column names: look up an ordinal by name and a name by ordinal.
var columns = new BiDictionary<string, int, StringFnV1AHasher, Int32IdentityHasher>();
columns.Add("id", 0);
columns.Add("name", 1);
columns.Add("email", 2);

int ordinal = columns["email"];        // 2
string column = columns.GetKey(1);     // "name"
bool known = columns.ContainsValue(3); // false, O(1)

// The value side is unique too: this would throw, because 0 already belongs to "id".
// columns["created"] = 0;

columns.ForceSet("created", 0);  // moves 0 to "created" and removes "id"
columns.RemoveValue(2);          // removes "email"

foreach (KeyValuePair<int, string> pair in columns.Inverse)
    Console.WriteLine($"{pair.Key} -> {pair.Value}");
```

---

## IntDictionary&lt;TValue&gt;

A convenience subclass of `IntDictionary<TValue, Int32WangNaiveHasher>` for the common case of integer-keyed dictionaries.

```csharp
public class IntDictionary<TValue>
    : IntDictionary<TValue, Int32WangNaiveHasher>
```

### Constructors

```csharp
public IntDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics and validation as `CelerityDictionary`.

### Inherited API

`IntDictionary<TValue>` exposes the same public surface as `IntDictionary<TValue, THasher>` (see below).

---

## IntDictionary&lt;TValue, THasher&gt;

A high-performance dictionary keyed by `int`, parameterized on a custom hash provider. This is a separate implementation from `CelerityDictionary` that avoids the boxing/equality-comparer overhead of generic key types by working directly with `int` keys and using `==` for comparisons. Implements both `IDictionary<int, TValue?>` and `IReadOnlyDictionary<int, TValue?>`.

```csharp
public class IntDictionary<TValue, THasher>
    : IDictionary<int, TValue?>, IReadOnlyDictionary<int, TValue?>
    where THasher : struct, IHashProvider<int>
```

### Constructors

```csharp
public IntDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public IntDictionary(
    IEnumerable<KeyValuePair<int, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

**Throws** the same exceptions as `CelerityDictionary`. The enumerable overload follows the same `source`-sizing and duplicate-key semantics described above.

### Properties

| Property | Type | Description |
|----------|------|-------------|
| `Count`  | `int` | Number of entries in the dictionary. |
| `Keys`   | `KeyCollection` | Allocation-free enumerable view over the keys. |
| `Values` | `ValueCollection` | Allocation-free enumerable view over the values. |

### Methods

The method signatures and semantics match `CelerityDictionary`:

- `this[int key]` — indexer (get throws `KeyNotFoundException` on miss; set inserts or overwrites).
- `bool ContainsKey(int key)`
- `bool TryGetValue(int key, out TValue? value)`
- `bool ContainsValue(TValue? value)` — BCL-parity `O(n)` linear scan over the probe table and, when present, the out-of-band zero-key slot.
- `void Add(int key, TValue value)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(int key, TValue value)`
- `bool Remove(int key)`
- `bool Remove(int key, out TValue? value)` — capture overload; `value` is the previous value or `default` if the key was absent.
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management, identical in semantics to `CelerityDictionary` (and to BCL `Dictionary<,>`): `EnsureCapacity` pre-grows the table to hold `capacity` entries without resizing; `TrimExcess` rehashes down to the smallest table that still holds `Count` (or `capacity`).
- `Enumerator GetEnumerator()` — struct enumerator yielding `KeyValuePair<int, TValue?>`. The out-of-band zero-key entry is yielded first if present. *Structurally* mutating the dictionary during enumeration — adding a new key, removing a key, or `Clear` — throws `InvalidOperationException` from the next `MoveNext` / `Reset` call, matching BCL `Dictionary<,>` semantics. Overwriting the value of an existing key via the indexer is *not* a structural change and does not invalidate an active enumerator. Iteration order is unspecified and may change between versions.

`IntDictionary<TValue, THasher>` also implements `IDictionary<int, TValue?>` and `IReadOnlyDictionary<int, TValue?>` with the same explicit-interface forwarding pattern as [`CelerityDictionary`](#idictionarytkey-tvalue).

### Zero-key handling

The key `0` collides with the internal `EmptyKey` sentinel. Like `CelerityDictionary`'s default-key handling, `IntDictionary` stores key `0` out-of-band via a `_hasZeroKey` flag and a dedicated value slot. This is invisible to callers.

### Usage example

```csharp
using Celerity.Collections;

var ids = new IntDictionary<string>();
ids[0] = "zero works";
ids[99] = "ninety-nine";

Console.WriteLine(ids.Count); // 2
ids.Remove(0);
Console.WriteLine(ids.Count); // 1

// Zero-allocation enumeration (struct enumerator):
foreach (var kvp in ids)
    Console.WriteLine($"{kvp.Key} -> {kvp.Value}");

foreach (int key in ids.Keys) { /* ... */ }
foreach (var value in ids.Values) { /* ... */ }
```

---

## LongDictionary&lt;TValue&gt;

A convenience subclass of `LongDictionary<TValue, Int64WangNaiveHasher>` for the common case of 64-bit integer-keyed dictionaries.

```csharp
public class LongDictionary<TValue>
    : LongDictionary<TValue, Int64WangNaiveHasher>
```

### Constructors

```csharp
public LongDictionary(
    int capacity = 16,
    float loadFactor = 0.75f)

public LongDictionary(
    IEnumerable<KeyValuePair<long, TValue>> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics and validation as `IntDictionary`.

---

## LongDictionary&lt;TValue, THasher&gt;

A high-performance dictionary keyed by `long`, parameterized on a custom hash provider. Mirrors `IntDictionary` but for 64-bit keys. Defaults to `Int64WangNaiveHasher` when used through the convenience subclass. Implements both `IDictionary<long, TValue?>` and `IReadOnlyDictionary<long, TValue?>`.

```csharp
public class LongDictionary<TValue, THasher>
    : IDictionary<long, TValue?>, IReadOnlyDictionary<long, TValue?>
    where THasher : struct, IHashProvider<long>
```

### API

The public surface and semantics match `IntDictionary`:

- `this[long key]`
- `bool ContainsKey(long key)`
- `bool TryGetValue(long key, out TValue? value)`
- `bool ContainsValue(TValue? value)` — BCL-parity `O(n)` linear scan over the probe table and, when present, the out-of-band zero-key slot.
- `void Add(long key, TValue value)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(long key, TValue value)`
- `bool Remove(long key)`
- `bool Remove(long key, out TValue? value)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management, identical in semantics to `CelerityDictionary`.
- `Enumerator GetEnumerator()` — struct enumerator yielding `KeyValuePair<long, TValue?>`.
- `KeyCollection Keys`, `ValueCollection Values` — allocation-free struct views.

### Zero-key handling

The key `0L` collides with the `EmptyKey` sentinel and is stored out-of-band the same way `IntDictionary` handles the key `0`. Two keys that share the lower 32 bits but differ in the upper 32 bits are kept distinct (the probe path does not truncate).

### Usage example

```csharp
using Celerity.Collections;

var map = new LongDictionary<string>();
map[0L] = "zero is fine";
map[long.MaxValue] = "edge";
map[(long)int.MaxValue + 1L] = "no truncation";

Console.WriteLine(map.Count); // 3
```

---

## CeleritySet&lt;T, THasher&gt;

A high-performance generic set parameterized on a custom hash provider. Set counterpart to `CelerityDictionary`. Implements `ISet<T>` and `IReadOnlySet<T>` (and therefore `ICollection<T>` / `IEnumerable<T>`), so it is a drop-in for `HashSet<T>` wherever set algebra is used.

```csharp
public class CeleritySet<T, THasher> : ISet<T>, IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

### Constructors

```csharp
public CeleritySet(
    int capacity = 16,
    float loadFactor = 0.75f)

public CeleritySet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

The first overload creates an empty set; `capacity` is rounded up to the next power of two and `loadFactor` controls the fill ratio before resizing.

The `IEnumerable<T>` overload copies elements from `source`. When `source` implements `ICollection<T>`, its `Count` is used to size the backing storage so the initial fill avoids resize work; otherwise the caller-supplied `capacity` parameter is used. Unlike the dictionary `IEnumerable<KeyValuePair<,>>` constructor, duplicate elements (including duplicate `default(T)` entries) are silently deduplicated to match BCL `HashSet<T>(IEnumerable<T>)` semantics — sets do not have a duplicate-key contract. The out-of-band `default(T)` slot is populated when `source` contains it.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(T item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(T item)` — `true` on success, `false` if already present.
- `bool Contains(T item)`
- `bool Remove(T item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring BCL `HashSet<T>`: `EnsureCapacity` pre-grows the table to hold `capacity` elements without resizing and returns the resulting capacity; `TrimExcess` rehashes down to the smallest table that still holds `Count` (or `capacity`). The out-of-band `default(T)` slot is preserved. `EnsureCapacity` throws `ArgumentOutOfRangeException` on a negative capacity; `TrimExcess(capacity)` throws if `capacity < Count`; both throw when the capacity is more than the largest table (2³⁰ slots) can hold at the set's load factor.
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator. The out-of-band `default(T)` entry (zero for primitives, `Guid.Empty`, `null` for reference types) is yielded first when present.
- `void CopyTo(T[] array, int arrayIndex)` — copies every element (the out-of-band `default(T)` entry first) into `array`, under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<T>` and `IReadOnlySet<T>`)

The full BCL `HashSet<T>` set-algebra surface is available and follows `HashSet<T>` semantics (duplicate-tolerant `other`, self-aliasing `other == this`, and the out-of-band `default(T)`/zero element all handled), with the one `ExceptWith` exception noted below:

- **Mutating:** `void UnionWith(IEnumerable<T> other)`, `void IntersectWith(IEnumerable<T> other)`, `void ExceptWith(IEnumerable<T> other)`, `void SymmetricExceptWith(IEnumerable<T> other)`.
- **Query:** `bool IsSubsetOf(...)`, `bool IsProperSubsetOf(...)`, `bool IsSupersetOf(...)`, `bool IsProperSupersetOf(...)`, `bool Overlaps(...)`, `bool SetEquals(...)`.

Each throws `ArgumentNullException` when `other` is `null`. `IsSupersetOf` and `Overlaps` stream `other` directly against `Contains` and may stop early. `IsSubsetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, and `SetEquals` materialize `other` once into a distinct `HashSet<T>` keyed by `EqualityComparer<T>.Default`, the equality this set uses. `IsSubsetOf` skips that copy when the receiver is empty; `IsProperSupersetOf` skips it when `other` is an empty `ICollection<T>`. Streaming does not copy `other`, but obtaining its enumerator can still allocate.

> **`ExceptWith` over a lazy view of the same set.** This is the one place the family departs from `HashSet<T>`. `s.ExceptWith(s.Where(...))` throws `InvalidOperationException`, because `Remove` invalidates the live enumerator the view is reading, whereas `HashSet<T>` completes. Materialize the view first (`s.ExceptWith(s.Where(...).ToList())`). Every mutable Celerity set behaves this way.

> **`Add` note.** `ISet<T>.Add(T)` returns `bool` (the non-throwing add, equivalent to `TryAdd`). The concrete `public void Add(T)` keeps its throw-on-duplicate behaviour — cast to `ISet<T>`, or use `TryAdd`, when you want the boolean result. `ICollection<T>.Add(T)` ignores duplicates (never throws).

The six query members are also reachable through `IReadOnlySet<T>`, which the set declares alongside `ISet<T>`. The two have to be declared separately — `ISet<T>` does not derive from `IReadOnlySet<T>`, exactly as `IDictionary<,>` does not derive from `IReadOnlyDictionary<,>` — and declaring both is what lets a Celerity set be passed to an API whose parameter is the read-only interface:

```csharp
static bool IsAuthorized(IReadOnlySet<string> allowed, string scope) => allowed.Contains(scope);

var scopes = new CeleritySet<string, DefaultHasher<string>>();
scopes.TryAdd("read");
scopes.TryAdd("write");

bool ok = IsAuthorized(scopes, "write"); // true
```

> **Overload-resolution caveat.** Carrying both interfaces can make a call ambiguous when a method is overloaded on `ISet<T>` *and* `IReadOnlySet<T>` and neither is more specific — the same situation BCL `HashSet<T>` has been in since .NET 5, which is why libraries that overload on both (xUnit's `Assert.Contains`, for instance) also ship a concrete `HashSet<T>` overload to break the tie. Celerity's sets get no such special-casing, so such a call site needs a cast — `Assert.Contains(x, (IReadOnlySet<int>)set)` — or the concrete member, `Assert.True(set.Contains(x))`.

### Span-keyed lookups (string elements)

When `T` is `string` and the hasher also implements `ISpanHashProvider` (every built-in `String*Hasher` does), `Contains(ReadOnlySpan<char>)` probes directly from a slice of a caller-held buffer — no `new string(span)` per lookup. See [span-keyed lookups](#span-keyed-lookups).

### Default-element handling

`default(T)` is stored out-of-band via a `_hasDefaultValue` flag and never collides with the empty-slot sentinel. Mutating the set during enumeration — including via a mutating set operation such as `UnionWith` — throws `InvalidOperationException` on the next `MoveNext` / `Reset`, matching BCL `HashSet<T>`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var ids = new CeleritySet<Guid, GuidHasher>();
ids.Add(Guid.NewGuid());
ids.Add(Guid.Empty); // default-element slot
Console.WriteLine(ids.Contains(Guid.Empty)); // True

foreach (var id in ids) { /* ... */ }
```

---

## SwissSet&lt;T, THasher&gt;

A drop-in peer of `CeleritySet` that resolves collisions with **SIMD-accelerated group probing** in the spirit of Google's Swiss Tables and Facebook's `F14`, instead of scalar linear probing. It is the set counterpart of `SwissDictionary` — the same control-byte machinery with no value array. The public surface — constructors, `Add` / `TryAdd` / `Contains` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator`, `CopyTo`, and the full `ISet<T>` / `IReadOnlySet<T>` set-algebra surface (see [`CeleritySet`](#celeritysett-thasher)) — is identical to `CeleritySet`. Only the probing strategy differs.

```csharp
public class SwissSet<T, THasher> : ISet<T>, IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

### What SIMD group probing does

The set keeps a parallel array of one-byte **control** tags — one per slot — separate from the element array. Each control byte is either `Empty`, `Deleted` (a tombstone), or, for an occupied slot, the low 7 bits of the element's hash (its *h2* fragment). Slots are grouped into aligned blocks of 16, so a single `Vector128<sbyte>` compare tests all 16 control bytes in a group at once: a membership test loads the 16 tags, compares them against the broadcast h2, and turns the result into a 16-bit candidate mask via `Vector128.ExtractMostSignificantBits`. Only the (usually one) candidate slots then pay a full element comparison; a group with any `Empty` slot ends the probe. Two consequences matter to callers:

- **One compare per group, not per slot.** The group compare amortizes the per-slot tag test across 16 slots, and the h2 tag filters out non-matching residents before any (potentially expensive) element comparison — so negative `Contains` lookups and lookups on clustered elements stay cheap. The portable `Vector128` API JITs to SSE2 / AVX2 on x86, AdvSimd on Arm, and a scalar software fallback elsewhere, so the type is correct everywhere and fast where hardware SIMD is available.
- **A small, predictable overhead.** Each slot carries a one-byte control tag (so the set allocates a little more than `CeleritySet`), and deletion uses tombstones that are reclaimed by a rehash once they accumulate, so a churn of add/remove cycles cannot grow the table without bound.

### When to choose it over `CeleritySet`

Reach for `SwissSet` for **membership-heavy** workloads where the group compare and h2 filtering pay off — large sets, many negative `Contains` lookups ("have I seen this?" dedup guards), or clustered elements — and where one extra control byte per slot is an acceptable cost. Membership is a set's primary operation, so the negative-lookup win is exactly the common case. For small sets or write-dominated workloads with a good hasher, `CeleritySet` has the smaller footprint and is competitive. Both are single-threaded and make no iteration-order guarantee.

### Constructors

```csharp
public SwissSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public SwissSet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CeleritySet` — duplicate elements (including duplicate `default(T)`) are silently deduplicated. The backing table is always a power of two and at least one SIMD group (16 slots), so a requested capacity below 16 is rounded up.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(T item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(T item)` — `true` on success, `false` if already present.
- `bool Contains(T item)`
- `bool Remove(T item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring `CeleritySet`; `TrimExcess` additionally drops accumulated tombstones. The out-of-band `default(T)` slot is preserved.
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator; the out-of-band `default(T)` entry is yielded first when present.

### Default-element handling

Identical to `CeleritySet`: `default(T)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band via a `_hasDefaultValue` flag, so the hasher is never invoked with it (string hashers throw on `null`). Unlike linear-probing tables, the Swiss layout tracks occupancy in the control bytes rather than by sentinel element value — the out-of-band slot is kept purely to honour the hasher contract. Mutating the set during enumeration throws `InvalidOperationException` on the next `MoveNext` / `Reset`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Membership-heavy set: each Contains tests a whole 16-slot group with one SIMD compare.
var seen = new SwissSet<int, Int32WangNaiveHasher>();
seen.Add(42);
seen.Add(0); // default-element slot

Console.WriteLine(seen.Contains(42));   // True
Console.WriteLine(seen.Contains(999));  // False — negative lookup short-circuits on the group scan

foreach (var item in seen) { /* ... */ }
```

---

## RobinHoodSet&lt;T, THasher&gt;

A drop-in peer of `CeleritySet` that resolves collisions with **Robin Hood open addressing** instead of plain linear probing. It is the set counterpart of `RobinHoodDictionary` — the same probe-sequence-length (PSL) machinery with no value array. The public surface — constructors, `Add` / `TryAdd` / `Contains` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator`, `CopyTo`, and the full `ISet<T>` / `IReadOnlySet<T>` set-algebra surface (see [`CeleritySet`](#celeritysett-thasher)) — is identical to `CeleritySet`. Only the probing strategy differs.

```csharp
public class RobinHoodSet<T, THasher> : ISet<T>, IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

### What Robin Hood probing does

The set keeps, for every occupied slot, the number of steps it sits away from its ideal (hash) slot — its **probe sequence length** (PSL), stored in a parallel `int` array alongside the elements. On insert, an incoming element that has travelled further than the element already occupying a slot **displaces** it ("robs from the rich"): the resident is evicted and re-inserted further along. This bounds the variance of probe lengths, so the worst-case lookup stays close to the average. Two consequences matter to callers:

- **Bounded probe variance.** On clustered or adversarial element distributions — where plain linear probing grows long runs and tail-latency lookups degrade toward O(n) — the displacement rule keeps every element close to its ideal slot.
- **Early-exit negative lookups.** The PSL invariant lets a *negative* `Contains` stop as soon as the probe distance exceeds the resident slot's PSL: if the element were present it would have displaced this shorter-distance resident, so it cannot be there. This is the common case for a set (presence checks, dedup guards). The cost is one extra `int` of PSL bookkeeping per slot and a small amount of displacement work per insert; deletion uses backward-shift-with-distance-decrement, so the table stays contiguous (no tombstones).

### When to choose it over `CeleritySet`

Reach for `RobinHoodSet` when your elements are **clustered or adversarial** and you want the worst-case `Contains` to track the average, or when negative lookups dominate and the PSL early-exit pays off. On uniform distributions with a good hasher it is typically a wash or a slight loss versus `CeleritySet` — the per-slot PSL `int` and the extra insert work are pure overhead there — so it is an opt-in type, not a default. Both are single-threaded and make no iteration-order guarantee.

### Constructors

```csharp
public RobinHoodSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public RobinHoodSet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CeleritySet` — duplicate elements (including duplicate `default(T)`) are silently deduplicated. The backing table is always rounded up to the next power of two.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(T item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(T item)` — `true` on success, `false` if already present.
- `bool Contains(T item)`
- `bool Remove(T item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring `CeleritySet`. The out-of-band `default(T)` slot is preserved.
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator; the out-of-band `default(T)` entry is yielded first when present.

### Default-element handling

Identical to `CeleritySet`: `default(T)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band via a `_hasDefaultValue` flag, so it never collides with the empty-slot sentinel and the hasher is never invoked with it (string hashers throw on `null`). Mutating the set during enumeration throws `InvalidOperationException` on the next `MoveNext` / `Reset`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Clustered elements: Robin Hood keeps the worst-case Contains close to the average.
var seen = new RobinHoodSet<int, Int32WangNaiveHasher>();
seen.Add(42);
seen.Add(0); // default-element slot

Console.WriteLine(seen.Contains(42));   // True
Console.WriteLine(seen.Contains(999));  // False — the PSL invariant stops the probe early

foreach (var item in seen) { /* ... */ }
```

---

## HashCachingSet&lt;T, THasher&gt;

A drop-in peer of `CeleritySet` that takes the struct-of-arrays layout one step further: alongside the `items` array it keeps a dense side array of 32-bit hash **fingerprints**. It is the set counterpart of `HashCachingDictionary` — the same cached-fingerprint machinery with no value array. The public surface — constructors, `Add` / `TryAdd` / `Contains` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator`, `CopyTo`, and the full `ISet<T>` / `IReadOnlySet<T>` set-algebra surface (see [`CeleritySet`](#celeritysett-thasher)) — is identical to `CeleritySet`. Only the probe representation differs.

```csharp
public class HashCachingSet<T, THasher> : ISet<T>, IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

### What the cached fingerprint does

Every occupied slot stores its element's hash with the top bit forced set (`hash | 0x80000000`), which makes the fingerprint always non-zero; an empty slot is the array default of `0`. A probe scan touches **only** the compact fingerprint buffer — comparing the cached fingerprint before it ever reads an element — so a candidate element is dereferenced (and the full equality check run) only on a fingerprint match. Two consequences matter to callers:

- **Cache-friendly probing.** The dense `int[]` metadata buffer packs many more slots per cache line than the element array, so cache-cold lookups walk metadata instead of chasing element references.
- **Short-circuited equality.** Elements with expensive equality (long strings, large structs) are compared in full only when their fingerprint matches, so negative lookups and colliding-slot probes reject on a single integer compare. Because the forced occupied bit sits above every power-of-two table mask, the cached fingerprint also yields the slot index directly (`fingerprint & mask`), so a resize re-homes every entry without recomputing a single hash. Deletion uses backward-shift (driven by the cached natural slot), so the table stays contiguous (no tombstones).

### When to choose it over `CeleritySet`

Reach for `HashCachingSet` on **lookup-dominated** workloads — large tables, many negative "have I seen this?" checks, or elements whose equality is expensive — where the fingerprint filter earns back its four bytes of metadata per slot. On tiny tables of cheap (e.g. `int`) elements it is roughly a wash versus `CeleritySet`, so it is an opt-in type, not a default. It is complementary to the SIMD-probing [`SwissSet`](#swisssett-thasher): both cut probe cost, one via a control-byte group compare, the other via a cached fingerprint. Both are single-threaded and make no iteration-order guarantee.

### Constructors

```csharp
public HashCachingSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public HashCachingSet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CeleritySet` — duplicate elements (including duplicate `default(T)`) are silently deduplicated. The backing table is always rounded up to the next power of two.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(T item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(T item)` — `true` on success, `false` if already present.
- `bool Contains(T item)`
- `bool Remove(T item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring `CeleritySet`. The out-of-band `default(T)` slot is preserved.
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator; the out-of-band `default(T)` entry is yielded first when present.

### Default-element handling

Identical to `CeleritySet`: `default(T)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band via a `_hasDefaultValue` flag, so it never collides with the empty-slot sentinel (a `0` fingerprint) and the hasher is never invoked with it (string hashers throw on `null`). Mutating the set during enumeration throws `InvalidOperationException` on the next `MoveNext` / `Reset`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Lookup-heavy dedup over long string keys: the cached fingerprint rejects
// most non-matches on a single integer compare, before any string equality.
var seen = new HashCachingSet<string, StringFnV1AHasher>();
seen.Add("alpha");
seen.Add(null!); // default-element slot

Console.WriteLine(seen.Contains("alpha")); // True
Console.WriteLine(seen.Contains("omega")); // False — rejected on the fingerprint compare

foreach (var item in seen) { /* ... */ }
```

---

## PooledCeleritySet<T, THasher>

An allocation-conscious peer of `CeleritySet` whose backing array is **rented from [`ArrayPool<T>.Shared`](https://learn.microsoft.com/dotnet/api/system.buffers.arraypool-1)** instead of being allocated on the managed heap. It is the set counterpart of `PooledCelerityDictionary` — the same rent / return lifecycle applied to a single element array rather than parallel key/value arrays. The public surface is identical to `CeleritySet` — same constructors, `Add` / `TryAdd` / `Contains` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator`, `CopyTo`, and the full `ISet<T>` / `IReadOnlySet<T>` set-algebra surface (see [`CeleritySet`](#celeritysett-thasher)) — with one addition: it implements `IDisposable`.

```csharp
public class PooledCeleritySet<T, THasher> : ISet<T>, IReadOnlySet<T>, IDisposable
    where THasher : struct, IHashProvider<T>
```

### Why pooled storage

In high-throughput code that builds and tears down many short-lived sets (per request, per frame, per batch), the backing array is a steady source of Gen 0 garbage and, once it crosses the [85 KB Large Object Heap threshold](https://learn.microsoft.com/dotnet/standard/garbage-collection/large-object-heap), of LOH pressure that a normal `HashSet<T>` or `CeleritySet` cannot avoid. `PooledCeleritySet` borrows its element array from the shared pool and returns it on `Dispose` (and on every internal resize), so a build/use/dispose cycle reuses buffers across iterations rather than allocating fresh ones each time. The `PooledCeleritySetBenchmark` reports the difference in its `Allocated` column.

### When to choose it over `CeleritySet`

Reach for the pooled variant when the set is **short-lived and rebuilt frequently on a hot path**, GC pressure is a measured concern, and you can guarantee a `Dispose` (e.g. a `using` scope). For a long-lived set that lives for the life of the process, the pooling buys nothing and the disposal contract is pure overhead — stay on `CeleritySet`. Like every Celerity collection it is **not thread-safe**.

### Lifecycle and pooling contract

- **Dispose returns the buffer.** Call `Dispose` (ideally via `using`) when finished so the array returns to the pool for reuse. Disposal is idempotent, and after it every member that reads or writes the contents throws `ObjectDisposedException` — including `MoveNext` / `Reset` on an enumerator obtained before the `Dispose` call. `Dispose` itself, `IsReadOnly`, and an enumerator's `Current` / `Dispose` do not throw.
- **Not disposing is not a leak.** If you forget to dispose, the rented array is simply garbage-collected like any other managed array — you just forfeit the pooling benefit.
- **Pool exhaustion is handled for you.** `ArrayPool<T>.Shared` allocates a fresh buffer when it has none to hand out, so a "pool empty" condition never surfaces to the caller.
- **Reference types are cleared on return** so the pool does not keep your elements reachable after disposal (memory-leak prevention); value-type buffers skip the clear for speed.
- **Over-provisioned rents are handled.** `ArrayPool.Rent` may return an array larger than requested; the set tracks its logical power-of-two capacity independently and only ever reads or writes the live region, so the (uncleared) tail of an oversized buffer never surfaces in `Count` or enumeration.

### Constructors

```csharp
public PooledCeleritySet(
    int capacity = 16,
    float loadFactor = 0.75f)

public PooledCeleritySet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics, sizing (including the `ICollection<T>` count-with-load-factor-headroom rule), validation, and exceptions as `CeleritySet` — duplicate elements (including duplicate `default(T)`) are silently deduplicated.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Default-element handling

Identical to `CeleritySet`: `default(T)` (`null` / `0` / `Guid.Empty` / …) is stored out-of-band so it never collides with the empty-slot sentinel. Transparent to callers.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A set built fresh on a hot path and thrown away each iteration — the rented
// buffer returns to the pool instead of becoming GC garbage.
using (var set = new PooledCeleritySet<int, Int32WangNaiveHasher>())
{
    set.Add(42);
    set.Add(0); // out-of-band default element

    if (set.Contains(42))
        Console.WriteLine("hit");

    foreach (var item in set)
        Console.WriteLine(item);
} // Dispose() returns the backing array to ArrayPool<T>.Shared here.
```

---

## LinkedSet&lt;T, THasher&gt;

A hash set that **remembers insertion order**, and the set counterpart of [`LinkedDictionary`](#linkeddictionarytkey-tvalue-thasher). It enumerates its elements in the order they were first added and keeps that order through any number of removals, at `O(1)` per `Remove`. It can also move an element to either end and read or remove the oldest and newest elements, all in `O(1)`. This is the shape of Java's `LinkedHashSet`. The rest of the public surface matches `CeleritySet`: constructors, `Add` / `TryAdd` / `Contains` / `Remove` / `Clear` / `EnsureCapacity` / `TrimExcess`, the struct `Enumerator`, the full `ISet<T>` algebra, and `IReadOnlySet<T>`.

```csharp
public class LinkedSet<T, THasher> : ISet<T>, IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

### Why not `HashSet` or `SortedSet`

.NET ships no insertion-ordered set:

- `HashSet<T>` enumerates in insertion order only until the first `Remove`. The freed entry goes on a free list, and the next `Add` reuses it, so the new element appears where the removed one was. The order is not documented, so even before a removal it is an accident of the implementation.
- `SortedSet<T>` keeps an order, but the comparer's order, not arrival order.
- .NET 9's `OrderedDictionary<TKey, TValue>`, keyed by the element with a value nobody reads, keeps arrival order through removals. It stores its entries in one dense array, so `Remove` shifts every later entry down and costs `O(n)`.
- The usual hand-rolls each pay somewhere. A `HashSet<T>` beside a `List<T>` removes in `O(n)`. A `Dictionary<T, LinkedListNode<T>>` beside a `LinkedList<T>` removes in `O(1)`, but allocates a node object per element and stores every element twice.

`LinkedSet` has `O(1)` removal and re-ordering, no per-element allocation, and **no index access**. If order does not matter at all, `CeleritySet` and `SwissSet` are smaller and faster.

### How it works

The layout is `LinkedDictionary`'s without the value. Elements live in one array of structs, each holding the element, its full hash, the next entry in the same hash bucket, and the previous and next entries in insertion order. Buckets are a power-of-two array of chain heads. A lookup hashes once and walks one chain. A removal unlinks the entry and puts its slot on a free list, so remove/add churn never grows the table. Growth copies the live entries **in order** into a fresh array, which compacts out every free slot and never calls the hasher again.

### Performance

Measured locally on Apple Silicon (.NET 10, default BenchmarkDotNet job); the dashboard's CI series is the contract. The baseline is .NET 9's `OrderedDictionary<int, byte>` used as a set, since the BCL ships no ready-made insertion-ordered set, except for the last row. There it is the hand-roll that also removes in `O(1)`, a `Dictionary<int, LinkedListNode<int>>` beside a `LinkedList<int>`, because `OrderedDictionary` removes in `O(n)` (see [`LinkedDictionary`](#linkeddictionarytkey-tvalue-thasher) for what that costs a drain).

| Operation, `int` elements | 1,000 | 100,000 |
|---|---|---|
| Add every element, pre-sized | 1.1x slower, 1.8x the allocation | 1.01–1.06x slower, 2.3x the allocation |
| `Contains`, every element a hit | 1.6x faster | 3.0x faster |
| Enumerate after removing half | **5.5x slower** | **4.6–5.5x slower** |
| Remove every element, shuffled order, against the hand-roll | 2.0x faster | 2.7x faster |

**Enumeration is the cost**, as on `LinkedDictionary`. `OrderedDictionary` reads one dense array front to back, where this type follows its order links, one dependent load per step, through an entry array that removals have left full of holes. Adds stay within 10% on time but allocate 1.8–2.3x as much, mostly from table sizing: the table is sized for a 0.75 load factor and rounded up to a power of two, where `OrderedDictionary` sizes its arrays to the next prime at or above the requested capacity, and each entry also carries two order links. Growth copies the live entries into a fresh array in order, which makes the walk sequential again. A `TrimExcess` does the same only when it changes the table size. One that leaves the bucket count unchanged rebuilds nothing, so it does not restore sequential layout after steady churn.

### Constructors

```csharp
public LinkedSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public LinkedSet(
    IEnumerable<T> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Validation and exceptions are the same as for `CeleritySet`: a negative `capacity` or a `loadFactor` outside the open interval (0, 1), NaN included, throws `ArgumentOutOfRangeException`. A `null` source throws `ArgumentNullException` before either is checked. `capacity` is the number of hash buckets, rounded up to a power of two. The set holds `capacity × loadFactor` elements (at least one) before it grows, so to pre-size for `n` elements call `EnsureCapacity(n)`. The source constructor adds elements in the order `source` enumerates them. Duplicates are dropped silently, as `HashSet<T>` drops them, and each element keeps the position of its first occurrence. An `ICollection<T>` source's `Count` sizes the table so the build never resizes.

`EnsureCapacity(n)` and `TrimExcess(n)` throw `ArgumentOutOfRangeException` if even the largest table (2³⁰ buckets) cannot hold `n` elements at the configured load factor, before allocating that table. `TrimExcess()` sizes for the current count. All three preserve the insertion order.

### Ordered operations

```csharp
public bool MoveToEnd(T item)
public bool MoveToFront(T item)
public bool TryGetFirst(out T item)
public bool TryGetLast(out T item)
public bool TryRemoveFirst(out T item)
public bool TryRemoveLast(out T item)
```

These behave exactly as `LinkedDictionary`'s do. `MoveToEnd` / `MoveToFront` return `false` for an absent element, and a move to the end the element is already at changes nothing and leaves active enumerators valid. `TryGetFirst` / `TryGetLast` read the oldest and newest elements. `TryRemoveFirst` / `TryRemoveLast` remove them, so a `TryRemoveFirst` loop drains the set first-in, first-out.

### Order semantics

- `Add`, `TryAdd`, `ISet<T>.Add` and `ICollection<T>.Add` append a **new** element at the end. Adding an element that is already present leaves it where it is, as `LinkedHashSet` does. To move it, call `MoveToEnd`.
- A removed element that is added again goes to the end.
- `UnionWith` appends the new elements in the order `other` first enumerates them. `IntersectWith` and `ExceptWith` keep the survivors in their order. `SymmetricExceptWith` keeps the survivors in their order and appends the elements only `other` held after them.
- `SetEquals` and the subset / superset queries compare membership only, never order.
- `GetEnumerator` and `CopyTo` yield oldest first.

### Default-element handling

Unlike the open-addressed sets, `default(T)` (`0`, a `null` reference, a `Nullable<T>` with no value) is stored **in the table** like any other element, so it keeps its place in the order rather than being yielded first. It is still never passed to the hasher: the default element gets hash code `0` directly, so string hashers that throw on `null` are safe.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Dedup a stream of user ids, keeping first-seen order.
var seen = new LinkedSet<int, Int32WangNaiveHasher>();
foreach (int id in new[] { 7, 3, 7, 9, 3, 1 })
    seen.TryAdd(id);                 // 7, 3, 9, 1

seen.Remove(3);                      // O(1); 7, 9, 1 keep their order
seen.MoveToEnd(7);                   // 9, 1, 7

while (seen.TryRemoveFirst(out int next))
    Console.WriteLine(next);         // 9, 1, 7
```

---

## IntSet

A convenience subclass of `IntSet<Int32WangNaiveHasher>` for the common case of integer sets.

```csharp
public class IntSet : IntSet<Int32WangNaiveHasher>
```

### Constructors

```csharp
public IntSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public IntSet(
    IEnumerable<int> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics and validation as `IntSet<THasher>` (see below).

---

## IntSet&lt;THasher&gt;

A high-performance set of `int` values, parameterized on a custom hash provider. Implements `ISet<int>` and `IReadOnlySet<int>` (and therefore `ICollection<int>` / `IEnumerable<int>`) — the full `HashSet<int>` set-algebra surface (`UnionWith` / `IntersectWith` / `ExceptWith` / `SymmetricExceptWith` / `IsSubsetOf` / … / `SetEquals`, plus `CopyTo`) is available with BCL semantics; see [`CeleritySet`](#celeritysett-thasher).

```csharp
public class IntSet<THasher> : ISet<int>, IReadOnlySet<int>
    where THasher : struct, IHashProvider<int>
```

### Constructors

```csharp
public IntSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public IntSet(
    IEnumerable<int> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

The `IEnumerable<int>` overload copies elements from `source`, following the same `ICollection<T>`-sizing rule as `CeleritySet`. Duplicate elements (including the out-of-band zero element appearing more than once) are silently deduplicated, matching BCL `HashSet<int>(IEnumerable<int>)` semantics.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(int item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(int item)`
- `bool Contains(int item)`
- `bool Remove(int item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring BCL `HashSet<T>` (the out-of-band zero element is preserved).
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator. The out-of-band zero entry is yielded first when present.

### Zero-element handling

The element `0` collides with the `EmptySlot` sentinel and is stored out-of-band, same pattern as `IntDictionary`'s zero-key handling.

### Usage example

```csharp
using Celerity.Collections;

var seen = new IntSet();
seen.Add(0);   // zero is fine
seen.Add(42);
Console.WriteLine(seen.Contains(0));  // True
Console.WriteLine(seen.Count);        // 2

foreach (int n in seen) { /* ... */ }
```

---

## LongSet

A convenience subclass of `LongSet<Int64WangNaiveHasher>` for the common case of 64-bit integer sets. Mirrors `IntSet` for `long` elements and defaults to the same `Int64WangNaiveHasher` `LongDictionary` uses.

```csharp
public class LongSet : LongSet<Int64WangNaiveHasher>
```

### Constructors

```csharp
public LongSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public LongSet(
    IEnumerable<long> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

Same semantics and validation as `LongSet<THasher>` (see below).

---

## LongSet&lt;THasher&gt;

A high-performance set of `long` values, parameterized on a custom hash provider. Implements `ISet<long>` and `IReadOnlySet<long>` (and therefore `ICollection<long>` / `IEnumerable<long>`) — the full `HashSet<long>` set-algebra surface (`UnionWith` / `IntersectWith` / `ExceptWith` / `SymmetricExceptWith` / `IsSubsetOf` / … / `SetEquals`, plus `CopyTo`) is available with BCL semantics; see [`CeleritySet`](#celeritysett-thasher).

```csharp
public class LongSet<THasher> : ISet<long>, IReadOnlySet<long>
    where THasher : struct, IHashProvider<long>
```

### Constructors

```csharp
public LongSet(
    int capacity = 16,
    float loadFactor = 0.75f)

public LongSet(
    IEnumerable<long> source,
    int capacity = 16,
    float loadFactor = 0.75f)
```

The `IEnumerable<long>` overload copies elements from `source`, following the same `ICollection<T>`-sizing rule as `IntSet`. Duplicate elements (including the out-of-band zero element appearing more than once) are silently deduplicated, matching BCL `HashSet<long>(IEnumerable<long>)` semantics.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentOutOfRangeException` if `loadFactor` is not in the open interval (0, 1) — NaN included.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods

- `void Add(long item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(long item)`
- `bool Contains(long item)`
- `bool Remove(long item)`
- `void Clear()`
- `int EnsureCapacity(int capacity)` / `void TrimExcess()` / `void TrimExcess(int capacity)` — capacity management mirroring BCL `HashSet<T>` (the out-of-band zero element is preserved).
- `int Count { get; }`
- `Enumerator GetEnumerator()` — struct enumerator. The out-of-band zero entry is yielded first when present.

### Zero-element handling

The element `0L` collides with the `EmptySlot` sentinel and is stored out-of-band, same pattern as `LongDictionary`'s zero-key handling.

### Usage example

```csharp
using Celerity.Collections;

var seen = new LongSet();
seen.Add(0L);            // zero is fine
seen.Add(long.MaxValue); // full 64-bit range
Console.WriteLine(seen.Contains(0L));  // True
Console.WriteLine(seen.Count);         // 2

foreach (long n in seen) { /* ... */ }
```

## FrozenCelerityDictionary&lt;TValue&gt;

```csharp
public sealed class FrozenCelerityDictionary<TValue>
    : FrozenCelerityDictionary<TValue, StringFnV1AHasher>
```

A build-once, read-many dictionary for `string` keys, in the spirit of the BCL
`System.Collections.Frozen.FrozenDictionary<TKey, TValue>` but tunable through
Celerity's `IHashProvider<T>`. The convenience type defaults to `StringFnV1AHasher`;
use the [generic overload](#frozenceleritydictionarytvalue-thasher) to supply a
different string hasher.

The dictionary is **immutable**: every key/value pair is supplied at construction and
there are no mutating members. The constructor first searches a small parameter space
(table size × a mixing seed) for a **perfect** — collision-free — placement of the keys.
When one is found, a lookup is a single hash, a single array index, and a single
equality check. That is realistic only for small key sets: near-certain up to about 100
keys, a matter of odds for most counts up to 333, and nil past that (see
[below](#frozenceleritydictionary-perfect-hash-fallback)). Other sets go into a
linear-probing table kept at most half full, where a hit inspects at most about 1.5 slots
on average.

**Against `FrozenDictionary`, it looks most keys up slower, and builds faster mainly for large
key sets.** On the
`FrozenCelerityDictionaryBenchmark` keys (identifier-shaped, about 30 characters; Apple M4,
.NET 10, default job):

| Card | 1,000 keys | 100,000 keys |
|---|---|---|
| Build | 1.76x faster (37 µs vs 65 µs) | 1.76x faster (6.1 ms vs 10.8 ms) |
| Lookup | 5.63x slower | 3.50x slower |
| Span lookup, against `GetAlternateLookup<ReadOnlySpan<char>>()` | 3.39x slower | 2.52x slower |

Both of those builds skip the perfect-hash search. Most smaller sets run it, every count up
to 235 keys and from 257 to 333, and build slower than `FrozenDictionary`'s: up to about 5x
slower from 16 keys up, at most about 45 µs, and 1.8 µs against 0.2 µs for 8 keys (a
Stopwatch loop on the same machine). From 236 to 256 keys no table size is plausible, so the
search is skipped and the build is about 3x faster.

`FrozenDictionary` spends build time finding a short substring that tells the keys apart,
then hashes only that substring on each lookup. This type hashes the whole key with its
hasher on every lookup, so the hasher sets most of the cost; the default
`StringFnV1AHasher` takes one character per step. Pick this type for a hasher you choose
(`<TValue, THasher>`), for a `null` key, to have duplicate keys rejected, or for a cheaper
build of a large key set; for the fastest reads, `FrozenDictionary` is the better choice.
On an Apple M4 the exception was successful lookups of short keys:
`FrozenCelerityDictionary<TValue, StringCityHash64Hasher>` found keys of up to about 16
characters as fast or faster, and this type found 3-character keys faster, but
`FrozenDictionary` still answered misses 1.3–1.6x faster (see the
[measurements by key length](#frozenceleritydictionarytvalue-thasher)).

### Constructors

```csharp
FrozenCelerityDictionary(IEnumerable<KeyValuePair<string, TValue>> source)
```

Freezes the supplied pairs. A single `null` key is allowed and stored out-of-band; the
empty string `""` is an ordinary key.

- Throws `ArgumentNullException` if `source` is `null`.
- Throws `ArgumentException` on a duplicate key (including a duplicate `null` key),
  matching the mutable Celerity dictionaries. BCL `ToFrozenDictionary` differs: it
  keeps the last value for a duplicate key instead of throwing.
- Throws `ArgumentException` if `source` holds `2^30` or more distinct non-`null` keys —
  the frozen table is a power-of-two array and a fallback build needs at least one empty
  slot, so the non-`null` key count must stay below the `2^30` ceiling (`NextPowerOfTwo`
  caps there). In practice this is unreachable (a billion distinct string keys is tens of
  GB); the guard fails fast with a clear error rather than overflowing the build search.

### Properties

| Member | Description |
|---|---|
| `int Count` | Number of pairs, including the out-of-band `null`-key entry if present. |
| `bool IsPerfectlyHashed` | `true` when the build found a collision-free placement, so lookups take the single-probe fast path. `false` means it uses the half-full linear-probing table instead (see below): always past 333 keys. |

### Indexer

```csharp
TValue this[string key] { get; }
```

Get-only. Throws `KeyNotFoundException` if the key is absent.

### Methods

| Member | Description |
|---|---|
| `bool ContainsKey(string key)` | Whether the key is present. |
| `bool TryGetValue(string key, out TValue? value)` | Non-throwing lookup. |
| `bool ContainsValue(TValue? value)` | `O(n)` scan for a value (`EqualityComparer<T>.Default`). |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator; the `null`-key entry (if present) is yielded first. |
| `KeyCollection Keys` / `ValueCollection Values` | Allocation-free struct views. |

Implements `IReadOnlyDictionary<string, TValue?>`.

<a id="frozenceleritydictionary-perfect-hash-fallback"></a>

### The perfect-hash fast path and the fallback

A perfect placement puts every key in its own slot through one seeded mix of its hash
code. For one seed, `n` keys land collision-free in `m` slots with probability at most
`e^(−n(n−1)/2m)` (the birthday bound), so it takes a table that grows with `n²`. The
search tries table sizes from `NextPowerOfTwo(n)` up to eight times that, so the odds
depend on where `n` falls between two powers of two. A perfect placement is near-certain
up to about 100 keys; above that the odds fall toward each power of two and recover just
past it: about 12% at 128 keys but nearly certain at 129, 85% at 150, 2% at 200 and 13% at
257. From 236 to 256 keys, and past 333, no seed has a realistic chance, and the build
skips the search. A
perfect placement is also impossible
when two distinct keys collide on the chosen hasher's raw 32-bit hash code — for example
`"A"` and `"Ł"` under the low-byte `StringFnV1AHasher`, which returns the same code for
both — because every seed maps them alike.

Otherwise the build uses an open-addressed linear-probing table at most half full
(`IsPerfectlyHashed` is then `false`), where a hit inspects at most about 1.5 slots on
average and a miss at most about 2.5. **Lookups are always correct either way**: the
equality check
tells colliding keys apart. A full-width or strong hasher (`StringFnV1AFullHasher`,
`StringMurmur3Hasher`, …) restores the perfect fast path only for a small key set that
the default collides; for a large set, `IsPerfectlyHashed` is `false` whatever the hasher.

### Null-key handling

The `null` key is stored out-of-band — the hasher is never invoked with `null`, so it
never collides with the empty-slot sentinel. `ContainsKey(null)`, `this[null]`, and
`TryGetValue(null, out _)` all work; an absent `null` key misses like any other.

### Usage example

```csharp
using Celerity.Collections;

var routes = new FrozenCelerityDictionary<int>(new[]
{
    new KeyValuePair<string, int>("/",        0),
    new KeyValuePair<string, int>("/health",  1),
    new KeyValuePair<string, int>("/metrics", 2),
});

Console.WriteLine(routes.IsPerfectlyHashed);   // True (three keys: single-probe lookups)
Console.WriteLine(routes["/health"]);          // 1
Console.WriteLine(routes.ContainsKey("/nope")); // False

foreach (var kvp in routes) { /* ... */ }
```

## FrozenCelerityDictionary&lt;TValue, THasher&gt;

```csharp
public class FrozenCelerityDictionary<TValue, THasher>
    : IReadOnlyDictionary<string, TValue?>
    where THasher : struct, IHashProvider<string>
```

The hasher-parameterized base type of
[`FrozenCelerityDictionary<TValue>`](#frozenceleritydictionarytvalue). Identical API and
semantics; the only difference is that you choose the string hasher used to build and
probe the frozen table. Every lookup hashes the whole key with it, so the hasher is the
main lever on lookup speed, and which hasher is fastest depends on how long the keys are
and on the CPU. The default `StringFnV1AHasher` folds the low byte of one character per
step, so its cost grows with every character, while the block hashers read the key four or
eight bytes at a time: `StringXxHash32Hasher` takes two characters per step, in four lanes
from eight characters up. Nanoseconds per successful lookup over 1,000 random ASCII keys,
probing with the stored strings themselves (Apple M4, .NET 10; a Stopwatch loop that
interleaves the four; each cell is the median of three runs, each run in its own process):

| Keys | `FrozenDictionary` | `StringFnV1AHasher` (default) | `StringXxHash32Hasher` | `StringCityHash64Hasher` |
|---|---|---|---|---|
| 3 characters | 3.6 | 2.5 | 3.6 | 2.7 |
| 8 characters | 3.6 | 5.0 | 4.2 | 3.0 |
| 16 characters | 3.8 | 12.0 | 5.8 | 3.7 |
| 32 characters | 3.8 | 21.8 | 9.2 | 6.1 |
| 48 characters | 3.9 | 33.5 | 13.2 | 13.7 |
| 64 characters | 3.9 | 46.4 | 17.2 | 13.9 |
| 5–10 characters | 4.1 | 4.2 | 4.3 | 3.0 |
| 8–24 characters | 4.0 | 6.7 | 6.0 | 4.4 |
| 20–40 characters | 3.9 | 16.9 | 8.9 | 8.4 |
| 16–48 characters | 4.0 | 17.0 | 9.3 | 10.1 |

On this machine `StringCityHash64Hasher` was the fastest hasher on keys of about 6 to 32
characters and on every mixed-length set up to 32, and found keys of up to about 16
characters as fast as `FrozenDictionary` or faster; misses, not in the table, took 1.3–1.6x
longer than `FrozenDictionary`'s at those lengths. Past 32 characters it and
`StringXxHash32Hasher` traded the lead, and on 3-character keys it was usually within 10% of
the default while `StringXxHash32Hasher` trailed both by 1.2–1.5x. Other CPUs can rank the
hashers differently, so time your own keys before you switch. Pick a full-width hasher
(`StringFnV1AFullHasher`) for keys with non-ASCII content, or a strong hasher
(`StringMurmur3Hasher`, `StringXxHash3Hasher`) when you want the perfect fast path for a
small key set a cheaper hasher would collide.

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var byName = new FrozenCelerityDictionary<int, StringMurmur3Hasher>(new[]
{
    new KeyValuePair<string, int>("alice", 1),
    new KeyValuePair<string, int>("bob",   2),
});
Console.WriteLine(byName["alice"]); // 1
```

Both the convenience type and this one also carry `TryGetValue(ReadOnlySpan<char>, out TValue?)` and `ContainsKey(ReadOnlySpan<char>)` — see [span-keyed lookups](#span-keyed-lookups).

## FrozenCeleritySet

```csharp
public sealed class FrozenCeleritySet : FrozenCeleritySet<StringFnV1AHasher>
```

A build-once, read-many set of `string` elements — the set counterpart of
[`FrozenCelerityDictionary`](#frozenceleritydictionarytvalue), in the spirit of the
BCL `System.Collections.Frozen.FrozenSet<T>` but tunable through Celerity's
`IHashProvider<T>`. The convenience type defaults to `StringFnV1AHasher`; use the
[generic overload](#frozenceleritysetthasher) to supply a different string hasher.

The set is **immutable**: every element is supplied at construction and there are no
mutating members. It shares `FrozenCelerityDictionary`'s layout: a **perfect** —
collision-free — placement for small sets (near-certain up to about 100 elements, a
matter of odds for most counts up to 333), where a membership test is a single hash, a
single array index
and a single equality check, and otherwise a linear-probing table at most half full.
On the benchmark's ~30-character elements it answers `Contains` 4.1–6.1x slower than
`FrozenSet<string>` at 1,000 to 100,000 elements, for the
[same reason](#frozenceleritydictionarytvalue): it hashes the whole element. It builds
1.75–1.86x faster at those sizes, and slower for most sets below 334
elements, where it runs the perfect-hash search: up to about 5x slower from 16 elements up,
and more for a handful (2.0 µs against 0.14 µs at 8).

### Constructors

```csharp
FrozenCeleritySet(IEnumerable<string> source)
```

Freezes the supplied elements. A single `null` element is allowed and stored
out-of-band; the empty string `""` is an ordinary element.

- Throws `ArgumentNullException` if `source` is `null`.
- Duplicate elements (including a duplicate `null`) are **silently deduplicated** —
  the defining property of a set, matching BCL `FrozenSet` and the mutable
  `CeleritySet`. (This is the one contract difference from `FrozenCelerityDictionary`,
  which *rejects* duplicate keys.)
- Throws `ArgumentException` if `source` holds `2^30` or more distinct non-`null`
  elements (the same power-of-two-table ceiling as `FrozenCelerityDictionary`;
  unreachable in practice, guarded for robustness).

### Properties

| Member | Description |
|---|---|
| `int Count` | Number of elements, including the out-of-band `null` element if present. |
| `bool IsPerfectlyHashed` | `true` when the build found a collision-free placement, so membership tests take the single-probe fast path. `false` means it uses the half-full linear-probing table instead (see below): always past 333 elements. |

### Methods

| Member | Description |
|---|---|
| `bool Contains(string item)` | Whether the element is present. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator; the `null` element (if present) is yielded first. |

Implements `IReadOnlySet<string>`, so the set-algebra members
`SetEquals`, `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`,
and `Overlaps` are all available (each throws `ArgumentNullException` on a `null`
`other`). `IsSupersetOf` and `Overlaps` stream `other` against `Contains` and may stop early.
`IsSubsetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, and `SetEquals` materialize its distinct
elements once into an ordinal `HashSet<string>`, including for empty and same-instance inputs.
Streaming does not copy `other`, but obtaining its enumerator can still allocate.

### The perfect-hash fast path and the fallback

The same as [`FrozenCelerityDictionary`'s](#frozenceleritydictionary-perfect-hash-fallback):
a perfect placement is near-certain up to about 100 elements and a matter of odds for
most counts up to 333; the build skips the search from 236 to 256 elements and past 333.
Two distinct elements that collide on the
hasher's raw 32-bit code (`"A"` and `"Ł"` under the low-byte `StringFnV1AHasher`) rule it
out at any size. Otherwise the build uses an open-addressed linear-probing table at most half
full (`IsPerfectlyHashed` is then `false`). **Membership tests are always correct either
way**: the equality check tells colliding elements apart.

### Null-element handling

The `null` element is stored out-of-band — the hasher is never invoked with `null`, so
it never collides with the empty-slot sentinel. `Contains(null)` works, and an absent
`null` element misses like any other.

### Usage example

```csharp
using Celerity.Collections;

var reserved = new FrozenCeleritySet(new[]
{
    "select", "from", "where", "join", "group", "order",
});

Console.WriteLine(reserved.IsPerfectlyHashed);     // True (six elements: single-probe membership)
Console.WriteLine(reserved.Contains("join"));      // True
Console.WriteLine(reserved.Contains("celerity"));  // False
Console.WriteLine(reserved.IsSupersetOf(new[] { "from", "where" })); // True

foreach (var keyword in reserved) { /* ... */ }
```

## FrozenCeleritySet&lt;THasher&gt;

```csharp
public class FrozenCeleritySet<THasher>
    : IReadOnlySet<string>
    where THasher : struct, IHashProvider<string>
```

The hasher-parameterized base type of [`FrozenCeleritySet`](#frozencelerityset).
Identical API and semantics; the only difference is that you choose the string hasher
used to build and probe the frozen table. As for the dictionary, every membership test
hashes the whole element, so the hasher is the main lever on its speed, and the
[dictionary's measurements by key length](#frozenceleritydictionarytvalue-thasher) apply:
there, on an Apple M4, `StringCityHash64Hasher` was the fastest hasher on keys of about 6 to
32 characters and on every mixed-length set up to 32, and `StringXxHash32Hasher` trailed the
default 1.2–1.5x on 3-character keys. Pick a full-width hasher (`StringFnV1AFullHasher`) for
elements with non-ASCII content, or a strong hasher (`StringMurmur3Hasher`,
`StringXxHash3Hasher`) when you want the perfect fast path for a small set a cheaper hasher
would collide.

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var tags = new FrozenCeleritySet<StringMurmur3Hasher>(new[] { "alice", "bob" });
Console.WriteLine(tags.Contains("alice")); // True
```

Both the convenience type and this one also carry `Contains(ReadOnlySpan<char>)` — see [span-keyed lookups](#span-keyed-lookups).

## CelerityMultiMap&lt;TKey, TValue, THasher&gt;

```csharp
public class CelerityMultiMap<TKey, TValue, THasher>
    : ILookup<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

A **multi-map** (a.k.a. multi-dictionary or one-to-many map): each key maps to an
ordered *group* of values rather than a single value. It is the one-to-many
counterpart to [`CelerityDictionary`](#celeritydictionarytkey-tvalue-thasher) and
shares its storage — keys live in the same open-addressed, linear-probing table,
with the same struct-hasher constraint so the JIT devirtualizes and inlines the
key hash. Alongside each key slot is a value group (a `List<TValue?>` of the values
added under that key, in insertion order).

`Add` **always appends**: adding the same key twice groups the values rather than
rejecting the second add, and adding the same value twice under one key keeps both
copies. This is what you reach for when modelling one-to-many relationships — event
handlers per event, members per group, postings per term.

Reads are allocation-free: the indexer and `TryGetValues` hand back a lightweight
`ValueGroup` struct view over the live backing list, and the enumerator yields
struct `Grouping` values. The map is **not** allocation-free on the write path —
each *distinct* key allocates one backing list — which is inherent to storing a
group per key.

The map implements `ILookup<TKey, TValue?>`, so it flows through LINQ and any
consumer that accepts an `ILookup`. The indexer returns an **empty group for an
absent key** (matching `ILookup` semantics) rather than throwing.

### Constructors

```csharp
CelerityMultiMap(int capacity = 16, float loadFactor = 0.75f)
CelerityMultiMap(IEnumerable<KeyValuePair<TKey, TValue>> source,
                 int capacity = 16, float loadFactor = 0.75f)
```

- `capacity` is the initial *key* capacity, rounded up to the next power of two.
- Throws `ArgumentOutOfRangeException` for a negative `capacity` or a `loadFactor`
  outside the open interval `(0, 1)`.
- The `source` constructor groups pairs by key in source order; unlike a
  dictionary, **duplicate keys are not an error** — they are grouped. Throws
  `ArgumentNullException` if `source` is `null`.

### Properties

| Member | Description |
|---|---|
| `int Count` | Number of **distinct keys** (i.e. value groups), including the out-of-band default-key group if present. |
| `int ValueCount` | Total number of values across all keys (a key with `n` values, counting duplicates, contributes `n`). |

### Indexer

```csharp
ValueGroup this[TKey key] { get; }
```

Get-only. Returns a `ValueGroup` view over the values added under `key`, in
insertion order; returns an **empty group** if the key is absent (no throw).

### Methods

| Member | Description |
|---|---|
| `void Add(TKey key, TValue value)` | Append a value to the key's group, creating the group if absent. Always succeeds. |
| `void AddRange(TKey key, IEnumerable<TValue> values)` | Append all `values` to the key's group. Throws `ArgumentNullException` if `values` is `null`, and `InvalidOperationException` if `values` is a non-empty live view of this map (e.g. `map[key]` for a present key; an empty view adds nothing and does not throw); values appended before a throw stay in the map. |
| `bool Remove(TKey key, TValue? value)` | Remove a single occurrence of `value` (first match, by `EqualityComparer<T>.Default`) from the key's group. If that empties the group, the key is removed. Returns `false` if the key or value is absent. |
| `bool RemoveAll(TKey key)` | Remove the key and **all** of its values. Returns `false` if the key is absent. |
| `bool ContainsKey(TKey key)` | Whether the key has at least one value. |
| `bool Contains(TKey key, TValue? value)` | Whether `key` is present and its group contains `value`. |
| `bool ContainsValue(TValue? value)` | `O(ValueCount)` scan for a value under any key (`EqualityComparer<T>.Default`). |
| `int CountValues(TKey key)` | Number of values for the key, or `0` if absent. |
| `bool TryGetValues(TKey key, out ValueGroup values)` | Non-throwing group lookup. |
| `void Clear()` | Remove all keys and values; key capacity is preserved. |
| `int EnsureCapacity(int capacity)` | Pre-grow the **key** table to hold at least `capacity` distinct keys without resizing, returning the resulting key capacity. Only the key table is affected; value groups are untouched. Throws `ArgumentOutOfRangeException` on a negative capacity, or one more than the largest table (2³⁰ slots) can hold at the map's load factor. |
| `void TrimExcess()` / `void TrimExcess(int capacity)` | Rehash the key table down to the smallest size that still holds the current distinct-key `Count` (or `capacity`). The out-of-band default-key group and the per-key value groups are preserved. `TrimExcess(capacity)` throws if `capacity < Count`, or if `capacity` is more than the largest table can hold, as `EnsureCapacity` does. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator yielding one `Grouping` per distinct key; the default-key group (if present) is yielded first. |
| `KeyCollection Keys` | Allocation-free struct view over the distinct keys. |

Implements `ILookup<TKey, TValue?>`: `Count` (distinct keys), `Contains(key)`,
the `IEnumerable<TValue?> this[key]` indexer (empty for an absent key), and
enumeration as `IGrouping<TKey, TValue?>`.

### Nested view types

- **`ValueGroup`** — a read-only struct view over one key's values. Implements
  `IReadOnlyList<TValue?>` (so `Count`, `this[int]`, and allocation-free `foreach`).
  It is live: it always reads the key's current values, so a view held across
  `RemoveAll`, `Clear`, or a `Remove` that empties the group is empty, and it picks up
  values added under the key later — including a key that was absent when the view was
  obtained. A view read after any map mutation re-probes the key on each access, so
  take a fresh one on a hot path. Its enumerator, though, fails fast: any
  modification of the map after the enumerator was created — under this key or any
  other, including `RemoveAll` and `Clear` — makes `MoveNext` / `Reset` throw
  `InvalidOperationException`, exactly as it does for the map's own enumerator. This is
  stricter than `Dictionary`'s views, which survive `Remove` and `Clear`. The check
  starts when the view is enumerated, not when it is obtained.
- **`Grouping`** — a key together with its `ValueGroup`, yielded by the map's
  enumerator. Implements `IGrouping<TKey, TValue?>`, so `foreach (var g in map)`
  gives `g.Key` and `foreach (var v in g)` over the values. Enumerating its values
  fails fast on a map modification exactly as `ValueGroup` does.

### Default-key handling

`default(TKey)` (`null` for reference types, `0` for `int`, `Guid.Empty`, …)
collides with the empty-slot sentinel used during probing, so its value group is
stored **out-of-band** — the hasher is never invoked with the default key, so it
never collides with the sentinel. The default key behaves as an ordinary key for
`Add`, `Remove`, `RemoveAll`, the indexer, enumeration (yielded first), and `Keys`.

### Usage example

```csharp
using System.Linq;
using Celerity.Collections;
using Celerity.Hashing;

// Subscribers per topic.
var subs = new CelerityMultiMap<string, string, StringFnV1AHasher>();
subs.Add("orders",   "billing");
subs.Add("orders",   "fulfilment");
subs.Add("shipments","tracking");

Console.WriteLine(subs.Count);                 // 2 distinct keys
Console.WriteLine(subs.ValueCount);            // 3 values
Console.WriteLine(subs["orders"].Count);       // 2
foreach (string handler in subs["orders"]) { /* billing, fulfilment */ }

subs.Remove("orders", "billing");              // drop one handler
subs.RemoveAll("shipments");                   // drop a whole topic

// Flows through LINQ as an ILookup<,>.
ILookup<string, string> lookup = subs;
var counts = lookup.ToDictionary(g => g.Key, g => g.Count());
```

## CelerityMultiSet&lt;T, THasher&gt;

```csharp
public class CelerityMultiSet<T, THasher>
    : IEnumerable<KeyValuePair<T, int>>
    where THasher : struct, IHashProvider<T>
```

A **counting multiset** (a.k.a. *bag* or *counter*): each distinct element maps to
its occurrence *count* (multiplicity) rather than being simply present or absent. It
is the natural sibling of [`CelerityMultiMap`](#celeritymultimaptkey-tvalue-thasher)
— where the multi-map maps one key to many values, the multiset maps one element to
a count — and shares the same open-addressed, linear-probing table and struct-hasher
constraint as [`CelerityDictionary`](#celeritydictionarytkey-tvalue-thasher).
Alongside each element slot is its multiplicity (a strictly positive `int`; an
element whose count would drop to zero is removed).

The headline workload is **frequency / histogram counting**. The idiomatic BCL
approach is `Dictionary<T,int>` with `d[x] = d.GetValueOrDefault(x) + 1`, which
performs *two* hash probes per item (one to read, one to write); `Add` does it in a
*single* probe-and-increment and runs the element hash through the devirtualized
struct hasher, so it also holds up on clustered / adversarial key shapes. The BCL
has no multiset / `Counter` type at all.

`Count` is the number of **distinct elements** (the number of entries you
enumerate); `TotalCount` is the sum of all multiplicities — mirroring
`CelerityMultiMap`'s `Count` / `ValueCount` split.

### Constructors

```csharp
CelerityMultiSet(int capacity = 16, float loadFactor = 0.75f)
CelerityMultiSet(IEnumerable<T> source, int capacity = 16, float loadFactor = 0.75f)
```

- `capacity` is the initial *distinct-element* capacity, rounded up to the next
  power of two.
- Throws `ArgumentOutOfRangeException` for a negative `capacity` or a `loadFactor`
  outside the open interval `(0, 1)`.
- The `source` constructor **counts occurrences**: each occurrence of an element
  increments its multiplicity, so a source with duplicate elements yields counts
  greater than one (it does **not** deduplicate). Throws `ArgumentNullException` if
  `source` is `null`.

### Properties

| Member | Description |
|---|---|
| `int Count` | Number of **distinct elements**, including the out-of-band default element if present. |
| `long TotalCount` | Sum of every element's multiplicity (an element added `n` times contributes `n`). |

### Indexer

```csharp
int this[T element] { get; set; }
```

Get returns the element's multiplicity (`0` if absent). Set is equivalent to
`SetCount(element, value)` — a value of `0` removes the element; a negative value
throws `ArgumentOutOfRangeException`.

### Methods

| Member | Description |
|---|---|
| `void Add(T element)` | Increment the element's multiplicity by one (creating it with count one if absent). Throws `OverflowException` if the count would exceed `int.MaxValue`. |
| `void Add(T element, int count)` | Add `count` occurrences. A `count` of `0` is a no-op (the element is not registered); a negative `count` throws `ArgumentOutOfRangeException`. |
| `bool Remove(T element)` | Remove one occurrence (decrement). If that empties the element, it is removed. Returns `false` if the element is absent. |
| `bool RemoveAll(T element)` | Remove the element entirely, discarding all occurrences. Returns `false` if the element is absent. |
| `int SetCount(T element, int count)` | Set the exact multiplicity (`0` removes; positive creates/overwrites), returning the **previous** count. Negative `count` throws. |
| `int GetCount(T element)` | The element's multiplicity, or `0` if absent (same as the indexer get). |
| `bool Contains(T element)` | Whether the element has a multiplicity of at least one. |
| `void Clear()` | Remove all elements; element capacity is preserved. |
| `int EnsureCapacity(int capacity)` | Pre-grow the element table to hold at least `capacity` distinct elements without resizing, returning the resulting capacity. Throws `ArgumentOutOfRangeException` on a negative capacity, or one more than the largest table (2³⁰ slots) can hold at the multiset's load factor. |
| `void TrimExcess()` / `void TrimExcess(int capacity)` | Rehash the element table down to the smallest size that still holds the current distinct-element `Count` (or `capacity`). The out-of-band default element and every multiplicity are preserved. `TrimExcess(capacity)` throws if `capacity < Count`, or if `capacity` is more than the largest table can hold, as `EnsureCapacity` does. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator yielding one `KeyValuePair<T,int>` (element → count) per distinct element; the default element (if present) is yielded first. |
| `ElementCollection Elements` | Allocation-free struct view over the distinct elements (each yielded once, regardless of multiplicity). |

### Default-element handling

`default(T)` (`null` for reference types, `0` for `int`, `Guid.Empty`, …) collides
with the empty-slot sentinel used during probing, so its count is stored
**out-of-band** — the hasher is never invoked with the default element, so it never
collides with the sentinel. The default element behaves as an ordinary element for
`Add`, `Remove`, `RemoveAll`, `SetCount`, the indexer, enumeration (yielded first),
and `Elements`.

### Usage example

```csharp
using System.Linq;
using Celerity.Collections;
using Celerity.Hashing;

// Word-frequency histogram.
var counts = new CelerityMultiSet<string, StringFnV1AHasher>();
foreach (string word in "the cat sat on the mat the".Split(' '))
    counts.Add(word);

Console.WriteLine(counts.Count);        // 5 distinct words
Console.WriteLine(counts.TotalCount);   // 7 total occurrences
Console.WriteLine(counts["the"]);       // 3

counts.Remove("the");                   // 2 left
counts.SetCount("cat", 0);              // remove "cat" entirely
counts["dog"] = 4;                      // set an exact multiplicity

// Enumerate (element, count) pairs, e.g. the top entry.
var top = counts.OrderByDescending(p => p.Value).First();
Console.WriteLine($"{top.Key}: {top.Value}");

// Count straight from a sequence.
var fromSeq = new CelerityMultiSet<int, Int32WangNaiveHasher>(new[] { 1, 1, 2, 3, 3, 3 });
Console.WriteLine(fromSeq[3]);          // 3
```

## SmallDictionary&lt;TKey, TValue&gt;

```csharp
public class SmallDictionary<TKey, TValue>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
```

A dictionary tuned for the **very-small** case (`n <= ~16`), where a linear scan
over a flat backing array beats a probe-based hash table. This is the shape you
hit constantly in compilers and IL emitters (per-scope symbol tables), AST
attribute bags, and per-request maps — most instances stay tiny, and for a tiny
`n` the cost of computing a hash, masking it, and chasing a probe chain is pure
overhead next to a cache-friendly scan of a handful of keys.

Unlike the hash-table dictionaries, `SmallDictionary` stores entries in
insertion-dense parallel arrays and answers every query with a linear scan using
`EqualityComparer<TKey>.Default`. There is **no hasher** (and so no `THasher` type
parameter): you do not pick a hash function, because it never hashes. The
trade-offs that follow directly from that:

- Lookups, `Add`/`TryAdd` (duplicate detection), `ContainsKey`, and `Remove` are
  `O(n)` rather than `O(1)`. The type is built for small `n` and **degrades for
  large key sets** — keep it to the small-`n` workloads it is designed for. It does
  *not* auto-promote to a hash table; it simply grows its arrays and keeps scanning.
- Because nothing is hashed, there is **no empty-slot sentinel** and therefore no
  special-casing of `default(TKey)`. A `0`, `null`, or `Guid.Empty` key is stored
  inline like any other — a small simplification over the hash-table dictionaries,
  which keep the default key out-of-band.
- `Remove` moves the last entry into the vacated slot (an `O(1)` swap once the key
  is found), so the relative order of the surviving entries is not preserved.
  Enumeration order is unspecified in general.

It implements both [`IDictionary<TKey, TValue?>`](#idictionarytkey-tvalue) and
`IReadOnlyDictionary<TKey, TValue?>`, ships allocation-free struct `Keys` / `Values`
views (read-only `ICollection<T>`s through the interface) and a struct enumerator, and
accepts an `IEnumerable<KeyValuePair<TKey, TValue>>` source at construction — the same
surface as the other Celerity dictionaries.

### Constructors

```csharp
SmallDictionary(int capacity = 4)
SmallDictionary(IEnumerable<KeyValuePair<TKey, TValue>> source, int capacity = 4)
```

- `capacity` is the number of entries the backing arrays are sized for up front.
  Unlike the hash-table dictionaries it is used **verbatim** (it is not rounded to
  a power of two), since there is no probe mask. `0` defers allocation until the
  first insert.
- Throws `ArgumentOutOfRangeException` for a negative `capacity`. There is **no
  `loadFactor`** parameter.
- The `source` constructor copies pairs in order and throws `ArgumentException` on
  a duplicate key (matching the other dictionaries), and `ArgumentNullException` if
  `source` is `null` (the null check beats the capacity validation).

### Properties

| Member | Description |
|---|---|
| `int Count` | Number of key/value pairs. |

### Indexer

```csharp
TValue this[TKey key] { get; set; }
```

Get throws `KeyNotFoundException` if the key is absent. Set overwrites an existing
key or appends a new one; a pure overwrite never grows the backing arrays.

### Methods

| Member | Description |
|---|---|
| `bool ContainsKey(TKey key)` | `O(n)` scan for the key. |
| `bool ContainsValue(TValue? value)` | `O(n)` scan for the value (`EqualityComparer<T>.Default`). |
| `bool TryGetValue(TKey key, out TValue? value)` | Non-throwing lookup. |
| `void Add(TKey key, TValue value)` | Add a new pair; throws `ArgumentException` if the key exists. |
| `bool TryAdd(TKey key, TValue value)` | Add a new pair; returns `false` (no change) if the key exists. |
| `bool Remove(TKey key)` | Remove by key; returns `false` if absent. |
| `bool Remove(TKey key, out TValue? value)` | Remove by key, capturing the removed value. |
| `void Clear()` | Remove all entries; capacity is preserved. |
| `int EnsureCapacity(int capacity)` | Grow the backing arrays to hold at least `capacity` entries, returning the resulting array length. Like the constructor, the length is **verbatim** (not rounded to a power of two), since there is no probe mask. Throws `ArgumentOutOfRangeException` on a negative capacity. |
| `void TrimExcess()` / `void TrimExcess(int capacity)` | Shrink the backing arrays to exactly the current `Count` (or `capacity`), reclaiming memory. `TrimExcess(capacity)` throws if `capacity < Count`. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator over the pairs. |
| `KeyCollection Keys` / `ValueCollection Values` | Allocation-free struct views. |

### Default-key handling

A `0`, `null`, or `Guid.Empty` key is an ordinary inline entry — store it, look it
up, and remove it exactly like any other key. There is no out-of-band slot.

### Usage example

```csharp
using Celerity.Collections;

// A tiny per-scope symbol table — almost always a handful of entries.
var scope = new SmallDictionary<string, int>();
scope["x"] = 1;
scope["y"] = 2;
scope.TryAdd("x", 99);            // false — already present, unchanged

Console.WriteLine(scope["x"]);    // 1
Console.WriteLine(scope.Count);   // 2

if (scope.TryGetValue("y", out int y)) { /* y == 2 */ }

scope.Remove("x");                // O(1) swap-removal after the scan
foreach (var kvp in scope) { /* ("y", 2) */ }
```

---

## SmallSet&lt;T&gt;

```csharp
public class SmallSet<T> : ISet<T>, IReadOnlySet<T>
```

The set counterpart to `SmallDictionary`, tuned for the **very-small** case
(`n <= ~16`), where a linear scan over a flat backing array beats a probe-based
hash table. This is the shape you hit constantly for per-scope "seen" sets, small
membership guards, and deduplicating a handful of items — most instances stay tiny,
and for a tiny `n` the cost of computing a hash, masking it, and chasing a probe
chain is pure overhead next to a cache-friendly scan of a handful of elements.

Unlike the hash-table sets, `SmallSet` stores elements in an insertion-dense flat
array and answers every query with a linear scan using `EqualityComparer<T>.Default`.
There is **no hasher** (and so no `THasher` type parameter): you do not pick a hash
function, because it never hashes. The trade-offs that follow directly from that:

- `Contains`, `Add`/`TryAdd` (duplicate detection), and `Remove` are `O(n)` rather
  than `O(1)`. The type is built for small `n` and **degrades for large sets** — keep
  it to the small-`n` workloads it is designed for. It does *not* auto-promote to a
  hash table; it simply grows its array and keeps scanning.
- Because nothing is hashed, there is **no empty-slot sentinel** and therefore no
  special-casing of `default(T)`. A `0`, `null`, or `Guid.Empty` element is stored
  inline like any other — a small simplification over the hash-table sets, which keep
  the default element out-of-band.
- `Remove` moves the last element into the vacated slot (an `O(1)` swap once the
  element is found), so the relative order of the surviving elements is not
  preserved. Enumeration order is unspecified in general.

It implements `ISet<T>` and `IReadOnlySet<T>` (and therefore `ICollection<T>` / `IEnumerable<T>`), ships an
allocation-free struct enumerator, and accepts an `IEnumerable<T>` source at
construction — the same surface as the other Celerity sets.

### Constructors

```csharp
SmallSet(int capacity = 4)
SmallSet(IEnumerable<T> source, int capacity = 4)
```

- `capacity` is the number of elements the backing array is sized for up front.
  Unlike the hash-table sets it is used **verbatim** (it is not rounded to a power of
  two), since there is no probe mask. `0` defers allocation until the first insert.
- Throws `ArgumentOutOfRangeException` for a negative `capacity`. There is **no
  `loadFactor`** parameter.
- The `source` constructor silently deduplicates (matching BCL `HashSet<T>(IEnumerable<T>)`
  semantics — sets have no duplicate-element contract), and throws
  `ArgumentNullException` if `source` is `null` (the null check beats the capacity
  validation).

### Methods

- `void Add(T item)` — throws `ArgumentException` on duplicate.
- `bool TryAdd(T item)` — `true` on success, `false` if already present.
- `bool Contains(T item)` — `O(n)` scan.
- `bool Remove(T item)` — `O(1)` swap-removal after the scan.
- `void Clear()` — capacity preserved.
- `int EnsureCapacity(int capacity)` — grow the backing array to hold at least
  `capacity` elements, returning the resulting array length. Like the constructor,
  the length is **verbatim** (not rounded to a power of two). Throws
  `ArgumentOutOfRangeException` on a negative capacity.
- `void TrimExcess()` / `void TrimExcess(int capacity)` — shrink the backing array to
  exactly the current `Count` (or `capacity`), reclaiming memory. `TrimExcess(capacity)`
  throws if `capacity < Count`.
- `int Count { get; }`
- `Enumerator GetEnumerator()` — allocation-free struct enumerator.
- `void CopyTo(T[] array, int arrayIndex)` — copies every element into `array`, under
  [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<T>` and `IReadOnlySet<T>`)

The full BCL `HashSet<T>` set-algebra surface is available and follows `HashSet<T>`
semantics (duplicate-tolerant `other`, self-aliasing `other == this`). One exception: `ExceptWith` over a lazy view of the same set throws, as described under
[`CeleritySet`](#celeritysett-thasher).

- **Mutating:** `void UnionWith(IEnumerable<T> other)`, `void IntersectWith(IEnumerable<T> other)`, `void ExceptWith(IEnumerable<T> other)`, `void SymmetricExceptWith(IEnumerable<T> other)`.
- **Query:** `bool IsSubsetOf(...)`, `bool IsProperSubsetOf(...)`, `bool IsSupersetOf(...)`, `bool IsProperSupersetOf(...)`, `bool Overlaps(...)`, `bool SetEquals(...)`.

Each throws `ArgumentNullException` when `other` is `null`. As with the hash-table
sets, `ISet<T>.Add(T)` returns `bool` (equivalent to `TryAdd`), the concrete
`public void Add(T)` keeps its throw-on-duplicate behaviour, and `ICollection<T>.Add(T)`
ignores duplicates.

### Default-element handling

A `0`, `null`, or `Guid.Empty` element is an ordinary inline entry — add it, test it,
and remove it exactly like any other element. There is no out-of-band slot.

### Usage example

```csharp
using Celerity.Collections;

// A tiny per-scope "already seen" set — almost always a handful of elements.
var seen = new SmallSet<string>();
seen.Add("x");
seen.Add("y");
Console.WriteLine(seen.TryAdd("x")); // False — already present, unchanged
Console.WriteLine(seen.Contains("y")); // True
Console.WriteLine(seen.Count); // 2

seen.Remove("x"); // O(1) swap-removal after the scan
foreach (var item in seen) { /* "y" */ }
```

---

## EnumSet&lt;TEnum&gt;

```csharp
public class EnumSet<TEnum> : ISet<TEnum>, IReadOnlySet<TEnum>
    where TEnum : struct, Enum
```

A set specialized for **enum element types**, backed by a dense bit vector indexed on
the enum's underlying integer value — the .NET analogue of Java's
`java.util.EnumSet`. Where `HashSet<TEnum>` hashes and boxes each element through
`EqualityComparer<TEnum>` and stores an open-addressed table, `EnumSet` stores **one
bit per possible element**:

- `Add` / `Contains` / `Remove` are a shift, a mask, and a single-`ulong` bit
  operation — no hash, no probe chain, no per-element allocation.
- Set algebra against another `EnumSet<TEnum>` is `O(words)` word-wise `OR` / `AND` /
  `AND-NOT` / `XOR` over a handful of `ulong`s (usually just **one**), versus
  `HashSet<T>`'s element-by-element rehash-and-probe.
- Enumeration is **deterministic and ascending by underlying value** (the bit vector
  is walked low bit first) — a bonus over the hash-table sets' unspecified order.

This is the classic bit-flags-set win, made type-safe and generic.

### Supported enums

The backing store is sized once from the enum's **maximum defined underlying value**,
so `EnumSet` supports enums whose members are **small, non-negative integers** — the
default `0, 1, 2, …` declaration, which covers the overwhelming majority of enums.

- An enum that declares a **negative** member throws `NotSupportedException` from the
  constructor (a bit vector cannot be indexed by a negative value).
- An enum whose **maximum value exceeds `65535`** — a sparse or `[Flags]`
  power-of-two enum, for which a dense bit vector would waste enormous memory — also
  throws `NotSupportedException`. Use `CeleritySet<TEnum, THasher>` for those.
- A runtime value **outside the supported range** (an out-of-range cast such as
  `(MyEnum)9999`) is rejected by `Add` / `TryAdd` with `ArgumentOutOfRangeException`,
  and reported as absent by `Contains` / `Remove`.

### Constructors

```csharp
EnumSet()
EnumSet(IEnumerable<TEnum> source)
```

- The parameterless constructor creates an empty set. There is **no capacity or
  `loadFactor` parameter** — the storage size is fixed by the enum, not by the element
  count.
- The `source` constructor silently deduplicates (matching BCL
  `HashSet<T>(IEnumerable<T>)` semantics) and throws `ArgumentNullException` if
  `source` is `null`. Copying from another `EnumSet<TEnum>` copies the bit vector
  wholesale.
- Both throw `NotSupportedException` if `TEnum` is unsupported (see above).

### Static factory

```csharp
static EnumSet<TEnum> All()
```

Returns a set containing **every declared constant** of `TEnum` — the full universe of
the enum (exactly the declared members, not every bit position).

### Methods

- `void Add(TEnum item)` — throws `ArgumentException` on duplicate,
  `ArgumentOutOfRangeException` for an out-of-range value.
- `bool TryAdd(TEnum item)` — `true` on success, `false` if already present; throws
  `ArgumentOutOfRangeException` for an out-of-range value.
- `bool Contains(TEnum item)` — single bit test.
- `bool Remove(TEnum item)` — single bit clear.
- `void Clear()`
- `int Count { get; }`
- `Enumerator GetEnumerator()` — allocation-free struct enumerator, ascending order.
- `void CopyTo(TEnum[] array, int arrayIndex)` — copies in ascending order, under
  [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<TEnum>` and `IReadOnlySet<TEnum>`)

The full BCL `HashSet<T>` set-algebra surface is available with `HashSet<T>` semantics.
One exception: `ExceptWith` over a lazy view of the same set throws, as described under
[`CeleritySet`](#celeritysett-thasher).
When the operand is another `EnumSet<TEnum>`, each operation runs as word-wise bitwise
work; for a general `IEnumerable<TEnum>` it falls back to the shared element-by-element
path.

- **Mutating:** `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`.
- **Query:** `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`,
  `Overlaps`, `SetEquals`.

Each throws `ArgumentNullException` when `other` is `null`. As with the hash-table
sets, `ISet<TEnum>.Add` returns `bool` (equivalent to `TryAdd`), the concrete
`public void Add` keeps its throw-on-duplicate behaviour, and `ICollection<TEnum>.Add`
ignores duplicates.

### Usage example

```csharp
using Celerity.Collections;

enum Permission { Read, Write, Execute, Delete, Admin }

var granted = new EnumSet<Permission> { Permission.Read, Permission.Write };
Console.WriteLine(granted.Contains(Permission.Write)); // True — a single bit test

// Set algebra between two EnumSets is a word-wise bitwise op.
var required = new EnumSet<Permission> { Permission.Read, Permission.Execute };
Console.WriteLine(granted.IsSupersetOf(required)); // False — Execute not granted

granted.UnionWith(required);                        // grant the missing ones
Console.WriteLine(granted.Count);                   // 3

var everything = EnumSet<Permission>.All();         // all declared constants
Console.WriteLine(everything.Count);                // 5
foreach (var p in granted) { /* ascending: Read, Write, Execute */ }
```

---

## SparseSet

```csharp
public class SparseSet : ISet<int>, IReadOnlySet<int>
```

A set of **non-negative integers over a bounded universe** `[0, Universe)`, backed by
the classic **Briggs–Torczon sparse-set representation**: a *dense* array holding the
present values contiguously, paired with a *sparse* array — indexed by value — that
points each present value back at its slot in the dense array. Membership is the
round-trip `sparse[v] < Count && dense[sparse[v]] == v`, which is correct even for a *stale*
sparse entry — one left over from before a `Clear`, or the zero a never-written slot still
holds. That single fact is what buys the type its two wins over `HashSet<int>`:

- **`Clear()` is `O(1)`** — it resets the count *without scanning or clearing the
  backing arrays*. `HashSet<int>.Clear()` is `O(capacity)` (it zeroes the whole entry table).
  This is the headline: per-frame / per-query "visited" sets in graph traversal (BFS/DFS), ECS
  entity membership, register-allocation liveness, and sweep-line algorithms clear on every
  iteration.
- **Dense, cache-friendly iteration** — present elements live contiguously in `[0, Count)`
  of the dense array, so enumeration is a linear scan over exactly `Count` ints with no
  empty-slot skipping.

`Add` / `Contains` / `Remove` are each `O(1)` with **no hashing**, no probe chain, and no
per-element allocation — a direct array index and the round-trip check. There is **no
hasher** (and so no `THasher` type parameter).

The trade-offs, stated honestly:

- The sparse index array is **`O(Universe)` memory**, sized once at construction. The type
  is worth it when the universe is bounded and the set is cleared / rebuilt / iterated
  often — not as a general `HashSet<int>` replacement. For an unbounded or huge-and-sparse
  key space, use [`IntSet`](#intset) / `HashSet<int>`.
- It stores **only non-negative values below `Universe`**. A value outside `[0, Universe)`
  is rejected by `Add` / `TryAdd` with `ArgumentOutOfRangeException`, and reported as absent
  by `Contains` / `Remove` (the bounded-universe analogue of `EnumSet`).
- `Remove` moves the last dense element into the vacated slot (an `O(1)` swap), so the
  relative order of the surviving elements is not preserved. Enumeration order is
  unspecified in general.

It implements `ISet<int>` and `IReadOnlySet<int>` (and therefore `ICollection<int>` / `IEnumerable<int>`), ships an
allocation-free struct enumerator, and accepts an `IEnumerable<int>` source at construction.

### Constructors

```csharp
SparseSet(int universe)
SparseSet(int universe, IEnumerable<int> source)
```

- `universe` is the **exclusive upper bound** of storable values; the set can hold any
  non-negative integer strictly less than it. It sizes the sparse index array once, so
  it is the dominant memory cost — choose it to match the actual value range. `0` creates
  a set that can store nothing.
- Throws `ArgumentOutOfRangeException` for a negative `universe`. There is **no
  `loadFactor`** parameter.
- The `source` constructor pre-sizes the dense array from an `ICollection<int>` source,
  silently deduplicates (matching BCL `HashSet<int>(IEnumerable<int>)` semantics), throws
  `ArgumentNullException` if `source` is `null` (the null check beats the universe
  validation), and throws `ArgumentOutOfRangeException` if any source value is outside
  `[0, universe)`.

### Methods

- `void Add(int item)` — throws `ArgumentException` on duplicate, `ArgumentOutOfRangeException` out of range.
- `bool TryAdd(int item)` — `true` on success, `false` if already present; throws out of range.
- `bool Contains(int item)` — `O(1)`; `false` for an out-of-range value.
- `bool Remove(int item)` — `O(1)` swap-removal; `false` for an absent or out-of-range value.
- `void Clear()` — **`O(1)`**, touches no memory; the set stays reusable.
- `int EnsureCapacity(int capacity)` — grow the dense array to hold at least `capacity`
  elements (clamped to `Universe`), returning the resulting dense-array length. Throws
  `ArgumentOutOfRangeException` on a negative capacity.
- `void TrimExcess()` / `void TrimExcess(int capacity)` — shrink the dense array to exactly
  the current `Count` (or `capacity`). `TrimExcess(capacity)` throws if `capacity < Count`
  or `capacity > Universe`. The sparse index array is unaffected.
- `int Count { get; }`, `int Universe { get; }`
- `Enumerator GetEnumerator()` — allocation-free struct enumerator over the dense array.
- `void CopyTo(int[] array, int arrayIndex)` — under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<int>` and `IReadOnlySet<int>`)

The full BCL `HashSet<int>` set-algebra surface is available and follows `HashSet<int>`
semantics within the universe (duplicate-tolerant `other`, self-aliasing
`other == this`). One exception: `ExceptWith` over a lazy view of the same set throws, as described under
[`CeleritySet`](#celeritysett-thasher).

- **Mutating:** `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`.
- **Query:** `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`, `Overlaps`, `SetEquals`.

Each throws `ArgumentNullException` when `other` is `null`. The one bounded-universe caveat:
a **mutating** operation that would *add* a value outside `[0, Universe)` (e.g. `UnionWith`
with such an element) throws `ArgumentOutOfRangeException` rather than silently growing an
unbounded set. Query operations tolerate out-of-range values in `other` (they simply read
as absent). As with the other sets, `ISet<int>.Add(int)` returns `bool` (equivalent to
`TryAdd`), the concrete `public void Add(int)` keeps its throw-on-duplicate behaviour, and
`ICollection<int>.Add(int)` ignores duplicates.

### Usage example

```csharp
using Celerity.Collections;

// A BFS "visited" set over a graph whose nodes are ids in [0, nodeCount).
var visited = new SparseSet(nodeCount);

for (int start = 0; start < nodeCount; start++)
{
    visited.Clear(); // O(1) — no memory touched, ready for the next traversal
    var queue = new Queue<int>();
    queue.Enqueue(start);
    visited.Add(start);

    while (queue.Count > 0)
    {
        int node = queue.Dequeue();
        foreach (int next in Neighbors(node))
        {
            if (visited.TryAdd(next)) // false if already seen
                queue.Enqueue(next);
        }
    }

    // Iterate exactly the reached nodes — a dense, contiguous scan.
    Process(visited);
}
```

---

## HierarchicalBitSet

```csharp
public class HierarchicalBitSet : ISet<int>, IReadOnlySet<int>
```

An **ordered set of non-negative integers over a bounded universe** `[0, Universe)`. It is a
bit vector with a **64-ary tree of summary words** above it, a flattened van Emde Boas layout.
Level 0 has one bit per storable value. Each level above has one bit per word of the level
below, set exactly when that word is non-zero, and the levels stop at a single word.

That tree gives the type the ordered surface a sorted set has, but each query costs a few word
reads instead of a tree search:

- **`Contains` is one bit test.** `Add` and `Remove` set or clear one bit. They touch a summary
  level only when a word turns non-zero or zero, so most updates write a single word. The worst
  case is a value alone in its word at every level, which writes one word per level:
  `O(log₆₄ Universe)`, the same bound as a query.
- **Successor and predecessor queries are `O(log₆₄ Universe)`.** A query masks the value's own
  leaf word. If nothing is left, it climbs to the first level with a set bit on the right side,
  then descends with one trailing-zero (or leading-zero) count per level. That is at most four
  levels for a universe of 16.7 million, and six for the largest one an `int` allows.
- **Enumeration is ascending.** The enumerator keeps the unvisited bits of the current leaf
  word, so a dense run costs one bit scan per element. It reaches the next non-empty word through
  the summaries, so long empty stretches are skipped rather than scanned.

The documented workload is an ordered set of integers from a known range, under a mix of
updates and "next or previous present value" queries:

- the lowest free id, port or slot;
- the next occupied timer bucket or calendar slot;
- the next live row in a scan;
- a monotone integer priority queue that also needs `Remove`.

The BCL's answer is `SortedSet<int>`, a red-black tree with a heap node per element and no
successor method; a caller has to go through `GetViewBetween`.

The trade-offs, stated honestly:

- **Memory follows `Universe`, not `Count`.** The bit vector and its summaries are about
  `Universe / 8` bytes from construction onwards. A few values spread over a huge range are
  better served by [`BTreeSet`](#btreesett-tcomparer) or [`CompressedIntSet`](#compressedintset).
- **`Clear()` zeroes the bit vector**, which is `O(Universe / 64)`. When order is not part of
  the question and the set is cleared often, [`SparseSet`](#sparseset) has an `O(1)` `Clear`.
- It stores **only non-negative values below `Universe`**. A value outside `[0, Universe)` is
  rejected by `Add` / `TryAdd` with `ArgumentOutOfRangeException`, and reported as absent by
  `Contains` / `Remove`. The ordered queries accept any `int`: `TryGetLowerBound(-5, …)`
  returns the minimum and `TryGetFloor(int.MaxValue, …)` the maximum.
- It is not thread-safe.

### Constructors

```csharp
HierarchicalBitSet(int universe)
HierarchicalBitSet(int universe, IEnumerable<int> source)
```

- `universe` is the **exclusive upper bound** of storable values. The whole structure is
  allocated once, at about `universe / 8` bytes. `0` creates a set that can store nothing.
- Throws `ArgumentOutOfRangeException` for a negative `universe`.
- The `source` constructor silently deduplicates, matching BCL `HashSet<int>(IEnumerable<int>)`.
  It throws `ArgumentNullException` if `source` is `null`; the null check beats the universe
  validation. It throws `ArgumentOutOfRangeException` if any source value is outside
  `[0, universe)`.

### Methods

- `void Add(int item)` — throws `ArgumentException` on a duplicate and `ArgumentOutOfRangeException` out of range.
- `bool TryAdd(int item)` — `true` on success and `false` if already present; throws out of range.
- `bool Contains(int item)` — one bit test; `false` for an out-of-range value.
- `bool Remove(int item)` — `false` for an absent or out-of-range value.
- `void Clear()` — zeroes the bit vector, `O(Universe / 64)`; a no-op on an empty set.
- `bool TryGetMin(out int item)` / `bool TryGetMax(out int item)` — the smallest / largest element.
- `bool TryGetLowerBound(int item, out int bound)` — the smallest element **≥** `item`.
- `bool TryGetUpperBound(int item, out int bound)` — the smallest element **>** `item`.
- `bool TryGetFloor(int item, out int bound)` — the largest element **≤** `item`.
- `bool TryGetPredecessor(int item, out int bound)` — the largest element **<** `item`.
- `RangeEnumerable EnumerateRange(int fromInclusive, int toExclusive)` — the elements in
  `[fromInclusive, toExclusive)`, ascending and allocation-free. Bounds outside the universe
  are clamped. Throws `ArgumentException` when `toExclusive < fromInclusive`.
- `int Count { get; }`, `int Universe { get; }`
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator, in ascending order.
- `void CopyTo(int[] array, int arrayIndex)` — copies in ascending order, under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

`TryGetLowerBound` and `TryGetUpperBound` are named after `BTreeSet`'s members of the same names,
and they answer the same questions. Each query returns `false` and sets `bound` to `0` when no
element qualifies. All six are `O(log₆₄ Universe)`. A `TryGetUpperBound(int.MaxValue, …)` or
`TryGetPredecessor(int.MinValue, …)` returns `false` rather than wrapping.

### Set operations (`ISet<int>` and `IReadOnlySet<int>`)

The full BCL `HashSet<int>` set-algebra surface is available, with `SparseSet`'s
bounded-universe caveat: a **mutating** operation that would *add* a value outside
`[0, Universe)` throws `ArgumentOutOfRangeException`. Query operations accept out-of-range
values in `other` and answer exactly as `HashSet<int>` does. Such a value can never be a member of
this set, but it still counts as a distinct element of `other`. So a set holding `{ 1 }` answers
`IsProperSubsetOf([1, 100])` with `true` and `SetEquals([1, 100])` with `false`. `ExceptWith` over a lazy view of the same set throws, as described
under [`CeleritySet`](#celeritysett-thasher).

- **Mutating:** `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`.
- **Query:** `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`, `Overlaps`, `SetEquals`.

As with the other sets, `ISet<int>.Add(int)` returns `bool`, the concrete `public void Add(int)`
throws on a duplicate, and `ICollection<int>.Add(int)` ignores duplicates.

### Performance

Against `SortedSet<int>` with BenchmarkDotNet's default job on Apple Silicon. The universe is
eight times the item count (12.5% dense), and each query arm runs 1,000 random probes. The BCL
arm asks for a successor through `GetViewBetween(probe, int.MaxValue).Min` (and a predecessor
through `GetViewBetween(int.MinValue, probe).Max`), because `SortedSet<T>` has no successor method.

| Operation | 1,000 values | 100,000 values |
|---|---:|---:|
| `TryGetLowerBound` (≥) | 20x faster | **32x faster** |
| `TryGetLowerBound` vs `BTreeSet<int>.TryGetLowerBound` | 14x faster | **18.9x faster** |
| `TryGetFloor` (≤) | 22x faster | 31x faster |
| `Add` (fill from empty, constructor included) | 9.0x faster | 48x faster |
| `Remove` (every element) | 14x faster | 64x faster |
| `Contains` | 22x faster | 139x faster |
| Ascending enumeration | 3.1x faster | 3.5x faster |
| Memory | 1,136 B vs 40,000 B | 101,866 B vs 4,000,018 B (39x smaller) |

Two caveats about these figures:

- **The `Contains` / `Add` / `Remove` margins grow with size partly because the bit vector
  stays small.** At 100,000 values it is about 100 KB, which fits in cache, while
  `SortedSet<int>`'s 4 MB of nodes does not.
- **Memory is the size of the structure, not a transient allocation.** Both sides are allocated
  once and have nothing to resize, so the allocated bytes are the retained bytes.
  `SortedSet<int>` spends about 40 bytes per element, and this type spends `Universe / 8`. They
  break even at about one value per 320 of the universe, and below that density `SortedSet<int>`
  uses less memory. The other sorted alternatives cross over much sooner. In a local measurement
  of live heap bytes over an 8,000,000 universe, [`BTreeSet`](#btreesett-tcomparer) held 9.5–13
  bytes a value (the high end for ascending inserts, which leave nodes half full), so it is
  smaller below about one value per 75–105. [`CompressedIntSet`](#compressedintset) stores two
  bytes a value in a sparse chunk and is smaller below about one value per 16. Check
  `CompressedIntSet.MemoryUsageInBytes` for your data.

### Usage example

```csharp
using Celerity.Collections;

// Hand out the lowest free connection slot out of 65,536, and take it back on disconnect.
var free = new HierarchicalBitSet(65_536, Enumerable.Range(0, 65_536));

int Acquire()
{
    if (!free.TryGetMin(out int slot))
        throw new InvalidOperationException("No free slot.");

    free.Remove(slot);
    return slot;
}

void Release(int slot) => free.Add(slot);

// The first free slot at or after a preferred one, wrapping to the lowest.
int Near(int preferred) =>
    free.TryGetLowerBound(preferred, out int slot) || free.TryGetMin(out slot) ? slot : -1;
```

---

## CompressedIntSet

```csharp
public sealed class CompressedIntSet : ISet<int>, IReadOnlySet<int>
```

**Two caveats first, because they decide whether this type is for you.**

1. **There is no portable serialization format.** Celerity ships no serializer for this type, so
   `CompressedIntSet` cannot read or write the portable **Roaring** format. The Lucene / Druid /
   Spark posting-list interop that is the most common reason to reach for a Roaring bitmap is
   **not available here**. This is an in-process data structure, not an interop codec — which is
   why it is named for what it does rather than for Roaring.
2. **This is not the only compressed integer set in .NET.** A maintained pure-C# Roaring
   implementation exists (`Equativ.RoaringBitmaps`). What this type offers instead of novelty is
   integration: full mutability, verified Native AOT and trim compatibility, published benchmarks against `HashSet<int>` on the project dashboard, and
   membership of the same [`BitSet`](#bitset) / [`SparseSet`](#sparseset) / [`IntSet`](#intset)
   family and shared test suites.

With that said: it is an **exact** set of 32-bit integers that partitions the value space into
**65,536-value chunks** and stores each chunk in the form that suits its density. Note the third
row: run encoding is **opt-in**, not something ordinary inserts and removals reach for.

| Container | Layout | Chosen when |
|---|---|---|
| **Sorted array** | `ushort[]` of offsets | the chunk is sparse (≤ 4096 values) |
| **Bitmap** | 1024 × 64-bit words (8 KB) | the chunk is dense (> 4096 values) |
| **Run-length** | `(start, length)` pairs | the chunk is clustered, runs cost less than either of the above, **and** `Optimize()` or `AddRange` has been asked to compress it |

4096 is where a sorted `ushort[]` and a 1024-word bitmap both cost 8 KB, so above it the bitmap is
never larger and answers `Contains` in `O(1)` instead of `O(log n)`.

It closes a real hole in the integer-set family:

| Shape | Type |
|---|---|
| dense and bounded | [`BitSet`](#bitset) |
| small and bounded, cleared often | [`SparseSet`](#sparseset) |
| unbounded, hash-probed | [`IntSet`](#intset) / `HashSet<int>` |
| **huge and sparse, set-algebra-heavy** | **`CompressedIntSet`** |

### The documented BCL-beating workload

**Set algebra over large, sparse integer sets** — intersecting or unioning ~1M values drawn from a
~100M-value space: inverted-index posting lists, bitmap analytics, column-store row-id sets, cohort
intersection. Two mechanisms:

- Inside a chunk the work is a sorted merge or a **whole-word bitmap operation** (64 values per
  ANDed word), not one hash probe and one random memory access per element.
- The chunk index is sorted, so an entire 65,536-value range is **skipped with a single
  comparison** whenever one side has nothing there. Cost tracks the number of *populated chunks*,
  not the number of elements.

Memory drops roughly **10x** against `HashSet<int>` for the sparse case, and far more for dense or
clustered data: a dense region collapses to one bit per value, a clustered one to four bytes per
run. `MemoryUsageInBytes` reports the current footprint.

`Contains` is where `HashSet<int>` still wins — a hash probe beats a binary search inside a chunk.
If point lookups are the whole workload and memory is not a concern, stay with `IntSet` /
`HashSet<int>`.

### Enumeration order

Chunk keys are the value's high 16 bits **with the sign bit flipped**, so the chunk index is sorted
by *signed* value and the set enumerates **in ascending order** from `int.MinValue` to
`int.MaxValue` — a guarantee `HashSet<int>` does not make. The full 32-bit range is storable,
negatives included.

### Compression is explicit

Run containers are produced by `Optimize()` and by `AddRange`, never speculatively on a single
`TryAdd`: deciding on every insert would cost more than it saves. This is the same
"compress once it has settled" contract as Roaring's own `runOptimize`.

- A single-element `TryAdd` / `Remove` landing in a run-encoded chunk **expands that chunk** back
  to its natural form first. Call `Optimize()` again after a burst of mutation.
- `Remove` never demotes a representation — a chunk that grew into a bitmap stays one until
  `Optimize()` (or a bulk set operation that rewrites it) says otherwise.
- Reading a chunk never changes it, so passing an optimized set as the *right-hand* operand of any
  set operation leaves its representation intact.

### Constructors

```csharp
CompressedIntSet()
CompressedIntSet(IEnumerable<int> source)
```

- The default constructor allocates no chunk storage until the first value is added.
- The `source` constructor silently deduplicates (matching BCL `HashSet<int>(IEnumerable<int>)`)
  and throws `ArgumentNullException` when `source` is `null`. There is **no capacity and no
  `loadFactor`** parameter — the structure has no table to pre-size.

### Properties

- `long Cardinality { get; }` — the number of elements. Always correct.
- `int Count { get; }` — the same number as an `int`. **Throws `OverflowException`** when the set
  holds more than `int.MaxValue` elements, which only a very wide `AddRange` can produce (the set
  can hold all 2^32 `int` values). Use `Cardinality` if that is reachable for your data.
- `long MemoryUsageInBytes { get; }` — the chunk index plus every container payload, excluding
  object headers. A measure of how well the data compressed; watch it across `Optimize()`. It counts
  the index's *capacity*, not just its used length, so it stays non-zero after a `Clear()` until
  `Optimize()` trims it.

### Methods

- `void Add(int item)` — throws `ArgumentException` on a duplicate.
- `bool TryAdd(int item)` — `true` if added, `false` if already present.
- `long AddRange(int start, int endInclusive)` — adds every value in the inclusive range and
  returns how many were **new**. A range landing in a chunk the set does not yet touch is stored as
  a **single run pair — four bytes of payload, whatever the range's width** (plus the array header,
  which `MemoryUsageInBytes` excludes too) — so this is the cheap way to
  build a clustered set. Throws `ArgumentOutOfRangeException` if `endInclusive < start`.
- `bool Contains(int item)` — `O(1)` in a bitmap chunk, `O(log n)` in an array or run chunk, and a
  single comparison against the chunk index when nothing covers the value.
- `bool Remove(int item)` — `true` if removed. A chunk emptied by its last removal is dropped.
- `void Clear()` — empties the set, dropping every container payload. The chunk index keeps its
  capacity so the set can be refilled without regrowing it, so `MemoryUsageInBytes` does not fall to
  zero after a `Clear()` — call `Optimize()` to hand that back. A `Clear()` on an already-empty set
  changes nothing and leaves active enumerators valid.
- `void Optimize()` — re-encodes every chunk in its smallest form (the only thing that produces
  run containers from existing data) and trims the chunk index and array containers to exact size.
  Purely a representation change: no element is added or removed, and active enumerators stay
  valid.
- `long IntersectCount(CompressedIntSet other)` — the size of the intersection, without building
  it. Allocation-free, and it skips a whole chunk with one key comparison wherever one side is
  empty. Throws `ArgumentNullException` for a `null` argument.
- `Enumerator GetEnumerator()` — allocation-free struct enumerator, ascending signed order.
- `void CopyTo(int[] array, int arrayIndex)` — under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<int>` and `IReadOnlySet<int>`)

The full BCL `HashSet<int>` set-algebra surface, with `HashSet<int>` semantics
(duplicate-tolerant `other`, self-aliasing `other == this`). One exception: `ExceptWith` over a lazy view of the same set throws, as described under
[`CeleritySet`](#celeritysett-thasher).

- **Mutating:** `UnionWith`, `IntersectWith`, `ExceptWith`, `SymmetricExceptWith`.
- **Query:** `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`, `Overlaps`, `SetEquals`.

Each throws `ArgumentNullException` when `other` is `null`. **Every one of them takes the chunk-wise
fast path when `other` is also a `CompressedIntSet`** — that is the workload the type exists for —
and otherwise falls back to an element-at-a-time implementation with the same `HashSet<int>`
answers, which is correct but forfeits the whole-chunk skipping. Two query shortcuts match the
rest of the set family: `IsSubsetOf` on an empty set never enumerates `other`, and
`IsProperSupersetOf` answers from `Count` when `other` is an empty `ICollection<int>`.
Fallbacks that depend on the receiver's size use its `long` `Cardinality`, so they keep working
past `int.MaxValue` elements, where `Count` throws. If you are intersecting two of these
sets, keep both as `CompressedIntSet`; do not project one through LINQ first.

**Allocation failure.** When `other` is also a `CompressedIntSet`, an `OutOfMemoryException`
from `UnionWith`, `IntersectWith`, `ExceptWith` or `SymmetricExceptWith` may leave the receiver
inconsistent. Discard that set and its existing enumerators; rollback and recovery are not
guaranteed. `AddRange` instead leaves a valid set containing any additions completed before an
allocation failure, and invalidates existing enumerators if its contents changed.

As with the other sets, `ISet<int>.Add(int)` returns `bool` (equivalent to `TryAdd`), the concrete
`public void Add(int)` keeps its throw-on-duplicate behaviour, and `ICollection<int>.Add(int)`
ignores duplicates.

The type is single-threaded, and any structural mutation invalidates active enumerators.

### Usage example

```csharp
using Celerity.Collections;

// Two inverted-index posting lists: document ids drawn from a ~100M-document corpus.
var termA = new CompressedIntSet(PostingsFor("celerity"));
var termB = new CompressedIntSet(PostingsFor("collections"));

// The data has settled — re-encode each chunk in its smallest form.
termA.Optimize();
termB.Optimize();

// How many documents match both? No intersection is materialized.
long both = termA.IntersectCount(termB);

// Materialize the conjunction. Chunks only one side populates are skipped by key comparison.
termA.IntersectWith(termB);

foreach (int documentId in termA) // ascending order, no allocation
    Render(documentId);

// Ranges are the cheap case: a contiguous block in a fresh chunk is one run pair.
var recentlyIngested = new CompressedIntSet();
recentlyIngested.AddRange(90_000_000, 99_999_999); // 10M ids
recentlyIngested.Optimize();
Console.WriteLine(recentlyIngested.MemoryUsageInBytes); // a few kilobytes, not tens of megabytes
```

---

## CompressedLongSet

```csharp
public sealed class CompressedLongSet : ISet<long>, IReadOnlySet<long>
```

The **64-bit sibling of [`CompressedIntSet`](#compressedintset)**: an exact, compressed set of
`long` values with the same containers, the same API and the same contracts. Everything in the
`CompressedIntSet` section above — the two caveats (no portable Roaring format, not the only
compressed set in .NET), the container table, explicit compression, `Remove` never demoting a
representation, the set-operation semantics — applies unchanged, because the two types run the
**same container code**. This section covers only what differs.

| Shape | Type |
|---|---|
| values fit an `int` | [`CompressedIntSet`](#compressedintset) |
| **values need 64 bits** — row ids past 2^31, 64-bit document or event ids, file offsets | **`CompressedLongSet`** |
| unbounded, hash-probed, no compression | [`LongSet`](#longset) / `HashSet<long>` |

### What changes at 64 bits

- **The chunk index.** A value's top **48** bits (sign bit flipped) are its chunk key and its low
  16 bits its offset in the chunk. A 32-bit set has at most 65,536 chunks; this one has one per
  populated 65,536-value window, with no fixed ceiling.
- **It compresses clustered 64-bit data, not uniformly random 64-bit data.** Compression comes
  from many values sharing a chunk. Values spread uniformly over the 64-bit space land one per
  chunk, and each then costs an index entry plus a small array, which is more than a
  `HashSet<long>` entry. Sequential ids, block-allocated ids, timestamps at a fixed resolution and
  row ids in a range are the shapes this type is for; hashes and random GUID halves are not.
  `MemoryUsageInBytes` tells you which one you have.
- **`AddRange` costs one index entry per chunk it touches.** A fresh chunk is still a single
  four-byte run pair, but a range a billion values wide spans about 15,000 chunks, where the 32-bit
  set's whole range is at most 65,536. A range spanning more than `Array.MaxLength` chunks (about
  1.4 × 10^14 values) can never be stored and is rejected up front with
  `ArgumentOutOfRangeException`, before the set is touched. Each new chunk is inserted into the
  sorted index on its own, so a wide range is cheapest added above the existing chunks or into an
  empty set; below many of them, every new chunk shifts the ones that follow.
- **`Cardinality` cannot overflow.** At most `Array.MaxLength` × 65,536 values are storable, which
  fits a `long`. `Count` still throws `OverflowException` past `int.MaxValue`, which a wide
  `AddRange` reaches cheaply.

Enumeration is in ascending signed order, from `long.MinValue` to `long.MaxValue`.

### The documented BCL-beating workload

The same as `CompressedIntSet`'s, moved past the 32-bit boundary: set algebra over ~1M values drawn
from a ~100M-value window. Measured on an Apple M4 (.NET 10, median of 15 runs, operands rebuilt
before each) with every value offset by 2^40, against `HashSet<long>`:

| 1M × 1M, sparse | `HashSet<long>` | `CompressedLongSet` | Ratio |
|---|---|---|---|
| `IntersectWith` | 36.3 ms | 5.86 ms | **6.2x** |
| `UnionWith` | 30.8 ms | 7.30 ms | **4.2x** |
| `ExceptWith` | 17.3 ms | 6.91 ms | **2.5x** |
| Retained heap (`GC.GetTotalMemory`) | 23.3 MB | 4.2 MB | **5.5x** less |

`CompressedIntSet` on the same values with the offset removed measured within 3% on every row,
so the wider chunk index costs nothing measurable here. Those are one-machine Stopwatch numbers;
the dashboard's `CompressedLongSet` card carries the CI measurements at 1,000 and 100,000
elements.

### Constructors

```csharp
CompressedLongSet()
CompressedLongSet(IEnumerable<long> source)
```

- The default constructor allocates no chunk storage until the first value is added.
- The `source` constructor silently deduplicates (matching BCL `HashSet<long>(IEnumerable<long>)`)
  and throws `ArgumentNullException` when `source` is `null`. There is no capacity parameter.

### Properties

- `long Cardinality { get; }` — the number of elements. Always correct.
- `int Count { get; }` — the same number as an `int`. **Throws `OverflowException`** past
  `int.MaxValue` elements.
- `long MemoryUsageInBytes { get; }` — the chunk index plus every container payload, excluding
  object headers. Counts the index's capacity, so it stays non-zero after `Clear()` until
  `Optimize()`.

### Methods

- `void Add(long item)` — throws `ArgumentException` on a duplicate.
- `bool TryAdd(long item)` — `true` if added, `false` if already present.
- `long AddRange(long start, long endInclusive)` — adds every value in the inclusive range and
  returns how many were new. Throws `ArgumentOutOfRangeException` if `endInclusive < start` or the
  range spans more than `Array.MaxLength` chunks.
- `bool Contains(long item)` — `O(log c)` over the `c` populated chunks to find the chunk, then
  `O(1)` in a bitmap chunk or `O(log n)` in an array or run chunk.
- `bool Remove(long item)` — `true` if removed. A chunk emptied by its last removal is dropped.
- `void Clear()` — empties the set; a `Clear()` on an empty set leaves enumerators valid.
- `void Optimize()` — re-encodes every chunk in its smallest form and trims the index. Purely a
  representation change; enumerators stay valid.
- `long IntersectCount(CompressedLongSet other)` — the size of the intersection, without building
  it. Throws `ArgumentNullException` for a `null` argument.
- `Enumerator GetEnumerator()` — allocation-free struct enumerator, ascending signed order.
- `void CopyTo(long[] array, int arrayIndex)` — under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).

### Set operations (`ISet<long>` and `IReadOnlySet<long>`)

The same surface and semantics as `CompressedIntSet`'s: `UnionWith`, `IntersectWith`,
`ExceptWith`, `SymmetricExceptWith`, `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`,
`IsProperSupersetOf`, `Overlaps`, `SetEquals`, each taking the chunk-wise path when `other` is also
a `CompressedLongSet` and falling back to an element-at-a-time implementation otherwise. A
`CompressedIntSet` is an `IEnumerable<int>`, so it cannot be passed as `other` here; convert it
once with `new CompressedLongSet(intSet.Select(x => (long)x))` and keep the result.

**Allocation failure.** When `other` is also a `CompressedLongSet`, an `OutOfMemoryException`
from `UnionWith`, `IntersectWith`, `ExceptWith` or `SymmetricExceptWith` may leave the receiver
inconsistent. Discard that set and its existing enumerators; rollback and recovery are not
guaranteed. `AddRange` instead leaves a valid set containing any additions completed before an
allocation failure, and invalidates existing enumerators if its contents changed.

`ISet<long>.Add(long)` returns `bool`, the concrete `Add(long)` throws on a duplicate, and
`ICollection<long>.Add(long)` ignores duplicates. The type is single-threaded, and any structural
mutation invalidates active enumerators.

### Usage example

```csharp
using Celerity.Collections;

// Row ids in a table that passed 2^31 rows long ago: two filters' matching rows.
var matchesStatus = new CompressedLongSet(RowIdsWhere("status = 'open'"));
var matchesRegion = new CompressedLongSet(RowIdsWhere("region = 'eu'"));
matchesStatus.Optimize();

long both = matchesStatus.IntersectCount(matchesRegion);  // nothing materialized
matchesStatus.IntersectWith(matchesRegion);               // chunk-wise; skips unshared chunks
foreach (long rowId in matchesStatus)                     // ascending, allocation-free
    Fetch(rowId);

// A freshly ingested id block is one run pair per 65,536-value chunk.
var ingested = new CompressedLongSet();
ingested.AddRange(5_000_000_000, 5_009_999_999);          // 10M ids past 2^32
ingested.Optimize();
Console.WriteLine(ingested.MemoryUsageInBytes);           // a few kilobytes
```

---

## EnumMap&lt;TEnum, TValue&gt;

```csharp
public class EnumMap<TEnum, TValue>
    : IDictionary<TEnum, TValue?>, IReadOnlyDictionary<TEnum, TValue?>
    where TEnum : struct, Enum
```

A dictionary specialized for **enum keys**, backed by a dense value array indexed on the
enum's underlying integer value plus a parallel occupancy bit vector — the .NET analogue
of Java's `java.util.EnumMap`. It is the **dictionary counterpart of `EnumSet<TEnum>`**:
where `EnumSet` stores one *bit* per possible element, `EnumMap` stores one *value slot*
per possible key. Where `Dictionary<TEnum, TValue>` runs every key through
`EqualityComparer<TEnum>` and a hash table, `EnumMap` maps the underlying value straight
to an array slot:

- `this[key]` / `TryGetValue` / `ContainsKey` / `Add` / `Remove` are a shift, a mask, a
  single-`ulong` bit test, and a contiguous array access — no hash, no probe chain, no
  per-entry node allocation.
- Storage is contiguous and cache-resident (a `TValue[]` plus a `ulong[]` occupancy
  vector), so a full sweep is a linear array walk.
- Enumeration is **deterministic and ascending by underlying value** (the occupancy
  vector is walked low bit first) — a bonus over the hash-table dictionaries' unspecified
  order.

Presence is tracked out-of-band in the occupancy bit vector, so a key mapped to
`default(TValue)` (`0`, `null`, …) is a genuine entry, distinct from an absent key.

This is the classic dense direct-indexed map, made type-safe and generic — the map sibling
of the bit-flags set.

### Supported enums

The backing store is sized once from the enum's **maximum defined underlying value**
(shared with `EnumSet` via the same internal layout metadata), so `EnumMap` supports enums
whose members are **small, non-negative integers** — the default `0, 1, 2, …` declaration,
which covers the overwhelming majority of enums.

- An enum that declares a **negative** member throws `NotSupportedException` from the
  constructor (an array cannot be indexed by a negative value).
- An enum whose **maximum value exceeds `65535`** — a sparse or `[Flags]` power-of-two
  enum, for which a dense array would waste enormous memory — also throws
  `NotSupportedException`. Use `CelerityDictionary<TEnum, TValue, THasher>` for those.
- A runtime key **outside the supported range** (an out-of-range cast such as
  `(MyEnum)9999`) is rejected by the write surface (`Add` / `TryAdd` / `this[key] = …`)
  with `ArgumentOutOfRangeException`, and reported as absent by the read surface
  (`ContainsKey` / `TryGetValue` / `Remove`; the indexer getter throws
  `KeyNotFoundException`).

That bounded key universe is the one place `EnumMap` differs from the rest of the family
when consumed as [`IDictionary<TEnum, TValue?>`](#idictionarytkey-tvalue): `Add` on an
out-of-range cast throws instead of storing. It is still an honest implementation —
`ArgumentOutOfRangeException` *is* an `ArgumentException`, the failure the interface
already documents for a key it cannot accept — but code that funnels arbitrary casts
through the interface should expect it. Every other interface member behaves exactly as it
does on the hash-table dictionaries.

### Constructors

```csharp
EnumMap()
EnumMap(IEnumerable<KeyValuePair<TEnum, TValue>> source)
```

- The parameterless constructor creates an empty map. There is **no capacity or
  `loadFactor` parameter** — the storage size is fixed by the enum, not by the entry
  count.
- The `source` constructor copies the pairs, throwing `ArgumentException` on a duplicate
  key (matching `Add` and the BCL dictionaries) and `ArgumentNullException` if `source` is
  `null`. Copying from another `EnumMap<TEnum, TValue>` copies both backing arrays
  wholesale.
- Both throw `NotSupportedException` if `TEnum` is unsupported (see above).

### Methods and properties

- `TValue this[TEnum key] { get; set; }` — getter throws `KeyNotFoundException` for an
  absent key; setter adds a new entry or overwrites an existing one. A pure overwrite does
  not invalidate active enumerators (matching `Dictionary<,>`).
- `void Add(TEnum key, TValue value)` — throws `ArgumentException` on duplicate,
  `ArgumentOutOfRangeException` for an out-of-range key.
- `bool TryAdd(TEnum key, TValue value)` — `true` on success, `false` if the key already
  exists; throws `ArgumentOutOfRangeException` for an out-of-range key.
- `bool ContainsKey(TEnum key)` — single bit test.
- `bool ContainsValue(TValue? value)` — `O(n)` scan of occupied slots, `EqualityComparer<T>.Default` semantics.
- `bool TryGetValue(TEnum key, out TValue? value)`.
- `bool Remove(TEnum key)` / `bool Remove(TEnum key, out TValue? value)` — clears the slot
  (releasing any reference) and the occupancy bit.
- `void Clear()`
- `int Count { get; }`
- `KeyCollection Keys` / `ValueCollection Values` — allocation-free struct views, ascending
  by key.
- `Enumerator GetEnumerator()` — allocation-free struct enumerator, ascending order.

### Usage example

```csharp
using Celerity.Collections;

enum Priority { Low, Normal, High, Critical }

var queued = new EnumMap<Priority, int>
{
    [Priority.Low] = 3,
    [Priority.High] = 7,
};

queued[Priority.High]++;                             // direct array index, no hashing
Console.WriteLine(queued[Priority.High]);            // 8

Console.WriteLine(queued.ContainsKey(Priority.Normal)); // False — a single bit test
Console.WriteLine(queued.TryGetValue(Priority.Low, out var n)); // True, n == 3

foreach (var (p, count) in queued.Select(kvp => (kvp.Key, kvp.Value)))
{
    // ascending by underlying value: Low, High
}
```

---

## SparseMap&lt;TValue&gt;

```csharp
public class SparseMap<TValue> : IDictionary<int, TValue?>, IReadOnlyDictionary<int, TValue?>
```

A dictionary keyed by **non-negative integers over a bounded universe** `[0, Universe)` —
the dictionary half of the **Briggs–Torczon sparse representation** that
[`SparseSet`](#sparseset) is the set half of. A *dense* array holds the present keys
contiguously, a **parallel dense array** holds their values at the same offsets, and a
*sparse* array — indexed by key — points each present key back at its dense slot.
Membership is the round-trip `sparse[k] < Count && dense[sparse[k]] == k`, which is correct
even for a *stale* sparse entry (one left over from before a `Clear`, or the zero a
never-written slot still holds). The two wins over `Dictionary<int, TValue>` follow from
that:

- **`Clear()` never touches the key or sparse arrays** — it resets the count.
  `Dictionary<int, TValue>.Clear()` zeroes its whole bucket array plus the used entry
  prefix. This is what the type is for: the clear-and-rebuild side tables a traversal
  keeps — distance / parent / colour maps in graph BFS/DFS, ECS component storage,
  register-allocation state, sweep-line bookkeeping.
- **Dense iteration** — present entries live contiguously in `[0, Count)`, so enumeration
  is a linear scan over exactly `Count` key/value pairs with no empty-slot skipping.

Lookup, insert and removal are each `O(1)` with **no hashing**, no probe chain, and no
per-entry allocation — a direct array index and the round-trip check. There is **no hasher**
(and so no `THasher` type parameter).

### Measured, with the losses

Against `Dictionary<int, TValue>` at **100,000 entries** over a 400,000-key universe
(~25% dense), on a development machine — the CI series on
[the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) is the contract:

| Arm | `Dictionary<int, V>` | `SparseMap<V>` | |
|---|---|---|---|
| `TryGetValue` over every key | 413.7 µs | 133.2 µs | **3.1x** |
| `Remove` every key | 805.3 µs | 220.9 µs | **3.6x** |
| `Clear` alone, `int` values | 10.27 µs | 0.02 µs | **~500x** |
| `Clear` alone, `string` values | 49.90 µs | 17.81 µs | **2.8x** |
| `Clear` + refill, `int` values | 591.6 µs | 243.1 µs | **2.4x** |
| `Clear` + refill, `string` values | 698.5 µs | 291.1 µs | **2.4x** |
| Fill a pre-sized map | 735.3 µs | 377.0 µs | **2.0x**, ⚠️ 1.10x the allocation |
| Enumerate every entry | 57.3 µs | 50.6 µs | ⚠️ 1.13x — a near-wash |

Read those two `Clear` pairs together, because the gap between them is the point:

- **`Clear` itself is the asymptotic win the representation promises** — 10.27 µs against
  0.02 µs for a reference-free `TValue`, and the fast side is sitting on the measurement
  floor, so treat the ~500x ratio as approximate. That row is *not* on the dashboard: an arm
  whose median is 0 ns publishes a chart nobody should read. It is measured here and
  quoted here instead.
- **The workload it sits in wins 2.4x, not 500x**, because clearing is followed by a
  refill and the refill dominates. If you are choosing this type for the clear, choose it
  on the 2.4x — that is what a caller actually experiences.
- The `string` rows are the `O(Count)` half of the split contract doing its work: still
  2.8x on the clear, because `Dictionary` zeroes its whole bucket array on top of its used
  entry prefix.

Two figures are warnings rather than wins:

- **Enumeration is barely ahead.** The pre-sized dictionary has no removed entries
  and already walks a compact entry table; the dense layout buys ~13%, not the multiple
  the mechanism suggests. If iteration is the whole workload, this
  is not the reason to switch.
- **Allocation is worse, and the fill loses at small sizes.** The `O(Universe)` sparse
  array is paid up front — at 100,000 entries over a 4x universe that is 1.6 MB of index
  for 0.8 MB of data, which is why the total is 1.10x `Dictionary`'s bytes (1.09x at
  1,000). At **1,000 entries the fill is 17% *slower***: the fixed sparse-array cost has
  not been amortized yet. This type is for larger, hotter, repeatedly-rebuilt maps.

  Both arms above are pre-sized — `Dictionary` through its capacity constructor and
  `SparseMap` through `EnsureCapacity`, since the universe constructor sizes only the
  *sparse* index array and leaves the dense key and value arrays empty. Pre-size before a
  bulk fill; an unsized fill pays the geometric resizes and measures ~1.7x the allocation
  rather than 1.10x.

### The split `Clear` contract

`SparseSet.Clear()` is unconditionally `O(1)` because the round-trip check tolerates
whatever the arrays still hold. A map cannot leave *values* behind without retaining them,
so the contract has two halves and both are documented rather than hidden behind an
int-valued measurement:

| `TValue` | What `Clear()` does | Cost |
|---|---|---|
| holds no references (`int`, `double`, a struct of blittables) | resets the count; nothing is cleared | `O(1)` |
| holds a reference (`string`, any class, a struct containing one) | additionally clears the dense value prefix `[0, Count)` so no value survives the call | `O(Count)` |

Either way, the key and sparse arrays are untouched, and the `O(Count)` half is still the
number of entries *actually present* where `Dictionary<,>` pays for its whole capacity.

The trade-offs, stated honestly:

- The sparse index array is **`O(Universe)` memory**, sized once at construction. The type
  is worth it when the universe is bounded and the map is cleared / rebuilt / iterated
  often — not as a general `Dictionary<int, TValue>` replacement. For an unbounded or
  huge-and-sparse key space, use [`IntDictionary`](#intdictionarytvalue) /
  `Dictionary<int, TValue>`.
- It stores **only non-negative keys below `Universe`**. A key outside `[0, Universe)` is
  rejected by the write surface (`Add` / `TryAdd` / the indexer's set) with
  `ArgumentOutOfRangeException`, and reported as absent by the read surface (`ContainsKey` /
  `TryGetValue` / `Remove`; the indexer's get throws `KeyNotFoundException`) — the
  bounded-universe analogue of [`EnumMap`](#enummaptenum-tvalue).
- `Remove` moves the last dense entry — **key and value together** — into the vacated slot
  (an `O(1)` swap), so the relative order of the surviving entries is not preserved.
  Enumeration order is unspecified in general.

It implements `IDictionary<int, TValue?>` and `IReadOnlyDictionary<int, TValue?>`, ships an
allocation-free struct enumerator plus struct `Keys` / `Values` views, and accepts an
`IEnumerable<KeyValuePair<int, TValue>>` source at construction.

### Constructors

```csharp
SparseMap(int universe)
SparseMap(int universe, IEnumerable<KeyValuePair<int, TValue>> source)
```

- `universe` is the **exclusive upper bound** of storable keys; the map can hold any
  non-negative integer key strictly less than it. It sizes the sparse index array once, so
  it is the dominant memory cost — choose it to match the actual key range. `0` creates a
  map that can store nothing.
- Throws `ArgumentOutOfRangeException` for a negative `universe`. There is **no
  `loadFactor`** parameter.
- The `source` constructor pre-sizes the dense arrays from an `ICollection<...>` source
  (clamped to `universe`), throws `ArgumentNullException` if `source` is `null` (the null
  check beats the universe validation), `ArgumentException` on a duplicate key (matching
  BCL `Dictionary<,>`, and unlike `SparseSet`'s source constructor, which deduplicates
  because a duplicate element carries no conflicting value to lose), and
  `ArgumentOutOfRangeException` if any source key is outside `[0, universe)`.

### Methods and properties

- `TValue this[int key] { get; set; }` — get throws `KeyNotFoundException` for an absent or
  out-of-range key; set inserts or overwrites, and throws `ArgumentOutOfRangeException` out
  of range. A pure overwrite is **not** a structural change, so it does not invalidate an
  active enumerator (matching `Dictionary<,>`).
- `void Add(int key, TValue value)` — throws `ArgumentException` on a duplicate key,
  `ArgumentOutOfRangeException` out of range.
- `bool TryAdd(int key, TValue value)` — `true` on success, `false` if the key already
  exists; throws out of range.
- `bool ContainsKey(int key)` — `O(1)`; `false` for an out-of-range key.
- `bool ContainsValue(TValue? value)` — `O(n)` scan of the dense value prefix, using
  `EqualityComparer<TValue?>.Default`.
- `bool TryGetValue(int key, out TValue? value)` — `O(1)`; `false` for an out-of-range key.
- `bool Remove(int key)` / `bool Remove(int key, out TValue? value)` — `O(1)` swap-removal;
  `false` for an absent or out-of-range key.
- `void Clear()` — see [the split `Clear` contract](#the-split-clear-contract) above; the
  map stays reusable.
- `int EnsureCapacity(int capacity)` — grow the dense arrays to hold at least `capacity`
  entries (clamped to `Universe`), returning the resulting dense-array length. Throws
  `ArgumentOutOfRangeException` on a negative capacity.
- `void TrimExcess()` / `void TrimExcess(int capacity)` — shrink the dense arrays to exactly
  the current `Count` (or `capacity`). `TrimExcess(capacity)` throws if `capacity < Count`
  or `capacity > Universe`. The sparse index array is unaffected.
- `int Count { get; }`, `int Universe { get; }`
- `KeyCollection Keys { get; }` / `ValueCollection Values { get; }` — allocation-free struct
  views over the dense prefix, in the map's enumeration order. Read-only: the
  `ICollection<T>` mutators throw `NotSupportedException`, exactly as
  `Dictionary<,>.KeyCollection` does.
- `Enumerator GetEnumerator()` — allocation-free struct enumerator over the dense arrays.
- `void CopyTo(KeyValuePair<int, TValue?>[] array, int arrayIndex)` — under
  [the library's `CopyTo` argument contract](#the-copyto-argument-contract); `Keys.CopyTo`
  and `Values.CopyTo` follow the same contract.

### Usage example

```csharp
using Celerity.Collections;

// BFS distances over a graph whose nodes are ids in [0, nodeCount) — a side table that is
// rebuilt on every traversal, which is exactly the shape this type is for.
var distance = new SparseMap<int>(nodeCount);

for (int start = 0; start < nodeCount; start++)
{
    distance.Clear();            // the key and sparse arrays are left as they are
    distance[start] = 0;

    var queue = new Queue<int>();
    queue.Enqueue(start);

    while (queue.Count > 0)
    {
        int node = queue.Dequeue();
        int next = distance[node] + 1;

        foreach (int neighbour in Neighbors(node))
        {
            if (distance.TryAdd(neighbour, next))  // false if already reached
                queue.Enqueue(neighbour);
        }
    }

    // Iterate exactly the reached nodes and their distances — a contiguous scan.
    foreach (KeyValuePair<int, int> entry in distance)
        Record(start, entry.Key, entry.Value);
}
```

---

## SlotMap&lt;TValue&gt;

```csharp
public class SlotMap<TValue> : IReadOnlyDictionary<SlotKey, TValue?>
public readonly struct SlotKey : IEquatable<SlotKey>
```

A **generational slot map**: a container that hands out its own keys. `Add(value)` stores a
value and returns a `SlotKey` — a slot index plus a 32-bit version — that addresses that value
until it is removed, and is reported absent after that, **even once the slot is reused** — up to
the [version ceiling](#the-version-ceiling) of 2³¹ reuses of the same slot. A
lookup is one array index and one version comparison: no hash, no probe, no per-entry
allocation.

.NET ships no container that issues stable handles, and the two hand-rolls a caller reaches for
each give something up:

- **`Dictionary<int, TValue>` keyed by an incrementing counter** is correct, but every access pays
  a hash, a bucket load and an entry load to answer a question whose answer was known at insertion
  time — where the value lives.
- **`List<TValue>` plus a free list of indices** is fast, but unsafe: a removed index is reused,
  and a caller still holding the old index silently reads the new occupant (the ABA problem).

A slot map is the second shape with the hazard closed. Every slot carries a version that is
stepped when the slot is filled and again when it is vacated, and a key matches only the version
it was issued with.
`SpatialGrid` and `TimerWheel` use the same mechanism internally for their handles; this type is that
mechanism as a general-purpose container.

**The workload** is an object pool or entity table addressed by handle: game entities and ECS
component storage, graph nodes referenced from outside the graph, connection or session tables,
resource handles in a renderer, undo-stack references to objects that may since have been
deleted. These add and remove continuously and look up by handle far more often than they change.

### How it works

One array of slots, indexed by `SlotKey`. Each slot holds its version, its value, and a link that
threads the vacant slots into a free list. A slot's version is **odd exactly while it holds a
value**, and keys are only ever issued with odd versions, so one comparison of the stored version
against the key's answers both "is this slot live?" and "is it still the value this key was issued
for?". The value sits next to the version, so a lookup touches one place in memory where the
`Dictionary` hand-roll touches two (its bucket array, then its entry array). `Remove` steps the
version and pushes the slot onto the free list; nothing moves, and every other key stays valid.

### Measured, with the losses

Against `Dictionary<int, int>` plus an incrementing id counter, at **100,000 values**, with
handles visited in shuffled order, on a development machine — the CI series on
[the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) is the contract:

| Arm | `Dictionary<int, V>` + counter | `SlotMap<V>` | |
|---|---|---|---|
| Look up every value by handle | 259.4 µs | 136.4 µs | **1.90x** — ⚠️ under the 2x bar |
| Churn: remove a value, add its replacement | 589.8 µs | 404.4 µs | **1.46x** — ⚠️ under the 1.5x bar |
| `Remove` every value | 401.3 µs | 208.7 µs | **1.92x** |
| Fill a pre-sized map | 296.9 µs | 215.0 µs | **1.38x**, 0.55x the allocation |
| Enumerate every entry | 57.5 µs | 55.9 µs | 1.03x — a wash |

At **1,000 values**, where both tables sit in cache: lookup 1.84x, churn 1.23x, remove 1.22x,
enumeration 1.12x, and the fill is a tie (1.00x), still at 0.55x the allocation.

**Both pre-registered kill criteria were missed, narrowly, and the type ships anyway.** The issue
([#527](https://github.com/marius-bughiu/Celerity/issues/527)) set a 2x bar on lookup and a 1.5x
bar on churn at 100,000 values; they came in at 1.90x and 1.46x. The case rests on the other limb of
the hard rule. No BCL type issues stable handles, so this is a genuine gap rather than a faster
counterpart. It also wins or ties every arm it is measured on.

How it got there is worth recording. The first implementation kept the values **packed** in a dense
array, with a back-pointer per position, so a sweep over them could be a contiguous span. That
layout measured 1.42x on lookup, 1.00x on churn, and `foreach` was 1.32x *slower*. A lookup cost two
dependent loads, slot then value, which is the same count the `Dictionary` pays, bucket then entry;
removing the hash saved arithmetic, not cache misses. Storing the value **in the slot**, and
deriving liveness from the version's parity, makes a lookup one load. That layout produced the
table above. What it cost is the packed span: the dense layout's values-only sweep was 2.2x the
`Dictionary` enumeration, and this type no longer has one.

Every figure is a local default-job run with handles visited in shuffled order. The `Dictionary`
side mints its own ids from a counter, so both sides do the same job.

### The version ceiling

A live slot's version is odd, and the 32-bit counter wraps from `uint.MaxValue` (odd, live) to
`0` (even, vacant), so the `default` key — version `0` — never resolves in any map. The one
limitation a fixed-width version cannot escape: a slot's version steps twice per use, so after
**2,147,483,648** reuses of the *same* slot the odd versions repeat, and a key retired exactly
that long ago starts resolving again. Every generational slot map has a ceiling of this kind;
reaching this one takes
two billion removals that all land on the one slot. `Clear` steps only the *live* slots, so a
slot that was already vacant is not walked any closer to the ceiling by an unrelated `Clear`.

### The trade-offs, stated honestly

- **The caller does not choose keys.** This is not a dictionary over a key you already have — for
  that, use `Dictionary<TKey, TValue>` or, for small non-negative ints, [`SparseMap`](#sparsemaptvalue).
  It implements `IReadOnlyDictionary<SlotKey, TValue?>` but not `IDictionary<,>`, because that
  interface's `Add(key, value)` is exactly the operation a slot map cannot offer.
- **The slot array never shrinks.** It holds one slot per value that was ever live at the same time:
  a slot discarded and later recreated would restart its version count and could resolve a key
  that had been retired. There is no `TrimExcess`.
- **Values are not packed.** Enumeration, `Clear` and `ContainsValue` walk every slot issued so
  far — the high-water mark of simultaneously live values, not `Count` — skipping vacant ones.
  After a mass removal that leaves a few survivors in a large table, a sweep pays for the holes,
  as `Dictionary<,>`'s enumeration pays for its freed entries.
- **A key belongs to the map that issued it.** The versions are per-map, so a key from another map
  may match a live value here and address it. That is a programming error the type cannot detect,
  as with an index into the wrong array. It never resolves a *vacant* slot, though: issued keys
  are odd and vacant slots even, whatever the two maps' histories.
- `Clear` is not `O(1)`: retiring every outstanding key means stepping every live slot's version.

### Constructors

```csharp
SlotMap()
SlotMap(int capacity)
```

- `capacity` pre-sizes the slot array. Throws `ArgumentOutOfRangeException` when negative.
- There is no `IEnumerable` source constructor: the keys are the point of the type, and a bulk
  constructor would have nowhere to return them. Call `Add` in a loop and keep what it returns.

### Methods and properties

- `SlotKey Add(TValue value)` — `O(1)` amortized. Duplicates and `null` are allowed; every call
  gets its own key. A vacated slot is reused before a new one is issued, under a version none of
  that slot's previous 2³¹ − 1 keys carried.
- `TValue this[SlotKey key] { get; set; }` — both require a live key and throw
  `KeyNotFoundException` for a retired or `default` key. (A key from another map is not reliably
  rejected; see the trade-offs above.) The set **overwrites only**; it cannot insert. A pure overwrite
  is not a structural change, so it does not invalidate an active enumerator (matching
  `Dictionary<,>`).
- `bool ContainsKey(SlotKey key)` / `bool TryGetValue(SlotKey key, out TValue? value)` — `O(1)`;
  `false` for a retired key and for the `default` key.
- `bool ContainsValue(TValue? value)` — scan of the issued slots, using
  `EqualityComparer<TValue?>.Default`.
- `bool Remove(SlotKey key)` / `bool Remove(SlotKey key, out TValue? value)` — `O(1)`; retires
  the key and releases the value; `false` if it was not live. No other value moves.
- `void Clear()` — retires every outstanding key, releases the values when `TValue` can hold a
  reference, and keeps the capacity. Vacant slots are not stepped. On an empty map it changes
  nothing and does not invalidate enumerators.
- `int EnsureCapacity(int capacity)` — grows the slot array in one copy; never shrinks. Throws
  `ArgumentOutOfRangeException` when negative.
- `int Count { get; }`, `int Capacity { get; }`
- `KeyCollection Keys { get; }` / `ValueCollection Values { get; }` — allocation-free struct views
  in the map's enumeration order. Read-only: the `ICollection<T>` mutators throw
  `NotSupportedException`.
- `Enumerator GetEnumerator()` — allocation-free struct enumerator in ascending slot order (not
  insertion order once slots are reused), yielding `KeyValuePair<SlotKey, TValue?>`. Any `Add`, successful `Remove`, non-empty `Clear` or growing
  `EnsureCapacity` invalidates it.
- `void CopyTo(KeyValuePair<SlotKey, TValue?>[] array, int arrayIndex)` — under
  [the library's `CopyTo` argument contract](#the-copyto-argument-contract); `Keys.CopyTo` and
  `Values.CopyTo` follow the same contract.

`SlotKey` is an opaque `readonly struct` with value equality, `==` / `!=`, and a debugging
`ToString()` of the form `#slot.version`. The `default` key renders as `#0.0` and is absent from
every map.

### Usage example

```csharp
using Celerity.Collections;

var entities = new SlotMap<Entity>(capacity: 1024);

SlotKey player = entities.Add(new Entity("player"));
SlotKey enemy  = entities.Add(new Entity("goblin"));

// Something elsewhere keeps the handle — a target lock, a parent link, an undo record.
SlotKey target = enemy;

entities.Remove(enemy);                     // the goblin dies; its slot goes on the free list
SlotKey loot = entities.Add(new Entity("loot")); // reuses the slot under a new version

Console.WriteLine(entities.ContainsKey(target)); // False — the stale handle does not see the loot
Console.WriteLine(entities[player].Name);        // "player" — other keys are unaffected

// Once per frame: visit every live entity, with its handle.
foreach (var (handle, entity) in entities)
    entity!.Tick(handle);
```

---

## BloomFilter&lt;T, THasher&gt;

A space-efficient **probabilistic** set membership filter parameterized on a custom
hash provider. It answers "is this element *possibly* in the set?" using nothing but
a bit array and a handful of hash functions, so for membership-only workloads it uses
a small fraction of the memory of a `HashSet<T>` and never grows with element size.

```csharp
public class BloomFilter<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The contract is the defining Bloom-filter trade-off:

- **No false negatives.** `Contains` returning `false` is always correct — the element
  was definitely never added.
- **Bounded false positives.** `Contains` returning `true` is *probably* correct, with a
  tunable probability of being a false positive once the filter holds its expected
  element count.
- **No `Remove`.** Clearing a single bit could erase membership for an unrelated element
  that hashed onto it, introducing false negatives. Use `Clear()` to reset the whole
  filter; reach for a counting-filter variant if per-element deletion is required.

### Sizing

The filter sizes itself at construction from the expected element count `n` and the
target false-positive rate `p`, using the standard optimal formulas:

- Bit count `m = ceil(-n·ln(p) / (ln 2)²)`, then rounded **up to a power of two** so a bit
  index is computed with a mask rather than a modulo. The extra bits only lower the
  realized false-positive rate, never raise it.
- Hash count `k = round((m/n)·ln 2)`, at least one.

The `k` bit positions for an element are derived from a **single** `IHashProvider<T>`
call by double hashing (Kirsch–Mitzenmacher): the 32-bit base hash is avalanched into
64 bits whose two halves seed the recurrence `g_i = h1 + i·h2`, so adding more hash
functions costs arithmetic, not more `Hash()` calls.

> **Hash entropy.** The 64 bits come from the hasher's own `Hash64` when it implements
> [`IHashProvider64<T>`](hashing.md#ihashprovider64t), and otherwise from widening its 32-bit
> code. Widening spreads the code over the 64-bit range but creates no entropy: the reachable
> space stays 2<sup>32</sup>, which puts a floor of roughly `n / 2^32` under the realized
> false-positive rate no matter how many bits you allocate — about 0.02% at a million
> elements and 0.23% at ten million. From about a million elements, use a 64-bit hasher such
> as `StringXxHash3Hasher` or `Int64WangHasher`.

### Constructors

```csharp
public BloomFilter(
    int expectedItems,
    double falsePositiveRate = 0.01)

public BloomFilter(
    IEnumerable<T> source,
    double falsePositiveRate = 0.01)
```

The first overload creates an empty filter sized for `expectedItems` elements at the
target `falsePositiveRate`.

The `IEnumerable<T>` overload pre-populates the filter and sizes it from the source's
element count — taken from `ICollection<T>.Count` when available, otherwise from a single
counting pass — so the realized false-positive rate honors `falsePositiveRate`.

The bit array is capped at `2^30` bits (128 MB). A size and rate that need more — about
112 million items at 1%, or 37 million at `1e-6` — are rejected rather than built with a
smaller array that would miss the requested rate.

**Throws:**

- `ArgumentOutOfRangeException` if `expectedItems <= 0`.
- `ArgumentOutOfRangeException` if `falsePositiveRate <= 0`, `>= 1`, or `NaN`.
- `ArgumentOutOfRangeException` if the filter would need more than `2^30` bits. The
  exception names `expectedItems`, or `source` for the enumerable overload.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats
  the rate validation, so a `null` source with a bad rate surfaces as
  `ArgumentNullException`.

### Methods and properties

- `void Add(T item)` — adds an element. Adding the same element twice is a no-op for
  membership but still increments `Count`.
- `bool Contains(T item)` — `false` ⇒ definitely absent; `true` ⇒ probably present.
- `void UnionWith(BloomFilter<T, THasher> other)` — merges another filter in place (bitwise
  OR), so this filter afterwards reports `true` for every element either held. Throws
  `ArgumentNullException` on a `null` argument and `ArgumentException` if the two filters
  have a different `BitCount` or `HashCount`.
- `void Clear()` — resets every bit; preserves the bit-array size and hash count.
- `int Count { get; }` — the number of `Add` calls since construction or the last `Clear`.
  This is an **insertion counter, not a distinct-element count** — a Bloom filter cannot
  tell whether an element was already present. It saturates at `int.MaxValue` rather than
  wrapping, including across `UnionWith`.
- `int Capacity { get; }` — the expected element count the filter was sized for.
- `int BitCount { get; }` — the number of bits in the backing array (`m`), a power of two.
- `int HashCount { get; }` — the number of hash functions applied per element (`k`).
- `double FalsePositiveRate { get; }` — the target rate the filter was sized for.
- `double CurrentFalsePositiveProbability { get; }` — an estimate of the *current* false-positive
  probability from how many bits are actually set (`(setBits / m)^k`). Climbs past
  `FalsePositiveRate` once the filter is holding more than its expected element count.

### Default-element handling

Because the filter stores only bits there is no empty-slot sentinel, so unlike the
hash-table collections it needs **no out-of-band handling** for `default(T)` — a zero
`int`, `Guid.Empty`, or the empty string is hashed and added like any other element. A
`null` reference is mapped to a fixed base hash so the filter never invokes the hasher
with `null` (the string hashers throw on `null`), matching the library's
out-of-band-`null` convention.

### Choosing it

Reach for `BloomFilter` when you need a **membership gate** and can tolerate a small,
bounded false-positive rate in exchange for a large memory saving: deduplication
pre-filters, "have I seen this URL / key / id before?" guards in front of an expensive
exact lookup (a database, a cache, a disk index), and set-reconciliation sketches. If
you need exact membership, enumeration, removal, or to retrieve the stored elements, use
`CeleritySet<T, THasher>` (or `FrozenCeleritySet` for build-once string sets) instead.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Sized for 1,000,000 expected URLs at a 0.1% false-positive rate.
var seen = new BloomFilter<string, StringMurmur3Hasher>(1_000_000, 0.001);

foreach (var url in crawlFrontier)
{
    if (seen.Contains(url))
        continue;              // probably already crawled — skip (0.1% may skip a new one)

    seen.Add(url);
    Crawl(url);                // definitely new — no false negatives
}

Console.WriteLine(seen.BitCount);    // power-of-two bit count, m
Console.WriteLine(seen.HashCount);   // hash functions per element, k
```

---

## CuckooFilter&lt;T, THasher&gt;

A space-efficient **probabilistic** set membership filter that — unlike `BloomFilter` —
**supports deletion**, parameterized on a custom hash provider. Like a Bloom filter it
answers "is this element *possibly* in the set?" with **no false negatives** and a tunable,
bounded false-positive rate, but instead of a bit array it stores a short *fingerprint* of
each element in a table of fixed-size buckets — which is what lets it answer the one
question a Bloom filter cannot: `Remove` deletes a single element without introducing false
negatives for the others. The BCL ships no probabilistic membership filter, so for
membership-only workloads this uses a small fraction of the memory of a `HashSet<T>`.

```csharp
public class CuckooFilter<T, THasher>
    where THasher : struct, IHashProvider<T>
```

### How it works

The structure is **partial-key cuckoo hashing** (Fan, Andersen, Kaminsky, Mitzenmacher —
*"Cuckoo Filter: Practically Better Than Bloom"*, CoNEXT 2014). Each element has two
candidate buckets, `i1 = h(x)` and `i2 = i1 XOR h(fingerprint)`; because the bucket count
is a power of two the XOR is an involution, so `i1` can be recovered from `i2` and the
stored fingerprint alone — no need to keep the original key. An insert places the
fingerprint in either candidate bucket; when both are full it evicts a resident fingerprint
and re-homes it in *its* alternate bucket, repeating up to a bounded number of "kicks". The
fingerprint and the primary index both come from a **single** `IHashProvider<T>.Hash` call
avalanched into 64 bits (the SplitMix64 finalizer). A lookup or delete touches at most two
buckets (≈ two cache lines) regardless of fill.

> **Hash entropy.** The 64 bits come from the hasher's own `Hash64` when it implements
> [`IHashProvider64<T>`](hashing.md#ihashprovider64t), and otherwise from widening its 32-bit
> code. Widening spreads the code over the 64-bit range but creates no entropy: the reachable
> space stays 2<sup>32</sup>, which puts a floor of roughly `n / 2^32` under the realized
> false-positive rate no matter how many bits you allocate — about 0.02% at a million
> elements and 0.23% at ten million. From about a million elements, use a 64-bit hasher such
> as `StringXxHash3Hasher` or `Int64WangHasher`.

### Cuckoo vs. Bloom

| | `BloomFilter` | `CuckooFilter` |
|---|---|---|
| No false negatives | ✅ | ✅ |
| Tunable false-positive rate | ✅ | ✅ |
| **Delete individual elements** | ❌ | ✅ |
| Lookup cost | `k` bit probes | ≤ 2 buckets (≈ 2 cache lines) |
| Insertion can fail when very full | ❌ (never) | ✅ (at high load — reports *full*) |
| Storage | bit array | `f`-bit fingerprints (one `ushort` each) |

Reach for `CuckooFilter` when you need **deletable** approximate membership — a sliding
window of "seen" keys, a cache-admission filter, a set that shrinks as items expire. If your
working set only ever grows (or you reset it wholesale), `BloomFilter` is simpler and can be
more compact at high target false-positive rates.

### Sizing

The filter sizes itself at construction from the expected element count `n` and the target
false-positive rate `p`:

- **Fingerprint width** `f = ceil(log2(2·4 / p))` bits (four slots per bucket, two candidate
  buckets), clamped to `[1, 16]`. A lower target rate widens the fingerprint. The achievable
  minimum rate is bounded by the 16-bit ceiling (≈ `8 / 2¹⁶ ≈ 1.2e-4`); a stricter request is
  clamped to that floor.
- **Bucket count**, rounded **up to a power of two** from `n / (4 · 0.94)`, so the alternate-bucket
  XOR stays in range and the realized table runs below full.

### Constructors

```csharp
public CuckooFilter(
    int expectedItems,
    double falsePositiveRate = 0.01)

public CuckooFilter(
    IEnumerable<T> source,
    double falsePositiveRate = 0.01)
```

The first overload creates an empty filter sized for `expectedItems` elements. The
`IEnumerable<T>` overload pre-populates the filter and sizes it from the source's element
count — taken from `ICollection<T>.Count` when available, otherwise from a single counting
pass.

**Throws:**

- `ArgumentOutOfRangeException` if `expectedItems <= 0`, or if it needs more than `2^30`
  fingerprint slots — any `expectedItems` above 1,009,317,314 (and, for the enumerable
  overload, a source that large). It throws before allocating.
- `ArgumentOutOfRangeException` if `falsePositiveRate <= 0`, `>= 1`, or `NaN`.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats the
  rate validation, so a `null` source with a bad rate surfaces as `ArgumentNullException`.
- `InvalidOperationException` (enumerable overload) if the filter becomes full before every
  element is added.

### Methods and properties

- `void Add(T item)` — adds an element. Adding the same element twice stores a second
  fingerprint copy and counts twice; a matching `Remove` removes one copy. **Throws
  `InvalidOperationException`** if the filter is full (an insertion exhausted its eviction
  budget) — only when loaded well beyond `Capacity`.
- `bool TryAdd(T item)` — the non-throwing form: returns `false` (leaving the filter
  unchanged) when full.
- `bool Contains(T item)` — `false` ⇒ definitely absent; `true` ⇒ probably present.
- `bool Remove(T item)` — removes one matching copy; returns `true` if found. **Only remove
  elements you know were added** — removing a never-added element can, with the false-positive
  probability, delete a different element that shares its fingerprint and bucket.
- `void UnionWith(CuckooFilter<T, THasher> other)` — merges another filter in place; both must
  have identical `BucketCount` and `FingerprintBits`. Throws `ArgumentNullException` on `null`,
  `ArgumentException` on incompatible geometry, and `InvalidOperationException` if this filter
  fills before absorbing all of `other`.
- `void Clear()` — resets to empty; preserves the bucket count and fingerprint width.
- `int Count { get; }` — the number of stored fingerprints (a **live** count: `Add` increments,
  `Remove` decrements).
- `int Capacity { get; }` — the expected element count the filter was sized for.
- `int BucketCount { get; }` — the number of buckets (a power of two; the table holds
  `BucketCount · 4` slots).
- `int FingerprintBits { get; }` — the fingerprint width in bits (`f`), in `[1, 16]`.
- `double FalsePositiveRate { get; }` — the target rate the filter was sized for.
- `double LoadFactor { get; }` — the fraction of slots occupied; insertions begin to risk
  failure as this approaches ~0.95.
- `bool IsFull { get; }` — whether an insertion has exhausted its eviction budget (a fingerprint
  is parked in the single-entry victim cache); a successful `Remove` clears it.

### Default-element handling

Because the filter stores fingerprints, not keys, it needs **no out-of-band handling** for
`default(T)` — a zero `int`, `Guid.Empty`, or the empty string is hashed and added like any
other element. A `null` reference is mapped to a fixed base hash so the filter never invokes
the hasher with `null` (the string hashers throw on `null`).

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A sliding window of recently-seen request ids, sized for ~100k live entries.
var recent = new CuckooFilter<long, Int64WangHasher>(100_000, 0.001);

void OnRequest(long id)
{
    if (recent.Contains(id))
        return;                 // probably a retry — drop it
    recent.Add(id);
    Process(id);
}

void OnExpire(long id) => recent.Remove(id);   // shrink the window — Bloom cannot do this
```

---

## XorFilter&lt;T, THasher&gt;

A **build-once, immutable** **probabilistic** set membership filter that is **smaller and
faster to query** than `BloomFilter` or `CuckooFilter` at the same false-positive rate,
parameterized on a custom hash provider. Like the other filters it answers "is this element
*possibly* in the set?" with **no false negatives** and a bounded false-positive rate — but
it is the *static* member of the family: the whole element set is supplied once at
construction and the filter is then immutable (there is **no `Add`, `Remove`, or `Clear`**).

```csharp
public class XorFilter<T, THasher>
    where THasher : struct, IHashProvider<T>
```

### How it works

The structure is the **xor filter** of Graf &amp; Lemire (*"Xor Filters: Faster and Smaller
Than Bloom and Cuckoo Filters"*, ACM JEA 2020). The backing store is a byte array of
`3 · blockLength ≈ 1.23 · n` 8-bit fingerprints, split into three equal segments; each
element maps to one slot in each segment (`h0`, `h1`, `h2`), and the filter is built so that

```
fingerprint(x) == store[h0] XOR store[h1] XOR store[h2]
```

holds for every element `x` of the set. Construction assigns the fingerprints by **peeling**
the 3-uniform hypergraph of element→slot incidences (repeatedly claiming a slot touched by
exactly one remaining element, then back-filling in reverse), retrying with a fresh internal
seed on the rare peel failure. A query recomputes the three slots and the fingerprint from a
**single** `IHashProvider<T>.Hash` call and compares — exactly **three memory probes and two
XORs**, with no probe loop and no data-dependent branch.

> **Hash entropy.** The 64-bit element key comes from the hasher's own `Hash64` when it
> implements [`IHashProvider64<T>`](hashing.md#ihashprovider64t), and otherwise from widening
> its 32-bit code with `fmix64`. Widening spreads the code over the 64-bit range but creates
> no entropy: the reachable space stays 2<sup>32</sup>, which puts a floor of roughly
> `n / 2^32` under the realized false-positive rate — and, because the construction
> deduplicates on the key, elements that share one are silently merged. An absent element whose
> 32-bit code matches a stored one always tests present, which adds about `n / 2^32` to the
> 0.39% fingerprint rate: 0.02% at a million elements, 0.23% at ten million (≈ 0.62% in all).
> From about a million elements, use a 64-bit hasher such as `StringXxHash3Hasher` or
> `Int64WangHasher`.

### Xor vs. Bloom vs. Cuckoo

| | `BloomFilter` | `CuckooFilter` | `XorFilter` |
|---|---|---|---|
| No false negatives | ✅ | ✅ | ✅ |
| Mutable after build (`Add`) | ✅ | ✅ | ❌ (build-once) |
| Delete individual elements | ❌ | ✅ | ❌ |
| Lookup cost | `k` bit probes | ≤ 2 buckets | **3 probes + 2 XORs (branch-free)** |
| Bits per element (@ ~0.4%) | ~12–14 | ~12 | **~9.84** |

Reach for `XorFilter` when the element set is **known up front and does not change** — static
allow/deny lists, a precomputed "have I seen this key?" gate in front of an expensive exact
lookup, read-only shard membership. If the set grows over the filter's lifetime use
`BloomFilter`; if it also shrinks use `CuckooFilter`; if you need exact membership or to
enumerate the elements use `FrozenCeleritySet` / `CeleritySet`. For a fixed set above about
twenty thousand elements, [`BinaryFuseFilter`](#binaryfusefiltert-thasher) is the same filter
in less memory (≈ 9.0 bits per element at a million).

### Sizing and the false-positive rate

The fingerprint width is fixed at **8 bits**, so the false-positive probability is a constant
`1 / 2⁸ ≈ 0.39%`, independent of the element count — unlike a Bloom filter, an xor filter does
not degrade as it fills; it is sized exactly for its element set at build time. The store is
`3 · blockLength ≈ 1.23 · n` bytes (`SlotCount`), giving ≈ 9.84 `BitsPerElement`.

### Constructor

```csharp
public XorFilter(IEnumerable<T> source)
```

Builds a filter holding exactly the elements of `source`. Because the source is a *set*, the
constructor **deduplicates internally**: two elements that hash to the same 64-bit value
collapse to one entry (harmless — both still test present), so `Count` is the number of
*distinct* element hashes, which can be below the source length.

**Throws:**

- `ArgumentNullException` if `source` is `null`.
- `InvalidOperationException` if the peel fails under every seed in its retry budget. An
  ordinary input fails a seed only occasionally, so this takes a source built to do it: the seed
  schedule is fixed, and a caller who controls the element hashes can plant one fully colliding
  pair per seed. That needs no inversion when the hasher's output can be computed offline, as it
  can for every Celerity hasher except `DefaultHasher<T>` over a type whose hash code is
  randomized per process, such as `string` (the keyed string hashers carry fixed, built-in keys):
  a pair can then be found by brute force. Treat a source an adversary controls as able to raise
  this exception.

### Methods and properties

- `bool Contains(T item)` — `false` ⇒ definitely absent (no false negatives); `true` ⇒
  probably present, subject to the ~0.4% false-positive rate.
- `int Count { get; }` — the number of distinct element hashes represented (the deduplicated
  element count).
- `int SlotCount { get; }` — the number of 8-bit fingerprint slots (`3 · blockLength`), which
  is also the filter's size in bytes.
- `const int FingerprintBits` — the fingerprint width in bits, fixed at 8 for every instance,
  so it is a constant on the type rather than an instance property (unlike `CuckooFilter`,
  whose width is chosen per filter).
- `double FalsePositiveRate { get; }` — the fixed theoretical rate, `1 / 2⁸ ≈ 0.0039`.
- `double BitsPerElement { get; }` — the storage cost per represented element
  (`SlotCount · 8 / Count`), ≈ 9.84 for a well-sized filter; `0` for an empty filter.

### Default-element handling

Because the filter stores fingerprints, not keys, it needs **no out-of-band handling** for
`default(T)` — a zero `int`, `Guid.Empty`, or the empty string is hashed like any other
element. A `null` reference is mapped to a fixed base hash so the filter never invokes the
hasher with `null` (the string hashers throw on `null`).

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A precomputed allow-list of known-good API keys, built once at startup and never mutated.
string[] issuedKeys = LoadIssuedApiKeys();
var known = new XorFilter<string, StringXxHash3Hasher>(issuedKeys);

bool MightBeIssued(string apiKey)
{
    // A false ends the request immediately (no false negatives); a true falls through to the
    // authoritative — and more expensive — exact lookup, wrong only ~0.4% of the time.
    if (!known.Contains(apiKey))
        return false;
    return Database.ApiKeyExists(apiKey);
}
```

---

## BinaryFuseFilter&lt;T, THasher&gt;

A **build-once, immutable** **probabilistic** set membership filter, and the successor to
[`XorFilter<T, THasher>`](#xorfiltert-thasher): the same 8-bit fingerprint, the same
**no false negatives** and fixed ~0.39% false-positive rate, the same three-read lookup — but
**smaller for large sets and faster to query**. Like `XorFilter` there is **no `Add`, `Remove`,
or `Clear`**: the element set is supplied once and the filter is then read-only.

```csharp
public class BinaryFuseFilter<T, THasher>
    where THasher : struct, IHashProvider<T>
```

### How it works

The structure is the **binary fuse filter** of Graf &amp; Lemire (*"Binary Fuse Filters: Fast and
Smaller Than Xor Filters"*, ACM JEA 2022). The query is an xor filter's —

```
fingerprint(x) == store[h0] XOR store[h1] XOR store[h2]
```

— and construction is the same peel. What changes is where the three slots are. An xor filter
cuts its store into three thirds and puts one slot of every element in each. A binary fuse filter
cuts it into **many segments of a power-of-two length** and puts an element's three slots in
**three consecutive segments**: `h0` anywhere in the first `segmentCount` segments, `h1` and
`h2` one and two segments further on. Two things follow.

- **Fewer spare slots.** The locality makes the peel converge with less headroom, so the store
  tends to `1.125 · n` bytes for a large set, against an xor filter's `1.23 · n`.
- **Faster lookups.** On an Apple M4 a `Contains` was about **1.34x faster** than `XorFilter`'s
  at both 1,000 and 100,000 elements, for hits and misses alike, and about 3x faster than a
  `HashSet<int>` at 100,000 (at 1,000 it ties the hash set on hits and is 1.19x slower on misses).
- **About the same build cost.** Construction counting-sorts the hashed keys by segment before
  peeling, but at these sizes that bought no speed: the build was 1.25x slower than
  `XorFilter`'s at 1,000 elements and 1.06x slower at 100,000, both dominated by deduplicating
  the source and by the peel itself. Either filter builds several times slower than a
  `HashSet<int>`; they are for sets that are built rarely and read often.

### Choosing between it and `XorFilter`

**The saving is a large-set effect.** The slot factor the peel needs rises as the set shrinks —
`max(1.125, 0.875 + 0.25 · ln(10⁶) / ln n)`, the paper's sizing rule — so the two filters are
about the same size at twenty thousand elements, and below that the fuse filter is the larger
one:

| Elements | `XorFilter` bits/element | `BinaryFuseFilter` bits/element |
|---:|---:|---:|
| 1,000 | 10.08 | 11.26 |
| 10,000 | 9.86 | 10.24 |
| 20,000 | 9.85 | 9.83 |
| 100,000 | 9.84 | 9.50 |
| 1,000,000 | 9.84 | 9.04 |

Use `XorFilter` below about twenty thousand elements and `BinaryFuseFilter` above it.
`BitsPerElement` reports what a built filter actually costs.

> **Hash entropy.** As for `XorFilter`: the 64-bit key is the hasher's own `Hash64` when it
> implements [`IHashProvider64<T>`](hashing.md#ihashprovider64t), and otherwise the 32-bit code
> widened with `fmix64`, which leaves the reachable space at 2<sup>32</sup>. An absent element
> whose 32-bit code matches a stored one always tests present, which adds about `n / 2^32` to the
> 0.39% fingerprint rate: 0.02% at a million elements, 0.23% at ten million (≈ 0.62% in all). From
> about a million elements, use a 64-bit hasher such as `StringXxHash3Hasher` or `Int64WangHasher`.

### Constructor

```csharp
public BinaryFuseFilter(IEnumerable<T> source)
```

Builds a filter holding exactly the elements of `source`. The constructor **deduplicates
internally** on the 64-bit element hash, so `Count` is the number of *distinct* element hashes
and the store is sized for that count, not for the source length.

**Throws:**

- `ArgumentNullException` if `source` is `null`.
- `InvalidOperationException` if the peel fails under every seed in its retry budget. An
  ordinary input fails a seed only occasionally, so this takes a source built to do it: the seed
  schedule is fixed, and a caller who controls the element hashes can plant one fully colliding
  pair per seed. That needs no inversion when the hasher's output can be computed offline, as it
  can for every Celerity hasher except `DefaultHasher<T>` over a type whose hash code is
  randomized per process, such as `string` (the keyed string hashers carry fixed, built-in keys):
  a pair can then be found by brute force. Treat a source an adversary controls as able to raise
  this exception.

### Methods and properties

- `bool Contains(T item)` — `false` ⇒ definitely absent (no false negatives); `true` ⇒
  probably present, subject to the ~0.4% false-positive rate.
- `int Count { get; }` — the number of distinct element hashes represented.
- `int SlotCount { get; }` — the number of 8-bit fingerprint slots, which is also the filter's
  size in bytes: whole segments, `segmentCount + 2` of them.
- `const int FingerprintBits` — fixed at 8.
- `double FalsePositiveRate { get; }` — the fixed theoretical rate, `1 / 2⁸ ≈ 0.0039`.
- `double BitsPerElement { get; }` — `SlotCount · 8 / Count`: ≈ 9.0 at a million elements,
  more for smaller sets (see the table above); `0` for an empty filter.

### Default-element handling

As for `XorFilter`: the filter stores fingerprints, not keys, so `default(T)` (a zero `int`,
`Guid.Empty`, the empty string) is an ordinary element, and a `null` reference is mapped to a
fixed base hash so the hasher is never called with `null`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Ten million known-bad URLs, rebuilt nightly and read-only in between. At this size the
// filter costs ~9.0 bits per URL — about 11 MB — where an XorFilter would take ~12 MB.
string[] blockList = LoadBlockList();
var blocked = new BinaryFuseFilter<string, StringXxHash3Hasher>(blockList);

bool ShouldBlock(string url)
{
    // A false lets the request through immediately (no false negatives). About 0.4% of
    // *absent* URLs also pass the filter, so a true is confirmed against the authoritative
    // list, which makes the final answer exact. When most requests are absent, most of the
    // filter's trues are those false positives: the filter's job is to skip the store for
    // the rest.
    return blocked.Contains(url) && BlockListStore.Contains(url);
}
```

---

## RangeFilter

A **build-once, immutable** **range** filter over `ulong` keys. Where the point filters answer
"may this key be present?", it answers **"may any key lie in `[low, high]`?"** — the question a
sorted run, a file segment or a time-partitioned shard asks before paying for a range scan —
with **no false negatives** and a false-positive rate bounded for **every** query.

```csharp
public sealed class RangeFilter
```

### How it works

The construction is the Grafite range filter of Costa, Ferragina &amp; Vinciguerra (*"Grafite:
Taming Adversarial Queries with Optimal Range Filters"*, SIGMOD 2024). The key space is cut
into blocks of `L` consecutive values (`MaxRangeLength`). A key's block number is hashed into a
reduced universe of `r = ⌈n · L / ε⌉` values, and the key's offset inside its block is added on,
modulo `r`:

```
h(x)     = (hash(x / L) + x mod L) mod r
hash(k)  = (((a · k + b) mod 2^128) >> 64) · r >> 64
```

`hash` is Dietzfelbinger's strongly universal multiply-shift — the top 64 bits of `a · k + b`
over 128-bit arithmetic, with `a` and `b` two random 128-bit coefficients — reduced to `[0, r)`
by a multiply-high.

Inside one block the mapping is a shift, so it keeps order and adjacency; across blocks it is a
hash. The `n` mapped values are sorted, deduplicated and stored in an
[`EliasFanoSequence`](#eliasfanosequence). A query of at most `L` values covers at most two
blocks, so its image is at most two runs of consecutive values (each may wrap past `r`), and
each run is answered by one `TryGetLowerBound`.

### The guarantee

A false positive needs a key from some *other* block to land inside the query's image, whose
size is the query's length `ℓ`. The multiply-shift family is pairwise independent: over a random
`a` and `b`, the 64-bit hashes of two distinct blocks are independent and uniform, and the
reduction to `[0, r)` gives each residue at most `2^64 / r + 1` of them. So for any range of
`ℓ ≤ L` values:

```
P(false positive) ≤ ℓ · n · (1/r + 2^-64) ≤ ℓ · ε / L + ℓ · n / 2^64
```

— `ε` (`FalsePositiveRate`) for a range of `L` values and `ε / L` for a single key, plus a second
term below `2^-30` whenever `n · L < 2^34`. The probability is over the hash, not over the
queries, so it holds **whatever the queries look like**, including a range that starts right
after a stored key — the correlated shape that breaks prefix-based range filters, which cannot
tell such a range from the key it follows. It does assume the queries do not depend on `a` and
`b`. By default the constructor draws them from `RandomNumberGenerator` — uniform, and unknown
to whoever picks the queries — which is exactly what the proof needs. Passing a `seed` expands it
into `a` and `b` with SplitMix64 instead: the filter becomes reproducible, but its coefficients
come from only `2^64` possibilities, so the bound is then a heuristic (the measured rates still
match it). Leave `seed` out when an adversary chooses the queries.

Measured on random 64-bit keys (the false-positive suite pins the bound, not these figures): at `L = 64`, `ε = 1%`,
uniformly placed empty ranges of 64 values are reported 1.02% of the time and ranges starting
one past a key 0.97% (a million keys).

### Space

About `log2(L / ε) + 4` bits a key — the `EliasFanoSequence` of `n` values below `r` costs
`floor(log2(r / n))` low bits each, plus about four for its high part and select indexes.

| `L` | `ε` | Bits a key (measured) | vs. a sorted `ulong[]` |
|---|---|---|---|
| 64 | 5% | 13.7 | 4.7× smaller |
| 64 | 1% | 16.2 | 4.0× smaller |
| 1024 | 1% | 20.2 | 3.2× smaller |

An `EliasFanoSequence` of the keys themselves — the exact alternative — costs about
`log2(u / n) + 4` bits, where `u` is the span the keys cover: around 48 bits a key for a million
keys spread over the 64-bit range.

### Exact mode

When the keys span no more than `r` values, storing each key's distance from the smallest one
costs no more than storing its hash, so the filter does that and **every answer is exact**, for
ranges of any length. `IsExact` reports it. This is the dense case — keys on average less than
`L / ε` apart — where a filter has nothing to win.

### Ranges longer than `L`

The smallest and largest key are kept exactly: a range that misses `[min, max]` is always
`false`, and one that overlaps it is clipped to it first. A clipped range longer than `L` spans
more than two blocks and is answered **`true`** without a lookup in the hashed mode — still never
a false negative, but with no bound on the false-positive rate. Size `L` for the longest range
the workload asks about.

### Constructor

```csharp
public RangeFilter(ReadOnlySpan<ulong> keys, long maxRangeLength, double falsePositiveRate, ulong? seed = null)
```

Builds a filter over `keys`, in any order; repeats count once (`Count` is the distinct count).
The keys are copied, so the caller's buffer may be reused. Building sorts the keys and then their
mapped values, `O(n log n)`, in one pooled buffer besides the encoding it keeps. Without a seed
every filter draws fresh coefficients, so its false positives differ from run to run; two filters
built from the same keys, parameters and seed are identical.

**Throws** `ArgumentOutOfRangeException` when `maxRangeLength` is outside
`[1, MaxRangeLengthLimit]` (`2^62`), when `falsePositiveRate` is not strictly between 0 and 1,
or when `distinct keys · maxRangeLength / falsePositiveRate` exceeds `2^62`.

Signed keys map to this order-preserving with `(ulong)key ^ 0x8000_0000_0000_0000`;
non-negative keys, such as timestamps, can be cast directly.

### Methods and properties

- `bool MayContainRange(ulong low, ulong high)` — `false` ⇒ no key lies in the range; `true` ⇒
  one does, or a false positive within the bound above. Throws `ArgumentException` when
  `low > high`.
- `bool MayContain(ulong key)` — the single-key range `[key, key]`, bounded by `ε / L`.
- `int Count { get; }` — the number of distinct keys.
- `long MaxRangeLength { get; }` — `L`.
- `double FalsePositiveRate { get; }` — `ε`, the bound for a range of `L` values; `0` when the
  filter is exact or empty.
- `bool IsExact { get; }` — whether every answer is exact (the exact mode, or no keys).
- `long MemoryUsageInBytes { get; }` — the encoding's size, the `MemoryUsageInBytes` of its
  `EliasFanoSequence`.
- `double BitsPerKey { get; }` — `MemoryUsageInBytes · 8 / Count`; `0` for an empty filter.
- `const long MaxRangeLengthLimit` — `2^62`.

### Cost

A query is one or two `EliasFanoSequence.TryGetLowerBound` calls and a division by `L`; a
range as long as `L` almost always straddles a block boundary, so it usually pays two. The
filter is bought for its size, not its speed. Measured with `RangeFilterBenchmark` on an Apple
M4 (random 64-bit keys, `L = 64`, `ε = 1%`, ranges of 64 values):

| | 1,000 keys | 100,000 keys |
|---|---|---|
| Empty ranges, vs. `Array.BinarySearch` on the sorted `ulong[]` | 4.9× slower | 2.5× slower |
| Ranges holding a key | 2.5× slower | 2.1× slower |
| Build, vs. copying and sorting the array | 2.6× slower | 2.2× slower |

Nearly all of the query time is the two successor searches over the `EliasFanoSequence`, about
80&#160;ns each on this data. Building allocates about a quarter of what the sorted copy does.
The type holds no mutable state after construction, so instances are safe to share across
threads.

### Usage example

```csharp
using Celerity.Collections;

// One filter per sorted segment of a log-structured store, kept in memory while the
// segments stay on disk. Queries ask about ranges of up to 64 values.
var filter = new RangeFilter(segmentKeys, maxRangeLength: 64, falsePositiveRate: 0.01);

IEnumerable<Record> Scan(ulong low, ulong high)
{
    // A false skips the segment's I/O and is always right; a true reads it. Of the empty
    // ranges, about one in a hundred also answers true (fewer if shorter than 64 values),
    // and that read finds nothing.
    if (!filter.MayContainRange(low, high))
        return [];
    return ReadSegment(low, high);
}
```

---

## MinimalPerfectHash&lt;T, THasher&gt;

A **build-once, immutable minimal perfect hash function**: it maps each key of a fixed set of
`n` keys to its own distinct index in `[0, n)`, and stores **none of the keys** — about **3.7
bits per key** at the default `Gamma`. Use it to give each key of a static set a dense slot
in a value array: words to embedding rows, URLs to counters, a build-time symbol table to a
value array.

```csharp
public class MinimalPerfectHash<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The BCL answer to "which slot is this key's?" is a `Dictionary<TKey, int>` or a
`FrozenDictionary<TKey, int>`, and both store every key, so the index costs the keys plus the
table. Measured with a forced full GC around construction, a `FrozenDictionary<string, int>`
over URL-shaped keys retains about **60 bytes per key** (64.5 at 100,000 keys, 60.6 at a
million) on top of the strings it references. `MinimalPerfectHash` retains **0.46 bytes per
key** at both sizes: about **130x less**, and small enough to stay in cache when the
dictionary does not.

> **It does not answer membership.** `GetIndex` returns a distinct index in `[0, Count)` for
> every key of the construction set, but for a key that was **not** in the set it returns
> either `-1` or an arbitrary index in that same range, because there is no stored key to
> compare against. If a lookup can be asked about keys outside the set, store each key (or a
> fingerprint of it) at its index and compare, as the usage example below does. When the
> keys must be stored anyway and memory does not matter, `FrozenDictionary` is simpler.

### How it works

The construction is **BBHash** (Limasset, Rizk, Chikhi &amp; Peterlongo, *"Fast and scalable
minimal perfect hashing for massive key sets"*, SEA 2017). Level 0 is a bit array of `γ·n`
bits. Each key hashes to one position in it; a position hit by exactly one key keeps its bit,
and the keys that collided move on to level 1, sized `γ·`(keys left), and so on until every
key has a bit. A key's index is the number of set bits before its own across all levels, read
from a popcount index kept per 256 bits (12.5% on top of the levels). With `γ = 2` about 61%
of keys settle at level 0, so a member lookup visits 1.6 levels on average: one hash, then a
bit test and a popcount per level.

**Keys sharing a full hash.** Two keys whose 64-bit hashes are equal land on the same
position at every level, so no level can separate them. Construction sorts the hashes once to
find them. A group of keys that all compare equal is one key given more than once and
collapses to a single index. A group holding different keys is a real hash collision, and its
keys go to a small exact table: the keys themselves, sorted by hash and searched with the hash
the lookup already computed, so the hasher still runs once per lookup (`FallbackCount`). With a 32-bit
hasher such collisions are near certain past about 100,000 string keys, because the hasher
reaches only 2<sup>32</sup> values: 221 of a million URL-shaped keys under
`StringFnV1AHasher`. With a 64-bit hasher the table stays empty in practice. Construction
therefore never throws on a valid source.

### Constructors

```csharp
public MinimalPerfectHash(IEnumerable<T> keys)
public MinimalPerfectHash(IEnumerable<T> keys, double gamma)
```

Builds the function over the distinct keys of `keys`. The source is enumerated once, and
duplicates collapse to one index. `gamma` (default `DefaultGamma`, 2.0) is the number of bits
per remaining key each level is sized at, from `MinGamma` (1.0) to `MaxGamma` (10.0). A larger
value settles more keys per level, so construction is faster and lookups visit fewer levels,
at more bits per key. Measured over a million keys, popcount index included: 3.1 bits at
1.0, 3.7 at 2.0 and 4.7 at 3.0. A gamma of 1.0 is the smallest but builds about 4x slower
than 2.0, because it needs 25 levels instead of 14.

**Throws:**

- `ArgumentNullException` if `keys` is `null` (checked before `gamma`).
- `ArgumentOutOfRangeException` if `gamma` is not a number in `[MinGamma, MaxGamma]`. NaN and
  infinity are rejected.

### Methods and properties

- `int GetIndex(T key)` — the key's index: distinct for every key of the set, and in
  `[0, Count)`. For a key outside the set: `-1`, or an index that belongs to another key.
- `int Count { get; }` — the number of distinct keys, which is also the size of the index
  range.
- `double Gamma { get; }` — the bits per remaining key each level was sized at.
- `int LevelCount { get; }` — the number of bit-array levels the construction used. A member
  lookup reads at most this many, and usually one or two.
- `int FallbackCount { get; }` — the number of distinct keys answered from the exact table:
  keys sharing their full 64-bit hash with a different key, and the rare key left over when a
  small late level settles nothing. Zero in practice with a 64-bit hasher.
- `double BitsPerKey { get; }` — the levels and their popcount index, in bits per key; `0`
  for an empty function. The exact table is not included.
- `const double DefaultGamma`, `MinGamma`, `MaxGamma` — 2.0, 1.0 and 10.0.

### Default-key handling

The function stores no keys, so `default(T)` — a zero `int`, `Guid.Empty`, the empty string —
is an ordinary key. A `null` reference is mapped to a fixed hash, so the hasher (the string
hashers throw on `null`) is never called with it.

### Performance

`MinimalPerfectHashBenchmark` maps URL-shaped strings of about 40 characters onto `[0, n)`
with `StringXxHash3Hasher`, against `FrozenDictionary<string, int>`. Each lookup round probes
every key through 16 independent shuffles, so the branch predictor cannot learn which level a
key settles in. Measured on an Apple M4 (.NET 10, default BenchmarkDotNet job):

| Operation | Keys | `FrozenDictionary` | `MinimalPerfectHash` | Ratio |
|---|---:|---:|---:|---:|
| Build | 1,000 | 238 µs | 20.2 µs | **11.7x faster** |
| Build | 100,000 | 24.1 ms | 5.69 ms | **4.2x faster** |
| Lookup, per key | 1,000 | 3.9 ns | 20.5 ns | 5.3x slower |
| Lookup, per key | 100,000 | 10.0 ns | 23.7 ns | 2.4x slower |
| Lookup, per key | 1,000,000 | 46.3 ns | 66.1 ns | 1.43x slower |
| Verified lookup, per key | 1,000 | 3.9 ns | 21.7 ns | 5.6x slower |
| Verified lookup, per key | 100,000 | 10.0 ns | 25.8 ns | 2.6x slower |
| Verified lookup, per key | 1,000,000 | 34.4 ns | 44.1 ns | 1.28x slower |
| Retained memory, per key | 100,000 | 64.5 B | 0.47 B | **138x less** |
| Retained memory, per key | 1,000,000 | 60.6 B | 0.46 B | **130x less** |

The million-key rows come from the same class run with its item count raised; CI measures 1,000
and 100,000. The two million-key lookup categories ran one after the other and both arms
came out about a third faster in the second, so compare the ratio within a row, not times across rows. The memory rows come from a forced full GC before and after construction, since
BenchmarkDotNet reports bytes allocated rather than retained.

`FrozenDictionary` is the stronger of the two BCL baselines for string keys. At build time it
finds a few character positions that tell this key set apart and hashes only those, while the
function hashes every character with XXH3. That is why the frozen dictionary wins lookups at
every measured size, by the most where its table fits in cache. **Read the memory column before the time columns: the function is
the choice when the key → slot index has to be small, not when it has to be the fastest.**
Verifying a key against a stored key array costs a random read into that array, which is
what the `VerifiedLookup` row adds.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A static vocabulary mapped onto rows of an embedding table, built once at startup.
string[] vocabulary = LoadVocabulary();
var slot = new MinimalPerfectHash<string, StringXxHash3Hasher>(vocabulary);

var words = new string[slot.Count];      // the key at each slot, kept to reject unknown words
var vectors = new float[slot.Count][];
foreach (string word in vocabulary)
{
    int i = slot.GetIndex(word);
    words[i] = word;
    vectors[i] = LoadVector(word);
}

float[]? Lookup(string word)
{
    int i = slot.GetIndex(word);
    // -1, or another word's slot, for a word outside the vocabulary.
    return i >= 0 && words[i] == word ? vectors[i] : null;
}
```

When every lookup is known to be a member (a value array keyed by the same set the function
was built from), the stored-key array and the comparison can go, and the slot index costs
about half a byte per key.

---

## BitSet

A dense, fixed-length array of bits packed into 64-bit words. It is the **exact,
deterministic** counterpart to the probabilistic `BloomFilter<T, THasher>`: where a
Bloom filter trades exactness for memory, a `BitSet` stores one bit per index with no
error. It is a drop-in alternative to `System.Collections.BitArray` tuned for two
operations the BCL type does not offer directly:

```csharp
public sealed class BitSet : IEnumerable<bool>
```

- **Population count.** `Count` returns the number of set bits in `O(Length / 64)` using
  a hardware population count per 64-bit word (`BitOperations.PopCount`). `BitArray`
  exposes no cardinality at all, forcing callers into a bit-by-bit loop.
- **SIMD-accelerated bulk boolean ops.** `And` / `Or` / `Xor` / `Not` combine the whole
  vector a `Vector<ulong>` at a time when the hardware accelerates it (falling back to a
  scalar 64-bit-word loop otherwise), where `BitArray` walks 32-bit words.

Bit `i` lives in word `i / 64` at bit position `i % 64`. Any bits in the final word
beyond `Length` are kept clear at all times — after `SetAll`, `Not`, and the bulk
operators — so `Count`, `Any`, and `All` never observe a stray out-of-range bit.

### Constructors

```csharp
public BitSet(int length)
public BitSet(int length, bool defaultValue)
public BitSet(bool[] values)
```

- `BitSet(int length)` — a set of `length` bits, all clear. `length` of `0` is a valid
  empty set.
- `BitSet(int length, bool defaultValue)` — every bit initialized to `defaultValue`.
- `BitSet(bool[] values)` — bit `i` is set iff `values[i]` is `true`; the set's length
  is the array's length.

**Throws:**

- `ArgumentOutOfRangeException` if `length` is negative.
- `ArgumentNullException` if `values` is `null`.

### Methods and properties

- `int Length { get; }` — the number of bits in the set.
- `int Count { get; }` — the number of set bits (population count), in `O(Length / 64)`.
- `bool this[int index] { get; set; }` — gets or sets a single bit.
- `bool Get(int index)` / `void Set(int index, bool value)` — single-bit access; both
  throw `ArgumentOutOfRangeException` for an index outside `[0, Length)`.
- `bool Flip(int index)` — toggles a bit and returns its new value.
- `void SetAll(bool value)` — sets every bit to `value`.
- `void Clear()` — clears every bit (equivalent to `SetAll(false)`).
- `BitSet And(BitSet other)` / `Or` / `Xor` — in-place bitwise combine with another
  equal-length set, returning `this` for chaining. Throw `ArgumentNullException` on a
  `null` argument and `ArgumentException` if the lengths differ.
- `BitSet Not()` — inverts every bit in place (one's complement), returning `this`.
- `bool Any()` — `true` if any bit is set.
- `bool All()` — `true` if every bit is set (an empty set is vacuously `true`).
- `bool None()` — the negation of `Any()`.
- `SetBitEnumerable EnumerateSetBits()` — an allocation-free enumerable over the indices
  of the set bits in ascending order, skipping clear words a whole word at a time and
  locating set bits within a word via `BitOperations.TrailingZeroCount`.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding each bit's
  *value* (`bool`) from index `0` to `Length - 1`, mirroring `BitArray`'s `IEnumerable`.

Both enumerators are invalidated by any structural mutation and throw
`InvalidOperationException` if the set is modified mid-iteration.

### Choosing it

Reach for `BitSet` when you have a **dense set of small integer indices** or a fixed
universe of flags and you care about counting set bits or combining whole vectors:
bitmap indexes, presence/visited masks over a contiguous id space, sieve-style
algorithms, and feature/permission flag sets. If your indices are sparse over a huge or
unbounded domain, a hash-based `IntSet` / `LongSet` is more memory-efficient; if you
only need approximate membership over arbitrary elements at a fraction of the memory,
use `BloomFilter<T, THasher>`.

### Usage example

```csharp
using Celerity.Collections;

// Sieve of Eratosthenes over [0, n): composite[i] == true means i is composite.
int n = 1_000_000;
var composite = new BitSet(n);
for (int p = 2; (long)p * p < n; p++)
{
    if (composite[p]) continue;
    for (int m = p * p; m < n; m += p)
        composite[m] = true;
}

// Flip to "is prime", clear 0 and 1, and count — all without a per-bit loop.
composite.Not();
composite[0] = false;
composite[1] = false;
Console.WriteLine(composite.Count);   // number of primes below n

// Walk the primes directly via the set-bit enumerator (skips runs of composites).
foreach (int prime in composite.EnumerateSetBits())
    Process(prime);

// Bulk set algebra: intersect two equal-length masks in place.
var aMask = new BitSet(n);
var bMask = new BitSet(n);
aMask.And(bMask);                     // SIMD over 64-bit words
```

---

## BitPackedArray

A mutable, fixed-length array of unsigned integers, each stored in exactly `BitsPerValue`
bits (1 to 64), packed end to end into 64-bit words. It covers the widths between
`System.Collections.BitArray` (and this library's `BitSet`), which store one bit per
element, and an `int[]` or `long[]`, which round every value up to a primitive width.

```csharp
public sealed class BitPackedArray : IReadOnlyList<ulong>
```

Use it for a large array of small integers whose range you know. Typical cases are
dictionary-encoded column codes, quantized features, node or symbol ids below some `2^w`,
palette indices, and small counters. A million 20-bit values take 2.5 MB here, against
4 MB as an `int[]` and 8 MB as a `long[]`, and each element is still read and written in
`O(1)`, in place. .NET has no multi-bit integer array narrower than a primitive: `BitArray` is the
one-bit case only, and `BitVector32` packs a few fields into a single 32-bit integer. `BitReader` / `BitWriter` in `Celerity.Primitives` pack arbitrary widths, but as
a sequential stream with no random access or in-place update. `EliasFanoSequence`
compresses further, but only a **sorted** sequence, and it is immutable.

**Layout.** Element `i` occupies bits `[i * w, (i + 1) * w)` of the word array,
least-significant bit first, so an element straddles two words whenever `w` does not
divide 64. One spare word past the last data word is kept zero. Because of it, every read
takes the same two loads, three shifts, an OR and a mask, and never branches on whether the element
straddles. Bits past the last element are also kept zero. The payload is
`ceil(Count * w / 64) + 1` words, which `MemoryUsageInBytes` reports.

**Values that do not fit are rejected, not truncated.** Every write checks the value
against `MaxValue` (`2^w - 1`) and throws when it is wider, because silently keeping its
low bits would corrupt the data with no error. `BitsRequired(maxValue)` picks the width.

### Constructors

```csharp
public BitPackedArray(int length, int bitsPerValue)
public BitPackedArray(IEnumerable<ulong> values, int bitsPerValue)
```

- `BitPackedArray(int length, int bitsPerValue)` creates `length` elements, all zero.
  A `length` of `0` is a valid empty array.
- `BitPackedArray(IEnumerable<ulong> values, int bitsPerValue)` packs `values` in
  enumeration order. A `ulong[]` or a `List<ulong>` itself (not a subclass) is packed
  directly, in one streaming pass that writes a whole word at a time. Any other counted
  collection has its length checked before anything is allocated and is then copied once,
  by enumeration, so one that changes while it is read contributes exactly what it yields.
  Any other sequence is materialized once.

**Throws:**

- `ArgumentOutOfRangeException` if `length` is negative, if `bitsPerValue` is outside
  `[1, 64]`, or if `length` needs more words than one array can hold. Below 64 bits a value
  every `int` length fits; at exactly 64 bits the limit is `Array.MaxLength - 1`, because
  of the padding word.
- `ArgumentNullException` if `values` is `null`.
- `ArgumentException` if a value in `values` is wider than `bitsPerValue` (the message
  names the first one and its position), or if there are more values than one array of
  words can hold at that width.

### Methods and properties

- `int Count { get; }` is the number of elements (the fixed length).
- `int BitsPerValue { get; }` is the width of each element.
- `ulong MaxValue { get; }` is the largest storable value, `2^BitsPerValue - 1`
  (`ulong.MaxValue` at 64 bits).
- `long MemoryUsageInBytes { get; }` is the size of the packed words,
  `(ceil(Count * BitsPerValue / 64) + 1) * 8`. It is payload only: it excludes the array
  header and the instance's own fields, the same accounting `EliasFanoSequence` uses.
- `ulong this[int index] { get; set; }` gets or sets one element.
- `ulong Get(int index)` and `void Set(int index, ulong value)` are single-element access.
  Both throw `ArgumentOutOfRangeException` for an index outside `[0, Count)`, and `Set` also
  throws it for a value above `MaxValue`, leaving the element unchanged.
- `void GetRange(int index, Span<ulong> destination)` unpacks `destination.Length`
  consecutive elements starting at `index`.
- `void SetRange(int index, ReadOnlySpan<ulong> values)` stores `values` into consecutive
  elements starting at `index`. Every value is checked before any is written, so a rejected
  call leaves the array unchanged.

  Both range methods throw `ArgumentOutOfRangeException` for an `index` outside
  `[0, Count]`, and `ArgumentException` when the span runs past the end (or, for
  `SetRange`, holds a value above `MaxValue`).
- `void Fill(ulong value)` sets every element to `value`.
- `void Clear()` sets every element to zero.
- `void CopyTo(ulong[] array, int arrayIndex)` copies every element, under the library's
  [`CopyTo` argument contract](#the-copyto-argument-contract).
- `static int BitsRequired(ulong maxValue)` returns the narrowest width that holds every
  value up to `maxValue`: `floor(log2(maxValue)) + 1`, and `1` for `0`.
- `Enumerator GetEnumerator()` is an allocation-free struct enumerator over the elements in
  index order.

The enumerator is invalidated by any write and throws `InvalidOperationException` if the
array is modified mid-iteration. As with `BitSet`, a write that stores the value already
there still counts as a write, and `Clear()` always invalidates, because establishing that
every element is already zero costs the same scan as clearing it. An empty `SetRange` and
every rejected write leave enumerators valid. The array is not thread-safe.

### Performance

Measured against the `int[]` a caller would otherwise use for 20-bit values (the narrowest
primitive that fits). These are local default-job runs on Apple Silicon; the CI series on
the dashboard is the contract.

| 20-bit values | 1,024 | 1,000,000 |
|---|---|---|
| Payload vs `int[]` | 1.59x smaller (2,568 B vs 4,096 B) | **1.60x smaller** (2.50 MB vs 4.00 MB) |
| Random read (`this[i]`) | 1.72x slower | 1.59x slower |
| Random write (`this[i] = v`) | 2.06x slower | 1.90x slower |
| Sequential pass (`foreach`) | 2.96x slower | 2.78x slower |
| Build from a `ulong[]` | on par (1.00x), 0.64x the allocation | **1.30x faster**, 0.63x the allocation |

Every access path pays for the packing: a read is two loads, three shifts, an OR and a mask where
the array's is one load, and a write is a read-modify-write of two words. A sequential pass
pays most, about 2.8–3x, because it decodes each element separately where the array's loop
is a plain load. Building is the exception: packing a `ulong[]` streams whole words, so it
writes 1.6x fewer bytes than narrowing the same values into an `int[]`. The footprint is the
case for the type, and the price is a constant factor on each access. These figures clear
all of the pre-registered bars in
[#547](https://github.com/marius-bughiu/Celerity/issues/547) (footprint ≥ 1.55x, reads
≤ 2x, writes ≤ 3x slower).

### Choosing it

Reach for `BitPackedArray` when you hold a **large, fixed-length array of integers with a
known range that is not a primitive width**, and memory or cache footprint is what limits
you. When the width is 8, 16, 32 or 64, a `byte[]`, `ushort[]`, `uint[]` or `ulong[]` is
the same size and faster. When the values are sorted, `EliasFanoSequence` stores them in
fewer bits than their width. When each value is a single flag, use `BitSet`.

### Usage example

```csharp
using Celerity.Collections;

// A dictionary-encoded column: a million rows, each a code into a table of 700,000
// distinct strings. Twenty bits a code instead of an int's 32.
int bits = BitPackedArray.BitsRequired(699_999);           // 20
var codes = new BitPackedArray(1_000_000, bits);

codes[0] = 123_456;
codes.SetRange(1, new ulong[] { 7, 699_999, 0 });
ulong code = codes[2];                                      // 699_999

// codes[3] = 1 << 20;   // throws ArgumentOutOfRangeException: does not fit in 20 bits

// Unpack a block of rows into a buffer for a vectorized scan.
Span<ulong> block = stackalloc ulong[256];
codes.GetRange(0, block);

Console.WriteLine(codes.MemoryUsageInBytes);                // 2,500,008 bytes, vs 4,000,000
```

---

## RankSelectBitVector

```csharp
public sealed class RankSelectBitVector
```

An **immutable** succinct index over a dense bit vector that answers the two positional
queries `BitSet` cannot:

- **`Rank(i)`** — how many bits are set *below* position `i`, in `O(1)`.
- **`Select(k)`** — the position of the `k`-th set bit, in `O(log n)`.

### When *not* to use this — read first

The vector is a **snapshot taken at construction** and the type has no mutating member.
A caller who changes the underlying bits must build a new `RankSelectBitVector`, which
costs `O(Length / 64)`. That makes this the wrong type for anything that mutates while
it queries — free-slot allocators, ECS id compaction, live "visited" sets — where a
rebuild per update is strictly *worse* than the naive counting loop. Use `BitSet` (or
`SparseSet`) there, and snapshot into a `RankSelectBitVector` only once the bits have
settled.

### The documented BCL-beating workload

There is no BCL counterpart at all: `BitArray` exposes neither rank nor select,
`BitOperations.PopCount` is per-word, and .NET ships no succinct data-structure
support — so the honest baseline is the loop a caller writes by hand, popcounting every
word below the query position. That loop is `O(index / 64)`: at the midpoint of a
100-million-bit vector it is roughly 780,000 iterations, which this type replaces with
two index loads and one masked population count, at a cost independent of the position.

The winning workloads are all **build-once**: dense↔sparse index remapping in column
stores (map a dense row ordinal to its position in a sparse column and back), succinct
and compressed tries, and wavelet trees. The library now ships both compositions —
[`SuccinctTrie<TValue>`](#succincttrietvalue) and [`WaveletTree`](#wavelettree) — so
they are worked examples rather than exercises left to the caller. The trie is what the
clear-bit half of the surface exists for: a tree encoded as a unary degree sequence
navigates by `Select0`, so `Rank0` alone could not support it. See the
[rank/select benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=RankSelectBitVector)
on the dashboard, whose baseline arm *is* that hand-rolled loop.

### How it works, and what it costs

The index is two arrays: an `int` per **256-bit superblock** holding the number of set
bits before it, plus a `byte` per **64-bit word** holding the number of set bits before
that word *within its superblock* (at most 192, so a byte suffices — which is what pins
the superblock at 256 bits). `Rank` is then one load from each array plus a single
masked `POPCNT` of the query word. `Select` binary-searches the superblock array, walks
the at most four words inside the chosen superblock, and resolves the position within
that word by a six-step popcount narrowing.

Together the two arrays cost 8 bytes per 32 bytes of vector — **25% over the bits
themselves**, the same price as the classic rank9 layout and the standard cost of an
exact rank that touches a single word. `IndexSizeInBytes` reports the exact figure for a
given instance.

### Constructors

```csharp
public RankSelectBitVector(BitSet bits)
public RankSelectBitVector(int length, ReadOnlySpan<ulong> words)
public RankSelectBitVector(int length, IEnumerable<int> positions)
```

- `RankSelectBitVector(BitSet bits)` — snapshots and indexes an existing `BitSet`. Later
  mutations of `bits` do not affect the vector.
- `RankSelectBitVector(int length, ReadOnlySpan<ulong> words)` — reads packed words,
  where bit `i` is bit `i % 64` of word `i / 64`. The span must hold at least
  `ceil(length / 64)` entries; any further words, and any bits at or beyond `length` in
  the final word, are ignored.
- `RankSelectBitVector(int length, IEnumerable<int> positions)` — sets the bits at the
  given positions, in any order. Repeated positions are idempotent.

**Throws:**

- `ArgumentNullException` if `bits` or `positions` is `null`.
- `ArgumentOutOfRangeException` if `length` is negative, or a position is outside
  `[0, length)`.
- `ArgumentException` if `words` is too short to hold `length` bits.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Length { get; }` | The number of bits in the vector. |
| `int Count { get; }` | The number of set bits. Precomputed at construction, so this is a field read rather than the `O(Length / 64)` scan `BitSet.Count` performs. |
| `int IndexSizeInBytes { get; }` | The size of the rank/select index, excluding the bits themselves — the space price of the constant-time rank. |
| `bool this[int index] { get; }` / `bool Get(int index)` | The value of a single bit. `ArgumentOutOfRangeException` outside `[0, Length)`. |
| `int Rank(int index)` | The number of set bits strictly below `index`, in `O(1)`. `index` runs from `0` to `Length` **inclusive**: `Rank(0)` is `0` and `Rank(Length)` is `Count`. `ArgumentOutOfRangeException` outside that range. |
| `int Rank0(int index)` | The number of *clear* bits strictly below `index` — the complement identity `index - Rank(index)`, with the same bounds. |
| `int Select(int rank)` | The position of the `rank`-th set bit, counting from zero, in `O(log n)`. Satisfies `Rank(Select(k)) == k`. Throws `ArgumentOutOfRangeException` if `rank` is outside `[0, Count)`. |
| `bool TrySelect(int rank, out int position)` | The non-throwing form: returns `false` and sets `position` to `-1` when `rank` is outside `[0, Count)`. |
| `int Count0 { get; }` | The number of *clear* bits — the complement identity `Length - Count`. |
| `int Select0(int rank)` | The position of the `rank`-th **clear** bit, counting from zero, in `O(log n)`. Satisfies `Rank0(Select0(k)) == k`. Throws `ArgumentOutOfRangeException` if `rank` is outside `[0, Count0)`. The padding between `Length` and the end of the final word is clear, but it sits above every clear bit of the vector proper, so an in-range `rank` can never resolve to one. |
| `bool TrySelect0(int rank, out int position)` | The non-throwing form: returns `false` and sets `position` to `-1` when `rank` is outside `[0, Count0)`. |
| `BitSet ToBitSet()` | A new, mutable `BitSet` holding a copy of the indexed bits — the way to edit a vector and rebuild the index over the result. |

The type holds no mutable state after construction, so instances are safe to share
across threads.

### Choosing it

Reach for `RankSelectBitVector` when a bit vector is **filled, frozen, and then queried
many times** by position, and the query is "how many before here" or "where is the k-th
one". If you only need the total set-bit count, `BitSet.Count` already gives it in one
pass with no index. If the bits keep changing, stay on `BitSet` — the rebuild dominates.
If you need prefix *sums over numbers* rather than counts over bits, and the values
mutate, that is `FenwickTree<T>`.

### Usage example

```csharp
using Celerity.Collections;

// A column store keeps values only for the rows that are non-null. `present` marks
// which logical rows those are; `values` is the dense array of just those rows.
var present = new BitSet(rowCount);
foreach (int row in nonNullRows)
    present[row] = true;

// Freeze the presence mask and index it once, after the load has finished.
var index = new RankSelectBitVector(present);

// Logical row -> dense slot: the number of present rows before it.
if (index[row])
    Console.WriteLine(values[index.Rank(row)]);

// Dense slot -> logical row: the inverse direction, in O(log n).
int logicalRow = index.Select(slot);

// Both directions without the index would be a scan of the whole mask.
Console.WriteLine($"{index.Count} present rows, index costs {index.IndexSizeInBytes} bytes");
```

---

## HyperLogLog&lt;T, THasher&gt;

A space-efficient **probabilistic cardinality estimator** parameterized on a custom
hash provider. It answers "roughly how many *distinct* elements have I seen?" from a
fixed array of small registers whose size does **not** grow with the number of
elements, so it counts the distinct values in a stream of any size from a few kilobytes
of memory — where a `HashSet<T>` must store every distinct element to count them.

```csharp
public class HyperLogLog<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The contract is the defining HyperLogLog trade-off:

- **Fixed, tiny memory.** The estimator allocates `m = 2^precision` one-byte registers
  (16&#160;KB at the default precision 14) and never grows, whether it counts a thousand
  distinct elements or a billion.
- **Bounded relative error.** `EstimateCardinality()` returns an *approximate* distinct
  count with a relative standard error of about `1.04 / sqrt(m)` (≈ 0.8% at the default
  precision), rather than an exact value.
- **Add-and-estimate only.** Like a Bloom filter it cannot remove an element or report
  whether a specific element was seen — it tracks only the aggregate distinct count. Use
  `Clear()` to reset, or `UnionWith` to combine two estimators.

### How it works

Each element is hashed to 64 bits, routed to one of the `m` registers by its top
`precision` bits, and the register records the largest "rank" — one plus the number of
leading zeros — seen in the remaining bits. A stream of `n` distinct elements fills the
registers with a predictable rank pattern, and the harmonic mean of `2^register` across
all registers recovers an estimate of `n` (Flajolet et&#160;al., 2007). The estimate
applies the standard small-range **linear counting** correction, so low cardinalities —
where many registers are still zero — are estimated accurately rather than by the
bias-prone raw formula.

### The hash space, and why the hasher choice matters past ~10<sup>8</sup>

The 64-bit hash comes from a **single** hasher call either way, but how much entropy that
call carries depends on the hasher, and the estimator adapts:

- **A hasher implementing [`IHashProvider64<T>`](hashing.md#ihashprovider64t)** — for example
  `Int64WangHasher`, `Int64Murmur3Hasher`, `GuidHasher`, or any of the nine 64-bit `string`
  hashers — supplies all 64 bits directly. The hash space is then 2<sup>64</sup>, which
  dwarfs any realistic cardinality, so no large-range correction is needed and the estimate
  holds its `StandardError` across the whole range. **Use one of these when counting beyond
  ~10<sup>8</sup> distinct elements.**
- **A 32-bit-only hasher** has its code avalanched into 64 bits by the SplitMix64 finalizer.
  That finalizer is a bijection, so it loses nothing — but it also creates nothing: the
  reachable hash space is still 2<sup>32</sup>, and distinct elements start sharing a hash
  as the count approaches it (~0.12% of elements at 10<sup>7</sup>, 1.2% at
  10<sup>8</sup>, 10.8% at 10<sup>9</sup>). The estimator detects this case and applies the
  classical Flajolet **large-range correction**, `−2^32 · ln(1 − E / 2^32)`, which recovers
  the true cardinality from the saturated distinct-hash count.

Either way `Add` costs one hasher call, and the selection is a compile-time type test the
JIT folds away — each instantiation compiles to a single straight-line path, and neither
allocates.

### Constructors

```csharp
public HyperLogLog(int precision = 14)

public HyperLogLog(
    IEnumerable<T> source,
    int precision = 14)
```

The first overload creates an empty estimator with `2^precision` registers. The
`IEnumerable<T>` overload pre-populates it with the source's distinct elements.

`precision` must be between `MinPrecision` (4, `m = 16`) and `MaxPrecision` (16,
`m = 65536`) inclusive. Larger values cost more memory but lower the standard error.

**Throws:**

- `ArgumentOutOfRangeException` if `precision` is outside `[MinPrecision, MaxPrecision]`.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats
  the precision validation, so a `null` source with a bad precision surfaces as
  `ArgumentNullException`.

### Methods and properties

- `void Add(T item)` — adds an element, updating the register its hash routes to. Adding
  an element already represented is a no-op for the estimate (a register only increases).
- `long EstimateCardinality()` — the estimated number of distinct elements, rounded to
  the nearest whole number. An `O(m)` pass over the registers; an empty estimator returns
  `0` exactly.
- `void UnionWith(HyperLogLog<T, THasher> other)` — merges another estimator in place
  (per-register maximum), so this estimator afterwards estimates the cardinality of the
  **union** of both input streams. Unlike a Bloom-filter union this introduces no error
  beyond the usual estimate of the merged set. Throws `ArgumentNullException` on a `null`
  argument and `ArgumentException` if the two estimators have a different `Precision`.
- `void Clear()` — resets every register; preserves the precision and register count.
- `int Precision { get; }` — the register-index precision (`p`).
- `int RegisterCount { get; }` — the number of registers (`m = 2^precision`).
- `double StandardError { get; }` — the relative standard error, ≈ `1.04 / sqrt(m)`.

### Default-element handling

Because the estimator stores only register ranks there is no empty-slot sentinel, so
unlike the hash-table collections it needs **no out-of-band handling** for `default(T)` —
a zero `int`, `Guid.Empty`, or the empty string is hashed and counted like any other
element. A `null` reference is mapped to a fixed base hash so the estimator never invokes
the hasher with `null` (the string hashers throw on `null`), matching the library's
out-of-band-`null` convention.

### Choosing it

Reach for `HyperLogLog` when you need a **distinct count over a large or unbounded
stream** and can tolerate a small, bounded relative error in exchange for fixed,
tiny memory: unique-visitor / unique-event counting, distinct-value cardinality in
analytics and query planners, and deduplicated counting across distributed shards (count
locally, then `UnionWith` the partial estimators). If you need an exact count, to test
membership of a specific element, or to retrieve the stored elements, use a
`HashSet<T>` / `CeleritySet<T, THasher>` instead; for approximate *membership* (rather
than counting), use `BloomFilter<T, THasher>`. If you also need the distinct count of an
**intersection or difference** of two streams, use [`ThetaSketch`](#thetasketcht-thasher):
`HyperLogLog` can only reach those by inclusion–exclusion, whose error is relative to the
union rather than to the answer.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Count distinct visitor ids in a high-volume stream from ~16 KB of registers.
// Int64Murmur3Hasher implements IHashProvider64<long>, so the estimator sees the full
// 2^64 hash space and stays accurate past 10^8 distinct ids.
var uniqueVisitors = new HyperLogLog<long, Int64Murmur3Hasher>();

foreach (long visitorId in eventStream)
    uniqueVisitors.Add(visitorId);

Console.WriteLine(uniqueVisitors.EstimateCardinality()); // ≈ distinct visitors (±0.8%)

// Merge two shards' partial estimators to count distinct across both.
var shardA = new HyperLogLog<long, Int64Murmur3Hasher>(shardAIds);
var shardB = new HyperLogLog<long, Int64Murmur3Hasher>(shardBIds);
shardA.UnionWith(shardB);
Console.WriteLine(shardA.EstimateCardinality());         // distinct across A ∪ B
```

## SlidingHyperLogLog&lt;T, THasher&gt;

A fixed-memory **distinct count over a time window**. It answers "roughly how many distinct
elements have I seen since *t*?" — unique users in the last five minutes, distinct source IPs in
the last hour — for any *t* chosen **at query time**, from memory that never grows with the stream.

```csharp
public class SlidingHyperLogLog<T, THasher>
    where THasher : struct, IHashProvider<T>
```

[`HyperLogLog`](#hyperloglogt-thasher) counts since construction and cannot forget, so a windowed
figure from it means a fresh sketch per window, or a ring of per-bucket sketches that answers only
at bucket granularity. The exact answer is a `Dictionary<TKey, long>` of last-seen timestamps:
memory that grows with every distinct key, and a full scan per windowed count. This type is a
**sliding HyperLogLog** (Chabchoub &amp; Hébrail, 2010) in its rank-indexed form.

- **Any window, chosen per query.** `EstimateCardinality(since)` counts the distinct elements added
  with a timestamp at or after `since`. The sketch is not built for one window length.
- **Same answer as HyperLogLog.** Elements are routed to registers and ranks exactly as
  `HyperLogLog` routes them, and the estimate is computed by the same code.
  `EstimateCardinality()` equals, bit for bit, a `HyperLogLog` of the same precision fed the same
  elements. `EstimateCardinality(since)` equals one fed only the in-window elements. The relative
  standard error is the HyperLogLog one, `≈ 1.04 / sqrt(2^precision)`, for every window.
- **Order-independent and exactly mergeable.** Each cell keeps the maximum timestamp it has seen,
  so adds may arrive out of order and `UnionWith` (an element-wise maximum) gives exactly the
  sketch of the combined stream. Given a deterministic hasher, the merge is byte-identical across
  runtimes.
- **Fixed but larger memory.** `2^precision · (65 − precision)` eight-byte timestamps plus one byte
  per register: **about 1.7&#160;MB at the default precision 12** (≈1.6% error). A plain
  `HyperLogLog` needs 4&#160;KB at that precision. The figure is set at construction and is the same
  whether the window holds a thousand distinct elements or a billion.

### How it works

For each of the `m = 2^precision` registers, and for each rank that register could hold, the sketch
remembers the **latest timestamp** at which an element produced that rank. `Add` hashes once and
does at most two stores: it raises that cell's timestamp, and it raises the register's all-time
rank. A query walks each register down from its all-time rank to the largest rank whose timestamp
is at or after `since`. That walk is about `log2(all-time distinct / in-window distinct)` steps per
register: around 8 for a five-minute window over a day of history, and never more than `65 − precision`. The
resulting ranks go into the ordinary HyperLogLog estimator, including its linear-counting and
large-range corrections. Old timestamps are never purged, because they never need to be: a query
just ignores cells older than its window.

**Timestamps are opaque `long` values that only need to be ordered**: `DateTime.Ticks`, Unix
milliseconds, `Environment.TickCount64`, or an event sequence number all work, and every `long` is
valid, including `long.MinValue`. The window has no upper bound. Each cell keeps only its latest
timestamp, so an element added later than the caller's "now" is still counted.

### Constructor

```csharp
public SlidingHyperLogLog(int precision = 12)
```

`precision` must be between `MinPrecision` (4, `m = 16`) and `MaxPrecision` (16, `m = 65536`,
about 25&#160;MB) inclusive. Each step up roughly doubles the memory and divides the standard error
by √2. The default is lower than `HyperLogLog`'s 14 because every register here carries a timestamp
per possible rank.

There is no `IEnumerable<T>` constructor, because every element needs a timestamp.

**Throws:** `ArgumentOutOfRangeException` if `precision` is outside `[MinPrecision, MaxPrecision]`.

### Methods and properties

- `void Add(T item, long timestamp)` — records `item` as seen at `timestamp`. Never allocates. A
  timestamp older than one already recorded for the item's cell changes nothing.
- `long EstimateCardinality(long since)` — the estimated number of distinct elements added at or
  after `since` (inclusive), rounded to the nearest whole number. It visits all `m` registers, each
  walked down a few ranks as described above, and does not allocate. It returns `0` exactly when nothing was added at or after `since`.
- `long EstimateCardinality()` — the all-time estimate, the same as `EstimateCardinality(long.MinValue)`.
- `void UnionWith(SlidingHyperLogLog<T, THasher> other)` — merges another sketch in place, so that
  every window afterwards covers the union of both streams. It adds no error beyond the usual
  estimate of the union. Throws `ArgumentNullException` on a `null` argument and
  `ArgumentException` if the precisions differ.
- `void Clear()` — forgets every timestamp, keeping the precision.
- `int Precision`, `int RegisterCount`, `double StandardError` — as on `HyperLogLog`.

### Default-element handling and hashing

The same as `HyperLogLog`. There is no empty-slot sentinel, so `default(T)` (a zero `int`,
`Guid.Empty`, the empty string) is counted like any other element. A `null` reference is mapped to
a fixed hash, so the hasher is never called with `null`. A hasher implementing
[`IHashProvider64<T>`](hashing.md#ihashprovider64t) supplies all 64 hash bits, which matters past
~10<sup>8</sup> distinct elements in a window. See
[the HyperLogLog hash-space note](#the-hash-space-and-why-the-hasher-choice-matters-past-108).

### Performance

Against the exact alternative, a `Dictionary<int, long>` of last-seen timestamps written through one
`CollectionsMarshal.GetValueRefOrAddDefault` lookup and counted by a scan over its values, both warm
and allocation-free (`SlidingHyperLogLogBenchmark`, Apple M-series, .NET 10):

| Distinct keys in the window | `Add` (per event stream) | Windowed count |
|---|---|---|
| 1,000 | a tie (1.66 µs both) | **5.0x slower** (2.8 µs vs 0.56 µs) |
| 100,000 | **3.1x faster** | **9.0x faster** (6.1 µs vs 55 µs) |
| 1,000,000 | **5.9x faster** | **88x faster** (6.3 µs vs 555 µs) |

The windowed count costs the same at every size because it visits the 4,096 registers, not the keys.
That is why it loses below a few thousand keys. Against a warm plain `HyperLogLog` at the same precision and with the
same hasher, windowing makes `Add` 1.40x slower at 1,000 keys and 1.53x slower at 100,000 and
1,000,000: that is the cost of the timestamp store. `Add` pulls ahead as the dictionary outgrows the
cache, while the sketch's hot rows stay put. Memory is the larger gap and does not show in
`[MemoryDiagnoser]`, because neither side allocates while measured: at a million keys the dictionary
retains about 28&#160;MB and grows with the window, while the sketch stays at 1.7&#160;MB.

### Choosing it

Reach for `SlidingHyperLogLog` when the question is **how many distinct, recently**: active users
over a trailing window, distinct keys per time slice in a dashboard, or a cardinality alert that
fires when distinct sources in the last minute exceed a threshold. The same sketch serves every
window length. If the window never moves (count since start-up), a plain
[`HyperLogLog`](#hyperloglogt-thasher) is 400x smaller at the same precision. If you need to know
whether a *specific* element was seen recently, use a removable membership filter
(`CuckooFilter`, or `DedupFilter` in `Celerity.Cardinality`). If you need the exact count and the
window holds only a few thousand keys, a last-seen `Dictionary<TKey, long>` is simpler and faster.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Distinct visitors over trailing windows, from a fixed ~1.7 MB.
var visitors = new SlidingHyperLogLog<long, Int64Murmur3Hasher>();

foreach (var e in eventStream)
    visitors.Add(e.VisitorId, e.Timestamp.Ticks);

long now = DateTime.UtcNow.Ticks;
long last5Min = visitors.EstimateCardinality(now - TimeSpan.FromMinutes(5).Ticks);
long lastHour = visitors.EstimateCardinality(now - TimeSpan.FromHours(1).Ticks);
long allTime  = visitors.EstimateCardinality();

// Merge per-node sketches; every window of the result covers both streams exactly.
nodeA.UnionWith(nodeB);
long clusterLast5Min = nodeA.EstimateCardinality(now - TimeSpan.FromMinutes(5).Ticks);
```

## MinHashSketch&lt;T, THasher&gt;

A fixed-size, mergeable **similarity sketch** parameterized on a custom hash provider. It
answers "how much do these two sets overlap?" — the **Jaccard similarity**
`|A ∩ B| / |A ∪ B|` — from two small register arrays whose size does **not** grow with the
sets. The exact answer needs both sets in full: two `HashSet<T>`s and an `O(|A|)`
intersection count, paid again for every pair compared.

```csharp
public class MinHashSketch<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The contract is the MinHash trade-off:

- **Fixed, small memory.** The sketch allocates `m = 2^precision` eight-byte registers
  (2&#160;KB at the default precision 8) and never grows, however large the set.
- **Comparison independent of set size.** `EstimateJaccard` is an `O(m)` pass over two
  register arrays. Build one sketch per document once, then compare sketches pairwise.
- **Approximate answer.** For large sets the estimate has a standard error of about
  `sqrt(J · (1 − J) / m)`, up to `0.5 / sqrt(m)` (≈ 0.031 at the default precision) at
  `J = 0.5`. That is a dispersion, not a hard bound: a single estimate can land further out,
  so leave a margin around any similarity threshold.
- **Add-only.** It cannot remove an element or say whether a specific element was added.
  Use `Clear()` to reset, or `UnionWith` to combine two sketches.

### How it works

This is **one-permutation** MinHash (Li, Owen &amp; Zhang, 2012). Each element is hashed
once to 64 bits. The top `precision` bits pick one of the `m` registers, and the register
keeps the smallest value of the remaining bits it has seen. When two sets share an element,
that element produces the same minimum in its register in both sketches whenever it is the
smallest there in both. That happens with probability equal to the Jaccard similarity.

`EstimateJaccard` counts the registers whose minima match and divides by the number of
registers that are non-empty in at least one sketch. That paper proves this estimator
unbiased. Registers that are empty in both carry no information, so a small set is estimated
from the registers it fills rather than diluted by the empty ones. That makes small sets
typically *more* accurate, not less. The minima of the `k` filled registers are a sample
drawn without replacement from the `n` elements of the union, so the variance is
`J · (1 − J) · (n − k) / (k · (n − 1))`. That finite-population correction reaches zero when
every element has a register to itself, and tends to `J · (1 − J) / m` as the union grows
past `m`.

`Add` costs one hasher call, a shift and a compare. The classic `m`-permutation form needs
`m` hash evaluations per element instead.

Hashing follows [`HyperLogLog`](#hyperloglogt-thasher). A hasher implementing
[`IHashProvider64<T>`](hashing.md#ihashprovider64t) supplies all 64 bits. A 32-bit-only
hasher has its code avalanched by the SplitMix64 finalizer, a bijection, so two elements
collide only when their 32-bit codes do. Two elements whose hashes are equal are the same
element to the sketch.

### Constructors

```csharp
public MinHashSketch(int precision = 8)

public MinHashSketch(
    IEnumerable<T> source,
    int precision = 8)
```

The first overload creates an empty sketch with `2^precision` registers. The
`IEnumerable<T>` overload adds every element of the source. Duplicates do not change the
sketch.

`precision` must be between `MinPrecision` (4, `m = 16`) and `MaxPrecision` (16,
`m = 65536`) inclusive. Larger values cost more memory but lower the standard error.

**Throws:**

- `ArgumentOutOfRangeException` if `precision` is outside `[MinPrecision, MaxPrecision]`.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats
  the precision validation, so a `null` source with a bad precision surfaces as
  `ArgumentNullException`.

### Methods and properties

- `void Add(T item)` — adds an element, lowering the register its hash routes to when the
  element's value is the smallest that register has seen. Adding an element already
  represented does not change the sketch.
- `double EstimateJaccard(MinHashSketch<T, THasher> other)` — the estimated Jaccard
  similarity, in `[0, 1]`. An `O(m)` pass; symmetric. It returns `0` whenever exactly one
  sketch is empty, and `1` when both are. Two empty sets are identical, and the choice keeps
  a sketch's similarity to itself at `1` in every state. Throws `ArgumentNullException` on a
  `null` argument and `ArgumentException` if the two sketches have a different `Precision`.
- `void UnionWith(MinHashSketch<T, THasher> other)` — merges another sketch in place
  (per-register minimum), so this sketch afterwards summarizes the **union** of both sets.
  That is exactly the sketch the combined stream would have produced, so the merge adds no
  error. Same exceptions as `EstimateJaccard`.
- `void Clear()` — resets every register; preserves the precision and register count.
- `bool IsEmpty { get; }` — whether no element has been added since construction or the
  last `Clear()`. An `O(m)` scan.
- `int Precision { get; }` — the register-index precision (`p`).
- `int RegisterCount { get; }` — the number of registers (`m = 2^precision`).
- `double StandardError { get; }` — the largest standard error for large sets,
  `0.5 / sqrt(m)`. A dispersion, not a bound on a single estimate; small sets are typically
  estimated more tightly.

### Default-element handling

The sketch stores register minima, not elements, so there is no empty-slot sentinel among
the elements. `default(T)` — a zero `int`, `Guid.Empty`, or the empty string — is hashed
like any other element. An empty register is marked by a value no hash can produce, so no
element is ever mistaken for one. A `null` reference is mapped to a fixed base hash so the
sketch never invokes the hasher with `null`, matching the library's out-of-band-`null`
convention.

### Performance

Two sets of `ItemCount` elements each sharing half of them (`J = 1/3`), against two
`HashSet<int>`s and an exact intersection count. Local default-job run on Apple Silicon. The
CI series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) is the
contract.

| Operation | 1,000 elements | 100,000 elements |
| --- | ---: | ---: |
| Compare two built sets (`EstimateJaccard` vs exact intersection) | 85.6 ns vs 2,146 ns (25x) | 84.8 ns vs 794,501 ns (~9,400x) |
| Build one set (`Add` × n vs `HashSet<int>.Add` × n) | 0.96 µs vs 5.96 µs (6.2x) | 84.6 µs vs 1,265 µs (15x) |
| Allocated per build | 2,072 B vs 58,600 B | 2,072 B vs 4,830,468 B |

The comparison is flat because it reads `m` registers whatever the set size. The build gap is
partly the `HashSet` growing from empty (the same shape as `HyperLogLog`'s benchmark), but the
sketch also never grows. What the sketch gives up is exactness: here the answer carries a
standard error of about 0.029.

### Choosing it

Reach for `MinHashSketch` when you need to **compare sets for overlap** and can tolerate a
small absolute error in exchange for fixed memory and set-size-independent comparison.
Typical uses are near-duplicate detection over document shingles, deduplicating crawled
pages, audience or basket overlap ("users who saw X also saw Y"), and comparing log windows.
Merge per-shard sketches with `UnionWith`.

Use something else when:

- you need the **exact** intersection, or the elements themselves: two `HashSet<T>`s;
- you need the **size** of a set, not its overlap with another: `HyperLogLog<T, THasher>`;
- you need the **size of the overlap** (`|A ∩ B|`, or `|A \ B|`) rather than its ratio:
  [`ThetaSketch`](#thetasketcht-thasher);
- you need **membership** of one element: `BloomFilter<T, THasher>`;
- you need the sets **similar to one set** among many stored ones: index the sketches in a
  [`MinHashLshIndex`](#minhashlshindextkey-t-thasher) instead of comparing against each;
- one set is tiny. With a handful of elements the exact intersection is already cheap, and
  the sketch's error is that of the few registers they fill.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// One sketch per document, built once from its word 3-shingles.
static MinHashSketch<string, StringXxHash64Hasher> Sketch(string text)
{
    string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var sketch = new MinHashSketch<string, StringXxHash64Hasher>(precision: 8);
    for (int i = 0; i + 2 < words.Length; i++)
        sketch.Add($"{words[i]} {words[i + 1]} {words[i + 2]}");
    return sketch;
}

var a = Sketch(documentA);
var b = Sketch(documentB);

// O(256) whatever the document sizes. The standard error is up to ~0.03, and that is not a
// hard bound, so keep the threshold clear of the decision you can't afford to get wrong.
if (a.EstimateJaccard(b) > 0.8)
    Console.WriteLine("near-duplicate");

// Sketch of A ∪ B, exactly as if built from both documents.
a.UnionWith(b);
```

## MinHashLshIndex&lt;TKey, T, THasher&gt;

A **near-duplicate search index** over [`MinHashSketch`](#minhashsketcht-thasher)es. It
stores one sketch per key and, given a query sketch, returns the keys whose sets are
*likely* to be similar to it without comparing the query against every stored sketch.
`MinHashSketch` makes comparing two sets cheap, but finding the near-duplicates of one set
among `n` stored ones is still `n` calls to `EstimateJaccard`, and deduplicating a corpus is
`n²` of them. .NET has nothing that indexes similarity.

```csharp
public class MinHashLshIndex<TKey, T, THasher> : IReadOnlyCollection<TKey>
    where TKey : notnull
    where THasher : struct, IHashProvider<T>
```

The contract:

- **Query cost follows matching bucket hits.** A query densifies and hashes the sketch once
  and reads one bucket per band, including false-positive candidates. It need not scan every
  stored sketch, but large buckets can still make a query costly. On the benchmark corpus below,
  query time was about the same at 100,000 stored sets as at 1,000.
- **Approximate in both directions.** The ideal independent-MinHash model returns a pair
  with Jaccard similarity `J` with probability `1 − (1 − J^r)^b` (`CandidateProbability`).
  This index's registers are dependent, so the curve is a tuning model, not a recall guarantee.
  A similar pair can be missed, and a dissimilar one returned. Candidates are not verified, so
  check the ones you act on with `EstimateJaccard` or against the exact sets.
- **Indexes a snapshot.** `Add` bands the sketch as it is at the time of the call and keeps
  no reference to it. To re-index a changed sketch, `Remove` the key and add it again.

### How it works

This is the classic **banding** technique (Leskovec, Rajaraman &amp; Ullman, *Mining of
Massive Datasets*, ch. 3). The first `b · r` registers are split into `b` bands of `r`
registers each, and each band is hashed to a bucket. Two sketches are candidates when they
agree on every register of at least one band. For independent MinHash registers with agreement
probability `J`, the candidate probability is an S-curve in `J`: near 0 well below its knee,
near 1 well above it, with the knee close to `(1/b)^(1/r)`. One-permutation registers are
dependent, especially after densifying small sets, so actual candidate rates can differ.

The threshold constructor chooses `b` and `r` with `GetOptimalParameters`, which tries the
pairs with `b · r ≤ 2^precision` whose proxy knee `b^(-1/r)` is within 0.25 of the threshold.
It keeps the one with the lowest numerically estimated false-positive area (the model's curve
integrated below the threshold) plus false-negative area (one minus the curve, integrated
above it). This weights both areas equally over a uniform similarity axis. Adaptive integration
has a finite depth limit, and the restricted search does not certify a global optimum or
workload recall. At the default precision 8, a 0.5 threshold gives 42 bands of 6 rows and a
0.8 threshold 17 bands of 15.

`MinHashSketch` is a one-permutation sketch, so a set with fewer elements than registers
leaves some registers empty. Two small sets would then agree on any band of empty registers
whatever they contain, and every short document would land in the same buckets. The index
**densifies** the registers it bands instead: an empty register borrows the value of the
first non-empty register in a fixed pseudo-random order of its own. This affine-probe variant
is inspired by the densification literature (Shrivastava, *Optimal Densification for Fast and
Accurate Minwise Hashing*, ICML 2017); no variance-optimality guarantee is asserted for this
variant. Under ideal random element hashing without collisions, the per-register agreement
probability is `J`. Each output chooses the minimum under a fixed ordering of element hashes,
so the minimum of two sets' union is equally likely to be any element and belongs to their
intersection with probability `J`. This marginal property does not imply independent registers.
The sketch itself is not changed. For `m` registers, densifying takes expected `O(m^1.5)` work
under uniformly distributed occupied bins, with a deterministic `O(m²)` worst-case bound.
Sketches of the empty set have nothing to borrow, so they all share every bucket and
are returned for each other, consistent with `EstimateJaccard` reporting `1` for two empty
sketches.

### Constructors

```csharp
public MinHashLshIndex(
    double threshold,
    int precision = 8,
    IEqualityComparer<TKey>? keyComparer = null)

public MinHashLshIndex(
    int bandCount,
    int rowsPerBand,
    int precision = 8,
    IEqualityComparer<TKey>? keyComparer = null)
```

The first overload chooses a layout around `threshold` using the model above. The second
takes the band layout directly. `precision` is the `MinHashSketch.Precision` every added or queried sketch must
have. Keys are compared with `keyComparer`, or `EqualityComparer<TKey>.Default`.

**Throws:** `ArgumentOutOfRangeException` if `threshold` is not strictly between 0 and 1,
`precision` is outside `[4, 16]`, `bandCount` or `rowsPerBand` is below 1, or
`bandCount · rowsPerBand` exceeds `2^precision`.

### Methods and properties

- `void Add(TKey key, MinHashSketch<T, THasher> sketch)` — indexes `key` under the sketch's
  current registers. Throws `ArgumentException` if the key is already present.
- `bool TryAdd(TKey key, MinHashSketch<T, THasher> sketch)` — the same, returning `false`
  and changing nothing if the key is already present.
- `bool Remove(TKey key)` — removes the key from every bucket; `false` if it was absent.
- `bool ContainsKey(TKey key)`, `int Count { get; }`, `void Clear()` — the usual
  members. `Clear()` keeps the capacity, and clearing an empty index does not invalidate
  enumerators.
- `int Query(MinHashSketch<T, THasher> sketch, ICollection<TKey> results)` — passes each
  candidate to `results.Add` once and returns how many it passed. A destination that ignores
  keys it already holds, like a `HashSet<T>` reused across queries, can grow by less. A key
  matching several bands contributes one hit per matching band before deduplication. After the
  densify-and-hash pass and bucket walks, sorting costs `O(h log h)` and the temporary hit buffer
  takes `O(h)` space for `h` total band hits, at most `Count · BandCount`. This can be much larger
  than the number of distinct candidates when many sketches match many bands. Small scratch
  buffers use the stack; larger ones are rented and returned. With suitable buffers available in
  the pool, the query allocates no managed scratch, but a first, larger or contended query can
  allocate; `results` may also grow. A query does not modify the index, so concurrent queries
  with no concurrent writer are safe.
- `List<TKey> Query(MinHashSketch<T, THasher> sketch)` — the same, into a new list.
- `double CandidateProbability(double jaccard)` — `1 − (1 − J^r)^b`, the candidate probability
  under the ideal independent-MinHash model, not a recall guarantee for the index.
- `static (int BandCount, int RowsPerBand) GetOptimalParameters(double threshold, int precision)`
  — the search the threshold constructor runs: several milliseconds at precision 8 and a
  second or more at 16. To build many indexes with one layout, call it once and use the
  explicit constructor.
- `int BandCount`, `int RowsPerBand`, `int Precision`, `IEqualityComparer<TKey> KeyComparer`.
- `GetEnumerator()` — a struct enumerator over the keys, in no particular order.

Every method that takes a sketch throws `ArgumentNullException` for a `null` sketch and
`ArgumentException` if its precision differs from the index's. `null` keys throw
`ArgumentNullException`.

### Performance

100,000 or 1,000 stored sets of 200 random elements, sketched at precision 8. Every 100th set
is an original followed by four copies with 10% of their elements replaced (`J ≈ 0.82`); the
rest are unrelated. Each invocation runs 16 queries spread over the originals (at 1,000 sets
there are only ten, so some appear twice). The baseline is
`MinHashSketch`'s own answer: a `List` of sketches scanned with `EstimateJaccard`, keeping
those at or above 0.5. The index is built for the same 0.5 threshold, and both sides return
the original and its four copies. Local default-job BenchmarkDotNet run on an Apple M4,
.NET 10. The CI series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/)
is the contract.

| 16 queries | 1,000 stored sets | 100,000 stored sets |
| --- | ---: | ---: |
| `MinHashLshIndex.Query` | 22.9 µs | 24.9 µs |
| `List` scan with `EstimateJaccard` | 5,470 µs (239x) | 538,838 µs (~21,600x) |
| Allocated | 0 B vs 0 B | 0 B vs 0 B |

On this corpus, the scan grows linearly with the stored sets while the index touches
roughly the same number of band hits. A corpus with more matching bucket entries increases
query work and scratch storage; these timings do not imply constant cost as the index grows.
Building and retaining the index also cost time and memory. A Stopwatch probe at 100,000 keys measured adds at
about 5 µs each at 42 bands (a 0.5 threshold) and 3 µs at 17 bands (0.8), and the index
retained about 2.2 KB and 0.9 KB per key, including growth slack. That is on top of any
sketches you keep to verify candidates.

### Choosing it

Reach for `MinHashLshIndex` when you hold **many** sets and need the ones similar to a given
set: deduplicating a crawled-page or document corpus, finding near-copies of a record,
grouping by overlap. Build a sketch per set, index them, and verify the candidates a query
returns.

Use something else when:

- you compare **one pair** at a time: `MinHashSketch.EstimateJaccard` directly;
- only **exact** duplicates matter: hash the whole set and use a dictionary;
- you have a few hundred sets: an `EstimateJaccard` scan is short, and it has no banding
  misses (it is still an estimate, with the sketch's error);
- a missed near-duplicate is unacceptable: compare the exact sets. Choosing a layout whose
  ideal curve is higher at your verification cut-off can be a useful tuning starting point,
  but measure recall on your corpus; neither the index nor a sketch scan can rule out misses.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

static MinHashSketch<string, StringXxHash64Hasher> Sketch(string text)
{
    string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var sketch = new MinHashSketch<string, StringXxHash64Hasher>();
    for (int i = 0; i + 2 < words.Length; i++)
        sketch.Add($"{words[i]} {words[i + 1]} {words[i + 2]}");
    return sketch;
}

var sketches = new Dictionary<string, MinHashSketch<string, StringXxHash64Hasher>>();
var index = new MinHashLshIndex<string, string, StringXxHash64Hasher>(threshold: 0.7);
foreach (var (url, text) in pages)
{
    var sketch = Sketch(text);
    sketches[url] = sketch;
    index.Add(url, sketch);
}

// Candidates for one new page, verified before use.
var incoming = Sketch(newPageText);
foreach (string url in index.Query(incoming))
{
    if (incoming.EstimateJaccard(sketches[url]) >= 0.8)
        Console.WriteLine($"near-duplicate of {url}");
}
```

## ThetaSketch&lt;T, THasher&gt;

A mergeable **distinct-count sketch with set expressions**, parameterized on a custom hash
provider. Like [`HyperLogLog`](#hyperloglogt-thasher) it estimates how many distinct elements
a stream holds in bounded memory. Unlike it, two sketches can also be **intersected** and
**differenced**: `|A ∩ B|` ("users who visited both pages"), `|A \ B|` ("customers of A who
never bought from B"), and any composition such as `|(A ∪ B) ∩ C|`. The exact answers need
both sets in full: `HashSet<T>`s and an `O(|A|)` membership pass per question.

```csharp
public class ThetaSketch<T, THasher>
    where THasher : struct, IHashProvider<T>

public sealed class CompactThetaSketch<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The contract is the theta-sketch trade-off:

- **Exact, then bounded.** Until it has seen about `1.5 · k` distinct elements
  (`k = 2^precision`, 4,096 by default) the sketch holds every hash and counts exactly.
  After that it holds between `k` and `1.5 · k` eight-byte hash values, 64&#160;KB at most at
  the default precision, however long the stream.
- **Set expressions.** `Compact()` freezes a sketch into an immutable, sorted
  `CompactThetaSketch`; `CompactThetaSketch.Union`, `Intersect` and `Except` combine two of
  them in one merge pass and return another, so expressions compose.
- **Approximate answers with error bars.** A single sketch's relative standard error is about
  `1 / sqrt(k)` (1.6% by default). An intersection or difference is estimated from the share
  of the sample that lands in it, so a result holding a fraction `f` of the union has a
  relative error of about `1 / sqrt(f · k)`. `GetLowerBound` / `GetUpperBound` give an
  approximate confidence interval that reflects this.
- **Add-only.** It cannot remove an element or say whether a specific element was added.

### How it works

This is the K-Minimum-Values **theta sketch** (Dasgupta, Lang, Rhodes &amp; Thaler, 2016).
Each element is hashed once to 64 bits and mapped to a 63-bit sample value. The sketch keeps
every distinct value at or below a threshold `θ` and none above it. While `θ` is `1` that is
every value, and the count is exact. When the sketch holds more than `1.5 · k` values it keeps
the `k` smallest and lowers `θ` to just below the next. The estimate is the retained count
divided by `θ`. `θ` is not a fixed rate chosen in advance: it is set from the data, as the
`(k + 1)`-th smallest hash, so the retained values are not an independent coin flip per
element. The estimator is unbiased all the same; that is the KMV result (`k / U(k+1)` for
the `(k + 1)`-th smallest of `N` uniform hashes has expectation `N`), which the theta-sketch
framework extends to the counts between rebuilds and to the set operations below. The
confidence bounds treat the retained count as binomial at rate `θ`, which is the standard
approximation for these sketches rather than an exact model.

Two sketches built with the same hasher sample the same elements at the same values. Cut both
down to the smaller of their two thresholds and they are samples of their sets taken at one
rate. The values in both are then a sample of the intersection, the values in only the first a
sample of the difference, and the estimate is again the count over `θ`. That is what
`HyperLogLog` cannot do: its registers keep a maximum, not a sample, so the only intersection
it offers is inclusion–exclusion, `|A| + |B| − |A ∪ B|`. That subtracts two large estimates to
get a small one, and its error is relative to the union, not to the answer.

The table is open-addressed with linear probing and starts at 32 slots, doubling while the
sketch is still exact, so a sketch of a small set stays small. Once the sketch samples, an
element whose value is above `θ` costs one hash and one compare and never touches the table,
and `θ` keeps falling as the stream grows, so almost every element of a long stream takes
that path.

Hashing follows `HyperLogLog`. A hasher implementing
[`IHashProvider64<T>`](hashing.md#ihashprovider64t) supplies all 64 bits. A 32-bit-only
hasher has its code avalanched by the SplitMix64 finalizer, a bijection, so two elements
collide only when their 32-bit codes do. Only sketches built with the same `THasher` can be
combined, which the type parameters enforce.

### Constructors

```csharp
public ThetaSketch(int precision = 12)

public ThetaSketch(
    IEnumerable<T> source,
    int precision = 12)
```

The first overload creates an empty sketch. The `IEnumerable<T>` overload adds every element
of the source; duplicates do not change the sketch.

`precision` must be between `MinPrecision` (4, `k = 16`) and `MaxPrecision` (20,
`k = 1,048,576`, a 16&#160;MB table) inclusive. Each step up doubles the memory ceiling and
divides the standard error by about 1.41.

**Throws:**

- `ArgumentOutOfRangeException` if `precision` is outside `[MinPrecision, MaxPrecision]`.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats
  the precision validation, so a `null` source with a bad precision surfaces as
  `ArgumentNullException`.

A `CompactThetaSketch` has no public constructor: get one from `ThetaSketch.Compact()` or as
the result of a set operation.

### Methods and properties

`ThetaSketch<T, THasher>`:

- `void Add(T item)` — adds an element. An element already represented, or one whose value
  is above the threshold, does not change the sketch.
- `double EstimateCardinality()` — the estimated number of distinct elements: the retained
  count over `Theta`. Exact while `IsEstimationMode` is `false`.
- `double GetLowerBound(int standardDeviations)` /
  `double GetUpperBound(int standardDeviations)` — an approximate confidence interval at 1,
  2 or 3 standard deviations: the range between the two bounds covers the true count with
  roughly 68%, 95% or 99.7% confidence. Up to 120 retained values the bounds come from exact
  Poisson tails, which keep their coverage when only a handful of values are retained (a
  sparse intersection) and give an empty estimation-mode result a positive upper bound; they
  are conservative, wider than needed, when `Theta` is close to 1. Above 120 they use the
  Wilson score interval of the binomial. Both equal the exact count in exact mode, and the lower bound is never
  below `RetainedCount`. Throws `ArgumentOutOfRangeException` for any other number of
  standard deviations.
- `void UnionWith(ThetaSketch<T, THasher> other)` — merges another sketch in place, so this
  sketch afterwards summarizes the **union**. The threshold drops to the smaller of the two,
  and the merged sketch keeps every value of either sketch below it, trimmed to this sketch's
  `NominalEntries`. Precisions may differ; the result keeps this sketch's. Merging a sketch
  into itself does nothing. Throws `ArgumentNullException` on `null`.
- `void UnionWith(CompactThetaSketch<T, THasher> other)` — the same for a compact sketch,
  which may be the result of a set expression, so `(A ∩ B) ∪ C` can be accumulated.
- `CompactThetaSketch<T, THasher> Compact()` — an immutable, sorted snapshot, unaffected by
  later adds. Copies and sorts the retained values: `O(n log n)` in `RetainedCount`.
- `void Clear()` — resets to empty. Keeps the precision and the table it has grown to.
- `int Precision { get; }`, `int NominalEntries { get; }` (`k = 2^precision`).
- `int RetainedCount { get; }` — the hash values held: the exact distinct count in exact mode.
- `double Theta { get; }` — the sampling rate, in `(0, 1]`.
- `bool IsEstimationMode { get; }` — whether `Theta` is below `1`.
- `bool IsEmpty { get; }` — whether the sketch summarizes the empty set (`O(1)`).
- `double StandardError { get; }` — `1 / sqrt(k)`, the *nominal* relative standard error in
  estimation mode: that of a sketch fed its stream directly, which holds at least `k` values.
  It is fixed by the precision, so it overstates the accuracy of a sketch holding fewer
  values, such as one that merged in a lower-precision sketch or a sparse set expression. A
  dispersion, not a bound; for merged results read `GetLowerBound` / `GetUpperBound`, which
  are computed from the values actually held.

`CompactThetaSketch<T, THasher>` exposes the same `RetainedCount`, `Theta`,
`IsEstimationMode`, `IsEmpty`, `EstimateCardinality()`, `GetLowerBound(int)` and
`GetUpperBound(int)`, plus three static operations. Each takes two compact sketches, throws
`ArgumentNullException` on `null`, restricts both to the smaller of their thresholds, walks
the two sorted value arrays once (`O(n + m)`), and returns a new compact sketch:

- `Union(a, b)` — `A ∪ B`: every value of either. It keeps all of them, so the result can
  hold as many values as both operands together; to union many sketches in bounded memory,
  accumulate them with `ThetaSketch.UnionWith` instead.
- `Intersect(a, b)` — `A ∩ B`: the values in both. Exactly empty if either operand is.
- `Except(a, b)` — `A \ B`: the values in `a` and not in `b`. Exactly empty if `a` is.

An estimation-mode result with no values, such as an intersection that caught nothing, is not
`IsEmpty`: the sample saw nothing at rate `θ`, but the set may still hold elements it missed,
and `GetUpperBound` says how many.

Neither type is thread-safe for writes; a `CompactThetaSketch` is immutable and safe to share.

### Default-element handling

The sketch stores hash values, not elements, so there is no empty-slot sentinel among the
elements. `default(T)` — a zero `int`, `Guid.Empty`, or the empty string — is counted like
any other element. An empty table slot is marked by `0`, which no sample value can be, since
sample values start at `1`. A `null` reference is mapped to a fixed base hash so the sketch
never invokes the hasher with `null`, matching the library's out-of-band-`null` convention.

### Performance

Two sets of `ItemCount` elements each sharing half of them, against `HashSet<int>`. Local
default-job run on an Apple M4. The CI series on the
[dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) is the contract.

| Operation | 1,000 elements | 100,000 elements |
| --- | ---: | ---: |
| Size of the intersection (`Intersect` of two compact sketches vs a `HashSet.Contains` pass) | 1.71 µs vs 2.18 µs (1.28x) | 10.1 µs vs 818 µs (81x) |
| Build one set (`Add` × n vs `HashSet<int>.Add` × n) | 5.21 µs vs 5.99 µs (1.15x) | 675 µs vs 1,103 µs (1.6x) |
| Allocated per build | 32,744 B vs 58,600 B | 131,097 B vs 4,831,074 B |

At 1,000 elements the sketch is still exact, so the intersection is a sorted merge against
hash probes and the answer is exact too. At 100,000 it samples: the intersection merges the two samples, between 4,096 and
6,144 values each, instead of probing 100,000 elements, and the estimate of the 50,000 shared
elements carries a relative standard error of about 2.8%. The compact snapshots were taken
outside the measured region, which is how they are used: frozen once, queried many times;
`Compact()` itself copies and sorts the retained values. The build stays ahead because once
the sketch samples, most elements are rejected by one compare against the threshold.

The intersection's error grows as the overlap shrinks. In the accuracy tests, at a 1%
overlap of two 100,000-element sets and equal memory (32&#160;KB each), the theta
intersection's error was smaller than `HyperLogLog` inclusion–exclusion's.

### Choosing it

Reach for `ThetaSketch` when you need **distinct counts of set expressions** over data too
large to keep: audience overlap ("users who saw campaign A and campaign B"), retention
("users active last week and this week"), funnel steps, or deduplicated counts sliced by
several dimensions and recombined at query time. Keep one compact sketch per slice, and
answer `|A ∩ B|` or `|A \ B|` from two of them without touching the raw data. Per-shard
sketches merge with `UnionWith`.

Use something else when:

- you only need **one** distinct count, or unions: `HyperLogLog<T, THasher>` is smaller for
  the same error (16&#160;KB for ~0.8% at its default precision, against 64&#160;KB for ~1.6%
  here) and also mergeable;
- you need the **similarity** of two sets as a ratio, from a fixed and smaller footprint:
  [`MinHashSketch`](#minhashsketcht-thasher);
- you need the **exact** answer, or the elements themselves: `HashSet<T>`;
- the intersection is a **tiny** share of the union. Its estimate rests on the few sampled
  values that land in it, so check `GetLowerBound` / `GetUpperBound` before acting on it, or
  raise the precision.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// One sketch per page, built from the user ids that visited it.
var pricing = new ThetaSketch<long, Int64Murmur3Hasher>();
var signup = new ThetaSketch<long, Int64Murmur3Hasher>();
foreach (var visit in visits)
{
    if (visit.Page == "/pricing")
        pricing.Add(visit.UserId);
    else if (visit.Page == "/signup")
        signup.Add(visit.UserId);
}

Console.WriteLine(pricing.EstimateCardinality()); // distinct visitors of /pricing

// Freeze them to combine: who visited both pages, and who visited /pricing but not /signup.
// The sketches keep hashes, not timestamps, so "both" says nothing about which came first.
var p = pricing.Compact();
var s = signup.Compact();
var both = CompactThetaSketch<long, Int64Murmur3Hasher>.Intersect(p, s);
var pricingOnly = CompactThetaSketch<long, Int64Murmur3Hasher>.Except(p, s);

Console.WriteLine($"{both.EstimateCardinality():F0} visited both " +
    $"(95%: {both.GetLowerBound(2):F0}–{both.GetUpperBound(2):F0})");
Console.WriteLine($"{pricingOnly.EstimateCardinality():F0} visited /pricing but not /signup");

// Per-shard sketches merge into one.
pricing.UnionWith(pricingFromOtherShard);
```

## InvertibleBloomFilter

An **invertible Bloom filter** over 64-bit keys, for **set reconciliation**: two parties each
summarize their set in a table sized for how much the sets *differ*, not for how large they
are, and subtracting one table from the other lists every key that only one side holds.

```csharp
public sealed class InvertibleBloomFilter
```

Two replicas holding a million IDs each that differ by a hundred can find those hundred
without either one sending its million. `HashSet<T>.SymmetricExceptWith` computes the same
answer only once both sets are in one place, so one side ships `8 · n` bytes. This table ships
about `30 · d + 660` bytes for a difference of `d` keys, whatever `n` is: 20 bytes a cell, and
about `1.5 · d + 32` cells at the default four hashes. That is 980 bytes for 10 differing keys,
3,700 for 100, and close to 30 bytes a key from a few hundred keys up.

The contract:

- **Sized for the difference.** Pick the cell count with `RecommendedCellCount(d)`. Both
  sides must use the same cell count, hash count and seed.
- **All or nothing.** `TryDecode` lists the whole difference or returns `false` and touches
  neither output. It does not return a partial or wrong list: a wrong answer needs a cell
  holding several keys to pass a 64-bit check-hash test, about a `2^-64` event per cell while
  every key's net count is `−1`, `0` or `+1`. A key added twice to one side and not to the
  other, or removed from a side that does not hold it while the other side holds it, makes the
  decode fail rather than hide another key, except with a probability of about `2^-63` per
  cell. *Keys and seeds* below covers larger counts and the misuse no check can see.
- **Failure means rebuild.** A difference larger than the table was sized for fails to
  decode. Rebuild both sides at a larger size and retry.
- **Keys only.** It stores no keys, so it cannot answer membership or enumerate its contents.
  Keys are `ulong` because a cell XORs them together; reconcile richer items by their 64-bit
  IDs or hashes.

### How it works

This is the structure of Eppstein, Goodrich, Uyeda &amp; Varghese, *"What's the Difference?
Efficient Set Reconciliation without Prior Context"* (SIGCOMM 2011), a specialization of
Goodrich &amp; Mitzenmacher's invertible Bloom lookup table. The table is split into
`HashCount` equal partitions, and every key touches one cell in each. A cell holds a count,
the XOR of the keys in it, and a check-hash sum: each key's 64-bit check hash times its count,
summed modulo `2^64`. `Add` increments the count, XORs in the key and adds its check hash in
each of its cells; `Remove` decrements the count, XORs in the key and subtracts its check hash.

A key present on both sides cancels out of every cell it touches when the filters are
subtracted, so only the difference remains. Decoding *peels* it. A cell whose count is
`±1`, whose check-hash sum is its key's check hash times that count, and whose key routes to
that cell holds exactly one key. That key is reported (`+1`: only in this filter, `−1`: only
in the other) and removed from its other cells, which exposes more such cells. Decoding
succeeds when every cell ends empty. A table past its *peeling threshold* stalls with cells
that each hold several keys, and `TryDecode` reports the failure.

Cell positions and check hashes come from a SplitMix64-style mix keyed by `Seed`. Each
partition reduces the hash with its own multiplier, so two keys that share a cell in one
partition are no more likely to share one in the next.

### Constructors

```csharp
public InvertibleBloomFilter(int cellCount, int hashCount = 4, ulong seed = DefaultSeed)

public InvertibleBloomFilter(
    IEnumerable<ulong> keys,
    int cellCount,
    int hashCount = 4,
    ulong seed = DefaultSeed)
```

The first overload creates an empty filter. The `IEnumerable<ulong>` overload adds every key
of the source; each key should appear once.

`cellCount` is rounded up to a multiple of `hashCount`, so `CellCount` can be up to
`hashCount − 1` larger. It must be between `hashCount` and `MaxCellCount` (67,108,860, the
largest multiple of every supported hash count below `2^26`). `hashCount` must be between
`MinHashCount` (3) and `MaxHashCount` (5). `seed` must match on both sides.

**Throws:**

- `ArgumentOutOfRangeException` if `hashCount` or `cellCount` is out of range.
- `ArgumentNullException` if `keys` is `null` (enumerable overload). This check beats the
  shape validation.

### Methods and properties

- `void Add(ulong key)` — adds a key. The filter cannot tell whether it is already present. A
  key added twice to one side and not to the other sits at `+2` after `Subtract`, which makes
  `TryDecode` fail and `IsEmpty` false rather than hide one of the other side's keys (barring a
  `2^-63` check-hash collision); added twice on one side and once on the other, it nets `+1` and
  decodes as held by the first side only.
- `void Remove(ulong key)` — removes a key. Removing a key that was never added records it as
  a negative key, which `TryDecode` reports among the keys only the other side holds; if the
  other side holds it, its net count is `±2`, which makes the decode fail like a key added
  twice. Removing a key more times than it was added does the same.
- `void Subtract(InvertibleBloomFilter other)` — subtracts `other` in place, cell by cell, so
  this filter afterwards holds the difference: keys only this side added count `+1`, keys only
  `other` added count `−1`, and shared keys cancel. `other` is left unchanged (unless it is
  this filter, which empties it). Throws `ArgumentNullException` on `null` and
  `ArgumentException` if the cell count, hash count or seed differ.
- `bool TryDecode(ICollection<ulong> onlyInThis, ICollection<ulong> onlyInOther)` — lists every
  key with a net count of `+1` into `onlyInThis` and of `−1` into `onlyInOther` (they may be
  the same collection), or returns `false` and leaves both untouched. The filter itself is not
  changed: decoding peels a copy rented from `ArrayPool<T>`. `O(CellCount + d · HashCount)`.
  The keys are added in peel order, which is unspecified.
- `static int RecommendedCellCount(int expectedDifference, int hashCount = 4)` — a cell count
  at which a difference of that many keys decodes at least 99% of the time (see
  [Sizing the table](#sizing-the-table)). Throws `ArgumentOutOfRangeException` for a negative difference, an
  out-of-range hash count, or a result above `MaxCellCount`.
- `int WriteTo(Span<byte> destination)` / `byte[] ToArray()` — serialize the filter (see
  [Wire format](#wire-format)). `WriteTo` throws `ArgumentException` if `destination` is
  shorter than `SerializedSize`, and returns the bytes written.
- `static InvertibleBloomFilter ReadFrom(ReadOnlySpan<byte> source)` — reads a serialized
  filter. Throws `ArgumentException` if `source` is not one: too short, an unknown magic
  number or version, a hash count or cell count out of range or not a multiple of the hash
  count, or a length that does not match the cell count.
- `void Clear()` — empties every cell; keeps the shape and seed.
- `bool IsEmpty { get; }` — whether every cell is empty. After `Subtract`, `true` means every
  key's net count is zero, so the two sets were equal if each side adds each key at most once and
  removes only keys it holds. Keys left at `+2` and `−2` by breaking that rule do not cancel into
  an empty filter, except with a probability of about `2^-63`. Counts divisible by a higher power
  of two cancel more often: keys at `+4` and `−4` that share every cell, about `2^-62` of the
  time (*Keys and seeds* below gives the general rule). An `O(CellCount)` scan.
- `int CellCount`, `int HashCount`, `ulong Seed { get; }` — the shape both sides must share.
- `int SerializedSize { get; }` — `HeaderSize + SerializedCellSize · CellCount` bytes.

### Sizing the table

A large difference decodes almost surely once the table passes the peeling threshold of its
hash count: about `1.22 · d` cells for 3 hashes, `1.30 · d` for 4 and `1.43 · d` for 5. Small
differences need a larger relative margin, most of all with 3 hashes, where two keys sharing
all three cells is likeliest. `RecommendedCellCount` uses:

| Hash count | Cells | Cells for `d = 100` | Worst measured failure rate |
| --- | --- | ---: | ---: |
| 3 | `ceil(2.5 · d) + 64` | 314 | 0.65% |
| **4 (default)** | `ceil(1.5 · d) + 32` | **182** | 0.37% |
| 5 | `ceil(1.7 · d) + 32` | 202 | 0.08% |

The failure rates are the worst over 10,000 seeded trials per size (1,000 for `d` of 2,000
and up), at every `d` in {1, 2, 3, 5, 8, 10, 16, 20, 32, 50, 64, 100, 128, 200, 300, 500,
1,000, 2,000, 5,000, 10,000}. A sweep of every `d` from 1 to 10,000 at the default four hashes
(20,000 trials per size up to 300, 4,000 up to 1,000 and at least 400 beyond) found no size
below 99%: the worst was about 0.34% failure, at `d` of 20 to 35, which matches an ideal random
hypergraph of that shape. Three and five hashes held 99% at every `d` up to 1,000 and every
ninth `d` beyond. Four hashes needs the fewest cells for every difference above 1, which is why it is the
default. When you do not know `d`, the difference in set sizes is a lower bound; past that, a
failed decode is the signal to retry larger.

### Wire format

The type exists to be sent, so its bytes are a contract. All integers are little-endian:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | Magic `"IBF"` and format version `1` (`49 42 46 01`) |
| 4 | 4 | Hash count |
| 8 | 4 | Cell count |
| 12 | 8 | Seed |
| 20 | 20 per cell | Count (4), key XOR (8), check-hash sum (8) |

The check-hash sum is each key's check hash times its count, summed modulo `2^64`, so a cell
holding one key at `−1` stores the two's complement of that key's check hash.

`ReadFrom` validates the shape, not the cells. A tampered or corrupted body reads back as a
filter that fails to decode or, with crafted cells, decodes to keys that were never added; a
crafted table that would make peeling cycle fails rather than hangs. Treat a filter from an
untrusted peer as untrusted input.

### Keys and seeds

Every key, `0` and `ulong.MaxValue` included, is an ordinary key. The filter models a *set* but
stores net counts, so deduplicate each side's keys before adding them, and remove only keys a
side holds; the net counts after `Subtract` are then exactly the set difference. What breaking
that rule does depends on the net count it leaves:

- **A key left at `±2` fails the decode.** That is a key added twice to one side and not to the
  other, or removed from a side that does not hold it (never added there, or removed once more
  than it was added) while the other side holds it. `TryDecode` returns `false` and `IsEmpty`
  returns `false`, because the check-hash sum weighs each key by its count. A doubled key `x`
  that shares a cell with a key `y` at `−1` leaves `2·c(x) − c(y)` there, not the `c(y)` of `y`
  alone at `+1`; colliding keys doubled on opposite sides leave `2·(c(x) − c(y))`, not zero.
  Either passes only if `c(x) ≡ c(y)` modulo `2^63`, about a `2^-63` event per cell. Counts
  divisible by a higher power of two weaken that bound, because the sums are modulo `2^64`. When
  a cell's count and key sum fit a wrong reading (empty, or one key at `±1`), the check-hash sum
  lets it through with a probability of about `2^(r−64)`, where `2^r` is the largest power of two
  dividing every key's gap between its count in that cell when it is checked (its net count,
  unless a wrong peel has already changed it) and the count that reading gives it. So keys at
  `+n` and `−n` that share every cell, for even `n`, cancel whenever `c(x) ≡ c(y)` modulo
  `2^(64−r)`, with `2^r` the largest power of two dividing `n`: keys at `±6` as rarely as keys at
  `±2`, keys at `±12` as often as keys at `±4`. At odd `n` their key sum `x ⊕ y` is never zero,
  so they never cancel. A key at `+9` beside one at `−8` leaves `9·c(x) − 8·c(y)`, which reads as
  `x` alone at `+1` when `8·(c(x) − c(y)) ≡ 0`, about a `2^-61` event. Peeling that `x` leaves
  `x` at `+8` beside `y` at `−8` in the other cells they share, which then read as empty under
  the same condition: gaps of `8`, not the `9` of `x`'s net count.
- **A misuse that leaves a key at `±1` decodes by its net count.** No check can tell it from a
  real difference: a key added twice on one side and once on the other decodes as held by the
  first side only, and a key removed from a side that does not hold it, while the other side
  does not hold it either, decodes as held only by the other side.

Counts are 32-bit and wrap on overflow. Under the rule that is harmless, because the subtraction
and the `±1` test are both exact modulo `2^32`, as the check-hash sums are modulo `2^64`.

The default seed is a fixed constant, so anyone who can choose the keys can choose keys that
collide in every partition; two such keys in the difference stall decoding. If an adversary
picks the keys, agree on a random seed per reconciliation.

### Performance

Two sets of `ItemCount` random keys each that differ by 1% of the set (at least 10 keys), half
on each side, against `HashSet<ulong>`. Local default-job run on an Apple M4. The hash set's
100,000-key build is bimodal by process, so that cell gives its range over five runs. The CI
series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) is the contract.

| Operation | 1,000 keys (`d = 10`) | 100,000 keys (`d = 1,000`) |
| --- | ---: | ---: |
| Reconcile (both filters built, subtracted, decoded vs `HashSet` built from A, then `SymmetricExceptWith(B)`) | 9.14 µs vs 10.7 µs (1.2x) | 897 µs vs 2,760 µs (3.1x) |
| Build one side (`Add` × n vs pre-sized `HashSet<ulong>.Add` × n) | 4.37 µs vs 2.12 µs (2.1x **slower**) | 437 µs vs 370–530 µs (level) |
| Allocated per reconcile | 2.7 KB vs 21.7 KB | 88 KB vs 2,147 KB |
| Bytes one side sends | 980 B vs 8,000 B for its keys | 30,660 B vs 800,000 B |

The win the type exists for is the last row: bytes on the wire scale with the difference, not
the sets. The reconcile arm charges the filter for *both* builds and `HashSet` for no transfer
at all, so it measures only whether that win costs CPU. It does not. The likely reason (not
profiled) is that at 100,000 keys each `Add` touches four cells of a 37 KB table that stays in
cache, while the hash set's 2 MB of buckets and entries do not; at 1,000 keys both fit, and the
hash set's one probe beats four cell updates.

### Choosing it

Reach for `InvertibleBloomFilter` when two parties hold **large, mostly equal sets** of IDs and
need the **keys** they differ by, and moving bytes costs more than CPU: replica anti-entropy,
offline or mobile sync, block or mempool sync, deduplicated backup.

Use something else when:

- both sets are already in one process: `HashSet<T>.SymmetricExceptWith` is exact, needs no
  sizing and cannot fail (the filter's reconcile measured faster at 100,000 keys above, but only
  with a difference it was sized for);
- the sets differ in most of their keys: the filter is then as large as the key list, and the
  key list is simpler;
- you need only *how much* two sets overlap, not which keys differ:
  [`MinHashSketch`](#minhashsketcht-thasher);
- you need to test **membership** of one key: [`BloomFilter`](#bloomfiltert-thasher) or
  [`XorFilter`](#xorfiltert-thasher).

### Usage example

```csharp
using Celerity.Collections;

// Both sides agree on the shape: here, sized for up to 100 differing IDs.
int cells = InvertibleBloomFilter.RecommendedCellCount(expectedDifference: 100);

// On the replica: summarize its IDs and send the bytes (3,700 here, for any number of IDs).
byte[] wire = new InvertibleBloomFilter(replicaIds, cells).ToArray();

// On the primary: subtract the replica's filter from its own and decode.
var primary = new InvertibleBloomFilter(primaryIds, cells);
primary.Subtract(InvertibleBloomFilter.ReadFrom(wire));

var replicaIsMissing = new List<ulong>();
var replicaHasExtra = new List<ulong>();
if (primary.TryDecode(replicaIsMissing, replicaHasExtra))
{
    // Ship replicaIsMissing to the replica; delete replicaHasExtra there.
}
else
{
    // More than ~100 IDs differ: rebuild both sides with RecommendedCellCount(200) and retry.
}
```

## CountMinSketch&lt;T, THasher&gt;

A space-efficient **probabilistic frequency estimator** parameterized on a custom hash
provider. It answers "roughly how many times have I seen this element?" from a fixed grid
of counters whose size does **not** grow with the number of distinct elements, so it
estimates per-element frequencies in a stream of any size from a few kilobytes of memory —
where a `Dictionary<TKey, int>` frequency table must store every distinct key to count it.

```csharp
public class CountMinSketch<T, THasher>
    where THasher : struct, IHashProvider<T>
```

The contract is the defining Count-Min trade-off:

- **Fixed, small memory.** The sketch allocates a `depth × width` grid of counters sized
  from the error parameters and never grows, whether it counts a thousand distinct
  elements or a billion.
- **One-sided error.** `EstimateCount(item)` **never underestimates** an element's true
  frequency. With probability at least `1 − delta` it overestimates by no more than
  `epsilon · TotalCount` (collisions can only inflate counters, never deflate them).
- **Add-and-estimate only.** Like a Bloom filter it has no `Remove` (decrementing a
  counter could push an unrelated element's estimate below its true frequency, breaking the
  never-underestimate guarantee). Use `Clear()` to reset, or `UnionWith` to combine two
  sketches.
- **Saturating counters.** A counter (and `TotalCount`) that would exceed `long.MaxValue`
  clamps there rather than wrapping to a negative value, so the never-underestimate
  guarantee holds even under counts larger than an in-memory sketch could otherwise
  represent (whether reached via `Add(item, count)` or `UnionWith`).

### How it works

The sketch is a grid of `depth` rows × `width` counters. Each element is mapped to one
counter per row; `Add` increments those `depth` counters by the added amount, and
`EstimateCount` returns the **minimum** across them. Because every counter an element
touches accumulates that element's full count plus only non-negative contributions from
colliding elements, the minimum is the tightest of the `depth` overestimates and can never
fall below the truth (Cormode & Muthukrishnan, 2005).

The grid is sized from two error parameters: the relative error factor `epsilon` drives the
per-row counter count `w = ceil(e / epsilon)` (rounded up to a power of two so a column
index is a mask, not a modulo), and the failure probability `delta` drives the row count
`d = ceil(ln(1 / delta))`. The `d` counter columns for an element are derived from a
**single** `IHashProvider<T>` call by double hashing (Kirsch–Mitzenmacher): the 32-bit base
hash is avalanched into 64 bits whose two halves seed the recurrence `g_i = h1 + i·h2`
(the stride forced odd so the rows spread out), so adding rows costs arithmetic, not more
`Hash()` calls.

> **Hash entropy.** The 64 bits come from the hasher's own `Hash64` when it implements
> [`IHashProvider64<T>`](hashing.md#ihashprovider64t), and otherwise from widening its 32-bit
> code. Widening spreads the code over the 64-bit range but creates no entropy: the reachable
> space stays 2<sup>32</sup>, so past ~10<sup>8</sup> distinct elements a growing fraction of
> them share a code and have their counts pooled — an overestimate the `epsilon` budget does
> not account for. Past that scale, use a 64-bit hasher.

### Constructors

```csharp
public CountMinSketch(
    double epsilon = 0.01,
    double delta = 0.01)

public CountMinSketch(
    IEnumerable<T> source,
    double epsilon = 0.01,
    double delta = 0.01)
```

The first overload creates an empty sketch sized for the given error parameters. The
`IEnumerable<T>` overload pre-populates it by adding each element once (so duplicates in the
source raise the estimated count).

`epsilon` and `delta` must each be strictly between 0 and 1. Smaller `epsilon` widens each
row (lowering the error); smaller `delta` adds rows (raising the confidence). The **total**
grid (`depth × width`) is capped at `2^30` counters. An `epsilon` below about `2.5e-9` needs
a single row wider than that and is rejected; a combination that fits one row but not all of
them (for example `epsilon = 1e-8` with `delta = 0.01`, five rows of `2^29`) is rejected too.
Neither is built smaller than requested. Realistic parameters stay far below this ceiling; if
you hit it, relax `epsilon` and/or `delta`.

**Throws:**

- `ArgumentOutOfRangeException` if `epsilon` or `delta` is not strictly between 0 and 1, or if
  the two together demand a counter grid larger than `2^30` counters. The exception names
  `epsilon` when one row is already too wide, and `delta` otherwise.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats the
  error-parameter validation, so a `null` source with a bad `epsilon` surfaces as
  `ArgumentNullException`.

### Methods and properties

- `void Add(T item)` — adds one occurrence, increasing the element's estimated frequency by
  one.
- `void Add(T item, long count)` — adds `count` occurrences. Throws
  `ArgumentOutOfRangeException` if `count` is not positive. A counter (and `TotalCount`)
  saturates at `long.MaxValue` rather than overflowing to a negative value.
- `long EstimateCount(T item)` — the estimated frequency of an element. Never less than the
  true count; with probability at least `1 − Delta` it exceeds it by no more than
  `Epsilon · TotalCount`. An element never added returns `0` unless collisions inflate it.
- `void UnionWith(CountMinSketch<T, THasher> other)` — merges another sketch in place
  (elementwise counter addition), so this sketch afterwards estimates frequencies over the
  combined streams. The result is exactly the counter state adding both streams to one
  sketch would have produced. Throws `ArgumentNullException` on a `null` argument and
  `ArgumentException` if the two sketches have a different `Width` or `Depth`.
- `void Clear()` — resets every counter; preserves the grid dimensions.
- `int Width { get; }` — the number of counters per row (`w`), a power of two.
- `int Depth { get; }` — the number of rows (`d`), the number of estimates minimized over.
- `double Epsilon { get; }` — the relative error factor the sketch was sized for.
- `double Delta { get; }` — the failure probability the sketch was sized for.
- `long TotalCount { get; }` — the total of all counts added (the `L1` norm the `Epsilon`
  bound is relative to).

### Default-element handling

Because the sketch stores only counters there is no empty-slot sentinel, so unlike the
hash-table collections it needs **no out-of-band handling** for `default(T)` — a zero
`int`, `Guid.Empty`, or the empty string is hashed and counted like any other element. A
`null` reference is mapped to a fixed base hash so the sketch never invokes the hasher with
`null` (the string hashers throw on `null`), matching the library's out-of-band-`null`
convention.

### Choosing it

Reach for `CountMinSketch` when you need **per-element frequency estimates over a large or
unbounded stream** and can tolerate a small, bounded overestimate in exchange for fixed,
small memory: heavy-hitter / top-k detection, approximate frequency counts in analytics and
network telemetry, rate limiting, and deduplicated frequency counting across distributed
shards (count locally, then `UnionWith` the partial sketches). If you need exact counts or
to enumerate the keys, use a `Dictionary<TKey, int>` (or a Celerity dictionary) frequency
table instead; for approximate *membership* use `BloomFilter<T, THasher>`, and for the
distinct-element *count* use `HyperLogLog<T, THasher>`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Estimate per-URL request frequencies in a high-volume stream from a few KB of counters.
var requests = new CountMinSketch<string, StringMurmur3Hasher>(epsilon: 0.001, delta: 0.001);

foreach (string url in requestStream)
    requests.Add(url);

Console.WriteLine(requests.EstimateCount("/api/login")); // >= true count, +<=0.1% of total

// Merge two shards' partial sketches to count frequencies across both.
var shardA = new CountMinSketch<string, StringMurmur3Hasher>(shardAUrls);
var shardB = new CountMinSketch<string, StringMurmur3Hasher>(shardBUrls);
shardA.UnionWith(shardB);
Console.WriteLine(shardA.EstimateCount("/api/login"));   // frequency across A ∪ B
```

## TopKSketch&lt;T, THasher&gt;

A space-bounded **top-k / heavy-hitters sketch** parameterized on a custom hash provider. It
answers "which elements occur most often, and roughly how often?" from a fixed number of
*monitors* whose count does **not** grow with the number of distinct elements — so it finds
a stream's heaviest hitters in `O(k)` memory, where a `Dictionary<TKey, int>` frequency table
must store every distinct key before it can rank them.

```csharp
public class TopKSketch<T, THasher>
    where THasher : struct, IHashProvider<T>
```

It implements the **Space-Saving** algorithm (Metwally, Agrawal & El Abbadi, 2005):

- **Fixed, small memory.** The sketch keeps exactly `Capacity` monitors (`element`, `count`,
  `error` triples) regardless of stream cardinality — `O(k)` space, not one entry per
  distinct key.
- **No heavy hitter is ever missed.** Any element whose true frequency exceeds
  `TotalCount / Capacity` is guaranteed to still be monitored, so a large enough `Capacity`
  cannot miss a genuine heavy hitter.
- **Bounded, one-sided error.** A monitor's `Count` **never underestimates** its element's
  true frequency and overestimates it by at most that monitor's `Error`, so the true
  frequency lies in `[Count − Error, Count]`. A monitor that never shared its slot has
  `Error == 0`, i.e. an exact count.
- **Add-and-query only.** Like a Bloom filter it has no `Remove` (decrementing a monitor
  would break the never-underestimate guarantee). Unlike `CountMinSketch` / `HyperLogLog` it
  has **no `UnionWith`**: two bounded top-k summaries cannot be merged into the exact top-k of
  the combined stream without error beyond each summary's own, so no lossy merge is offered.
  Use `Clear()` to reset.
- **Saturating counters.** A monitor count (and `TotalCount`) that would exceed
  `long.MaxValue` clamps there rather than wrapping negative.

### How it works

The sketch keeps `Capacity` monitors. An observed element that is already monitored has its
counter incremented. While free monitors remain, an unmonitored element takes a fresh one with
`Error == 0`. Once all monitors are in use, the element in the monitor with the **smallest**
count is evicted: the newcomer reuses that monitor, inheriting the evicted count as its `Error`
and setting its count to that minimum plus the new occurrences. Handing the newcomer the
current minimum is what bounds the error and yields the guarantees above.

The monitors live in an indexed binary **min-heap** keyed on count, so the next eviction victim
(the minimum) sits at the root, and an element→monitor index dogfoods
`CelerityDictionary<T, int, THasher>` — which is where `THasher` is used, and which also
supplies the out-of-band handling for a `default(T)` or `null` element (so a string hasher is
never invoked with `null`). Both a repeat observation and an eviction cost `O(log Capacity)`;
`GetTopK` sorts the monitors, an `O(k log k)` query-time cost off the add hot path.

### Constructors

```csharp
public TopKSketch(int capacity = 128)

public TopKSketch(
    IEnumerable<T> source,
    int capacity = 128)
```

The first overload creates an empty sketch that monitors up to `capacity` elements. The
`IEnumerable<T>` overload pre-populates it by adding each element once (so duplicates in the
source raise the tracked frequency). A larger `capacity` tracks more candidates and tightens
the guarantees, at proportional memory.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is less than 1.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This check beats the
  capacity validation, so a `null` source with a bad `capacity` surfaces as
  `ArgumentNullException`.

### Methods and properties

- `void Add(T item)` — records one occurrence of an element.
- `void Add(T item, long count)` — records `count` occurrences. Throws
  `ArgumentOutOfRangeException` if `count` is not positive. A monitor count (and `TotalCount`)
  saturates at `long.MaxValue` rather than overflowing.
- `bool TryGetCount(T item, out long count, out long error)` — reads a monitored element's
  count and error. Returns `false` if the element is not currently monitored (in which case its
  true frequency is at most the smallest monitored count).
- `TopKEntry<T>[] GetTopK()` — every monitored element, ordered by estimated count descending.
- `TopKEntry<T>[] GetTopK(int count)` — the `count` most frequent monitored elements. Values
  greater than `Count` return all monitors; `0` returns an empty array; a negative value throws
  `ArgumentOutOfRangeException`.
- `void Clear()` — discards every monitor; preserves the capacity.
- `int Capacity { get; }` — the number of monitors kept (the `k` in top-k).
- `int Count { get; }` — the number of elements currently monitored (`0..Capacity`).
- `long TotalCount { get; }` — the total occurrences observed (the stream length `N`, the
  denominator of the `N / Capacity` heavy-hitter threshold).

`TopKEntry<T>` is a small readonly struct with `Element`, `Count`, and `Error` — the monitored
element, its estimated (upper-bound) count, and the maximum amount that count may overestimate
the truth.

### Default-element handling

The element→monitor index is a `CelerityDictionary<T, int, THasher>`, so a `default(T)` element
(a zero `int`, `Guid.Empty`, …) is stored in that dictionary's out-of-band slot and a `null`
reference is routed out-of-band rather than hashed — the hasher is never invoked with the
zero / null element, matching the rest of the family.

### Choosing it

Reach for `TopKSketch` when you need the **most frequent elements of a large or unbounded,
high-cardinality stream** and only the heaviest hitters matter: top URLs / IPs in log
analytics, trending items, network flow monitoring, hot database keys. It holds only `k`
monitors, so its memory is independent of the distinct-key count — the win over a
`Dictionary<TKey, int>` that must materialize every distinct key just to sort out the top few.
If you need the exact, fully-ranked counts (and can afford `O(distinct)` memory), use a
dictionary frequency table; if you need the estimated frequency of a **specific** element
rather than the top set, use `CountMinSketch<T, THasher>`; for the distinct-element *count* use
`HyperLogLog<T, THasher>`, and for approximate *membership* use `BloomFilter<T, THasher>`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Track the 100 most-requested URLs in a high-cardinality stream from ~100 monitors,
// regardless of how many distinct URLs appear.
var hot = new TopKSketch<string, StringMurmur3Hasher>(capacity: 100);

foreach (string url in requestStream)
    hot.Add(url);

foreach (TopKEntry<string> entry in hot.GetTopK(10))
    Console.WriteLine($"{entry.Element}: ~{entry.Count} (±{entry.Error})");

// A specific element's tracked frequency, if it survived as a heavy hitter.
if (hot.TryGetCount("/api/login", out long count, out long error))
    Console.WriteLine($"/api/login seen {count - error}..{count} times");
```

## LruCache&lt;TKey, TValue, THasher&gt;

A fixed-capacity **least-recently-used (LRU) cache** parameterized on a custom hash provider: an
`O(1)` get/put map that automatically **evicts the least-recently-used entry** when a new key would
push the count past `Capacity`.

```csharp
public class LruCache<TKey, TValue, THasher>
    : IReadOnlyCollection<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
```

The BCL ships no bounded LRU cache. The idiomatic .NET LRU pairs a
`Dictionary<TKey, LinkedListNode<(TKey, TValue)>>` with a `LinkedList<(TKey, TValue)>`, which
**heap-allocates a `LinkedListNode` per insertion** and threads its recency order through pointers
scattered across the managed heap. `LruCache` instead threads an **intrusive doubly-linked list
through fixed-size node arrays** (allocated once, sized to `Capacity`) alongside a key→node-slot
index chained through those same slots, so after construction the hot get/put/evict path performs **no allocation at
all**. Against that idiomatic LRU, hits and eviction churn are faster and allocate nothing, and a
stream of misses over a wide key space is about 2x slower; the numbers are under
[Performance](#lrucache-performance) below.

### How it works

Every entry occupies a slot in the fixed node arrays. Occupied slots form a doubly-linked
**most-recently-used → least-recently-used** chain via parallel `prev`/`next` index arrays; the
free slots form a stack via the same `next` array. The key→slot index, which is where `THasher` is
used, is a hash table chained through the node slots themselves (see
[The key index](#the-key-index)). Because a slot index is **stable across recency reordering**, a
cache hit relinks the chain but never touches the index. When a new key arrives at capacity, the tail (LRU) slot is
evicted and **recycled in place** for the newcomer, so steady-state churn neither allocates nor
frees.

### Reads are mutating

LRU semantics require a lookup to count as a *use*. The indexer getter and `TryGet` therefore
**promote the entry to most-recently-used**, which reorders the recency list and invalidates any
in-progress enumerator (matching "collection was modified" semantics). The one exception is a hit on
the entry that is *already* most-recently-used: there is nothing to reorder, so the promotion is a
no-op and active enumerators stay valid. To inspect the cache without
disturbing recency order — and without invalidating an active enumerator — use `TryPeek`,
`ContainsKey`, or the `TryPeekLeastRecentlyUsed` / `TryPeekMostRecentlyUsed` inspectors.

### Constructors

```csharp
public LruCache(int capacity)

public LruCache(
    int capacity,
    IEnumerable<KeyValuePair<TKey, TValue?>> source)
```

The first overload creates an empty cache that retains at most `capacity` entries. The `source`
overload primes it by inserting each pair in enumeration order, so if the source yields more than
`capacity` distinct keys the earliest ones are evicted and the last `capacity` survive as the
most-recently-used entries.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is less than 1.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods and properties

- `int Capacity` — the maximum number of entries retained before eviction.
- `int Count` — the current number of entries (never greater than `Capacity`).
- `TValue? this[TKey key]` — **get** promotes the entry to most-recently-used and throws
  `KeyNotFoundException` if absent; **set** adds the key (evicting the LRU entry first if full) or
  overwrites an existing value, and in either case promotes it to most-recently-used.
- `bool TryGet(TKey key, out TValue? value)` — a *use*: promotes the entry to most-recently-used on
  a hit.
- `bool TryPeek(TKey key, out TValue? value)` — reads without changing recency (does not count as a
  use).
- `bool ContainsKey(TKey key)` — membership test; does not change recency.
- `void AddOrUpdate(TKey key, TValue? value)` — inserts (evicting the LRU entry if full) or
  overwrites, promoting to most-recently-used.
- `void Add(TKey key, TValue? value)` — inserts as most-recently-used; throws `ArgumentException`
  if the key already exists.
- `bool TryAdd(TKey key, TValue? value)` — inserts as most-recently-used if absent (evicting the LRU
  entry if full); returns `false` and leaves the cache unchanged if the key exists.
- `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` — removes an entry, optionally
  returning its value.
- `void Clear()` — removes all entries; the backing storage (sized to `Capacity`) is retained.
- `bool TryPeekLeastRecentlyUsed(out TKey? key, out TValue? value)` — reads the next eviction
  candidate without changing recency.
- `bool TryPeekMostRecentlyUsed(out TKey? key, out TValue? value)` — reads the freshest entry
  without changing recency.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding entries in
  **most-recently-used → least-recently-used** order. Enumeration is a peek and does not change
  recency.

### Default-key handling

`default(TKey)` — `0` for `int`, `null` for reference types — is a valid key, and the whole surface
(get / set / peek / remove) works with it. The key index hashes the default key to a fixed bucket
without invoking the hasher, so a hasher is never handed `0`, `null` or an empty `Nullable<T>`.

### The key index

All five caches (`LruCache`, `LfuCache`, `SieveCache`, `TinyLfuCache`, `TtlCache`) share one key→slot index. A slot never moves
while its entry is resident, so the index stores no entries of its own. Each bucket holds the first
slot of its chain, and each slot records its key, its full hash and the next slot in the same bucket.
There are at least twice as many buckets as slots, so a full cache leaves most buckets empty and a
miss usually stops at the first read. An insert pushes the slot onto its bucket's chain, and a removal
or eviction unlinks it using the stored hash. Nothing is rehashed or moved, and nothing allocates
after construction.

Until [#544](https://github.com/marius-bughiu/Celerity/issues/544) the index was a `CelerityDictionary<TKey, int, THasher>`. Its linear probing suited a
growing map but not a cache. A miss walked a cluster whose length the branch predictor cannot learn
over a stream of distinct keys. Every eviction ran a backward-shift delete that rehashed the keys
after the gap. The chained index cut the cost of a miss roughly in half and of a churning insert to
about a third, and left the cost of a hit within a few percent.

<a id="lrucache-performance"></a>
### Performance

From `LruCacheBenchmark` (capacity 1,024, Apple M-series, .NET 10). The baseline is the idiomatic
.NET LRU, a `Dictionary` keyed to `LinkedList` nodes. The "before" column is the
`CelerityDictionary`-indexed `LruCache` measured on the same machine.

| Arm | Items | Baseline LRU | `LruCache` | Before #544 | Ratio |
|---|---:|---:|---:|---:|---:|
| `Get` (1,024 warm hits) | 100,000 | 20.11 µs | 2.67 µs | 2.50 µs | **7.5x faster** |
| `Put` (eviction churn) | 1,000 | 14.20 µs | 5.34 µs | 12.14 µs | **2.66x faster**, 0 B vs 48.7 KB |
| `Put` (eviction churn) | 100,000 | 1.30 ms | 0.98 ms | 3.52 ms | **1.32x faster**, 0 B vs 4.8 MB |
| `GetMissing` | 100,000 | 135–191 µs | 244–371 µs | 717–737 µs | about **2x slower** |

`GetMissing` varies from run to run on both sides, so the row gives the range over four runs. The
benchmark's warm keys are `1..1024`, which the baseline's identity hash spreads over that many
buckets without a single collision, so a miss there costs one comparison against a key that is
always present. Keys that are not dense integers do not get that layout. `LfuCache` and `SieveCache`
moved the same way on the same arms; `LfuCache`'s 100,000-key `Put` went from 3.81 ms to 1.12 ms.

### Thread safety

`LruCache` is not thread-safe; concurrent callers must synchronize externally. In particular, note
that reads mutate recency, so even a read-mostly workload needs a write lock (or an external
concurrent cache) under concurrency.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A bounded memoization cache for an expensive lookup, keyed by user id.
var cache = new LruCache<long, Profile, Int64WangHasher>(capacity: 10_000);

Profile GetProfile(long userId)
{
    if (cache.TryGet(userId, out Profile? cached))
        return cached!;               // a hit promotes the entry to most-recently-used

    Profile fresh = LoadFromDatabase(userId);
    cache[userId] = fresh;            // insert; the least-recently-used profile is evicted if full
    return fresh;
}

// Inspect the cache without disturbing eviction order.
if (cache.TryPeekLeastRecentlyUsed(out long coldKey, out _))
    Console.WriteLine($"Next to be evicted: user {coldKey}");
```

## LfuCache&lt;TKey, TValue, THasher&gt;

A fixed-capacity **least-frequently-used (LFU) cache** parameterized on a custom hash provider: an
expected-`O(1)` get/put map that automatically **evicts the least-frequently-used entry** when a new
key would push the count past `Capacity`, breaking ties between equally-frequent entries by
least-recently-used. The eviction bookkeeping itself is `O(1)` *worst case*; the **How it works**
section below says what each half of that bound covers.

```csharp
public class LfuCache<TKey, TValue, THasher>
    : IReadOnlyCollection<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
```

The BCL ships no bounded cache of any policy, and [`LruCache`](#lrucachetkey-tvalue-thasher) is this
library's answer for the recency-ordered one. `LfuCache` is its frequency-ordered sibling, and it
exists to cover the one failure mode recency cannot see: **an LRU is scan-vulnerable**. Because
recency is the only thing it measures, a single sequential pass over `Capacity` cold keys evicts the
entire hot set no matter how often those hot keys were used, and every subsequent lookup misses until
the cache is re-warmed. That is the ordinary shape of a table scan, a backfill, or a crawler sharing a
cache with steady-state traffic. A frequency-ordered cache protects what has proven popular from that,
and the guarantee is worth stating precisely, because it is **conditional**.

**A scan of any length costs at most one entry that has been used more than once.** A
one-shot scan key arrives at frequency 1, so it is outranked by anything read even twice, and each cold
key is dropped by the next cold key rather than by a popular entry. The "at most one" is the boundary
case: if the cache is full and *nothing* is at frequency 1 when the scan begins, the first cold key has
no peer to displace and takes the least-recently-used of the lowest-frequency residents; from the
second cold key onward there always is one. With spare room the cost is zero.

**Entries still at frequency 1 are not protected, and should not be.** An entry that was inserted and
never read again sits at exactly the frequency a scan key arrives at, so the only thing separating them
is the recency tie-break — and the resident is the older of the two, so it goes first. A scan evicts
every such entry. That is not a defect in the policy, it *is* the policy: LFU protects what has
demonstrated reuse, and an entry never read after its insert has demonstrated none. What you get in
exchange is the bound above — the popular set gives up *at most one* entry to a scan, where under an
LRU it is collateral damage in full: the same scan costs an LRU its *entire* working set, however hot
those entries were.

The idiomatic .NET LFU pairs a `Dictionary` from key to its `(value, frequency, last-use stamp)`
triple with a `SortedSet` over that triple, whose minimum is the eviction victim. That is `O(log n)`
per operation — every hit changes the frequency, so the entry has to leave and re-enter the set — and
it **allocates a red-black tree node per insertion**. `LfuCache` replaces that logarithmic term with
a constant one — its **policy bookkeeping is `O(1)` worst case** — and, after construction,
**allocates nothing** on the hot get/put/evict path.

A note on what that bound covers. The bucket and chain relinking is worst-case constant, but a
complete cache operation also looks the key up in the key index, a hash table whose chains lengthen
when the hasher clusters the keys. **End to end, an operation is expected `O(1)`**,
on the same terms as every other hash-backed collection in this library; it is the *policy* half —
the half a sorted-structure LFU pays `O(log n)` for — that is worst-case constant.

### How it works

Entries live in **frequency buckets** — one bucket per distinct use count currently present — and the
buckets themselves are held in a doubly-linked list in **ascending frequency order**. Within a bucket
the entries form an intrusive most-recently-used → least-recently-used chain, so the eviction victim
is always exactly defined: the LRU entry of the lowest-frequency bucket. This is the structure from
Shah, Mitra and Matani, *"An O(1) algorithm for implementing the LFU cache eviction scheme"*.

Both the entry chains and the bucket list are threaded through **fixed-size arrays allocated once at
construction**. `Capacity` bucket slots are always enough, because a live bucket holds at least one of
the at-most-`Capacity` entries. The key→slot index, which is where `THasher` is used, is the one
`LruCache` uses, chained through the node slots (see [The key index](#the-key-index)). Because a slot
index is **stable across bucket movement**, a cache hit relinks chains but
never touches the index. When a new key arrives at capacity, the victim's slot is **recycled in
place** for the newcomer, so steady-state churn neither allocates nor frees.

Promoting an entry from `f` to `f + 1` moves it into the bucket for `f + 1`, creating that bucket if
no entry currently sits there. One case avoids the bucket churn entirely: when the entry is the **sole
occupant** of its bucket and nothing sits at `f + 1`, the bucket it would move to is the bucket it is
already in, so the bucket is **relabelled in place** — no allocation, and no relink of the frequency
chain, because `f + 1` is still strictly above the previous bucket and strictly below the next one.

### Reads are mutating

LFU semantics require a lookup to count as a *use*. The indexer getter and `TryGet` therefore
**increment the entry's frequency** and invalidate any in-progress
enumerator (matching "collection was modified" semantics). Unlike `LruCache` there is **no exemption
for an entry that is already at the front**: *every* hit invalidates, even when its bucket is
relabelled in place. Overwriting a value through `AddOrUpdate` or the indexer setter also counts as a
use and always invalidates. To inspect the cache without counting a use — and without invalidating an
active enumerator — use `TryPeek`, `ContainsKey`, `TryGetFrequency`, or the
`TryPeekLeastFrequentlyUsed` / `TryPeekMostFrequentlyUsed` inspectors.

### The tradeoff, stated plainly

Frequencies are `long` and **never age**. That is classic LFU, and it means a key that was hot long
ago can hold its slot indefinitely against a key that is hot now. `LfuCache` is therefore the right
pick for a **stable, skewed popularity distribution** — the Zipfian read cache — and for any workload
where scans must not evict the hot set. For recency-dominated or shifting workloads, where what was
popular yesterday is irrelevant today, [`LruCache`](#lrucachetkey-tvalue-thasher) remains the right
pick. Neither is universally better; pick the one whose notion of "worth keeping" matches the
workload.

The counter is a `long` and is not clamped, so `long.MaxValue` is the ceiling on a single entry's use
count. Reaching it is not physically possible — 2<sup>63</sup> hits on one key is close to three
centuries of continuous use at a billion hits a second — which is precisely why the counter is a
`long` rather than an `int`, where the ceiling *would* be reachable in minutes of ordinary traffic.

### Constructors

```csharp
public LfuCache(int capacity)

public LfuCache(
    int capacity,
    IEnumerable<KeyValuePair<TKey, TValue?>> source)
```

The first overload creates an empty cache that retains at most `capacity` entries. The `source`
overload primes it by inserting each pair in enumeration order, each arriving at a frequency of 1. A
later duplicate key overwrites the earlier value and counts as a further use, raising that entry's
frequency above the singletons around it — **but only while the earlier occurrence is still
resident**. In a source longer than `capacity` an early occurrence may already have been evicted, in
which case the later one is a fresh frequency-1 insert: an evicted entry keeps no history, exactly as
with `Remove` followed by a re-add.

If the source is **duplicate-free**, every key arrives at frequency 1, ties break by recency, and the
effect is the familiar one: the earliest keys are evicted and the last `capacity` survive. **With
duplicates that no longer holds**, and deliberately so — a key repeated early reaches a frequency the
later singletons never do, and outlives them. Seeding `{1, 1, 2, 3}` into a capacity of 2 keeps `1`
and `3`, not the last two distinct keys.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is less than 1.
- `ArgumentNullException` if `source` is `null` (enumerable overload).

### Methods and properties

- `int Capacity` — the maximum number of entries retained before eviction.
- `int Count` — the current number of entries (never greater than `Capacity`).
- `TValue? this[TKey key]` — **get** counts as a use and throws `KeyNotFoundException` if absent;
  **set** adds the key at frequency 1 (evicting the least-frequently-used entry first if full) or
  overwrites an existing value and counts as a use.
- `bool TryGet(TKey key, out TValue? value)` — a *use*: increments the entry's frequency on a hit.
- `bool TryPeek(TKey key, out TValue? value)` — reads without counting a use.
- `bool ContainsKey(TKey key)` — membership test; does not count as a use.
- `bool TryGetFrequency(TKey key, out long frequency)` — reads an entry's use count (one for the
  insert, plus one per subsequent read or overwrite) without counting a use. This has no `LruCache`
  analogue: recency has no scalar to report, whereas frequency is exactly the quantity the eviction
  order is sorted on.
- `void AddOrUpdate(TKey key, TValue? value)` — inserts at frequency 1 (evicting the victim if full),
  or overwrites and counts the write as a use.
- `void Add(TKey key, TValue? value)` — inserts at frequency 1; throws `ArgumentException` if the key
  already exists.
- `bool TryAdd(TKey key, TValue? value)` — inserts at frequency 1 if absent (evicting the victim if
  full); returns `false` and leaves the cache unchanged — including every frequency, since a rejected
  add is not a use — if the key exists.
- `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` — removes an entry, optionally
  returning its value. The frequency is discarded: re-adding the key later starts it back at 1.
- `void Clear()` — removes all entries; the backing storage (sized to `Capacity`) is retained.
- `bool TryPeekLeastFrequentlyUsed(out TKey? key, out TValue? value)` — reads the next eviction
  candidate (lowest frequency, least recently used among equals) without counting a use.
- `bool TryPeekMostFrequentlyUsed(out TKey? key, out TValue? value)` — reads the most-frequently-used
  entry without counting a use.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding entries in
  **most-frequently-used → least-frequently-used** order, most-recently-used first within one
  frequency. Enumeration is a peek and does not count as a use.

### Default-key handling

`default(TKey)` — `0` for `int`, `null` for reference types — is a valid key, and the whole surface
(get / set / peek / remove) works with it. The key index hashes the default key to a fixed bucket
without invoking the hasher.

### Thread safety

`LfuCache` is not thread-safe; concurrent callers must synchronize externally. In particular, note
that reads count as uses and mutate the bucket structure, so even a read-mostly workload needs a
write lock (or an external concurrent cache) under concurrency.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A bounded cache in front of an expensive lookup, on a workload where a nightly batch job scans
// every product while interactive traffic keeps hitting the same popular few. Under LRU the scan
// would evict the popular set every night; under LFU it cannot.
var cache = new LfuCache<long, Product, Int64WangHasher>(capacity: 10_000);

Product GetProduct(long productId)
{
    if (cache.TryGet(productId, out Product? cached))
        return cached!;               // a hit raises the entry's frequency

    Product fresh = LoadFromDatabase(productId);
    cache[productId] = fresh;         // insert at frequency 1; the coldest entry is evicted if full
    return fresh;
}

// The batch scan touches every id exactly once, so each scanned product enters at frequency 1 and is
// evicted by the next one rather than by a popular product. Every product the interactive traffic has
// requested more than once outranks the scan, and the whole scan costs at most one of them — one only
// if the cache was full with nothing at frequency 1 when it began, none if there was spare room. A
// product served exactly once is at the scan's own frequency and goes with it.
foreach (long id in AllProductIds())
    _ = GetProduct(id);

// Inspect the cache without counting uses.
if (cache.TryPeekLeastFrequentlyUsed(out long coldKey, out _))
    Console.WriteLine($"Next to be evicted: product {coldKey}");

if (cache.TryGetFrequency(bestSellerId, out long uses))
    Console.WriteLine($"Best seller served from cache {uses} times");
```

## SieveCache&lt;TKey, TValue, THasher&gt;

A fixed-capacity cache with **SIEVE eviction** (Zhang et al., *SIEVE is Simpler than LRU*, NSDI
2024), parameterized on a custom hash provider. A hit sets a per-entry *visited* flag instead of
reordering anything; an insert into a full cache sweeps a "hand" over an insertion-ordered queue and
evicts the first entry that was not used since the hand last passed it.

```csharp
public class SieveCache<TKey, TValue, THasher>
    : IReadOnlyCollection<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
```

The BCL ships no bounded cache, and the library's two others order their entries by use:
[`LruCache`](#lrucachetkey-tvalue-thasher) relinks a hit at the head of its recency list, and
[`LfuCache`](#lfucachetkey-tvalue-thasher) moves a hit to the next frequency bucket. `SieveCache`
does neither. A hit is one flag write rather than a relink, and it is not a structural change:
**reads leave active enumerators valid**. The policy also misses less
often than LRU on skewed workloads, because an entry inserted and never read again is evicted on the
hand's next pass, while an entry that keeps being read survives every pass without paying to be
promoted.

### How it works

Entries sit in a queue threaded through one fixed array of node structs (allocated once, sized to
`Capacity`), newest at the head. Each node carries its value, the two queue links and the visited
flag, so a hit's value read and flag write share a cache line. The key→slot index, which is where
`THasher` is used and which holds the keys, is the one `LruCache` uses (see
[The key index](#the-key-index)).

- **A hit** (the indexer getter, `TryGet`, or an `AddOrUpdate` that overwrites) sets the entry's
  visited flag. Nothing moves.
- **An insert into a full cache** starts at the hand, or at the oldest entry when the hand is unset.
  It walks toward the newest entry, clearing each visited flag it passes, and evicts the first entry
  whose flag is already clear. Past the newest entry it wraps back to the oldest. The hand then rests
  on the victim's newer neighbour, so the next sweep resumes there instead of starting over. The new
  entry goes in at the head, unvisited, in the victim's recycled slot.
- **`Remove`** of the entry under the hand moves the hand to its newer neighbour, as an eviction
  would. **`Clear`** resets the hand.

Because the hand resumes where it stopped and new entries go in behind it, the hand chases fresh
inserts: with no hits, each insert evicts the entry the hand rests on. The cache then behaves as a
FIFO over the newest entries, while an older entry the hand has already passed stays until the hand
next laps the queue.

### Cost

A hit or a miss is one index lookup plus `O(1)` work. An eviction is `O(1)` **amortized**: every
flag the hand clears was set by an earlier use, so the total sweep work never exceeds the inserts
plus the uses. A *single* eviction can still sweep the whole queue, when every entry was used since
the hand last passed it. Nothing on the get/put/evict path allocates after construction.

### Miss ratio

Measured on a seeded Zipf(α) trace of 1,000,000 requests over 100,000 distinct keys at capacity
1,024. Every policy saw the identical request stream, with a get followed by a put on a miss. The
α = 1.0 row is pinned by a test.

| α | `SieveCache` | `LruCache` | `LfuCache` |
|---|---:|---:|---:|
| 0.6 | 88.40% | 94.53% | 88.66% |
| 0.8 | 69.17% | 79.36% | 69.64% |
| 1.0 | 40.17% | 49.16% | 40.46% |
| 1.2 | 15.94% | 20.33% | 16.11% |

A stationary Zipf stream is LFU's best case, since popularity never changes, so SIEVE matching LFU
there is the notable result. Unlike `LfuCache`, it holds no counts that need to age when popularity
drifts. LRU still wins when recency is the whole signal, for example a working set that leaves and
then returns within one capacity's worth of requests. Measure against your own trace before you
switch.

### Performance

From `SieveCacheBenchmark` (capacity 1,024, Apple M-series, .NET 10). The baseline is the
idiomatic .NET LRU, a `Dictionary` keyed to `LinkedList` nodes.

| Arm | Items | Baseline LRU | `SieveCache` | Ratio |
|---|---:|---:|---:|---:|
| `Get` (1,024 warm hits) | 100,000 | 19.33 µs | 1.71 µs | **11.3x faster** |
| `ZipfWorkload` (get, put on miss) | 100,000 | 2.59 ms | 0.99 ms | **2.61x faster**, 0 B vs 2.36 MB |
| `Put` (eviction churn) | 1,000 | 13.74 µs | 6.22 µs | **2.21x faster**, 0 B vs 48.7 KB |
| `Put` (eviction churn) | 100,000 | 1.26 ms | 1.01 ms | **1.25x faster**, 0 B vs 4.8 MB |
| `GetMissing` | 100,000 | 136–144 µs | 255–376 µs | about **2x slower** |

On the same warm hits, `LruCache` takes 2.67 µs, so a SIEVE hit is about 1.6x cheaper than an LRU
relink. Until [#544](https://github.com/marius-bughiu/Celerity/issues/544) replaced the shared key
index, the 100,000-key `Put` and `GetMissing` arms lost 2.65x and 5.35x. The miss row is the one
that still loses, for the reason given under [LruCache's numbers](#lrucache-performance). A cache
that mostly misses on dense integer keys may still be better served by the baseline. A cache that
mostly hits, which is what a cache is for, is where this one wins.

### Constructors

```csharp
public SieveCache(int capacity)

public SieveCache(
    int capacity,
    IEnumerable<KeyValuePair<TKey, TValue?>> source)
```

The first overload creates an empty cache that retains at most `capacity` entries. The `source`
overload inserts each pair in enumeration order through `AddOrUpdate`. A later duplicate key
therefore overwrites the earlier value and counts as a use of it, and a source with more than
`capacity` distinct keys evicts under the SIEVE policy as it goes.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is less than 1.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This takes priority over an
  invalid `capacity`.

### Methods and properties

- `int Capacity` — the maximum number of entries retained.
- `int Count` — the current number of entries (never greater than `Capacity`).
- `TValue? this[TKey key]` — **get** marks the entry visited and throws `KeyNotFoundException` if
  absent; **set** behaves like `AddOrUpdate`.
- `bool TryGet(TKey key, out TValue? value)` — a *use*: marks the entry visited on a hit.
- `bool TryPeek(TKey key, out TValue? value)` — reads without marking the entry visited.
- `bool ContainsKey(TKey key)` — membership test; does not mark the entry visited.
- `void AddOrUpdate(TKey key, TValue? value)` — inserts as the newest, unvisited entry (evicting
  one first if full), or overwrites an existing value and marks it visited.
- `void Add(TKey key, TValue? value)` — inserts; throws `ArgumentException` if the key exists.
- `bool TryAdd(TKey key, TValue? value)` — inserts if absent (evicting one first if full); returns
  `false` and leaves the cache unchanged, including the existing entry's flag, if the key exists.
- `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` — removes an entry,
  optionally returning its value.
- `void Clear()` — removes all entries and resets the hand; the backing storage is retained.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding entries
  **newest-inserted → oldest-inserted**. Hits never change that order. Enumeration is a peek.

There is no counterpart to `LruCache.TryPeekLeastRecentlyUsed`. The next victim depends on the
flags between the hand and the first unvisited entry, so finding it without moving the hand would
cost a sweep of its own.

### Enumeration and versioning

`MoveNext` and `Reset` throw `InvalidOperationException` after an insert, an eviction, a successful
`Remove`, or a `Clear` of a non-empty cache. A hit, an overwrite, a rejected `TryAdd`, a failed
`Remove` and a `Clear` of an empty cache change neither the entry set nor the order, so they leave
active enumerators valid. That makes "read every cached entry while serving reads from it" legal
here. On `LruCache` it throws as soon as a read promotes an entry that was not already the most
recently used, and on `LfuCache` every hit invalidates.

### Default-key handling

`default(TKey)` — `0` for `int`, `null` for reference types — is a valid key, and the whole surface
works with it. The key index hashes the default key to a fixed bucket without invoking the hasher.

### Thread safety

`SieveCache` is not thread-safe; concurrent callers must synchronize externally. A read writes the
visited flag, so even a read-only workload is a write to shared state.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A bounded cache in front of an expensive lookup, keyed by product id.
var cache = new SieveCache<long, Product, Int64WangHasher>(capacity: 10_000);

Product GetProduct(long id)
{
    if (cache.TryGet(id, out Product? cached))
        return cached!;               // a hit only marks the entry visited

    Product fresh = LoadFromDatabase(id);
    cache[id] = fresh;                // insert; the hand evicts one unvisited entry if full
    return fresh;
}

// Reads do not invalidate an enumerator, so a snapshot can be taken while serving hits.
foreach (KeyValuePair<long, Product?> entry in cache)
    _ = GetProduct(entry.Key);
```

## TinyLfuCache&lt;TKey, TValue, THasher&gt;

A fixed-capacity cache with **W-TinyLFU eviction** (Einziger, Friedman and Manes, *TinyLFU: A
Highly Efficient Cache Admission Policy*, 2017; the policy behind Java's Caffeine), parameterized on a
custom hash provider. Every new key enters a small LRU *window*. A key leaving the window replaces the
main region's victim only if a frequency sketch says it was used more often recently, and the sketch
remembers keys that are no longer resident.

```csharp
public class TinyLfuCache<TKey, TValue, THasher>
    : IReadOnlyCollection<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
```

The three caches that came before it judge a key only by what happened while it was resident.
[`LruCache`](#lrucachetkey-tvalue-thasher) keeps recency, [`LfuCache`](#lfucachetkey-tvalue-thasher)
keeps a use count that resets to 1 when the key is evicted and comes back, and
[`SieveCache`](#sievecachetkey-tvalue-thasher) keeps one visited flag. None of them can learn from a key
that keeps returning after it was evicted. The plainest case is a **loop over more keys than the
cache holds**: a batch job re-reading a table, a crawler revisiting a site, a working set just over
capacity. Each key comes back just after an LRU-ordered cache has evicted it, so all three miss
**every** request. `TinyLfuCache` counts those returns in its sketch, keeps most of the loop resident,
and misses about a third of them. It stays level with the best of those three on a stationary
Zipf stream, and the sketch ages, so popularity that drifts does not pin stale keys the way
`LfuCache`'s counts do.

### How it works

Capacity is split three ways: a **window** of 1% (at least one entry), and a **main region** of the
rest, divided into a **protected** segment of 80% and a **probation** segment. Each segment is an LRU
list threaded through one fixed array of node structs. The key→slot index, which is where `THasher` is
used and which holds the keys, is the one the other caches use (see [The key index](#the-key-index)).

- **A new key** always goes to the front of the window, so a key just put is always resident.
- **When the window overflows**, its least-recently-used entry, the *candidate*, moves to the front of
  probation. While the cache has room that move is free. Once the cache is full, the candidate has to
  earn it against probation's least-recently-used entry, the *victim*. The candidate stays and the
  victim is evicted only if the candidate's frequency estimate is **strictly** higher. On a tie or a
  loss the candidate is evicted.
- **A hit in probation** promotes the entry to the front of protected. If protected is then over its
  share, its least-recently-used entry drops back to the front of probation. **A hit in the window or
  in protected** moves the entry to the front of its segment.
- **`Remove`** unlinks the entry from whichever segment holds it. **`Clear`** empties every segment and
  forgets every frequency.

With capacity 1 there is no main region, so the cache is a one-entry LRU. With capacity 2 the
protected share rounds down to zero, so a promoted entry drops straight back to probation.

### The frequency sketch

The sketch is a count-min sketch of 4-bit counters, sixteen to a `ulong`, with one `ulong` per unit of
capacity rounded up to a power of two (at least 8, at most 2<sup>27</sup>). For capacities from 8 to
2<sup>27</sup> that is 8–16 bytes per entry, depending on how far the rounding reaches; below 8 the
64-byte minimum costs more per entry. Each key maps to four counters, picked from a 64-bit mix of its
32-bit hash, and its estimate is the smallest of the four. Collisions can only overstate an
estimate, and a counter saturates at 15.

- **Recorded:** every hit (indexer get, `TryGet`, an overwriting `AddOrUpdate`) and every insert.
- **Not recorded:** a miss through `TryGet`, because the insert that usually follows it records the
  access, and every peek (`TryPeek`, `ContainsKey`, `GetFrequencyEstimate`, enumeration).
- **Ageing:** whenever the accesses the sketch holds reach `10 × Capacity`, every counter is halved.
  A halving keeps at most half of them, so the first comes after `10 × Capacity` recorded accesses and
  later ones after `5`–`10 × Capacity` (about `6 × Capacity` on uniform and all-unique traffic), as in
  Caffeine. An access counts fully until the next
  halving, half after it, and so on, so the estimate is of *recent* frequency. Accesses whose four
  counters are already saturated are not recorded.
- **History outlives residency.** An evicted or removed key keeps its counts until they age out, so a
  key that keeps returning is admitted on its record.

Admission is deterministic. Caffeine also admits a warm candidate at random now and then, so an
attacker who controls the key stream cannot keep a victim resident by colliding it in the sketch. This
port does not, so a caller who knows the hasher and controls the keys can choose which keys collide.

### Cost

Every operation is one index lookup plus `O(1)` list work. A hit or an insert also updates four
sketch counters, and an insert into a full cache reads eight more for the admission test. The halving
sweeps the sketch about once per `5`–`10 × Capacity` recorded accesses, so it is `O(1)` amortized. Nothing on the
get/put/evict path allocates after construction.

### Miss ratio

Measured on seeded traces of 1,000,000 requests at capacity 1,024, with a get followed by a put on a
miss. Every policy saw the identical request stream. The three marked rows are pinned by tests.

| Trace | `TinyLfuCache` | `SieveCache` | `LfuCache` | `LruCache` |
|---|---:|---:|---:|---:|
| Loop over 1.5 × capacity keys (pinned) | **34.1%** | 100% | 100% | 100% |
| Loop over 4 × capacity keys | **76.4%** | 100% | 100% | 100% |
| Zipf(1.0) interleaved 1:1 with a loop over 2 × capacity keys (pinned) | **56.8%** | 70.9% | 70.9% | 79.0% |
| Zipf(1.0) over 100,000 keys (pinned) | 39.9% | 40.2% | 40.5% | 49.2% |
| Zipf(1.0), popular keys replaced every 250,000 requests | 41.2% | 42.0% | 69.2% | 49.2% |

A stationary Zipf stream is where the other frequency-aware caches already do well, and
`TinyLfuCache` is level with them there. The loops are where it is alone: no policy without memory of
non-resident keys can hit on them. On the last row the ageing keeps it level with `SieveCache`, while
`LfuCache`'s counts never age and leave it holding the previous phase's keys.

**Where it loses.** The window is a fixed 1%, so a trace whose recency is most of the signal can favour
`LruCache`. On the shifting trace at capacity 10,000, `LruCache` misses 27.2% against `TinyLfuCache`'s
30.4%. Caffeine sizes its window adaptively to close that gap; this port does not. Measure against
your own trace before you switch.

### Performance

From `TinyLfuCacheBenchmark` (capacity 1,024, Apple M4, .NET 10, default job). The baseline is the
idiomatic .NET LRU, a `Dictionary` keyed to `LinkedList` nodes. Misses cost nothing here beyond the
cache's own work; in a real cache each one is a trip to whatever the cache fronts.

| Arm | Items | Baseline LRU | `TinyLfuCache` | Ratio |
|---|---:|---:|---:|---:|
| `Get` (1,024 warm hits) | 100,000 | 19.56 µs | 10.09 µs | **1.94x faster** |
| `ZipfWorkload` (get, put on miss) | 100,000 | 2.67 ms | 2.55 ms | 1.05x faster, 0 B vs 2.36 MB |
| `LoopWorkload` (get, put on miss) | 100,000 | 1.44 ms | 1.12 ms | 1.29x faster (34% misses vs 100%), 0 B vs 4.8 MB |
| `Put` (eviction churn) | 1,000 | 14.27 µs | 15.10 µs | about even, 0 B vs 48.7 KB |
| `Put` (eviction churn) | 100,000 | 1.29 ms | 2.29 ms | **1.78x slower**, 0 B vs 4.8 MB |
| `GetMissing` | 100,000 | 198 µs | 265 µs | 1.34x slower |

**The price of the sketch.** Every hit and insert updates four counters, and every insert into a full
cache reads eight more, so per operation this is the slowest of the four caches that evict by use. On the same warm
hits `LruCache` takes 2.76 µs, about 3.7x less, and on the loop `SieveCache` takes 0.55 ms, half the
time, while missing every request. The benchmark's `Get` arm cycles through the warm keys in order,
which is also the worst case for the segments: each hit lands on probation's oldest entry, promotes
it and demotes another. `TinyLfuCache` pays off when a miss costs more than the tens of nanoseconds
it spends per operation, which is the usual reason to have a cache.

### Constructors

```csharp
public TinyLfuCache(int capacity)

public TinyLfuCache(
    int capacity,
    IEnumerable<KeyValuePair<TKey, TValue?>> source)
```

The first overload creates an empty cache that retains at most `capacity` entries. The `source`
overload inserts each pair in enumeration order through `AddOrUpdate`. A later duplicate key
therefore overwrites the earlier value and counts as a use of it, and a source with more than
`capacity` distinct keys evicts under the W-TinyLFU policy as it goes.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is less than 1.
- `ArgumentNullException` if `source` is `null` (enumerable overload). This takes priority over an
  invalid `capacity`.

### Methods and properties

- `int Capacity` — the maximum number of entries retained.
- `int Count` — the current number of entries (never greater than `Capacity`).
- `TValue? this[TKey key]` — **get** is a use (records an access and moves the entry forward) and
  throws `KeyNotFoundException` if absent; **set** behaves like `AddOrUpdate`.
- `bool TryGet(TKey key, out TValue? value)` — a *use* on a hit; a miss records nothing.
- `bool TryPeek(TKey key, out TValue? value)` — reads without counting a use.
- `bool ContainsKey(TKey key)` — membership test; does not count a use.
- `int GetFrequencyEstimate(TKey key)` — the sketch's estimate of recent uses, `0` to `15`, for any
  key, resident or not. This is the number admission compares. It records nothing.
- `void AddOrUpdate(TKey key, TValue? value)` — inserts at the front of the window (evicting one entry
  first if full), or overwrites an existing value and counts a use.
- `void Add(TKey key, TValue? value)` — inserts; throws `ArgumentException` if the key exists.
- `bool TryAdd(TKey key, TValue? value)` — inserts if absent (evicting one first if full); returns
  `false` and leaves the cache unchanged, recording nothing, if the key exists.
- `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` — removes an entry,
  optionally returning its value. The key's frequency history stays in the sketch.
- `void Clear()` — removes all entries and resets the sketch; the backing storage is retained.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding the **window, then
  probation, then protected**, each from most to least recently used. Enumeration is a peek.

### Enumeration and versioning

`MoveNext` and `Reset` throw `InvalidOperationException` after an insert, an eviction, a successful
`Remove`, a `Clear` of a non-empty cache, or a use that moved an entry. A use moves nothing only when
the entry is already the most-recently-used entry of the window or of protected, so that use, a value
overwrite of such an entry, a rejected `TryAdd`, a failed `Remove`, every peek and a `Clear` of an
empty cache leave active enumerators valid. A `Clear` of an empty cache still resets the sketch.

### Default-key handling

`default(TKey)` — `0` for `int`, `null` for reference types — is a valid key, and the whole surface
works with it, `GetFrequencyEstimate` included. The key index hashes the default key to a fixed value
without invoking the hasher, and the sketch uses that same value.

### Thread safety

`TinyLfuCache` is not thread-safe; concurrent callers must synchronize externally. A read updates the
sketch and usually relinks an entry, so even a read-only workload is a write to shared state.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A nightly job re-reads 15,000 customer records through a cache of 10,000. An LRU-ordered cache
// evicts each record just before the next pass needs it; TinyLFU keeps most of them resident.
var cache = new TinyLfuCache<long, Customer, Int64WangHasher>(capacity: 10_000);

Customer GetCustomer(long id)
{
    if (cache.TryGet(id, out Customer? cached))
        return cached!;               // a hit records a use and moves the entry forward

    Customer fresh = LoadFromDatabase(id);
    cache[id] = fresh;                // enters the window; an older entry may lose admission
    return fresh;
}

// The estimate is available for keys that are not resident, too.
int recentUses = cache.GetFrequencyEstimate(42);
```

## TtlCache&lt;TKey, TValue, THasher&gt;

A fixed-capacity **time-to-live cache**, parameterized on a custom hash provider. Each entry expires a
set time after it was written; a read treats an expired entry as absent, and a full cache drops expired
entries first and then the entry closest to expiry.

```csharp
public class TtlCache<TKey, TValue, THasher>
    : IEnumerable<KeyValuePair<TKey, TValue?>>
    where THasher : struct, IHashProvider<TKey>
```

The BCL has no time-to-live cache, and the library's other four caches
([`LruCache`](#lrucachetkey-tvalue-thasher), [`LfuCache`](#lfucachetkey-tvalue-thasher),
[`SieveCache`](#sievecachetkey-tvalue-thasher), [`TinyLfuCache`](#tinylfucachetkey-tvalue-thasher))
evict by use, never by age. Use this one when a cached value stops being *valid* after a while: DNS
answers, access tokens, rate-limit and permission lookups, session state, negative-lookup caches.
`Microsoft.Extensions.Caching.Memory.MemoryCache` answers the same need for concurrent callers, with an
entry object allocated per write; the single-threaded hand-roll this type replaces is a
`Dictionary<TKey, (TValue, long Expiry)>` plus a `PriorityQueue<TKey, long>` that says what expires
next. That queue cannot change a priority, so every overwrite pushes a duplicate and leaves the old
entry behind to be skipped later. Its size follows the writes made within one time-to-live, not the
number of keys.

### How it works

Entries live in one fixed array of slots (allocated once, sized to `Capacity`), found through the key
index the other caches share (see [The key index](#the-key-index)). Expiry order is kept in two
structures threaded through the same slots:

- **A list in write order.** A write whose expiry is no earlier than the latest expiry so far is
  appended in `O(1)`, so the list is always sorted. With one time-to-live and a clock that does not run
  backwards, every write lands here, and the cache behaves as a first-in, first-out queue by last write.
- **A min-heap** for the rest: a write with a per-write time-to-live short enough to expire before
  an earlier write. It costs `O(log h)` for `h` such entries.

The entry closest to expiry is whichever of the list head and the heap root expires first. Each slot
records where it sits, so an overwrite moves its entry in place and nothing is left stale.

- **Reads are pure.** The indexer getter, `TryGet`, `ContainsKey` and `TryGetTimeToLive` compare the
  entry's expiry with the clock and change nothing. An expired entry reads as absent.
- **Writes purge.** `AddOrUpdate`, `TryAdd`, `Add` and `Remove` first remove every entry that has
  expired, at `O(1)` each for list entries and `O(log h)` for heap entries. An expired entry therefore stays resident,
  and keeps its value reachable, until the next write or `RemoveExpired()`, and `Count` includes it
  until then.
- **Eviction.** A new key that meets a cache still full after the purge evicts the entry with the
  earliest expiry time. That is Redis's `volatile-ttl` policy, except that entries that never expire
  are not exempt: once they are all that is left, they are evicted too. Entries whose expiry times are
  equal are evicted in no particular order.
- **Expiry is absolute.** An overwrite restarts the entry's time-to-live; a read does not. There is no
  sliding expiration.

Time comes from a `TimeProvider`, `TimeProvider.System` by default. The cache reads the system clock
through `Stopwatch.GetTimestamp()` directly, skipping the virtual call. Pass your own provider to
drive expiry from a test clock. An entry is live while the clock reads strictly before its expiry
time. A time-to-live is rounded up to a whole clock tick, so a positive one always lasts at least
one. `Timeout.InfiniteTimeSpan` means the entry never expires, and so does a time-to-live too long for
the clock to represent.

### Cost

A read is one index lookup, one clock read and a compare. A write is one index lookup, one clock read
and `O(1)` list work when its expiry is in write order, `O(log h)` when it is not, where `h` is the
number of heap entries. Removing an entry, whether by `Remove`, eviction or purge, is `O(1)` from the
list and `O(log h)` from the heap. On top of that, a write pays for every entry it purges, so one write
after a quiet spell can purge up to `Capacity` entries. Each entry is purged at most once, so with one
time-to-live writes are `O(1)` **amortized**, not worst case. Nothing allocates after construction.

### Performance

From `TtlCacheBenchmark` (capacity 1,024, Apple M-series, .NET 10). The baseline is the hand-roll
described above, a `Dictionary` of value and expiry plus a `PriorityQueue` of expiries, reading the
same clock as often. `Put`, `Get`, `GetMissing` and `Refresh` run on the system clock with a one-hour
time-to-live, so nothing expires. `Expire` starts each iteration from an empty cache on a manual clock
that advances one tick per write, with a time-to-live of half the capacity (512 ticks). Its first 512
writes only insert (the cache peaks at 512 of its 1,024 slots), and every later write expires one older
entry instead of evicting: 488 of the 1,000 writes at 1,000 items, 99,488 of 100,000. As in
`LruCacheBenchmark`, the warm set is the smaller of the capacity and the item count, so at 1,000 items
the first 24 `Put` writes fill free slots before eviction starts. `GetMissing` probes keys that were
never inserted, read in order from a pool of 2^20, so the sequence repeats only about every million
probes; a pool of 2^21 or 2^22 keys moved each `GetMissing` ratio by under 5%.

| Arm | Items | Hand-roll | `TtlCache` | Ratio |
|---|---:|---:|---:|---:|
| `Put` (eviction churn) | 1,000 | 28.16 µs | 12.82 µs | **2.20x faster** |
| `Put` (eviction churn) | 100,000 | 3.86 ms | 1.58 ms | **2.45x faster** |
| `Expire` (expiry churn) | 1,000 | 13.39 µs | 5.77 µs | **2.32x faster** |
| `Expire` (expiry churn) | 100,000 | 2.21 ms | 0.73 ms | **3.04x faster** |
| `Refresh` (overwrite resident keys) | 1,000 | 11.70 µs | 12.13 µs | 1.04x slower, 0 B vs 33.5 KB |
| `Refresh` (overwrite resident keys) | 100,000 | 1.07 ms | 1.01 ms | 1.06x faster, 0 B vs 4.16 MB |
| `Get` (1,024 warm hits) | 100,000 | 8.51 µs | 9.11 µs | 1.07x slower |
| `GetMissing` | 1,000 | 2.09 µs | 5.41 µs | **2.59x slower** |
| `GetMissing` | 100,000 | 184 µs | 519 µs | **2.83x slower** |

`Put` and `Expire` are where the hand-roll pays for its queue: each eviction or expiry is a
`PriorityQueue` dequeue, `O(log n)`, against an unlink here. `Refresh` is a tie on time, and the
difference is memory. The hand-roll's queue gains one entry per overwrite and sheds them only as
they reach the top, so a cache renewed 10,000 times a second with a one-hour time-to-live holds
36 million queue entries; this one holds `Capacity` slots whatever the write rate. Hits cost a few
percent more. Misses on dense integer keys are the rows that lose, for the reason given under
[LruCache's numbers](#lrucache-performance): the baseline `Dictionary` hashes small integers to
themselves and lays them out without a collision.

**One pre-registered kill criterion was missed.** [#707](https://github.com/marius-bughiu/Celerity/issues/707)
set three bars against this hand-roll: eviction churn at least 1.5x faster with no allocation, renewals
at least 1.5x faster, and hits no more than 1.2x slower. `Put` and `Get` clear theirs; the `Refresh`
tie misses, and the issue said a miss there meant closing. The type ships anyway, on the maintainer's
call.

### Constructors

```csharp
public TtlCache(int capacity, TimeSpan defaultTimeToLive)

public TtlCache(int capacity, TimeSpan defaultTimeToLive, TimeProvider timeProvider)
```

The first overload times entries with `TimeProvider.System`. `defaultTimeToLive` is what a write uses
when it does not name its own time-to-live. The provider's `TimestampFrequency` is read once, at
construction.

**Throws:**

- `ArgumentNullException` if `timeProvider` is `null`. This takes priority over the other checks.
- `ArgumentOutOfRangeException` if `capacity` is less than 1, if `defaultTimeToLive` is neither
  positive nor `Timeout.InfiniteTimeSpan`, or if the provider's `TimestampFrequency` is not positive.

There is no constructor that primes the cache from a sequence of pairs, as `LruCache` has: every entry
it wrote would share one expiry time, and a `foreach` over `AddOrUpdate` says the same thing.

### Methods and properties

- `int Capacity` — the maximum number of entries retained.
- `int Count` — the resident entries (never greater than `Capacity`), including expired entries that
  no write has purged yet. Call `RemoveExpired()` first for a count of live entries.
- `TimeSpan DefaultTimeToLive` — the time-to-live a write uses when it does not name one.
- `TimeProvider TimeProvider` — the clock.
- `TValue? this[TKey key]` — **get** throws `KeyNotFoundException` if the key is absent or expired;
  **set** behaves like `AddOrUpdate(key, value)`.
- `bool TryGet(TKey key, out TValue? value)` — `false` for an absent or expired key. Changes nothing.
- `bool ContainsKey(TKey key)` — `true` only for a live key. Changes nothing.
- `bool TryGetTimeToLive(TKey key, out TimeSpan timeToLive)` — the time left, rounded up to a whole
  `TimeSpan` tick, or `Timeout.InfiniteTimeSpan` for an entry that never expires. Changes nothing.
- `void AddOrUpdate(TKey key, TValue? value)` / `void AddOrUpdate(TKey key, TValue? value, TimeSpan timeToLive)`
  — adds the key or overwrites it, restarting its time-to-live.
- `bool TryAdd(TKey key, TValue? value)` / `bool TryAdd(TKey key, TValue? value, TimeSpan timeToLive)` —
  adds the key unless a *live* entry has it, in which case it returns `false` and leaves that entry's
  value and expiry unchanged. An expired key counts as absent.
- `void Add(TKey key, TValue? value)` / `void Add(TKey key, TValue? value, TimeSpan timeToLive)` — as
  `TryAdd`, but throws `ArgumentException` for a live key.
- `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` — removes a live entry,
  optionally returning its value. An expired key counts as absent.
- `int RemoveExpired()` — removes every expired entry and returns how many. Writes already do this; call
  it to release values from a cache that has gone quiet.
- `void Clear()` — removes all entries; the backing storage is retained. On a non-empty cache it resets
  every slot, so it costs `O(Capacity)` however few entries there are.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator over the entries live when it
  was created, in no particular order. It visits every slot, so it costs `O(Capacity)`.

Every write overload validates a per-write `timeToLive` before it changes anything, and throws
`ArgumentOutOfRangeException` unless it is positive or `Timeout.InfiniteTimeSpan`.

### Enumeration and versioning

`MoveNext` and `Reset` throw `InvalidOperationException` after an insert, an eviction, a removal, or a
`Clear` of a non-empty cache, including the removals of the purge a write runs first. Reads never do,
and neither does an overwrite, which moves an entry in expiry order but not between slots. The type
implements `IEnumerable<KeyValuePair<TKey, TValue?>>` but not `IReadOnlyCollection`, since `Count`
can include entries that enumeration skips.

### Default-key handling

`default(TKey)` — `0` for `int`, `null` for reference types — is a valid key, and the whole surface
works with it. The key index hashes the default key to a fixed bucket without invoking the hasher.

### Thread safety

`TtlCache` is not thread-safe; concurrent callers must synchronize externally. Reads write nothing,
so concurrent readers are safe only while no writer runs.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Cache resolved addresses for five minutes; keep at most 10,000 hosts.
var dns = new TtlCache<string, IPAddress, StringFnV1AHasher>(
    capacity: 10_000, defaultTimeToLive: TimeSpan.FromMinutes(5));

IPAddress Resolve(string host)
{
    if (dns.TryGet(host, out IPAddress? cached))
        return cached!;                     // live: written less than five minutes ago

    IPAddress fresh = LookUp(host);
    dns[host] = fresh;                      // purges expired hosts; if still full, evicts the one closest to expiry
    return fresh;
}

// A record that says how long it may be cached gets that time-to-live instead of the default.
dns.AddOrUpdate("short-lived.example", IPAddress.Loopback, TimeSpan.FromSeconds(30));
dns.TryGetTimeToLive("short-lived.example", out TimeSpan left); // about 30 seconds
```

## Deque&lt;T&gt;

A growable **double-ended queue** backed by a single **circular buffer**: an array with a moving
front index, so pushing and popping at **either** end is `O(1)` amortized and the elements stay
contiguous.

```csharp
public sealed class Deque<T> : IReadOnlyList<T>
```

The BCL ships no double-ended queue. `Queue<T>` is FIFO-only (no push-front / pop-back), `Stack<T>`
is LIFO-only, and the only type that supports `O(1)` at **both** ends — `LinkedList<T>` —
**heap-allocates a node per element** and threads its order through pointers scattered across the
managed heap. `Deque<T>` instead keeps every element in one array indexed by a moving `head` plus a
count, wrapping around the ends, so it is the array-backed deque the BCL lacks — the .NET analogue of
Java's `ArrayDeque` or C++'s `std::deque`. It also offers `O(1)` random access by index, which a
linked list cannot.

The documented BCL-beating workload is any sequence that pushes and pops at both ends — a bounded
FIFO queue, a sliding window, a work-stealing / undo buffer — where `Deque<T>` wins on **allocation**
(a warm bounded churn reuses the array with wrap-around and allocates nothing, where `LinkedList<T>`
allocates and frees a node per operation) and on **cache locality** (contiguous storage versus
pointer-chased nodes).

### How it works

Elements live in a single `T[]`; a `head` index marks the front and a `count` marks how many slots
are occupied, wrapping modulo the array length. A `PushFront` steps `head` back one slot (wrapping to
the end); a `PushBack` writes at `head + count` (wrapping); the pops mirror them and clear the vacated
slot so references are released for GC. When the buffer fills, it grows by doubling, **re-linearizing**
the elements into a fresh array so the front returns to index `0` (making a push `O(1)` amortized,
`O(n)` on the growth step). Because the storage is contiguous, the front-relative indexer, `ToArray`,
`CopyTo`, and enumeration are simple index arithmetic — at most two `Array.Copy` runs across the
wrap point.

### Constructors

```csharp
public Deque()
public Deque(int capacity)
public Deque(IEnumerable<T> collection)
```

- The parameterless constructor allocates nothing until the first push.
- The `capacity` overload pre-sizes the backing array so an expected number of pushes avoids growth.
- The `collection` overload copies the elements in enumeration order, so the first element yielded
  becomes the front and the last becomes the back.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is negative.
- `ArgumentNullException` if `collection` is `null`.

### Methods and properties

- `int Count` — the number of elements currently in the deque.
- `int Capacity` — the number of elements the deque can hold before its backing array must grow.
- `T this[int index]` — the element at position `index` **counting from the front** (`0` is the
  front, `Count - 1` the back); get and set both throw `ArgumentOutOfRangeException` if out of range.
  A set is an in-place replacement and does **not** invalidate an active enumerator (matching
  `List<T>`).
- `void PushFront(T item)` / `void PushBack(T item)` — add at the front / back (`O(1)` amortized).
- `T PopFront()` / `T PopBack()` — remove and return the front / back element; throw
  `InvalidOperationException` if empty.
- `T PeekFront()` / `T PeekBack()` — read the front / back element without removing it; throw
  `InvalidOperationException` if empty.
- `bool TryPopFront(out T item)` / `bool TryPopBack(out T item)` — non-throwing pops; return `false`
  when empty.
- `bool TryPeekFront(out T item)` / `bool TryPeekBack(out T item)` — non-throwing peeks; return
  `false` when empty.
- `bool Contains(T item)` — linear `O(n)` membership test using `EqualityComparer<T>.Default`.
- `T[] ToArray()` — a new array of the elements in front-to-back order.
- `void CopyTo(T[] array, int arrayIndex)` — copies the elements, front to back, into `array`, under
  [the library's `CopyTo` argument contract](#the-copyto-argument-contract).
- `int EnsureCapacity(int capacity)` — grows the backing array if needed; returns the resulting
  capacity.
- `void TrimExcess()` — shrinks the backing array to exactly `Count`, re-linearizing so the front
  sits at index `0`.
- `void Clear()` — removes all elements; the backing array is retained (use `TrimExcess` to release
  it). Clearing an **already-empty** deque is a true no-op and does **not** invalidate an active
  enumerator, matching the rest of the collection family.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator yielding elements **front to
  back**; a structural modification during enumeration throws `InvalidOperationException`.

### Thread safety

`Deque<T>` is not thread-safe; concurrent callers must synchronize externally.

### Usage example

```csharp
using Celerity.Collections;

// A fixed sliding window over the most recent N samples: push new samples at the back and drop the
// oldest off the front. The circular buffer is reused with wrap-around, so this loop allocates nothing.
var window = new Deque<double>(capacity: 100);

void Record(double sample)
{
    window.PushBack(sample);
    if (window.Count > 100)
        window.PopFront();          // evict the oldest — O(1), no shifting
}

// Random access by position, newest at the back.
double newest = window[window.Count - 1];

// A deque doubles as a double-ended work queue: take work from either end.
var work = new Deque<int>(new[] { 1, 2, 3 });
work.PushFront(0);                  // [0, 1, 2, 3]
int hi = work.PopFront();           // 0 — high-priority, from the front
int lo = work.PopBack();            // 3 — low-priority, from the back
```


## BTreeList&lt;T&gt;

A **positional list** laid out as a **counted B+ tree**: inserting or removing at any index is
`O(log n)` plus a shift inside one bounded leaf, where `List<T>` shifts every later element and pays
`O(n)`. It is the list for **a sequence that keeps changing in the middle**.

```csharp
public sealed class BTreeList<T> : IList<T>, IReadOnlyList<T>
```

**Positional, not sorted.** It shares a layout family with [`BTreeSet<T, TComparer>`](#btreesett-tcomparer)
and [`BTreeDictionary<TKey, TValue, TComparer>`](#btreedictionarytkey-tvalue-tcomparer), but it keeps
elements wherever the caller puts them, exactly as `List<T>` does, and never compares them. The tree is
keyed by *position*: every internal node records where each child's elements start, so reaching index
`i` is a descent that compares positions.

### Why not `List<T>`, `LinkedList<T>` or `ImmutableList<T>`

Three BCL types hold a sequence you edit in the middle, and each pays for it somewhere:

- `List<T>` indexes in `O(1)`, but `Insert` and `RemoveAt` move every later element, so each middle
  edit is `O(n)` and a list churned in the middle is quadratic.
- `LinkedList<T>` inserts in `O(1)` once you hold a node, but reaching position `i` is an `O(i)` walk,
  and it has no indexer at all.
- `ImmutableList<T>` and its `Builder` are `O(log n)` on both an edit and a read, but they are an AVL
  tree with **one heap node per element**. Every read follows a pointer per level of a tree about
  `1.44 log2 n` deep, and every element carries a node header, two child references, a height and a
  count.

`BTreeList<T>` stores up to 128 elements contiguously in each leaf and up to 64 children in each internal
node, so at a million elements the tree is four levels deep where an AVL tree is around twenty, and
the elements sit in arrays. Java users
know this shape as Apache Commons `TreeList` (an AVL tree like `ImmutableList`) or Python's `blist` (a B+
tree like this one). [`Rope`](#rope) is the same idea specialized to `char`, with text operations on top.
[`RankedSet<T, TComparer>`](#rankedsett-tcomparer) also answers positional questions, but over a *sorted* set.

### How it works

- **Leaves** hold a fixed 128-slot array and a count, and are chained left to right, so a `foreach`,
  `IndexOf`, `CopyTo` or `ToArray` walks the chain and never touches an internal node.
- **Internal nodes** hold up to 64 children and a parallel `int[]` of the position each child starts
  at, padded with `int.MaxValue` past the last child. A descent finds its child with one vector compare
  over those positions and a sum, with no data-dependent branch (see [Measured](#measured-btreelist) for
  why that matters). An edit shifts the later positions by one on each level on the way back.
- **A full leaf splits**, and the split point follows the edit. An append past a node's last slot keeps
  the left node three quarters full and gives the right one a quarter. A prepend at slot 0 mirrors that,
  and an insert anywhere else splits evenly. That is why a list built by `Add` ends up about three
  quarters dense, not half. Internal nodes take the append bias too, but not the prepend one, since
  the child a split adds always lands after its sibling, so a list built only by prepending has
  half-full internal nodes. Those hold no elements, so the cost is a little depth, not memory.
- **A node that falls below a quarter full** merges with a neighbour when the two fit in one node.
  Otherwise the two split their entries evenly. Internal nodes follow the same rule one level up, and a
  root branch left with one child is replaced by that child. So every node except the root stays at least
  a quarter full under **any** sequence of edits, and the depth stays `O(log n)`.
- **The `IEnumerable<T>` constructor builds bottom-up in `O(n)`**, with every node three quarters full.
  That leaves each leaf room for 32 inserts before its first split. The last node on each level is evened
  out with its neighbour so it never starts below the floor.

`Depth` is public, so the cost of a descent can be observed rather than taken on trust. It is `1` while
the root is a single leaf, `2` to a few thousand elements, `3` to a few hundred thousand and `4` at a
million. A leaf holds up to 128 elements, but a list that small can still be at depth `2`: the
`IEnumerable<T>` constructor fills leaves to 96, and two leaves merge back into one only once one drops
below 32. The exact thresholds depend on how full the edit history has left the nodes.

### Constructors

```csharp
public BTreeList()
public BTreeList(IEnumerable<T> collection)
```

- The parameterless constructor allocates one empty leaf.
- The `collection` overload copies the elements in enumeration order, in one pass, without asking the
  source for its count.

**Throws:** `ArgumentNullException` if `collection` is `null`.

### Methods and properties

| Member | Cost | Behaviour |
| --- | --- | --- |
| `int Count` | `O(1)` | The number of elements. |
| `int Depth` | `O(1)` | Node levels from the root to a leaf. |
| `T this[int index] { get; set; }` | `O(log n)` | Get and set by position. Both throw `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. A set replaces the element in place and does **not** invalidate an active enumerator (see below). |
| `void Add(T item)` | `O(log n)` | Appends at the end. |
| `void Insert(int index, T item)` | `O(log n)` + one leaf shift | Inserts at `index`, moving the element there and every later one up a position. `index == Count` appends. Throws `ArgumentOutOfRangeException` when `index` is negative or greater than `Count`. |
| `void RemoveAt(int index)` | `O(log n)` + one leaf shift | Removes the element at `index`. Throws `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. |
| `bool Remove(T item)` | `O(n)` | Removes the first match under `EqualityComparer<T>.Default`. The search is linear, as on `List<T>`; the removal itself is `O(log n)`. |
| `int IndexOf(T item)` / `bool Contains(T item)` | `O(n)` | A linear scan of the leaf chain under `EqualityComparer<T>.Default`. The tree indexes position, not value. |
| `void Clear()` | `O(1)` | Drops the whole tree. Clearing an **already-empty** list is a true no-op and leaves enumerators valid, like the rest of the library. |
| `T[] ToArray()` | `O(n)` | One `Array.Copy` per leaf. |
| `void CopyTo(T[] array, int arrayIndex)` | `O(n)` | Under [the library's `CopyTo` argument contract](#the-copyto-argument-contract). |
| `Enumerator GetEnumerator()` | `O(1)` per step | An allocation-free struct enumerator that walks the leaf chain front to back. |

The "one leaf shift" is at most 127 elements, whatever the size of the list.

**What invalidates an enumerator.** Every structural mutation does: `Add`, `Insert`, `RemoveAt`, a
`Remove` that finds its element, and a `Clear` that had something to clear. Assignment through the
indexer does **not**, because it replaces one element in place and moves no leaf boundary. That is the
rule [`Deque<T>`](#dequet) and [`Rope`](#rope) follow, and it is the one place this type deliberately
differs from `List<T>`, whose indexer setter does invalidate.

### When not to reach for it

- **If the edits cluster around a cursor, use [`GapBuffer<T>`](#gapbuffert).** An edit next to the
  previous one is `O(1)` there, and a read is an array load rather than a descent.
- **If you only append and read, use `List<T>`.** A read here is a descent of three or four levels
  where `List<T>` does one array load. Random reads lose by the factor in the table below, and nothing
  in this type wins it back if you never edit the middle.
- **If the list is small and mostly read, use `List<T>`.** At a thousand elements the edits still win,
  by 1.3–2x, but reads lose by 4x, so a small list needs to be edited far more often than it is read
  before this type pays. The 1,000-element rows below have the numbers.
- **If you need a snapshot, use `ImmutableList<T>` or [`PersistentVector<T>`](#persistentvectort).**
  This type is mutable and does not share structure between versions.
- **If the order is a sort order, use [`BTreeSet<T, TComparer>`](#btreesett-tcomparer)** (or
  [`RankedSet<T, TComparer>`](#rankedsett-tcomparer) if you also need ranks). Keeping a positional list
  sorted by hand means a linear search for every insert position.
- **Memory is in the same range as `List<T>`'s, not below it.** Every leaf owns its full 128-slot array
  whatever it holds, so even an empty list owns one. A list at the three-quarter fill spends about a
  third more than its elements need, plus a small node object per leaf and per internal node. A
  `List<T>` that grew by doubling carries up to twice what it needs, so neither is consistently smaller.

### Thread safety

`BTreeList<T>` is not thread-safe. Concurrent callers must synchronize externally.

<a id="measured-btreelist"></a>

### Measured

The bars were pre-registered in [#565](https://github.com/marius-bughiu/Celerity/issues/565) before
implementation, on `int` at 100,000 elements, and all three clear. Each edit row is a thousand edits at
positions drawn once, so every arm edits the same positions in the same order, against a list rebuilt
for each iteration. **These are development-machine numbers** (Apple Silicon, .NET 8). CI publishes
its own on [the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=BTreeList) at
each merge to `main`.

| At 100,000 | Baseline | `BTreeList<int>` | Ratio | Bar |
| --- | ---: | ---: | ---: | ---: |
| `Insert` ×1,000 vs `List<int>` | 2.93 ms | 36.7 µs | **~80x** | 5x |
| `RemoveAt` ×1,000 vs `List<int>` | 2.89 ms | 35.0 µs | **~83x** | 5x |
| `Insert` ×1,000 vs `ImmutableList<int>.Builder` | 126 µs | 38.0 µs | **3.3x** | 2x |
| Random read ×10,000 vs `ImmutableList<int>.Builder` | 640 µs | 70.0 µs | **9.1x** | 2x |
| **Random read ×10,000 vs `List<int>`** | 5.74 µs | 70.7 µs | **a 12.3x loss** | — |
| **Enumerate vs `List<int>`** | 34.1 µs | 58.7 µs | **a 1.72x loss** | — |

| At 1,000 | Baseline | `BTreeList<int>` | Ratio |
| --- | ---: | ---: | ---: |
| `Insert` ×1,000 vs `List<int>` | 38.1 µs | 19.2 µs | 2.0x |
| `RemoveAt` ×1,000 vs `List<int>` | 17.3 µs | 13.3 µs | 1.3x |
| `Insert` ×1,000 vs `ImmutableList<int>.Builder` | 39.7 µs | 19.2 µs | 2.1x |
| Random read ×10,000 vs `ImmutableList<int>.Builder` | 134 µs | 17.6 µs | 7.6x |
| **Random read ×10,000 vs `List<int>`** | 4.21 µs | 17.6 µs | **a 4.2x loss** |
| **Enumerate vs `List<int>`** | 341 ns | 506 ns | **a 1.48x loss** |

**The edit arms run one invocation per iteration**, because each needs its list rebuilt, so they move
from run to run. Read them as directions, not as ratios to three figures. The read and enumerate rows
are stable. The edits allocate almost nothing: a split allocates one leaf, and an edit that splits nothing
allocates nothing at all.

**Reads are where the layout earned its keep.** The first version scanned each internal node's child
counts one by one, and a random read cost 21 ns at 100,000 elements, a 35x loss to `List<int>`. Every
level of every read mispredicted that scan's exit. Internal nodes now hold each child's *starting
position*, padded with `int.MaxValue` past the last child, and the child is found by one vector compare
and a horizontal sum, with no data-dependent branch. Independent reads now overlap in the pipeline, and
a read costs 7 ns. Edits paid a little for it (they now shift the later offsets on each level), and they
moved from about 30 µs to about 36 µs for a thousand inserts.

### Usage example

```csharp
using Celerity.Collections;

// A playlist edited in the middle: tracks are inserted after the current one and removed from
// anywhere. Each edit is a short descent plus a shift inside one 128-slot leaf.
var playlist = new BTreeList<string>(new[] { "intro", "verse", "chorus", "outro" });

playlist.Insert(2, "bridge");          // intro, verse, bridge, chorus, outro
playlist.RemoveAt(0);                  // verse, bridge, chorus, outro
playlist[playlist.Count - 1] = "coda"; // verse, bridge, chorus, coda

Console.WriteLine(playlist[1]);                   // bridge
Console.WriteLine(playlist.IndexOf("chorus"));    // 2 (a linear scan, as on List<T>)
Console.WriteLine(string.Join(", ", playlist));   // verse, bridge, chorus, coda

// At scale, the edit no longer scales with the list. A List<T> would move half a million
// elements for each of these inserts.
var big = new BTreeList<int>(Enumerable.Range(0, 1_000_000));
for (int i = 0; i < 1_000; i++)
    big.Insert(big.Count / 2, -i);

Console.WriteLine(big.Count);  // 1001000
Console.WriteLine(big.Depth);  // 4
```


## GapBuffer&lt;T&gt;

A **positional list** laid out as a **gap buffer**: one array whose free space is kept where the caller
is editing, so an insert or removal next to the previous edit is `O(1)`, where `List<T>` shifts every
later element and pays `O(n)`. It is the list for **a sequence edited around a moving cursor**, and it
reads at the speed of an array.

```csharp
public sealed class GapBuffer<T> : IList<T>, IReadOnlyList<T>
```

### Why not `List<T>`, `LinkedList<T>` or `BTreeList<T>`

Edits in a text or token buffer behind a caret, a timeline edited at a playhead, or any sequence
changed in bursts around one spot land next to each other. Three types could hold that sequence, and
each pays somewhere:

- `List<T>` indexes in `O(1)`, but `Insert` and `RemoveAt` move every later element, however close
  together the edits are. At 100,000 elements an edit near the middle shifts about 50,000 of them.
- `LinkedList<T>` edits in `O(1)` once you hold a node, but it has no indexer and allocates a node per
  element.
- [`BTreeList<T>`](#btreelistt) edits anywhere in `O(log n)`, but every read is a tree descent, which
  loses random reads to `List<T>` by about 12x at 100,000 elements.

A gap buffer keeps `List<T>`'s read path and makes the clustered edit cheap. Emacs and most editor
buffers are built this way. [`Rope`](#rope) is the `char`-only structure for text edited *anywhere*.
`GapBuffer<char>` is the cheaper choice when edits follow a cursor.

### How it works

- **One array, split by a gap.** Elements `[0, GapPosition)` sit at the front of the backing array and the
  rest sit at its end. The slots between them are the gap, and they hold `default(T)`, so a removed or
  moved reference type is not kept alive.
- **An edit at the gap moves nothing.** `Insert(GapPosition, x)` writes into the gap's first slot.
  `RemoveAt` of the element on either side of the gap (a backspace or a delete at the cursor) widens the
  gap by one.
- **An edit elsewhere moves the gap first.** The move copies exactly the elements between the old and the
  new position, so an edit costs `O(distance from the previous edit)`, not `O(n)`.
- **A read never branches on the gap.** The indexer adds the gap's length to positions past it with a
  mask rather than an `if`. With the gap in the middle a branch would mispredict on about half of all
  random reads. That measured 2.5x a `List<T>` read in the prototype. With the mask, reads come in at
  1.14–1.28x. The mapped slot is also the range check: it lands inside the array exactly when the position
  is inside `[0, Count)`, so a read costs the one bounds check the array access makes anyway.
- **Growth reopens the gap at the edit.** When the gap is used up the array doubles, and the copy puts the
  gap at the insert position, so a growth costs one copy of the elements rather than a copy and a move.
- **`RemoveRange` absorbs a range that touches or straddles the gap** without moving any element.
  Otherwise the gap moves to the range's nearer end first.

`GapPosition` is public, so the cost of the next edit can be observed rather than taken on trust.

### Constructors

```csharp
public GapBuffer()
public GapBuffer(int capacity)
public GapBuffer(IEnumerable<T> collection)
```

- The parameterless constructor allocates nothing until the first insert.
- The `capacity` overload pre-sizes the backing array, all of it gap. `0` allocates nothing yet.
- The `collection` overload copies the elements in enumeration order, with the gap at the end. An
  `ICollection<T>` source is copied into an array of exactly its size, so the gap starts empty and the
  first insert grows it.

**Throws:** `ArgumentOutOfRangeException` if `capacity` is negative; `ArgumentNullException` if
`collection` is `null`.

### Methods and properties

| Member | Cost | Behaviour |
| --- | --- | --- |
| `int Count` | `O(1)` | The number of elements. |
| `int Capacity` | `O(1)` | The length of the backing array. |
| `int GapPosition` | `O(1)` | The number of elements before the gap. An edit at position `p` first copies `\|p - GapPosition\|` elements. |
| `T this[int index] { get; set; }` | `O(1)`, 1.14–1.28x `List<T>` | Get and set by position, wherever the gap is. Both throw `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. A set does **not** invalidate an active enumerator (see below). |
| `void Add(T item)` | `O(1)` amortized at the end | Appends. The first append after editing elsewhere moves the gap to the end. |
| `void Insert(int index, T item)` | `O(1)` amortized at the gap, `O(distance)` elsewhere | Inserts at `index`. `index == Count` appends. Throws `ArgumentOutOfRangeException` when `index` is negative or greater than `Count`. |
| `void InsertRange(int index, ReadOnlySpan<T> items)` | gap move + `O(items.Length)` | Inserts the run in order and leaves the gap just after it. The span may come from this buffer's own `GetSpans`. An empty span changes nothing. |
| `void RemoveAt(int index)` | `O(1)` either side of the gap, `O(distance)` elsewhere | Removes the element at `index`. Throws `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. |
| `void RemoveRange(int index, int count)` | `O(count)` touching the gap, plus the move otherwise | Removes `count` elements from `index`. Validates like `List<T>.RemoveRange`: `ArgumentOutOfRangeException` for a negative argument, `ArgumentException` for a range past the end. A `count` of `0` changes nothing. |
| `bool Remove(T item)` | `O(n)` | Removes the first match under `EqualityComparer<T>.Default`. The search is linear, as on `List<T>`. |
| `int IndexOf(T item)` / `bool Contains(T item)` | `O(n)` | A linear scan of both halves under `EqualityComparer<T>.Default`. The gap does not move. |
| `void Clear()` | `O(n)` for references, `O(1)` otherwise | Keeps the array and makes all of it the gap, at position `0`. Clearing an **already-empty** buffer is a true no-op and leaves enumerators valid, like the rest of the library. |
| `void GetSpans(out ReadOnlySpan<T> beforeGap, out ReadOnlySpan<T> afterGap)` | `O(1)` | The elements without copying, as the run before the gap and the run after it. The gap does not move; the next structural edit invalidates the spans. |
| `int EnsureCapacity(int capacity)` | `O(n)` if it grows | Grows the array to at least `capacity`, keeping the gap's position. Returns the new capacity. |
| `void TrimExcess()` | `O(n)` | Shrinks the array to `Count`. The gap keeps its position but becomes empty, so the next insert grows the array again. |
| `T[] ToArray()` | `O(n)` | Two `Array.Copy` runs, either side of the gap. |
| `void CopyTo(T[] array, int arrayIndex)` | `O(n)` | Under [the library's `CopyTo` argument contract](#the-copyto-argument-contract). |
| `Enumerator GetEnumerator()` | `O(1)` per step | An allocation-free struct enumerator, front to back. |

**What invalidates an enumerator.** Every structural mutation does: `Add`, `Insert`, a non-empty
`InsertRange`, `RemoveAt`, a non-empty `RemoveRange`, a `Remove` that finds its element, a `Clear` that
had something to clear, and a reallocation by `EnsureCapacity` or `TrimExcess`. Assignment through the
indexer does **not**, because it replaces one slot and moves neither the gap nor any element. That is
the rule [`BTreeList<T>`](#btreelistt) and [`Deque<T>`](#dequet) follow, and it is the one place this
type deliberately differs from `List<T>`.

### When not to reach for it

- **If the edits jump around, use [`BTreeList<T>`](#btreelistt).** An edit at a random position moves the
  gap about a third of the list on average. That is the same order of cost as `List<T>`'s shift, and far
  worse than `BTreeList<T>`'s `O(log n)`.
- **If you only append and read, use `List<T>`.** It does the same thing with no gap arithmetic on the
  read.
- **If you edit text anywhere in a large document, use [`Rope`](#rope).** It edits at any position in
  `O(log n)` and has text operations on top.
- **If you need a snapshot, use [`PersistentVector<T>`](#persistentvectort) or `ImmutableList<T>`.**
  This type is mutable.

### Thread safety

`GapBuffer<T>` is not thread-safe. Concurrent callers must synchronize externally.

<a id="measured-gapbuffer"></a>

### Measured

The bars were pre-registered in [#592](https://github.com/marius-bughiu/Celerity/issues/592) before
implementation, on `int`. The edit rows are a thousand edits alternating `Insert` and `RemoveAt` at a
cursor that starts in the middle and drifts by a random step in [-8, 8]. The positions are drawn once, so
every arm edits the same positions in the same order, and each iteration gets a freshly built list. The read
and enumerate rows run with the gap in the **middle**, the read path's worst case. **These are
development-machine numbers** (Apple Silicon, BenchmarkDotNet default job). CI publishes its own on
[the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=GapBuffer) at each merge to
`main`.

| At 100,000 | Baseline | `GapBuffer<int>` | Ratio | Bar |
| --- | ---: | ---: | ---: | ---: |
| Cursor edit ×1,000 vs `List<int>` | 2.34 ms | 9.11 µs | **~257x** | 50x |
| Cursor edit ×1,000 vs `BTreeList<int>` | 26.9 µs | 9.11 µs | **2.95x** | 2x |
| **Random read ×1,000 vs `List<int>`** | 487 ns | 553 ns | **a 1.14x loss** | ≤1.25x |
| Enumerate vs `List<int>` | 40.6 µs | 31.3 µs | 1.30x | — |
| `Add` ×100,000 from empty vs `List<int>` | 117 µs | 119 µs | 1.01x loss | — |

| At 1,000 | Baseline | `GapBuffer<int>` | Ratio |
| --- | ---: | ---: | ---: |
| Cursor edit ×1,000 vs `List<int>` | 31.8 µs | 6.21 µs | 5.1x |
| Cursor edit ×1,000 vs `BTreeList<int>` | 17.9 µs | 6.21 µs | 2.9x |
| **Random read ×1,000 vs `List<int>`** | 428 ns | 550 ns | **a 1.28x loss** |
| Enumerate vs `List<int>` | 341 ns | 323 ns | 1.06x |
| `Add` ×1,000 from empty vs `List<int>` | 890 ns | 976 ns | 1.10x loss |

**The read bar is met at 100,000 and missed at 1,000**, by 0.03. A read does the gap arithmetic that
`List<T>` does not, and at a thousand elements, where every read hits L1, that arithmetic is a
visible share of the cost. The enumerator walks the two runs as physical slots and skips the gap
once, so it does no arithmetic per element and runs slightly ahead of `List<T>`'s. The cursor-edit arms run
one invocation per iteration, because each needs its list rebuilt. Read their ratios as directions, not
as three-figure ratios. None of the arms allocates during an edit.

**Two layout lessons from getting `Add` to `List<T>`'s speed.** The first version of `Add` measured 3.7x
`List<T>.Add`, and the reason was store-to-load forwarding on Arm64. The JIT pairs adjacent `int` fields
into one 8-byte load or store. When an append's 4-byte store to the gap's start was followed by the next
append's paired load of the gap's start and end, the load could not be forwarded from that store and
waited for it to retire. `Add` now bumps the version first, as `List<T>.Add` does, and the version field
is declared between the gap's two bounds, so nothing pairs.

### Usage example

```csharp
using Celerity.Collections;

var text = new GapBuffer<char>("hello world");

// Type ", dear" after "hello": every keystroke lands next to the previous one.
int caret = 5;
foreach (char c in ", dear")
    text.Insert(caret++, c);
Console.WriteLine(new string(text.ToArray()));  // hello, dear world
Console.WriteLine(text.GapPosition);            // 11 — the gap followed the caret

// Backspace over "dear" and type "friend" instead. Nothing but the edited slots moves.
for (int i = 0; i < 4; i++)
    text.RemoveAt(--caret);
foreach (char c in "friend")
    text.Insert(caret++, c);
Console.WriteLine(new string(text.ToArray()));  // hello, friend world

// Reads are one array load wherever the gap is.
Console.WriteLine(text[7]);                     // f

// Zero-copy access to both halves, e.g. to write the buffer out.
text.GetSpans(out ReadOnlySpan<char> before, out ReadOnlySpan<char> after);
Console.WriteLine($"{before.Length} + {after.Length}");  // 13 + 6
```


## SegmentedList&lt;T&gt;

A **growable list stored in fixed-size segments**, each one below the 85,000-byte Large Object Heap
threshold. Once the first segment is full, appending never copies an element already stored, and no segment
is ever allocated on the LOH. It is the
list for **a large sequence built by appending** when the final size is not known up front: a result
set, a parsed file, a log, an index under construction.

```csharp
public sealed class SegmentedList<T> : IList<T>, IReadOnlyList<T>
```

### Why not `List<T>`

`List<T>` keeps one contiguous array and doubles it when it fills. For a list built by `Add` to *n*
elements that means:

- **About *2n* slots allocated and *n* copied.** Each growth copies everything stored so far into an array
  twice the size, and the old array becomes garbage.
- **Three times the data at the peak.** While a growth copies, the old array and the new one are both live.
- **Gen-2 collections.** Every array past 85,000 bytes (about 21,000 `int`s or 10,600 references) is
  allocated on the Large Object Heap, zeroed, and charged to the gen-2 budget. A workload that builds large
  lists keeps triggering **full** collections, even when every list dies young.

Pre-sizing with `new List<T>(capacity)` avoids all three, but only when the final count is known before the
first `Add`. Roslyn hit exactly this shape and keeps an internal `SegmentedList<T>`. The BCL ships nothing
equivalent. [`Deque<T>`](#dequet) and [`BTreeList<T>`](#btreelistt) solve other shapes (both-ends churn and
middle edits).

### How it works

- **A spine of segments.** Every segment holds `SegmentLength` elements: the largest power of two whose
  array fits in 64 KB. That is 16,384 `int`s, 8,192 references or `long`s, and 65,536 `byte`s, so every
  segment stays in the small-object heap. The spine itself, one reference per segment, is the only array
  that grows by doubling; it reaches the LOH only past 8,192 segments (about 134 million `int`s). Element `i` lives at segment `i >> k`, slot `i & (SegmentLength - 1)`:
  two dependent loads.
- **Growth adds a segment.** When the last segment is full, `Add` allocates one more and copies nothing.
  A full segment is never reallocated.
- **The first segment grows like a `List<T>`.** It starts at 4 slots and doubles until it reaches
  `SegmentLength`, so a short list costs what a short `List<T>` costs. Only after that does the second
  segment appear.
- **`Clear` keeps the segments**, as `List<T>.Clear` keeps its array, and the next `Add`s reuse them.
  `TrimExcess` releases them.
- **`GetSegment(i)` hands out a segment as a `ReadOnlySpan<T>`.** Walking segments `0` to `SegmentCount - 1`
  visits every element in order at array speed, and is the way to feed span-based or vectorized code.

An element wider than 32 KB gets a one-element segment, which still stays under the LOH threshold (the
runtime cannot make an array of a value type of 64 KB or more at all). One runtime exception: a 32-bit x86
process allocates every `double` array of 1,000 or more elements on the LOH to align it, so there the full
segments of a `SegmentedList<double>` land on it too, as `List<double>`'s arrays would. The list holds at
most `2^31 - SegmentLength` elements.

### Constructors

```csharp
public SegmentedList()
public SegmentedList(int capacity)
public SegmentedList(IEnumerable<T> collection)
```

- The parameterless constructor allocates nothing until the first `Add`.
- The `capacity` overload reserves room for at least `capacity` elements. Past `SegmentLength` it allocates
  whole segments.
- The `collection` overload appends the elements in enumeration order, as `AddRange` does.

**Throws:** `ArgumentOutOfRangeException` if `capacity` is negative or above the element ceiling;
`ArgumentNullException` if `collection` is `null`.

### Methods and properties

| Member | Cost | Behaviour |
| --- | --- | --- |
| `int Count` | `O(1)` | The number of elements. |
| `int Capacity` | `O(1)` | The slots across the allocated segments. |
| `int SegmentLength` | `O(1)` | Elements in one full segment for this `T`. |
| `int SegmentCount` | `O(1)` | Segments holding elements; `0` for an empty list. Segments retained by `Clear` are not counted. |
| `T this[int index] { get; set; }` | `O(1)` | Get and set by position: two dependent loads. Both throw `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. A set replaces the element in place and does **not** invalidate an active enumerator (see below). |
| `void Add(T item)` | `O(1)` | Appends at the end. Allocates one segment when the last is full, and copies nothing except while the first segment is still growing. |
| `void AddRange(IEnumerable<T> collection)` | `O(m)` | Appends in enumeration order. A `T[]`, an `ArraySegment<T>`, a `List<T>` or another `SegmentedList<T>` is copied a block at a time after one capacity check, and any other `ICollection<T>` is enumerated once into capacity reserved for its `Count`, with its elements published only when that enumeration finishes, so no temporary copy of it is made. Exactly what that enumeration yields is appended, more or fewer than its `Count`, so a collection another thread changed after it was counted loses none of its elements. Adding a list to itself, or a collection that wraps it, appends one copy of its current elements, as on `List<T>`. A counted source that would pass the element ceiling throws `OverflowException` and appends nothing; when its `Count` alone passes the ceiling, nothing is reserved either. Throws `ArgumentNullException` for `null`. |
| `void Insert(int index, T item)` | `O(n - index)` | Inserts at `index`, shifting every later element up a position across segment boundaries. `index == Count` appends. Throws `ArgumentOutOfRangeException` when `index` is negative or greater than `Count`. |
| `void RemoveAt(int index)` | `O(n - index)` | Removes the element at `index`. Removing the last element is `O(1)`. Throws `ArgumentOutOfRangeException` when `index` is negative or not less than `Count`. |
| `bool Remove(T item)` | `O(n)` | Removes the first match under `EqualityComparer<T>.Default`. |
| `int IndexOf(T item)` / `bool Contains(T item)` | `O(n)` | A linear scan, one `Array.IndexOf` per segment, under `EqualityComparer<T>.Default`. |
| `void Clear()` | `O(n)` for references, `O(1)` otherwise | Removes every element and keeps the segments for reuse. Clearing an **already-empty** list is a true no-op and leaves enumerators valid, like the rest of the library. |
| `int EnsureCapacity(int capacity)` | `O(capacity)` | Reserves room and returns the new `Capacity`. Throws `ArgumentOutOfRangeException` when `capacity` is negative or above the element ceiling. |
| `void TrimExcess()` | `O(1)`, or `O(n)` within one segment | Releases the segments past the last one in use, and shrinks a list that fits in one segment to exactly `Count` slots. |
| `ReadOnlySpan<T> GetSegment(int segmentIndex)` | `O(1)` | Segment `segmentIndex`'s elements as a span, valid until the list is next modified. Throws `ArgumentOutOfRangeException` when `segmentIndex` is negative or not less than `SegmentCount`. |
| `T[] ToArray()` | `O(n)` | One `Array.Copy` per segment. |
| `void CopyTo(T[] array, int arrayIndex)` | `O(n)` | Under [the library's `CopyTo` argument contract](#the-copyto-argument-contract). |
| `Enumerator GetEnumerator()` | `O(1)` per step | An allocation-free struct enumerator that walks the segments front to back. |

**What invalidates an enumerator.** Every structural mutation does: `Add`, `AddRange`, `Insert`,
`RemoveAt`, a `Remove` that finds its element, a `Clear` that had something to clear, and an
`EnsureCapacity` or `TrimExcess` that changed the capacity. Assignment through the indexer does **not**,
because it replaces one element in place. That is the rule [`Deque<T>`](#dequet) and
[`BTreeList<T>`](#btreelistt) follow, where `List<T>`'s indexer setter does invalidate. The family rule
also departs from `List<T>` in two quieter places: a `TrimExcess` that releases capacity invalidates here
and not there, and a `Clear` of an empty list invalidates there and not here.

### When not to reach for it

- **If you know the final size, pre-size a `List<T>`.** `new List<T>(n)` allocates once, copies nothing,
  and reads with one load. This type wins only when growth is unavoidable.
- **If the list stays small, use `List<T>`.** Below `SegmentLength` this type is a `List<T>` with an extra
  indirection, and it builds slightly slower (see [Measured](#measured-segmentedlist)).
- **If reads dominate, measure first.** A random read is two dependent loads, and `foreach` through the
  struct enumerator is slower than `List<T>`'s. A hot sequential loop should walk `GetSegment` instead.
- **If you edit the middle, use [`BTreeList<T>`](#btreelistt).** `Insert` and `RemoveAt` here are
  `O(n)`, exactly as on `List<T>`.
- **If you need one contiguous `Span<T>` over everything, use `List<T>`.** There is no
  `CollectionsMarshal.AsSpan` equivalent: the elements are not contiguous by design.

### Thread safety

`SegmentedList<T>` is not thread-safe. Concurrent callers must synchronize externally.

<a id="measured-segmentedlist"></a>

### Measured

The bars were pre-registered in [#586](https://github.com/marius-bughiu/Celerity/issues/586) before the
benchmark ran, against a `List<int>` that is **not** pre-sized. Pre-sizing is the fix when the size is known,
and this type is for when it is not. Five bars clear and one is missed. **These are development-machine
numbers** (Apple M4, .NET 10). CI publishes its own on
[the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=SegmentedList) at each merge to
`main`.

| Build by `Add` | `List<int>` | `SegmentedList<int>` | Ratio | Allocated | Gen-2 per 1,000 builds | Bar |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 1,000 | 878 ns | 1,113 ns | **a 1.27x loss** | 8.4 KB vs 8.5 KB | 0 vs 0 | ≤1.25x loss: **missed** |
| 100,000 | 109 µs | 85 µs | **1.28x** | 1,050 KB vs 525 KB (0.50x) | 200 vs **0** | ≤0.6x allocation: met |
| 1,000,000 | 1,069 µs | 832 µs | **1.28x** | 8,389 KB vs 4,132 KB (0.49x) | 598 vs **0** | ≥1.15x, ≤0.6x, zero gen-2: met |

| Reads | 1,000 | 100,000 | 1,000,000 | Bar |
| --- | ---: | ---: | ---: | --- |
| 10,000 random indexed reads | a 1.39x loss | a 1.23x loss | a 1.24x loss | ≤1.5x loss: met |
| `GetSegment` walk vs a `CollectionsMarshal.AsSpan` scan | 1.01x | 0.99x | 1.00x | within 1.1x: met |
| `foreach` vs `List<int>`'s `foreach` | a 1.51x loss | a 1.51x loss | a 1.52x loss | published, no bar |

**The small-list miss** is what the layout costs below `SegmentLength`. There the type does the same work a
`List<T>` does, plus a separate fill count for the tail segment that every `Add` updates, and it has nothing
to win back. A list that stays small should be a `List<T>`.

**The gen-2 column is the point.** A `List<int>` past about 21,000 elements allocates each new array on the
Large Object Heap, and the measured run paid about 600 full collections for every 1,000 one-million-element
builds. This type's segments all stay in the small-object heap and never trigger one.

**`foreach` was first measured at 5x slower.** The first enumerator called an out-of-line helper on its end
path and passed it the enumerator's address, which kept the JIT from holding the enumerator's fields in
registers, so every element paid a store and reload. Inlining that path and throwing through a static helper
brought it to 1.5x.

### Name clash with TraceEvent

`Microsoft.Diagnostics.Tracing.TraceEvent` ships a public `System.Collections.Generic.SegmentedList<T>` in
its `Microsoft.Diagnostics.FastSerialization.dll`, and BenchmarkDotNet pulls that package in. A project
that references it and imports both namespaces gets a `CS0104` ambiguity. Qualify the name, or alias it:

```csharp
using SegmentedList = Celerity.Collections.SegmentedList<int>;
```

### Usage example

```csharp
using Celerity.Collections;

var log = new SegmentedList<int>();
for (int i = 0; i < 100_000; i++)
    log.Add(i);                          // no element is ever copied once its segment is full

log.AddRange(new[] { 100_000, 100_001 });

Console.WriteLine(log.Count);            // 100002
Console.WriteLine(log.SegmentLength);    // 16384 — 64 KB of ints, under the LOH threshold
Console.WriteLine(log.SegmentCount);     // 7
Console.WriteLine(log[54_321]);          // 54321

// Walk the storage a segment at a time, at array speed.
long sum = 0;
for (int s = 0; s < log.SegmentCount; s++)
    foreach (int x in log.GetSegment(s))
        sum += x;
Console.WriteLine(sum);                  // 5000150001

log.Insert(0, -1);                       // O(n), shifting across every segment
log.RemoveAt(1);                         // removes the 0 that the insert pushed to position 1
Console.WriteLine(log[0]);               // -1
Console.WriteLine(log[1]);               // 1

while (log.Count > 20_000)
    log.RemoveAt(log.Count - 1);         // removing the last element is O(1)
Console.WriteLine(log.Capacity);         // 114688 — emptied segments are kept for reuse
log.TrimExcess();
Console.WriteLine(log.Capacity);         // 32768 — two segments in use, the rest released
```


## PersistentVector&lt;T&gt;

An **immutable indexed sequence** backed by a **32-way bit-partitioned trie** with a tail buffer:
every operation returns a new vector that **shares** all but `O(log32 n)` of the old one's storage,
and both indexing and appending cost at most seven array hops.

```csharp
public sealed class PersistentVector<T> : IReadOnlyList<T>
```

`System.Collections.Immutable` ships two array-shaped sequences and they sit at opposite ends of one
trade with nothing in between:

- `ImmutableArray<T>` is a `T[]` in a struct. Indexing is a single array load, but **every** `Add`
  copies the whole array, so building `n` elements one at a time is `O(n²)`.
- `ImmutableList<T>` is an **AVL tree with one heap node per element**. `Add` is `O(log n)`, but so
  is `this[int]` — a pointer chase per level over nodes scattered across the heap, each carrying a
  balance field and two child references, paid for every element.

`PersistentVector<T>` is the structure that closes that gap: the 32-way bit-partitioned vector trie
(Clojure's `PersistentVector`, Scala's `Vector`), which .NET does not ship in any form. The
documented BCL-beating workload is any sequence that is **built by appending and then read by
index** — an accumulated log or event list handed to readers as a snapshot, a parsed token stream, an
undo history, a versioned document model — where `ImmutableArray<T>` loses on the build and
`ImmutableList<T>` loses on every read.

### How it works

Elements live in **32-element leaf arrays**: one object header per 32 elements, rather than one AVL
node per element. The leaves hang off a trie of 32-slot `object[]` internal nodes, and an element's
index selects the path to its leaf five bits at a time — `(index >> shift) & 31` per level, ending
with `index & 31` inside the leaf.

Depth grows only when the **trie** fills, and the trie holds everything except the up-to-32 elements in
the tail — so the thresholds are a tail block above the round powers of 32, and a formula in `n` alone
gets them wrong. A level is added on the append that produces element **1,057**, then **32,801**, then
**1,048,609**, and so on; a 32,769-element vector is still two levels deep, because 32,768 of its
elements fit the trie and the remainder sits in the tail. A read costs one array load per level plus
the read inside the leaf: two loads at a thousand elements, four at a hundred thousand, and at most
seven for any vector an `int` can index.

The last up-to-32 elements additionally live in a **tail buffer** hanging directly off the root. That
is what makes appending cheap: 31 appends out of 32 copy only the tail — at most 32 elements — and
reuse the whole trie by reference. The thirty-second hands the full tail to the trie as a leaf, which
path-copies the `O(log32 n)` internal nodes from the root down and, when the trie is full at its
current depth, grows a level by re-parenting the old root. `RemoveLast` runs the same boundaries
backwards, promoting the trie's last leaf to be the new tail (by reference — it is immutable, so it
needs no copy) and collapsing a level when that leaves the root with a single child.

Every mutation is **path copying**: the returned vector allocates the nodes along one root-to-leaf
path and points at the receiver's storage for everything else. That is the whole of the structural
sharing, and it is why the receiver is never touched.

Enumeration walks **whole leaf arrays** rather than descending the trie per element. It refreshes its
leaf exactly when the low five bits of the index wrap, which is correct because trie leaves are 32
wide *and* the tail always starts at a multiple of 32. `CopyTo` uses the same walk with an
`Array.Copy` per leaf.

### Constructors

```csharp
public PersistentVector(IEnumerable<T> items)
public static readonly PersistentVector<T> Empty
```

- `Empty` is the empty vector, and is the instance `RemoveLast` returns when the vector holds a
  single element.
- The `items` constructor appends the source through a `Builder`, so no intermediate vector is
  allocated per element. What is allocated is the `n / 32` leaves the result keeps, the internal nodes
  it keeps (about `n / 1024` at the level above the leaves, plus the thinner levels above that), and
  the root-to-leaf path the builder copies on each of its `n / 32` tail pushes — `O(log32 n)` nodes
  *per push*, not `O(log32 n)` in total.

**Throws:**

- `ArgumentNullException` if `items` is `null`.

### Methods and properties

- `int Count` — the number of elements in the vector.
- `bool IsEmpty` — whether the vector holds no elements.
- `T this[int index]` — the element at `index`; throws `ArgumentOutOfRangeException` if out of range.
  There is no setter: `SetItem` returns a new vector instead.
- `PersistentVector<T> Add(T value)` — a vector with `value` appended. `O(1)` while the tail has room
  (31 appends out of 32); `O(log32 n)` on the append that pushes a full tail into the trie.
- `PersistentVector<T> AddRange(IEnumerable<T> items)` — a vector with `items` appended in order,
  through one `Builder` rather than one intermediate vector per element. Returns the receiver
  unchanged when `items` is empty. Throws `ArgumentNullException` if `items` is `null`.
- `PersistentVector<T> SetItem(int index, T value)` — a vector of the same length with the element at
  `index` replaced; throws `ArgumentOutOfRangeException` if out of range.
- `PersistentVector<T> RemoveLast()` — a vector with the last element removed; throws
  `InvalidOperationException` if the vector is empty.
- `void CopyTo(T[] array, int arrayIndex)` — copies every element into `array`, one `Array.Copy` per
  leaf, under [the library's `CopyTo` argument contract](#the-copyto-argument-contract).
- `T[] ToArray()` — a new array of the elements in order.
- `Builder ToBuilder()` — a mutable builder seeded with this vector's elements.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator that refreshes its leaf once per
  32 elements. Nothing can invalidate it, so it carries no version check; once `MoveNext` has returned
  `false` it keeps returning `false`, and `Reset` replays the sequence. `Current` is `default(T)` both
  before the first `MoveNext` and after the last, matching the rest of the collection family and
  `List<T>.Enumerator`'s public `Current`.

#### Builder

```csharp
public sealed class Builder
```

The builder exists to skip the vector-per-element cost of repeated `Add`, and it does that by
**owning its tail buffer and writing into it in place** — 31 appends out of 32 are a single array
store. The thirty-second pushes the tail into the trie exactly as `Add` does and then takes a fresh
buffer, so no array is ever shared between the builder and a vector it has already handed out.

- `Builder()` — a new, empty builder.
- `int Count` — the number of elements the builder holds.
- `T this[int index]` — get **and set** the element at `index`; throws `ArgumentOutOfRangeException`
  if out of range.
- `void Add(T value)` / `void AddRange(IEnumerable<T> items)` — append.
- `PersistentVector<T> ToImmutable()` — a vector holding the builder's current elements. It copies the
  live part of the tail and adopts the trie by reference, so it is `O(32)` and may be called as often
  as you like, including between further appends; a vector it has already returned never sees a later
  change to the builder.

### Two deliberate omissions

**There is no `Clear()`.** Everywhere else in this library `Clear()` means in-place mutation, so the
empty vector is spelled `PersistentVector<T>.Empty` rather than given a method that would read like
the family's mutating one.

**`PersistentVector<T>` does not implement `IImmutableList<T>`.** That interface promises `Insert` and
`RemoveAt` at an arbitrary index, which a vector can only answer in `O(n)`, and shipping them behind an
interface whose other implementation answers them in `O(log n)` would invite exactly the misuse this
type exists to avoid. Appends and updates at the end are what it is for.

### When not to reach for it

**If you never append, use `ImmutableArray<T>`.** It is a bare array, so its indexer is a single load
against this type's two-to-three; measured on the same harness as the figures below, it reads about
**5.7x faster**. `PersistentVector<T>` earns its trie only when the sequence grows.

**If you insert or remove in the middle, use `ImmutableList<T>`.** It does that in `O(log n)`; a
vector cannot do it at all without rebuilding the tail of the sequence. If nobody needs the old
versions, [`BTreeList<T>`](#btreelistt) does the same edits mutably, with no node per element.

### Thread safety

Concurrent readers need no synchronization, for the reason a value needs none: no instance is ever
mutated after its constructor returns, so there is no state for two threads to race over. It shares
that with the library's build-once types — `KdTree`, `SuffixArray`, `SparseTable`, `IntervalTree`,
`RTree` and the rest all document the same guarantee — and differs from them in *how* it gets there:
they are built once and then frozen, so a changed data set means a rebuild, while this one is never
mutated at all and an edit simply produces another vector that the old readers cannot see. That does
not make it a concurrency abstraction — a shared *variable* holding successive vectors still needs the
usual publication rules — it makes each vector a snapshot that can be handed across a thread boundary
without copying or locking. `Builder` is **not** thread-safe; the vectors it produces are.

### Measured

The four bars below were pre-registered in
[#431](https://github.com/marius-bughiu/Celerity/issues/431) *before* implementation, with `Index` and
`Append` named as the ship / no-ship pair. All four clear. The figures are `int` elements at 100,000,
against `ImmutableList<int>`:

| Operation | Bar | Measured |
| --- | --- | --- |
| `Index` — random indexed reads | ≥ 3x | **14.3x** |
| `Append` — build 100,000 elements one at a time | ≥ 3x | **16.3x** |
| `Enumerate` — the whole sequence in order | ≥ 2x | **7.7x** |
| `SetItem` — replace at a random index | ≥ 2x | **2.8x** |

`ImmutableArray<int>` is the second `Add` baseline. It runs in the CI suite as the `AppendAtMost10k`
category — both arms capped at 10,000 elements, because its `Add` copies the whole array and an uncapped
100,000-element build is 5×10⁹ element copies, minutes per invocation. At that length it is **50x**
slower to build than this type, and because its cost per append is `O(n)` the gap widens linearly.

That category is deliberately **not** on the dashboard, for two reasons that are properties of the page
rather than of the measurement: a card is labelled by the class's `ItemCount`, so the 100,000 bucket
would publish a 10,000-element result under a "100,000 items" heading; and the page renders one `vs`
baseline per collection, so the card would read "vs `ImmutableList<int>`" while plotting
`ImmutableArray` data. It is in the joined report instead, which is where the 50x above comes from.

**Retained memory**, measured with `GC.GetTotalMemory(true)` around the build with the source data
allocated beforehand and kept alive throughout, at 100,000 `int` elements:

| | Retained |
| --- | --- |
| `PersistentVector<int>` | 996 KB |
| `ImmutableList<int>` | 9,389 KB — **9.4x** |
| `ImmutableArray<int>` | 391 KB |

Two caveats on those numbers, because both matter more than the headline. First, they are **retained
by the built structure**, not allocated during the build — a `[MemoryDiagnoser]` `Allocated` column
answers the second question and would be the wrong one here. Second, the *absolute* figures are
inflated by the runtime's accounting for many small objects: a control that allocates nothing but the
3,125 `int[32]` leaf arrays measures 978 KB on the same instrument, which is 98% of the vector's whole
footprint. The honest reading is therefore that `PersistentVector<T>`'s overhead **is** its leaf
arrays and nothing else, and that the 9.4x against `ImmutableList<T>` — measured on the same
instrument, byte-identical across three process runs — is the comparison that transfers.

Every ratio above was measured on a development machine. The CI series that is the project's contract
is published to the [benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) and
refreshes on merge to `main`.

### Usage example

```csharp
using Celerity.Collections;

// An append-only event log that readers take snapshots of. Each Add returns a new vector sharing all
// but one root-to-leaf path with the previous one, so publishing a snapshot costs nothing to copy.
PersistentVector<string> log = PersistentVector<string>.Empty;

log = log.Add("started");
log = log.Add("connected");

PersistentVector<string> snapshot = log;   // hand this to a reader on another thread

log = log.Add("closed");                   // the snapshot still has two entries
Console.WriteLine(snapshot.Count);         // 2
Console.WriteLine(log.Count);              // 3

// Indexed reads are at most a handful of array hops, whatever the length.
Console.WriteLine(log[1]);                 // connected

// Replace in place — persistently. The receiver is untouched.
PersistentVector<string> amended = log.SetItem(0, "restarted");
Console.WriteLine(log[0]);                 // started
Console.WriteLine(amended[0]);             // restarted

// Bulk construction goes through the builder, which writes into an owned tail buffer instead of
// allocating a vector per element.
var builder = new PersistentVector<int>.Builder();
for (int i = 0; i < 100_000; i++)
    builder.Add(i);

PersistentVector<int> numbers = builder.ToImmutable();
Console.WriteLine(numbers[99_999]);        // 99999
```



## PersistentHashMap&lt;TKey, TValue, THasher&gt;

An **immutable hash map** backed by a **CHAMP** trie (Compressed Hash-Array Mapped Prefix-tree):
a **single-key edit** returns a new map that **shares** all but one root-to-leaf path of the old
one's storage — while a write that changes nothing hands back the receiver — and a lookup is one
popcount-indexed array read per level over a 32-way trie. (The bulk methods reach as many branches as
their keys do, which is why they run through a `Builder`.)

```csharp
public sealed class PersistentHashMap<TKey, TValue, THasher> : IReadOnlyDictionary<TKey, TValue?>
    where THasher : struct, IHashProvider<TKey>
```

`System.Collections.Immutable.ImmutableDictionary<TKey, TValue>` is the BCL's only immutable map, and
it is an **AVL tree keyed by hash code** — one heap node per entry carrying key, value, hash, two
child references and a height field. Its branching factor is **two**, so:

- **every lookup is a pointer chase per level** — about seventeen node dereferences at 100,000
  entries, each one a likely cache miss, before the key comparison even happens;
- **every `SetItem` path-copies and rebalances that same depth**;
- **every entry costs its own object header**, plus the AVL bookkeeping.

`PersistentHashMap<TKey, TValue, THasher>` is the structure the functional languages reach for
instead: the **CHAMP** trie of Steindorfer and Vinju (OOPSLA 2015). It refines the hash-array mapped
trie of Bagwell that Clojure's `PersistentHashMap` is built on — that one interleaves entries and
sub-nodes in a single array under a single bitmap, and carries a distinct collision-node type — and
it is the layout Scala's `HashMap` adopted in 2.13. A node reads five bits of the
hash, so the branching factor is **32** and 100,000 entries are four levels deep rather than
seventeen.

The documented BCL-beating workload is the one `ImmutableDictionary` is reached for and loses at: a
map **read far more often than it is written, that must still be updatable without copying** — a
configuration or feature-flag snapshot swapped atomically and read on every request, a symbol table
threaded through a compiler pass, an interpreter environment, or any per-version state handed to
readers on another thread.

### How it works

A node carries **two 32-bit occupancy maps** and three flat arrays. `_dataMap` says which of its 32
slots hold an entry inline; `_nodeMap` says which hold a sub-node; a slot in neither is empty. The
arrays are exactly as long as the number of slots of each kind, and the position of a slot's payload
is the **popcount of the occupancy bits below it** — so finding an entry is `PopCount(map & (bit - 1))`
plus one array load, and a node holding `k` entries is three objects rather than `k`.

That two-map split is what makes it CHAMP rather than a plain HAMT. A HAMT node interleaves entries
and sub-nodes in one array and has to test what it found; separating them means a lookup knows from
the bitmaps alone whether the slot holds an entry (compare the key and stop, either way — no other
slot can hold it) or a sub-node (descend), and it means enumeration walks a node's entries
contiguously.

Descent reads the hash five bits at a time — `(hash >>> shift) & 31` — at shifts 0, 5, 10, 15, 20, 25
and 30, the last of which reads only the top two bits. A shift past 32 has consumed the whole hash, so
the node it names is a **collision node**: the one shape in the structure that is not a bitmap node,
holding every entry that shares a full 32-bit hash in one flat list. It needs no marker, because two
keys can only reach one by agreeing on all 32 bits, and the caller's own shift says which shape it is
looking at.

A single-key mutation is **path copying**: the returned map allocates the nodes along one root-to-leaf
path and points at the receiver's storage for everything else. The bulk methods are not bounded by
one path — `SetItems` and `RemoveRange` touch as many branches as their keys reach — which is why
they run through a `Builder` rather than chaining single-key edits. Removal additionally **dissolves** a node
left holding a single entry into its parent, and because that parent may then be a single-entry node
itself, the collapse propagates upward on its own — so a map drained back to two keys is shaped
exactly like the map built from those two keys, not like a skeleton of the map it used to be.

The key `default(TKey)` — `null` for a reference type, `0` for an integer — is held in a **dedicated
slot on the map** rather than in the trie, as in `CelerityDictionary` and the rest of the family, and
is never handed to `THasher`. That is what lets a `null` key work with a hasher that rejects one:
every string hasher in `Celerity.Hashing` throws `ArgumentNullException` on a `null` key, since a
hash of its characters has nothing to read. (`DefaultHasher<T>` is *not* an example — its inner
`EqualityComparer<T>.GetHashCode` returns `0` for a `null` reference rather than throwing.)

### Constructors

```csharp
public PersistentHashMap(IEnumerable<KeyValuePair<TKey, TValue>> source)
public static readonly PersistentHashMap<TKey, TValue, THasher> Empty
```

- `Empty` is the empty map, and is the instance `Remove` returns when it takes the last entry.
- The `source` constructor inserts through a `Builder`, so no intermediate map is allocated per entry
  and no root-to-leaf path is copied per entry either.

**Throws:**

- `ArgumentNullException` if `source` is `null`.
- `ArgumentException` if `source` contains duplicate keys.

### Methods and properties

- `int Count` — the number of entries in the map.
- `bool IsEmpty` — whether the map holds no entries.
- `TValue this[TKey key]` — the value stored under `key`; throws `KeyNotFoundException` if absent.
  There is no setter: `SetItem` returns a new map instead.
- `KeyCollection Keys` / `ValueCollection Values` — allocation-free struct views over the keys and
  values, each with a `Count` and a struct enumerator.
- `bool ContainsKey(TKey key)` — whether the key is present.
- `bool ContainsValue(TValue? value)` — whether any entry holds the value, compared with
  `EqualityComparer<TValue>.Default`. `O(n)`: the trie is indexed by key, and nothing about a value
  says where it lives.
- `bool TryGetValue(TKey key, out TValue? value)` — lookup without throwing. One popcount and one array
  load per level: four levels at 100,000 entries and never more than eight. The exception is a key
  whose **whole 32-bit hash** is shared, which lands in a collision node scanned linearly and not
  bounded at 32 entries — a property of the hasher, not of the map.
- `PersistentHashMap<...> Add(TKey key, TValue value)` — a map with the entry added; throws
  `ArgumentException` if the key is already present. This matches `Dictionary<,>.Add` and is
  deliberately stricter than `ImmutableDictionary<,>.Add`, which tolerates a duplicate key whose value
  is equal to the one already stored.
- `PersistentHashMap<...> SetItem(TKey key, TValue value)` — a map with the entry inserted or
  overwritten. Returns **the receiver** when the key already maps to an equal value. Copying is
  confined to the root-to-leaf path: at most eight nodes, seven of them holding at most 32 entries
  each; the eighth is the optional collision node, which is unbounded, so overwriting a key that
  shares its whole hash with `k` others rebuilds an array of `k + 1`.
- `PersistentHashMap<...> SetItems(IEnumerable<KeyValuePair<TKey, TValue>> items)` — the same for many
  entries, through one `Builder`; later entries win over earlier ones. Returns the receiver when
  nothing changed. Throws `ArgumentNullException` if `items` is `null`.
- `PersistentHashMap<...> Remove(TKey key)` — a map without that key. Returns **the receiver** when the
  key was absent, and `Empty` when it was the last entry.
- `PersistentHashMap<...> RemoveRange(IEnumerable<TKey> keys)` — the same for many keys, ignoring those
  that are absent. Returns the receiver when none was present. Throws `ArgumentNullException` if
  `keys` is `null`.
- `Builder ToBuilder()` — a mutable builder seeded with this map's entries.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator. Nothing can invalidate it, so it
  carries no version check; once `MoveNext` has returned `false` it keeps returning `false`, and
  `Reset` replays the sequence. The out-of-band `default(TKey)` entry is yielded first; the order
  beyond that is unspecified and may change across versions.

The descent stack the enumerator walks is held **inline in the struct** — the trie is at most eight
levels deep, which is a structural bound rather than a guess — which is what makes enumeration
allocation-free.

#### Builder

```csharp
public sealed class Builder
```

The builder exists to skip the map-per-entry cost of repeated `SetItem`, and it does that by
**stamping every node it creates with an ownership token** and writing such a node in place rather
than copying it. The saving is the **ancestors**, and it is amortized rather than fixed: the first
write down a path the builder does not yet own still forks every node on that path — cloning the
payload arrays, so no owned node ever shares one with a map already handed out — and every write
after that reuses them in place. The node the entry actually lands in is rebuilt either way, since
an insert resizes both its key and its value array. What the token removes is the fresh node per
level from the root down, not the payload copy itself.

`ToImmutable()` takes a **new** token, which makes every node the builder has handed out read-only
again in one assignment. That is why the builder stays usable afterwards and why no map it has
produced can be changed behind a caller's back.

- `Builder()` — a new, empty builder.
- `int Count` — the number of entries the builder holds.
- `TValue this[TKey key]` — get **and set**; the setter inserts when the key is absent. The getter
  throws `KeyNotFoundException` if absent.
- `bool ContainsKey(TKey key)` / `bool TryGetValue(TKey key, out TValue? value)` — the read surface.
- `void Add(TKey key, TValue value)` — insert; throws `ArgumentException` if the key is present.
- `bool Remove(TKey key)` — remove, reporting whether the key was there.
- `PersistentHashMap<...> ToImmutable()` — a map holding the builder's current entries. It adopts the
  trie by reference, so it is `O(1)` and may be called as often as you like, including between further
  writes; a map it has already returned never sees a later change to the builder.

### Two deliberate omissions

**There is no `Clear()`.** Everywhere else in this library `Clear()` means in-place mutation, so the
empty map is spelled `PersistentHashMap<TKey, TValue, THasher>.Empty` rather than given a method that
would read like the family's mutating one. This is the same call `PersistentVector<T>` made.

**It does not implement `IImmutableDictionary<TKey, TValue>`.** Two of that interface's members
contradict decisions taken above it. It requires a `Clear()` returning an empty instance, and
`Clear()` is the name this library reserves for in-place mutation — which is why the empty map is
spelled `Empty`. And its `Add` returns the receiver when the key is already present with an *equal*
value, throwing only on a conflicting one; this type's `Add` throws on any duplicate, matching
`Dictionary<,>.Add`. Implementing the interface would mean shipping those semantics under names this
type already gives different ones, which is worse than not implementing it. (`Contains(KeyValuePair)`
and `TryGetKey` would also have to be added; neither is contentious, only unused.) It implements
`IReadOnlyDictionary<TKey, TValue?>`, which asks for nothing it does not already do.

### When not to reach for it

**If the map never changes after it is built, use `FrozenDictionary<,>`, `FrozenCelerityDictionary` or
`Dictionary<,>`.** A frozen table or a `Dictionary<,>` answers a lookup in about one probe; this
type pays a few array hops for the ability to produce an edited copy cheaply. It earns the trie only
when the map is written to as well as read.

**If nobody holds an old version, use a mutable dictionary.** Structural sharing buys nothing when
there is nothing to share with, and every write here allocates a root-to-leaf path where
`CelerityDictionary` writes one slot.

**If you need ordered iteration or range queries, use `PersistentSortedMap`** — or `BTreeDictionary`
when nobody holds an old version. A hash trie's enumeration order is unspecified.

### Thread safety

Concurrent readers need no synchronization, for the reason a value needs none: no published map is
ever mutated after its constructor returns, so there is no state for two threads to race over. It
shares that with `PersistentVector<T>` and the library's build-once types, and differs from the
mutable dictionaries in the same way: an edit produces another map rather than changing this one. That
does not make it a concurrency abstraction — a shared *variable* holding successive maps still needs
the usual publication rules — it makes each map a snapshot that can be handed across a thread boundary
without copying or locking. `Builder` is **not** thread-safe; the maps it produces are.

The guarantee is about the map's **own** state, and it carries the same callback caveat as
[`IntervalTree<TKey, TValue, TComparer>`](#intervaltreetkey-tvalue-tcomparer) and
[`SparseTable<T, TMonoid>`](#sparsetablet-tmonoid): **every lookup calls `THasher`, and then
`EqualityComparer<TKey>.Default.Equals`**, and `ContainsValue` calls
`EqualityComparer<TValue>.Default.Equals` on the stored values — so a hasher, a key, or a value whose
own `Equals` / `GetHashCode` is not thread-safe makes concurrent reads unsafe however immutable the
map is. Every hasher in `Celerity.Hashing` is a stateless struct and ordinary keys and values compare
without side effects, so the usual case is safe; a stateful one you write yourself is yours to reason
about.

### Measured

`int` keys and `string` values, against `ImmutableDictionary<int, string>`. The type's case rests on
`Lookup` — it is the operation the documented workload is dominated by, and the one
`ImmutableDictionary`'s branching factor of two costs the most:

| Operation | 1,000 entries | 100,000 entries |
| --- | --- | --- |
| `Lookup` — `TryGetValue` at random keys | **8.3x** | **10.6x** |
| `Insert` — build the whole map one entry at a time | **2.0x** | **2.1x** |
| `Update` — `SetItem` over an existing key | **3.2x** | **2.3x** |
| `Enumerate` — every entry | **4.3x** | **2.7x** |

`Update` **allocates about 9% more** than `ImmutableDictionary` does at 100,000 entries even while
running 2.3x faster, and that is worth stating rather than burying: a path copy here rebuilds four
nodes of up to 32 slots, where an AVL path copy rebuilds seventeen nodes of three fields. The bytes
come out close; the node count, and therefore the time, does not.

The `Update` arms write a **distinct value per step**. Probes are drawn with replacement, and both
structures return the receiver unchanged when `SetItem` writes a value equal to the one already
stored — so a constant value would turn nine calls in ten at 1,000 entries into an equality check
rather than a path copy, and the figure would be measuring the wrong thing in both arms.

<a id="persistenthashmap-measured"></a>

**Retained memory**, measured with `GC.GetTotalMemory(true)` around the build with the source data
allocated beforehand and kept alive throughout, at 100,000 `int` → `string` entries (one shared string
instance, so the values themselves are charged to neither):

| | Retained |
| --- | --- |
| `PersistentHashMap<int, string, ...>` | 10,090 KB |
| `ImmutableDictionary<int, string>` | 12,518 KB — **1.24x** |
| `Dictionary<int, string>` (mutable, presized) | 2,971 KB |

That margin is the **smallest** figure on this page, and the reason is structural on both sides.
`ImmutableDictionary` pays an object header per entry; this type pays three array headers per node,
and at 100,000 random hashes the trie's bottom level averages about three entries a node — so the
per-node overhead is amortized over few entries and most of the saving is given back. The mutable
`Dictionary<,>` row is there to size the whole thing honestly: persistence is not free, and it costs
about **3.4x** what a plain hash table does. **The reason to reach for this type is the read**, not
the footprint.

Every ratio above was measured on a development machine. The CI series that is the project's contract
is published to the [benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) and
refreshes on merge to `main`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A feature-flag snapshot: read on every request, rewritten occasionally, and handed to readers on
// other threads without a lock. Each SetItem returns a new map sharing all but one root-to-leaf path
// with the previous one.
PersistentHashMap<string, bool, StringXxHash3Hasher> flags =
    PersistentHashMap<string, bool, StringXxHash3Hasher>.Empty
        .Add("new-checkout", false)
        .Add("dark-mode", true);

PersistentHashMap<string, bool, StringXxHash3Hasher> snapshot = flags;  // hand to another thread

flags = flags.SetItem("new-checkout", true);   // the snapshot still reads false
Console.WriteLine(snapshot["new-checkout"]);   // False
Console.WriteLine(flags["new-checkout"]);      // True

// A no-op write hands back the receiver rather than an equal copy.
Console.WriteLine(ReferenceEquals(flags, flags.SetItem("dark-mode", true)));  // True

// Removal returns a map without the key, and the receiver is untouched.
PersistentHashMap<string, bool, StringXxHash3Hasher> trimmed = flags.Remove("dark-mode");
Console.WriteLine(flags.ContainsKey("dark-mode"));     // True
Console.WriteLine(trimmed.ContainsKey("dark-mode"));   // False

// Bulk construction goes through the builder, which writes nodes it owns in place instead of
// allocating a map per entry.
var builder = new PersistentHashMap<int, string, Int32WangNaiveHasher>.Builder();
for (int i = 0; i < 100_000; i++)
    builder.Add(i, i.ToString());

PersistentHashMap<int, string, Int32WangNaiveHasher> numbers = builder.ToImmutable();
Console.WriteLine(numbers[99_999]);            // 99999
```


## PersistentHashSet&lt;T, THasher&gt;

An **immutable hash set** backed by the same **CHAMP** trie as
[`PersistentHashMap<TKey, TValue, THasher>`](#persistenthashmaptkey-tvalue-thasher), with the value
array taken out: a **single-element edit** returns a new set that **shares** all but one root-to-leaf
path of the old one's storage — while an edit that changes nothing hands back the receiver — and a
membership test is one popcount-indexed array read per level over a 32-way trie. (The set-algebra
methods reach as many branches as their operands do, which is why they run through a `Builder`.)

```csharp
public sealed class PersistentHashSet<T, THasher> : IReadOnlySet<T>
    where THasher : struct, IHashProvider<T>
```

`System.Collections.Immutable.ImmutableHashSet<T>` is the BCL's only immutable hash set, and it is an
**AVL tree keyed by hash code** — one heap node per distinct hash carrying the hash, a bucket, two
child references and a height field. Its branching factor is **two**, so a membership test is a
pointer chase per level (about seventeen at 100,000 elements) and every `Add` or `Remove` path-copies
and rebalances that same depth. This type is the map's 32-way trie: 100,000 elements are four levels
deep, elements sit inline in one flat array per node, and a node holding `k` elements is three
objects — the node, its element array and its child array — rather than `k`.

The documented BCL-beating workload is the one `ImmutableHashSet` is reached for and loses at: a set
**tested far more often than it is written, that must still be updatable without copying** — an
allow- or deny-list swapped atomically and consulted on every request, the visited set threaded
through a backtracking search, the set of names in scope in a compiler pass, or any per-version
membership state handed to readers on another thread.

### How it works

Everything [`PersistentHashMap`'s "How it works"](#persistenthashmaptkey-tvalue-thasher) describes
applies unchanged — the two occupancy maps and popcount-indexed slots, the five-bits-per-level
descent, the collision node below a full 32-bit match, path copying, and removal **dissolving** a
node left holding one element into its parent so the trie stays canonical. The one difference is the
payload: a node carries an element array where the map carries a key array and a parallel value
array.

The element `default(T)` — `null` for a reference type, `0` for an integer — is a **flag on the set**
rather than an entry in the trie, as in `CeleritySet` and the rest of the family, and is never handed
to `THasher`. That is what lets a `null` element work with a hasher that rejects one: every string
hasher in `Celerity.Hashing` throws `ArgumentNullException` on a `null` key.

### Constructors

```csharp
public PersistentHashSet(IEnumerable<T> source)
public static readonly PersistentHashSet<T, THasher> Empty
```

- `Empty` is the empty set, and is the instance `Remove` returns when it takes the last element.
- The `source` constructor inserts through a `Builder`. **Duplicates are ignored**, as `HashSet<T>`'s
  sequence constructor ignores them — unlike `PersistentHashMap`'s, which rejects a duplicate key,
  because a duplicate element carries no conflicting value to lose.

**Throws:** `ArgumentNullException` if `source` is `null`.

### Methods and properties

- `int Count` — the number of elements in the set.
- `bool IsEmpty` — whether the set holds no elements.
- `bool Contains(T item)` — membership. One popcount and one array load per level: four levels at
  100,000 elements and never more than eight. The exception is an element whose **whole 32-bit hash**
  is shared, which lands in a collision node scanned linearly — a property of the hasher, not of the
  set.
- `bool TryGetValue(T equalValue, out T actualValue)` — the **stored** element equal to
  `equalValue`, for canonicalizing an equal-but-distinct reference. On a miss `actualValue` is
  `equalValue` itself — what `ImmutableHashSet<T>.TryGetValue` does, and not what
  `HashSet<T>.TryGetValue` does (it writes `default`). Handing back the argument keeps a non-nullable
  `T` non-null on both paths; the return value is what says whether the element was found.
- `PersistentHashSet<...> Add(T item)` — a set with the element added. Returns **the receiver** when
  the element is already present, as `ImmutableHashSet<T>.Add` does. Copying is confined to the
  root-to-leaf path: at most eight nodes, seven of them holding at most 32 elements each; the eighth
  is the optional collision node, which is unbounded.
- `PersistentHashSet<...> Remove(T item)` — a set without the element. Returns **the receiver** when
  it was absent, and `Empty` when it was the last element.
- `PersistentHashSet<...> Union(IEnumerable<T> other)` — every element of both. Returns the receiver
  when `other` adds nothing.
- `PersistentHashSet<...> Except(IEnumerable<T> other)` — the elements not in `other`. Returns the
  receiver when none of `other` was present.
- `PersistentHashSet<...> Intersect(IEnumerable<T> other)` — the elements also in `other`. Built up
  from the members of `other` this set contains rather than by removing the rest from a copy, so a
  small intersection of a large set costs a small set's allocation; the **stored** instances are the
  ones kept. Returns the receiver when every element is in `other`.
- `PersistentHashSet<...> SymmetricExcept(IEnumerable<T> other)` — the elements in exactly one of the
  two. A duplicate in `other` toggles once, as in `HashSet<T>.SymmetricExceptWith`. Returns the
  receiver when `other` is empty.
- `IsSubsetOf` / `IsProperSubsetOf` / `IsSupersetOf` / `IsProperSupersetOf` / `Overlaps` /
  `SetEquals` — the `IReadOnlySet<T>` queries, with `HashSet<T>` semantics: duplicates in `other` are
  ignored. `IsSupersetOf` and `Overlaps` stream `other` against `Contains` and may stop early;
  `IsSubsetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`, and `SetEquals` materialize its distinct
  elements once into a `HashSet<T>` using `EqualityComparer<T>.Default`, unless a fast path answers
  first. All six answer same-instance inputs without enumeration; `IsSubsetOf` and `Overlaps`
  also return immediately when the receiver is empty. Streaming does not copy `other`, but obtaining
  its enumerator can still allocate.
- `Builder ToBuilder()` — a mutable builder seeded with this set's elements.
- `Enumerator GetEnumerator()` — an allocation-free struct enumerator over an inline descent stack.
  Nothing can invalidate it; once `MoveNext` has returned `false` it keeps returning `false`, and
  `Reset` replays the sequence. The out-of-band `default(T)` element is yielded first; the order
  beyond that is unspecified.

Every set-algebra method throws `ArgumentNullException` if `other` is `null`, and passing the set
itself as `other` is answered without enumerating it.

#### Builder

```csharp
public sealed class Builder
```

The same ownership-token builder as `PersistentHashMap.Builder`: nodes it creates carry its token and
are written in place, the first write down a path it does not yet own forks that path (cloning the
payload arrays), and `ToImmutable()` takes a fresh token so every node it has handed out becomes
read-only again.

- `Builder()` — a new, empty builder.
- `int Count` — the number of elements the builder holds.
- `bool Contains(T item)` — membership.
- `bool Add(T item)` — add, reporting whether the element was new.
- `bool Remove(T item)` — remove, reporting whether the element was there.
- `PersistentHashSet<...> ToImmutable()` — a set holding the builder's current elements, in `O(1)`;
  the builder stays usable and a set it has already returned never sees a later change.

### Two deliberate omissions

**There is no `Clear()`** and **it does not implement `IImmutableSet<T>`**, for the reason
`PersistentHashMap` and `PersistentVector<T>` give: `Clear()` is the name this library reserves for
in-place mutation, and `IImmutableSet<T>` requires one returning an empty instance. The empty set is
spelled `PersistentHashSet<T, THasher>.Empty`. It implements `IReadOnlySet<T>`, which asks for
nothing it does not already do.

### When not to reach for it

**If the set never changes after it is built, use `FrozenSet<T>`, `FrozenCeleritySet` (for strings) or
`HashSet<T>`.** A frozen table answers membership in about one probe; this type pays a few array hops
for the ability to produce an edited copy cheaply.

**If nobody holds an old version, use a mutable set.** Structural sharing buys nothing when there is
nothing to share with, and every edit here allocates a root-to-leaf path where `CeleritySet` writes
one slot.

**If you need ordered iteration or range queries, use
[`PersistentSortedSet`](#persistentsortedsett-tcomparer)** — or `BTreeSet` when nobody holds an old
version. A hash trie's enumeration order is unspecified.

### Thread safety

Concurrent readers need no synchronization: no published set is ever mutated after its constructor
returns. It shares that with `PersistentHashMap` and `PersistentVector<T>`, and with the same caveat
— **every membership test calls `THasher` and then `EqualityComparer<T>.Default.Equals`**, so a hasher
or an element whose own `Equals` / `GetHashCode` is not thread-safe makes concurrent reads unsafe
however immutable the set is. A shared *variable* holding successive sets still needs the usual
publication rules. `Builder` is **not** thread-safe; the sets it produces are.

### Measured

<a id="persistenthashset-measured"></a>

`int` elements against `ImmutableHashSet<int>`. `Contains` is the ship / no-ship figure, and was
pre-registered in [#446](https://github.com/marius-bughiu/Celerity/issues/446) at ≥3x, with `Add`
at ≥1.5x:

| Operation | 1,000 elements | 100,000 elements |
| --- | --- | --- |
| `Contains` — half the probes present, half absent | **6.1x** | **5.2x** |
| `Insert` — build the whole set one `Add` at a time | **2.4x** | **2.4x** |
| `Remove` — take out 500 / 10,000 elements one at a time | **2.5x** | **2.1x** |
| `Enumerate` — every element | **5.0x** | **3.5x** |

`Remove` **allocates about 16% more** than `ImmutableHashSet` at 100,000 elements while running 2.1x
faster, for the reason the map's `SetItem` does: a path copy here rebuilds four nodes of up to 32
slots where an AVL path copy rebuilds seventeen small ones, so the bytes come out close and the node
count does not. `Insert`'s allocation is a wash at 100,000 (about 1% less) and 19% less at 1,000.

**Retained memory**, measured with `GC.GetTotalMemory(true)` around the build with the source array
allocated beforehand and kept alive throughout, at 100,000 `int` elements:

| | Retained |
| --- | --- |
| `PersistentHashSet<int, ...>` | 6,429 KB |
| `ImmutableHashSet<int>` | 10,962 KB — **1.71x** |
| `HashSet<int>` (mutable) | 1,706 KB |

That is a wider margin than the map's 1.24x, as expected from dropping one array header per node, and
still the weakest figure on this page. The `HashSet<int>` row sizes persistence honestly: it costs
about **3.8x** what a plain hash set does. `ImmutableHashSet` and `HashSet` reproduced to the byte
across three runs; this type's two later runs agreed to within 48 bytes and the first read about 1%
lower. At 1,000 elements the same measurement was dominated by noise and is not quoted.

Every figure above is a local short-job run on a development machine. The CI series that is the
project's contract is published to the
[benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) and refreshes on merge to
`main`.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// A deny-list consulted on every request and edited occasionally, handed to request threads without a
// lock. Each Add returns a new set sharing all but one root-to-leaf path with the previous one.
PersistentHashSet<string, StringXxHash3Hasher> blocked =
    PersistentHashSet<string, StringXxHash3Hasher>.Empty
        .Add("203.0.113.7")
        .Add("198.51.100.23");

PersistentHashSet<string, StringXxHash3Hasher> snapshot = blocked;  // hand to another thread

blocked = blocked.Add("192.0.2.99");               // the snapshot is untouched
Console.WriteLine(snapshot.Contains("192.0.2.99")); // False
Console.WriteLine(blocked.Contains("192.0.2.99"));  // True

// An edit that changes nothing hands back the receiver rather than an equal copy.
Console.WriteLine(ReferenceEquals(blocked, blocked.Add("203.0.113.7")));  // True

// Set algebra returns a new set and leaves both operands alone.
PersistentHashSet<string, StringXxHash3Hasher> expired = blocked.Except(["198.51.100.23"]);
Console.WriteLine(expired.Count);                   // 2
Console.WriteLine(blocked.IsSupersetOf(expired));   // True

// Bulk construction goes through the builder, which writes nodes it owns in place.
var builder = new PersistentHashSet<int, Int32WangNaiveHasher>.Builder();
for (int i = 0; i < 100_000; i++)
    builder.Add(i);

PersistentHashSet<int, Int32WangNaiveHasher> numbers = builder.ToImmutable();
Console.WriteLine(numbers.Contains(99_999));        // True
```


## PersistentSortedMap&lt;TKey, TValue, TComparer&gt;

An **immutable sorted map** backed by a **persistent B+ tree**: a **single-key edit** returns a new
map that **shares** all but one root-to-leaf path of the old one's storage (plus a neighbour per
level on a removal that rebalances) — while a write that changes nothing hands back the receiver —
and the ordered queries the BCL's immutable sorted
dictionary does not have (`Min`, `Max`, lower and upper bound, floor and predecessor, range
enumeration) each cost one `O(log n)` descent. The sorted sibling of
[`PersistentHashMap`](#persistenthashmaptkey-tvalue-thasher), and the immutable sibling of
[`BTreeDictionary`](#btreedictionarytkey-tvalue-tcomparer).

```csharp
public sealed class PersistentSortedMap<TKey, TValue, TComparer> : IReadOnlyDictionary<TKey, TValue?>
    where TComparer : struct, IComparer<TKey>
```

`System.Collections.Immutable.ImmutableSortedDictionary<TKey, TValue>` is the BCL's only immutable
sorted map, and it has two problems:

- **It is an AVL tree with one heap node per entry.** Its branching factor is two, so a lookup is a
  pointer chase per level — about seventeen at 100,000 entries — and every comparison is an
  interface call through the `IComparer<TKey>` it holds.
- **It answers only exact questions.** There is no `Min` / `Max`, no floor or ceiling, and no range
  enumeration, so on it "the first key at or after *x*" — or "the value as of time *t*" — is an `O(n)`
  scan from the start. The BCL's `O(log n)` route is a different type: an `ImmutableSortedSet<T>` of the
  pairs ordered by key alone, where `IndexOf` returns the complement of the next larger element's index
  for a miss and the indexer reads it, two descents of an AVL tree. It has no range view either, and
  changing a value there is a remove and an add.

`PersistentSortedMap<TKey, TValue, TComparer>` is a **B+ tree of fan-out 32**. Every entry lives in a
leaf of up to 32 entries held in two flat arrays; a branch holds up to 32 children and the separator
keys between them. 100,000 entries are four levels deep rather than seventeen, a level costs one
binary search over a contiguous key array, and in-order enumeration walks leaf arrays rather than a
node per entry. `TComparer` is a struct type argument, as in `BTreeDictionary`, so the comparison is
inlined rather than dispatched.

The documented BCL-beating workload is the one `PersistentHashMap` serves, when the reader also needs
**order**: a sorted snapshot read far more often than it is written, that must still be updatable
without copying, and that is queried by **position in the order** as well as by key — a versioned
order book or price ladder, a time-indexed state answering "the value as of *t*" with `TryGetFloor`,
a route or range table swapped atomically, or a sorted symbol table threaded through a compiler pass.

### How it works

A leaf holds keys and values in `[0, Count)` of two arrays. A branch holds `Count` children and the
`Count - 1` separators between them; separator *i* is a lower bound on every key under child *i + 1*
and orders after every key under child *i*, so a descent picks the child by counting the separators
at or below the key. Every node except the root holds between **16 and 32** entries or children, so
the tree is at most eight levels deep for any count an `int` can hold — the structural bound the
enumerator's inline path is sized from.

A single-key mutation is **path copying**. An insert that overflows a leaf to 33 entries splits it
into 16 and 17 and inserts the new separator into the parent, which may split in turn; a root that
splits gains a level. A removal that drops a node below 16 **borrows** from a neighbour, sharing the
pair's entries out evenly, or **merges** with it when the two fit in one node; a root branch left
with one child is dropped. Each copied node gets exact-length arrays, and a copy whose separators did
not change — overwriting a value, or replacing one child — **shares** the old node's key array,
since nothing ever writes through a node a published map can reach. A rebalancing removal copies the
neighbour too, so it copies up to two nodes per level it reaches.

There is **no out-of-band `default(TKey)` slot**, unlike the hashed persistent types. A comparer
orders `null` and `0` like any other key, so they are stored inline: `Comparer<TKey>.Default` puts
`null` before every non-`null` key, and a value-type `default(TKey)` sorts wherever the comparer puts
it, exactly as in `BTreeDictionary`.

**The comparer is `default(TComparer)`.** Every map — `Empty` included — orders by the default value
of `TComparer`, because the type shares one static empty map and every node operation is static. A
comparer must carry its configuration in its *type* rather than in fields, as `DefaultComparer<T>`
does. Unlike `BTreeDictionary`, there is no constructor taking a comparer instance.

### Constructors

```csharp
public PersistentSortedMap(IEnumerable<KeyValuePair<TKey, TValue>> source)
public static readonly PersistentSortedMap<TKey, TValue, TComparer> Empty
```

- `Empty` is the empty map, and is the instance `Remove` returns when it takes the last entry.
- The `source` constructor inserts through a `Builder`, so no intermediate map is allocated per entry
  and no root-to-leaf path is copied per entry either. The source does not need to be sorted.

**Throws:**

- `ArgumentNullException` if `source` is `null`.
- `ArgumentException` if `source` contains duplicate keys.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `bool IsEmpty { get; }` | The number of entries, and whether there are none. |
| `TValue this[TKey key] { get; }` | The value stored under `key`; throws `KeyNotFoundException` if absent. There is no setter: `SetItem` returns a new map instead. |
| `KeyCollection Keys { get; }` / `ValueCollection Values { get; }` | Allocation-free struct views in ascending key order, each with a `Count`. |
| `bool ContainsKey(TKey key)` / `bool TryGetValue(TKey key, out TValue? value)` | `O(log n)`: one binary search per level, four levels at 100,000 entries and never more than eight. |
| `bool ContainsValue(TValue? value)` | `O(n)` scan with `EqualityComparer<TValue>.Default` — the tree is ordered by key. |
| `KeyValuePair<TKey, TValue?> Min { get; }` / `Max { get; }` | First / last entry in key order, `O(log n)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out ...)` / `TryGetMax(out ...)` | The non-throwing forms. |
| `bool TryGetLowerBound(TKey key, out ...)` | First entry with a key **≥** `key` (`lower_bound`, the ceiling); an exact match is its own lower bound. |
| `bool TryGetUpperBound(TKey key, out ...)` | First entry with a key **>** `key` (`upper_bound`). |
| `bool TryGetFloor(TKey key, out ...)` | Last entry with a key **≤** `key` — the "value as of *t*" query. |
| `bool TryGetPredecessor(TKey key, out ...)` | Last entry with a key **<** `key`. |
| `RangeEnumerable EnumerateRange(TKey fromInclusive, TKey toExclusive)` | The entries of `[fromInclusive, toExclusive)`, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `PersistentSortedMap<...> Add(TKey key, TValue value)` | A map with the entry added; throws `ArgumentException` if the key is present — matching `Dictionary<,>.Add`, and stricter than `ImmutableSortedDictionary<,>.Add`, which tolerates a duplicate with an equal value. |
| `PersistentSortedMap<...> SetItem(TKey key, TValue value)` | A map with the entry inserted or overwritten; returns **the receiver** when the key already maps to an equal value. |
| `PersistentSortedMap<...> SetItems(IEnumerable<KeyValuePair<TKey, TValue>> items)` | The same for many entries, through one `Builder`; later entries win. Returns the receiver when nothing changed. |
| `PersistentSortedMap<...> Remove(TKey key)` | A map without the key; returns **the receiver** when it was absent and `Empty` when it was the last entry. |
| `PersistentSortedMap<...> RemoveRange(IEnumerable<TKey> keys)` | The same for many keys, ignoring absent ones; returns the receiver when none was present. |
| `Builder ToBuilder()` | A mutable builder seeded with this map's entries. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in ascending key order. Nothing can invalidate it, so it has no version check; `Reset` replays the sequence. The root-to-leaf path is held inline in the struct. |

#### Builder

```csharp
public sealed class Builder
```

The builder works as `PersistentHashMap`'s does: it **stamps every node it creates with an ownership
token** and edits such a node in place rather than copying it. A write that reaches a node shared
with a published map copies it once — into arrays one slot past full, so the node can take the next
insert in place — and owns the copy from then on. `ToImmutable()` takes a **new** token, which makes
every node the builder has handed out read-only again in one assignment; it is `O(1)`.

- `Builder()` — a new, empty builder.
- `int Count` — the number of entries the builder holds.
- `TValue this[TKey key]` — get **and set**; the setter inserts when the key is absent.
- `bool ContainsKey(TKey key)` / `bool TryGetValue(TKey key, out TValue? value)` — the read surface.
- `void Add(TKey key, TValue value)` — insert; throws `ArgumentException` if the key is present.
- `bool Remove(TKey key)` — remove, reporting whether the key was there.
- `PersistentSortedMap<...> ToImmutable()` — a map holding the builder's current entries.

### Two deliberate omissions

Both mirror `PersistentHashMap`. **There is no `Clear()`**: everywhere else in this library
`Clear()` means in-place mutation, so the empty map is spelled `Empty`. And it **does not implement
`IImmutableDictionary<TKey, TValue>`**, whose `Clear()` and duplicate-tolerant `Add` contradict those
decisions. It implements `IReadOnlyDictionary<TKey, TValue?>`.

### When not to reach for it

**If nobody holds an old version, use `BTreeDictionary`.** Structural sharing buys nothing when there
is nothing to share with: the mutable B-tree writes into one node where this allocates a path.

**If the map never needs order, use `PersistentHashMap`.** A hash trie looks a key up with a popcount
per level instead of a binary search per level.

**If the map never changes after it is built, a sorted array is hard to beat.** `Array.BinarySearch`
over a sorted key array answers lookups and bounds with no tree at all.

### Thread safety

Concurrent readers need no synchronization: no published map is ever mutated after it is returned.
A shared *variable* holding successive maps still needs the usual publication rules, and the
guarantee covers the map's own state only — every lookup calls `TComparer`, and `ContainsValue`
calls `EqualityComparer<TValue>.Default`, so a comparer, key or value whose comparison is not
thread-safe makes concurrent reads unsafe however immutable the map is. `Builder` is **not**
thread-safe; the maps it produces are.

### Measured

`int` keys and `string` values, against `ImmutableSortedDictionary<int, string>`, as speedups (BCL
time ÷ this type's time; below 1x is a loss):

| Operation | 1,000 entries | 100,000 entries |
| --- | --- | --- |
| `LowerBound` — `TryGetLowerBound` at random keys, against `ImmutableSortedSet` `IndexOf` + indexer over the pairs | **1.38x** | **3.07x** |
| `Enumerate` — every entry in order | **2.3x** | **3.9x** |
| `Insert` — build the whole map one entry at a time | 1.13x | **1.85x** |
| `Update` — `SetItem` over an existing key | 1.10x | **1.48x** |
| `Lookup` — `TryGetValue` at random keys | ⚠️ **0.71x** (1.40x slower) | **1.29x** |

**The type's case rests on the ordered queries**, which `ImmutableSortedDictionary` does not have at
all: code that holds one can only scan it in key order, `O(n)` a seek. The `LowerBound` row measures
the BCL's best answer instead, the key-ordered `ImmutableSortedSet` of the pairs, so it compares one
`O(log n)` descent with two; against the scan the ratio would only measure *n*. The timings for the queries both types share are mixed, and the issue's pre-registered bars
were missed at 1,000 entries for all three of them: **a lookup there is 1.40x slower**, because a
1,000-entry AVL tree is about ten levels deep and fits in cache, where its ten comparisons beat three
binary searches over 32-wide nodes. At 100,000 entries the AVL tree's pointer chase costs more and
the B+ tree wins every shared operation.

**Writes allocate more**: 1.36x the BCL's bytes when building at 1,000 entries, and 1.23x on
`Update` at 100,000, while running faster. A path copy here rebuilds about four nodes of up to 32
slots, where an AVL path copy rebuilds about seventeen nodes of a few fields: fewer objects, more
bytes.

Every ratio above was measured on a development machine (Apple Silicon, .NET 10). The CI series that
is the project's contract is published to the
[benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=PersistentSortedMap)
and refreshes on merge to `main`.

### Usage example

```csharp
using Celerity.Collections;

// A price ladder: bids keyed by price, republished to readers on every change.
PersistentSortedMap<decimal, int, DefaultComparer<decimal>> bids =
    PersistentSortedMap<decimal, int, DefaultComparer<decimal>>.Empty
        .Add(99.50m, 300)
        .Add(99.75m, 120)
        .Add(100.00m, 40);

PersistentSortedMap<decimal, int, DefaultComparer<decimal>> snapshot = bids; // hand to a reader
bids = bids.SetItem(99.60m, 75);                    // snapshot is untouched

Console.WriteLine(bids.Max.Key);                    // 100.00 — best bid
bids.TryGetLowerBound(99.55m, out var atOrAbove);   // 99.60 — first level at or above
bids.TryGetFloor(99.70m, out var atOrBelow);        // 99.60 — last level at or below

foreach (KeyValuePair<decimal, int> level in bids.EnumerateRange(99.50m, 100.00m))
    Console.WriteLine($"{level.Key}: {level.Value}");  // 99.50, 99.60, 99.75 in ascending order

Console.WriteLine(snapshot.ContainsKey(99.60m));    // False

// A version history: the value as of any point in time is a floor query.
var history = new PersistentSortedMap<long, string, DefaultComparer<long>>.Builder();
history.Add(1_000, "v1");
history.Add(2_000, "v2");
history.Add(3_000, "v3");

PersistentSortedMap<long, string, DefaultComparer<long>> versions = history.ToImmutable();
versions.TryGetFloor(2_500, out var asOf);          // (2000, "v2")
```


## PersistentSortedSet&lt;T, TComparer&gt;

An **immutable sorted set** backed by a **persistent B+ tree**: a **single-element edit** returns a
new set that **shares** all but one root-to-leaf path of the old one's storage (plus a neighbour per
level on a removal that rebalances) — while an edit that changes nothing hands back the receiver —
and the ordered queries (`Min`, `Max`, lower and upper bound, floor and predecessor) each cost
`O(log n)`, with range enumeration in `O(log n + k)`. The set half of
[`PersistentSortedMap`](#persistentsortedmaptkey-tvalue-tcomparer), the sorted sibling of
[`PersistentHashSet`](#persistenthashsett-thasher), and the immutable sibling of
[`BTreeSet`](#btreesett-tcomparer).

```csharp
public sealed class PersistentSortedSet<T, TComparer> : IReadOnlySet<T>
    where TComparer : struct, IComparer<T>
```

`System.Collections.Immutable.ImmutableSortedSet<T>` is the BCL's only immutable sorted set. It is an
**AVL tree with one heap node per element**, each carrying the element, two children, a height and a
subtree count. Its branching factor is two, so a membership test is a pointer chase per level — about
seventeen at 100,000 elements — and every comparison is an interface call through the `IComparer<T>`
it holds. It has `Min` and `Max`, but no floor, ceiling or range view: "the first element at or after
*x*" is an `IndexOf` binary search followed by an indexer descent, and a range is that seek followed
by one more descent per element.

`PersistentSortedSet<T, TComparer>` is `PersistentSortedMap`'s tree with the value array taken out:
every element lives in a leaf of up to 32 held in one flat array, and a branch holds up to 32 children
and the separators between them. 100,000 elements are four levels deep rather than seventeen, a level
costs one binary search over a contiguous array, and in-order enumeration — of the whole set or of a
range — walks leaf arrays rather than a node per element. `TComparer` is a struct type argument, as in
`BTreeSet`, so the comparison is inlined rather than dispatched.

The documented BCL-beating workload is the one `PersistentHashSet` serves, when the reader also needs
**order**: a sorted snapshot read far more often than it is written, that must still be updatable
without copying, and that is queried by **position in the order** as well as by membership — a free-id
or free-slot pool handed to readers as a version, a set of active timestamps or sequence numbers asked
"the next one after *t*", a sorted allow-list or symbol set threaded through a compiler pass, or the
visited frontier of a search that backtracks.

### How it works

The tree is `PersistentSortedMap`'s, node for node: every node except the root holds between **16 and
32** elements or children, so the tree is at most eight levels deep for any count an `int` can hold;
an insert that overflows a leaf splits it into 16 and 17, a removal that drops a node below 16
borrows from or merges with a neighbour, and a single-element edit **path-copies** its root-to-leaf
path (plus a neighbour per level on a removal that rebalances) into exact-length arrays while sharing
every other node.

**Equality is the comparer's.** Two elements `TComparer` orders equal are the same element — under a
case-insensitive order, `"a"` and `"A"` are one — and the whole surface answers that way, the
set-algebra methods included, as `SortedSet<T>` does. The four queries that need the *distinct*
elements of the other operand (`SetEquals`, `IsSubsetOf`, `IsProperSubsetOf`, `IsProperSupersetOf`)
collapse it under `TComparer` rather than into a `HashSet<T>`, exactly as `BTreeSet` and `RankedSet`
do.

There is **no out-of-band `default(T)` slot**, unlike `PersistentHashSet`. A comparer orders `null`
and `0` like any other element, so they are stored inline: `Comparer<T>.Default` puts `null` before
every non-`null` element.

**The comparer is `default(TComparer)`.** Every set — `Empty` included — orders by the default value
of `TComparer`, because the type shares one static empty set and every node operation is static. A
comparer must carry its configuration in its *type* rather than in fields, as `DefaultComparer<T>`
does; there is no constructor taking a comparer instance.

### Constructors

```csharp
public PersistentSortedSet(IEnumerable<T> source)
public static readonly PersistentSortedSet<T, TComparer> Empty
```

- `Empty` is the empty set, and is the instance `Remove` returns when it takes the last element.
- The `source` constructor inserts through a `Builder`, so no intermediate set is allocated per
  element. The source does not need to be sorted, and duplicates — under `TComparer` — are ignored
  rather than rejected, as `SortedSet<T>`'s sequence constructor does; the first occurrence in the
  source is the one kept.

**Throws:** `ArgumentNullException` if `source` is `null`.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `bool IsEmpty { get; }` | The number of elements, and whether there are none. |
| `bool Contains(T item)` | `O(log n)`: one binary search per level, four levels at 100,000 elements and never more than eight. |
| `bool TryGetValue(T equalValue, out T actualValue)` | The **stored** instance equal to `equalValue` — the original casing under a case-insensitive order, say. On a miss `actualValue` is the argument itself, as `ImmutableSortedSet<T>.TryGetValue` hands it back. |
| `T Min { get; }` / `T Max { get; }` | Smallest / largest element, `O(log n)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out T)` / `TryGetMax(out T)` | The non-throwing forms. |
| `bool TryGetLowerBound(T item, out T)` | First element **≥** `item` (`lower_bound`, the ceiling); an equal element is its own lower bound. |
| `bool TryGetUpperBound(T item, out T)` | First element **>** `item` (`upper_bound`, the successor). |
| `bool TryGetFloor(T item, out T)` | Last element **≤** `item`. |
| `bool TryGetPredecessor(T item, out T)` | Last element **<** `item`. |
| `RangeEnumerable EnumerateRange(T fromInclusive, T toExclusive)` | The elements of `[fromInclusive, toExclusive)`, ascending, in `O(log n + k)`, allocation-free. Throws `ArgumentException` when the bounds are inverted. |
| `PersistentSortedSet<...> Add(T item)` | A set with the element added; returns **the receiver** when an equal element is present, keeping the stored instance — as `ImmutableSortedSet<T>.Add` does. |
| `PersistentSortedSet<...> Remove(T item)` | A set without the element; returns **the receiver** when it was absent and `Empty` when it was the last element. |
| `PersistentSortedSet<...> Union(IEnumerable<T> other)` | Every element of either side, through one `Builder`; returns the receiver when `other` added nothing. |
| `PersistentSortedSet<...> Except(IEnumerable<T> other)` | This set without `other`'s elements; returns the receiver when none was present. |
| `PersistentSortedSet<...> Intersect(IEnumerable<T> other)` | Only the elements also in `other`, built up from the matches so intersecting a large set with a small `other` costs a small set's allocation; `other` is copied and sorted first. Keeps the **stored** instances, not `other`'s equal ones; returns the receiver when every element survives. |
| `PersistentSortedSet<...> SymmetricExcept(IEnumerable<T> other)` | The elements in exactly one side. `other` is collapsed under `TComparer` first, so equal elements toggle once, not once per occurrence. Returns the receiver when `other` is empty. |
| `SetEquals` / `IsSubsetOf` / `IsProperSubsetOf` / `IsSupersetOf` / `IsProperSupersetOf` / `Overlaps` | The `IReadOnlySet<T>` queries, under the comparer's equality. `IsSupersetOf` and `Overlaps` stream `other` and may stop early; the other four sort and collapse it once. `SetEquals`, `IsSubsetOf` and `IsProperSubsetOf` then merge it against this set's ascending order, and `IsProperSupersetOf` calls `Contains` once per distinct element. |
| `Builder ToBuilder()` | A mutable builder seeded with this set's elements. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in ascending order. Nothing can invalidate it, so it has no version check; the root-to-leaf path is held inline in the struct. |

#### Builder

```csharp
public sealed class Builder
```

The builder works as `PersistentSortedMap`'s does: it stamps every node it creates with an ownership
token and edits such a node in place, copying a node shared with a published set once and owning the
copy from then on. `ToImmutable()` takes a new token, which makes every node it has handed out
read-only again; the builder stays usable afterwards.

- `Builder()` — a new, empty builder.
- `int Count` — the number of elements the builder holds.
- `bool Contains(T item)` — membership.
- `bool Add(T item)` — add, reporting whether the element was new.
- `bool Remove(T item)` — remove, reporting whether the element was there.
- `PersistentSortedSet<...> ToImmutable()` — a set holding the builder's current elements.

### Three deliberate omissions

**There is no `Clear()`**: everywhere else in this library `Clear()` means in-place mutation, so the
empty set is spelled `Empty`. It **does not implement `IImmutableSet<T>`**, whose `Clear()`
contradicts that; it implements `IReadOnlySet<T>`. And there is **no positional access** — no indexer
and no `IndexOf` — because the tree keeps no subtree counts, which is what keeps an edit's copy to one
array per level. For rank and select over a sorted set use [`RankedSet`](#rankedsett-tcomparer)
(mutable) or `ImmutableSortedSet<T>`, whose AVL nodes carry the count.

### When not to reach for it

**If nobody holds an old version, use `BTreeSet`.** Structural sharing buys nothing when there is
nothing to share with: the mutable B-tree writes into one node where this allocates a path.

**If the set never needs order, use `PersistentHashSet`.** A hash trie tests membership with a
popcount per level instead of a binary search per level.

**If the set never changes after it is built, use [`FrozenSortedSet`](#frozensortedsett) for
integer elements in their natural order** — a static, read-only layout with no path copying at all.
For other element types or comparers, a sorted array searched with `Array.BinarySearch` and the
same comparer answers lookups and bounds with no tree at all.

**A removed element can stay referenced.** A branch separator is a copy of the first element of the
subtree to its right, and a removal that does not rebalance leaves the separator in place, so the new
set can keep a removed element alive (never returning it) until a later removal makes one of the two
leaves either side of that separator borrow from or merge with the other. A split never replaces a
separator, so a set that only grows afterwards keeps the element referenced. `PersistentSortedMap`'s
keys behave the same way; it matters only for elements that pin large object graphs.

### Thread safety

Concurrent readers need no synchronization: no published set is ever mutated after it is returned. A
shared *variable* holding successive sets still needs the usual publication rules, and the guarantee
covers the set's own state only — every lookup calls `TComparer`, so a comparer or element whose
comparison is not thread-safe makes concurrent reads unsafe however immutable the set is. `Builder`
is **not** thread-safe; the sets it produces are.

### Measured

`int` elements, against `ImmutableSortedSet<int>`, as speedups (BCL time ÷ this type's time; below 1x
is a loss):

| Operation | 1,000 elements | 100,000 elements |
| --- | --- | --- |
| `Enumerate` — every element in order | **2.7x** | **4.1x** |
| `Insert` — build the whole set one element at a time | **1.75x** | **2.5x** |
| `LowerBound` — `TryGetLowerBound` at random probes, against `IndexOf` + indexer | **1.67x** | **2.15x** |
| `Remove` — take out half the set (at most 10,000) one element at a time | **1.35x** | **1.76x** |
| `Contains` — random probes, about half of them misses | 1.04x (a wash) | **1.37x** |

Unlike `PersistentSortedMap`, no shared operation loses at 1,000 elements, but the reads are not the
same workload: the map's one loss there, `Lookup`, probes only present keys, where about half the
`Contains` probes here miss. **Removal allocates more**, though — 1.19x the BCL's bytes at 1,000
elements and 1.11x at 100,000 — for the reason the map's writes do: at 100,000 elements a path copy
here rebuilds about four arrays of up to 32 slots where an AVL path copy rebuilds about seventeen
small nodes. Inserting allocates about the same (0.91x and 1.01x).

Every ratio above was measured on a development machine (Apple Silicon, .NET 10). The CI series that
is the project's contract is published to the
[benchmark dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=PersistentSortedSet)
and refreshes on merge to `main`.

### Usage example

```csharp
using Celerity.Collections;

// A pool of free slot ids, handed to readers as a version and edited by one writer.
PersistentSortedSet<int, DefaultComparer<int>> free =
    new PersistentSortedSet<int, DefaultComparer<int>>(new[] { 7, 3, 12, 5 });

PersistentSortedSet<int, DefaultComparer<int>> snapshot = free; // hand to a reader
free = free.Remove(free.Min);                       // claim the lowest id; snapshot still has 3

Console.WriteLine(free.Min);                        // 5
free.TryGetLowerBound(6, out int next);             // 7 — the first free id at or after 6
free.TryGetFloor(11, out int below);                // 7 — the last free id at or below 11

foreach (int id in free.EnumerateRange(5, 12))
    Console.WriteLine(id);                          // 5, 7 in ascending order

Console.WriteLine(snapshot.Contains(3));            // True
Console.WriteLine(free.Union(new[] { 3 }).Count);   // 4 — the receiver is untouched

// Bulk construction goes through the builder, which writes nodes it owns in place.
var builder = new PersistentSortedSet<long, DefaultComparer<long>>.Builder();
for (long t = 0; t < 100_000; t += 10)
    builder.Add(t);

PersistentSortedSet<long, DefaultComparer<long>> timestamps = builder.ToImmutable();
timestamps.TryGetUpperBound(12_345, out long after); // 12350 — the next timestamp after t
```


## DisjointSet&lt;T&gt;

A **disjoint-set** (union-find) over arbitrary elements. It partitions the elements it holds into non-overlapping sets and answers *"are these two in the same set?"* (`Connected`) and *"merge these two sets"* (`Union`) in near-constant amortized time. Implements `IReadOnlyCollection<T>`.

```csharp
public sealed class DisjointSet<T> : IReadOnlyCollection<T>
    where T : notnull
```

The element type must be non-null; equality uses `EqualityComparer<T>.Default`.

The BCL ships no union-find structure. The idiomatic substitutes are both super-linear for a run of merges: keeping a `Dictionary<T, HashSet<T>>` from element to its group and copying the smaller group into the larger on every union is `O(n)` per merge (`O(n²)` to build one component from `n` singletons), and rebuilding a graph to run a BFS/DFS per connectivity query is `O(V + E)` *every* query. `DisjointSet<T>` is the near-`O(1)` structure they approximate.

### How it works

Each set is a forest of parent pointers packed into dense `int[]` arrays (an element→slot map turns arbitrary keys into dense indices). Two classic optimizations keep the trees flat:

- **Union by size** — the smaller tree is hung under the larger tree's root, so heights grow slowly.
- **Path halving** — every `Find` points each node it walks at its grandparent, flattening the path it just traversed.

Together these give `Union`, `Find`, and `Connected` an `O(α(n))` amortized cost, where `α` is the inverse-Ackermann function and is `≤ 4` for any practical `n` — effectively `O(1)`.

### The documented BCL-beating workload

Any **incremental connectivity / connected-components** pass — a stream of `Union` operations interleaved with `Connected` queries: union of equivalence classes, Kruskal's minimum spanning tree, clustering, image segmentation, cycle detection in an undirected graph. `DisjointSet<T>` runs the whole stream in near-linear total time where the `Dictionary`-of-`HashSet` merge approach is quadratic. See the [union-find benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=DisjointSet) on the dashboard.

### Constructors

```csharp
public DisjointSet()
public DisjointSet(int capacity)
public DisjointSet(IEnumerable<T> elements)
```

- The parameterless constructor starts empty with a small default capacity.
- The `capacity` overload pre-sizes the backing storage to hold at least `capacity` elements before the first growth.
- The `IEnumerable<T>` overload seeds each distinct element as its own singleton set, in enumeration order; duplicates after the first are ignored.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentNullException` if `elements` is `null` (enumerable overload).

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of elements. |
| `int SetCount` | Number of disjoint sets (connected components). Starts equal to `Count` and drops by one on every effective `Union`. |
| `int Capacity` | Elements the backing storage can hold before it must grow. |
| `bool Add(T element)` | Adds `element` as a new singleton. Returns `false` if already present. |
| `bool Contains(T element)` | Whether `element` is present. |
| `bool Union(T a, T b)` | Merges the sets containing `a` and `b`, **auto-adding either if absent** (so it doubles as the edge-insertion primitive). Returns `true` if they were in different sets and are now merged; `false` if already together. |
| `T Find(T element)` | The representative element of `element`'s set. Two elements are in the same set iff their representatives are equal. Throws `KeyNotFoundException` if absent. |
| `bool TryFind(T element, out T representative)` | Non-throwing `Find`. |
| `bool Connected(T a, T b)` | Whether `a` and `b` are in the same set. A **pure query** — unlike `Union` it never adds a missing element, returning `false` if either is absent. |
| `int ComponentSize(T element)` | Number of elements in `element`'s set (`≥ 1`). Throws `KeyNotFoundException` if absent. |
| `IReadOnlyList<IReadOnlyList<T>> GetComponents()` | A snapshot of the current partition as grouped element lists (`Count == SetCount`). `O(n)`. |
| `void Clear()` | Removes all elements. |
| `Enumerator GetEnumerator()` | A struct enumerator over the elements in insertion order. |

The representative returned by `Find` is stable only between mutations — a later `Union` may change which element represents a set. `Connected` / `Find` compress internal paths but do not count as structural changes, so they do not invalidate an in-flight enumerator; `Add`, an effective `Union`, and `Clear` do.

### Choosing it

Reach for `DisjointSet<T>` when you are tracking connectivity or equivalence classes that only ever **grow by merging** — you union pairs and ask whether two elements are connected, or how many distinct groups remain. It does not support splitting a set back apart (no `un-union`), and it is not an `ISet<T>`: if you want element membership with add/remove/set-algebra, use `CeleritySet` or the BCL `HashSet<T>` instead.

### Usage example

```csharp
using Celerity.Collections;

// Detect a cycle while adding undirected edges (union-find cycle detection).
var uf = new DisjointSet<string>();
(string, string)[] edges =
{
    ("a", "b"), ("b", "c"), ("d", "e"), ("c", "a") // the last edge closes a cycle a-b-c-a
};

foreach (var (u, v) in edges)
{
    if (uf.Connected(u, v))
        Console.WriteLine($"Edge {u}-{v} closes a cycle");
    else
        uf.Union(u, v);
}

Console.WriteLine($"{uf.SetCount} connected component(s)");   // 2: {a,b,c} and {d,e}

// Enumerate the components.
foreach (var component in uf.GetComponents())
    Console.WriteLine(string.Join(", ", component));
```

## IndexedPriorityQueue&lt;TElement, TPriority, THasher&gt;

An **addressable (indexed) priority queue**: a binary min-heap that maps each element to its position in the heap, so — unlike the BCL `PriorityQueue<TElement, TPriority>` — it can **change a queued element's priority** (`Update` / decrease-key / increase-key) and **remove an arbitrary element** (`Remove`) in `O(log n)`, and answer `Contains` / `TryGetPriority` in `O(1)`. Implements `IReadOnlyCollection<KeyValuePair<TElement, TPriority>>`.

```csharp
public sealed class IndexedPriorityQueue<TElement, TPriority, THasher>
    : IReadOnlyCollection<KeyValuePair<TElement, TPriority>>
    where THasher : struct, IHashProvider<TElement>
```

Each element is a **key**: it appears in the queue at most once, and equality uses `EqualityComparer<TElement>.Default` through the supplied `THasher`. The `THasher` is a struct implementing `IHashProvider<TElement>`, so the element hashing behind the index devirtualizes and inlines.

The BCL `PriorityQueue<TElement, TPriority>` is a plain binary heap with no handle to an element already inside it: it exposes neither a priority update nor an arbitrary remove. The idiomatic workaround is **lazy deletion** — re-enqueue the element with its new priority and skip stale copies when they surface at the top — which lets the heap grow to `O(operations)` rather than `O(distinct elements)` and still cannot answer *"what is this element's current priority?"*. `IndexedPriorityQueue` keeps the heap at exactly the live elements.

### How it works

Two parallel arrays hold the heap (`_elements[i]` / `_priorities[i]`, a 0-based binary heap: node `i`'s children are `2i+1` and `2i+2`). Beside them, an **element→heap-slot index** — a dogfooded `CelerityDictionary<TElement, int, THasher>` — records where each element currently sits. Every sift/swap updates the index in lockstep, so `Update` and `Remove` locate their element in `O(1)` and then restore the heap invariant in `O(log n)` by sifting the affected slot up or down. Because the index is a `CelerityDictionary`, the out-of-band `default(TElement)` / `null` element is handled for free, exactly as in the rest of the family.

It is a **min-heap** by default (`Comparer<TPriority>.Default`): `Peek` and `Dequeue` return the element with the smallest priority. Pass a custom `IComparer<TPriority>` to invert the order (a max-heap) or to order by any other key.

### The documented BCL-beating workload

The **priority-relaxation loop** at the heart of Dijkstra's shortest paths, Prim's minimum spanning tree, A\*, and discrete-event simulation: seed the frontier, then repeatedly `Update` (decrease-key) an element's priority and `Dequeue` the current minimum. The addressable heap keeps its size at `O(distinct elements)` and updates a priority in `O(log n)`, where the lazy-deletion substitute over a BCL `PriorityQueue` grows the heap by one entry per relaxation and pays to skip the stale ones. It pairs with [`DisjointSet<T>`](#disjointsett) (union-find / Kruskal's MST) to cover the graph-algorithm primitives the BCL omits. See the [priority-queue benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=IndexedPriorityQueue) on the dashboard.

### Constructors

```csharp
public IndexedPriorityQueue()
public IndexedPriorityQueue(int capacity)
public IndexedPriorityQueue(IComparer<TPriority>? comparer)
public IndexedPriorityQueue(int capacity, IComparer<TPriority>? comparer)
public IndexedPriorityQueue(IEnumerable<KeyValuePair<TElement, TPriority>> items)
public IndexedPriorityQueue(IEnumerable<KeyValuePair<TElement, TPriority>> items, IComparer<TPriority>? comparer)
```

- The `capacity` overloads pre-size the backing storage to hold at least `capacity` elements before the first growth.
- A `null` `comparer` means `Comparer<TPriority>.Default` (a min-heap). Invert it for a max-heap.
- The `IEnumerable` overloads seed the queue with element/priority pairs; a **duplicate element keeps its last-seen priority** (the seeding is an upsert, matching `EnqueueOrUpdate`).

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentNullException` if `items` is `null` (enumerable overloads).

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of elements currently in the queue. |
| `int Capacity` | Elements the backing storage can hold before it must grow. |
| `IComparer<TPriority> Comparer` | The comparer used to order priorities. |
| `void Enqueue(TElement element, TPriority priority)` | Adds `element`. Throws `ArgumentException` if it is already present. |
| `bool TryEnqueue(TElement element, TPriority priority)` | Adds `element`; returns `false` (queue unchanged) if it is already present. |
| `bool EnqueueOrUpdate(TElement element, TPriority priority)` | Adds `element` if absent (returns `true`) or changes its priority if present (returns `false`). |
| `TElement Peek()` | The minimum-priority element. Throws `InvalidOperationException` if empty. |
| `bool TryPeek(out TElement element, out TPriority priority)` | Non-throwing `Peek`. |
| `TElement Dequeue()` | Removes and returns the minimum-priority element. Throws `InvalidOperationException` if empty. |
| `bool TryDequeue(out TElement element, out TPriority priority)` | Non-throwing `Dequeue`. |
| `bool Contains(TElement element)` | Whether `element` is present. `O(1)`. |
| `TPriority GetPriority(TElement element)` | `element`'s current priority. Throws `KeyNotFoundException` if absent. `O(1)`. |
| `bool TryGetPriority(TElement element, out TPriority priority)` | Non-throwing `GetPriority`. |
| `void Update(TElement element, TPriority priority)` | Changes `element`'s priority (decrease- or increase-key) and restores its position. Throws `KeyNotFoundException` if absent. `O(log n)`. |
| `bool TryUpdate(TElement element, TPriority priority)` | Non-throwing `Update`. |
| `bool Remove(TElement element)` | Removes `element` wherever it sits in the heap. Returns `false` if absent. `O(log n)`. |
| `bool Remove(TElement element, out TPriority priority)` | `Remove` that also returns the removed element's priority. |
| `void Clear()` | Removes all elements. The backing storage is retained. |
| `int EnsureCapacity(int capacity)` | Grows the backing storage to hold at least `capacity` elements; returns the resulting capacity. |
| `void TrimExcess()` | Shrinks the backing storage to fit the current count. |
| `Enumerator GetEnumerator()` | A struct enumerator over the element/priority pairs in **heap order** (not priority order). |

Enumeration yields the pairs in heap-array order, which is **not** priority order. To visit elements by priority, `Dequeue` them (which empties the queue) or copy the pairs out and sort them. A pure read (`Peek`, `Contains`, `TryGetPriority`) does not invalidate an in-flight enumerator; every mutation (`Enqueue`, `Dequeue`, `Update`, `Remove`, `Clear`, and a capacity change that reallocates) does.

### Choosing it

Reach for `IndexedPriorityQueue` when you need a priority queue whose elements' priorities **change while they are queued**, or where you must **remove or look up a specific element** by value — the shortest-path / MST / A\* relaxation loop, an event scheduler that can cancel or reschedule a pending event, or any "best-so-far" frontier. If you only ever `Enqueue` and `Dequeue` and never touch an element already inside, the BCL `PriorityQueue<TElement, TPriority>` is simpler and allows duplicate elements; `IndexedPriorityQueue` trades that for the addressable operations and the one-element-per-key constraint. This type is not thread-safe; concurrent callers must synchronize externally.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

// Dijkstra's shortest paths over a tiny weighted graph, using decrease-key.
var dist = new IndexedPriorityQueue<int, int, Int32WangHasher>();
foreach (int v in new[] { 0, 1, 2, 3, 4 })
    dist.Enqueue(v, v == 0 ? 0 : int.MaxValue); // source at 0, everything else at infinity

// adjacency: node -> (neighbour, weight)
var graph = new Dictionary<int, (int to, int w)[]>
{
    [0] = new[] { (1, 4), (2, 1) },
    [1] = new[] { (3, 1) },
    [2] = new[] { (1, 2), (3, 5) },
    [3] = new[] { (4, 3) },
    [4] = Array.Empty<(int, int)>(),
};

var final = new Dictionary<int, int>();
while (dist.TryDequeue(out int u, out int du))
{
    final[u] = du;
    if (du == int.MaxValue) continue; // unreachable
    foreach (var (to, w) in graph[u])
    {
        // relax the edge: decrease-key if we found a shorter path
        if (dist.TryGetPriority(to, out int old) && du + w < old)
            dist.Update(to, du + w);
    }
}

Console.WriteLine(string.Join(", ", final.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}")));
// 0:0, 1:3, 2:1, 3:4, 4:7
```

## MinMaxHeap&lt;TElement, TPriority, TComparer&gt;

A **double-ended priority queue**: a min-max heap that hands out both its **minimum** and its **maximum**. `PeekMin` / `PeekMax` are `O(1)`, and `Enqueue` / `DequeueMin` / `DequeueMax` are `O(log n)`, all from one flat array with no object per entry. The BCL `PriorityQueue<TElement, TPriority>` serves only its minimum. Implements `IReadOnlyCollection<(TElement Element, TPriority Priority)>`.

```csharp
public class MinMaxHeap<TElement, TPriority, TComparer>
    : IReadOnlyCollection<(TElement Element, TPriority Priority)>
    where TComparer : struct, IComparer<TPriority>

public class MinMaxHeap<TElement, TPriority>
    : MinMaxHeap<TElement, TPriority, DefaultComparer<TPriority>>
```

Elements are **payload, not keys**. The same element may be queued any number of times, and so may the same priority. The heap never hashes or compares an element. `TComparer` is a struct, so the JIT inlines the comparisons on the sift paths, the same arrangement as [`BTreeSet`](#btreesett-tcomparer) and `RankedSet`. The two-parameter alias closes over `DefaultComparer<TPriority>` for the natural order.

### How it works

This is the min-max heap of Atkinson, Sack, Santoro and Strothotte (1986): an implicit binary heap whose levels alternate between **min levels** (the root's level, and every second level below it) and **max levels**. An entry on a min level is no greater than anything beneath it, and an entry on a max level is no smaller. So the minimum is the root and the maximum is the larger of the root's two children.

- **`Enqueue`** places the new leaf by comparing it with its parent, which sits on the opposite kind of level. That settles which ordering it belongs to, and it then climbs that ordering's chain of grandparents.
- **`DequeueMin` / `DequeueMax`** move the last leaf into the vacated slot and trickle it down through grandchildren. When all four grandchildren exist, the extreme is among them alone, because a child on the opposite level already bounds its own children. So most steps cost three comparisons rather than five.
- **The source constructor** builds bottom-up in `O(n)` (Floyd's construction carries over to this layout) rather than by `n` insertions.

Both sifts move a hole rather than swapping entries.

### The documented BCL-beating workload

A **bounded priority buffer that is served from one end and evicted from the other**:

- a work queue with a memory cap, which dequeues the most urgent item and, when full, drops the least urgent;
- a fixed-width beam or branch-and-bound frontier;
- a "best K so far" that is consumed while it fills.

`EnqueueDequeueMax` performs the admission step, offering the newcomer and keeping the better of it and the incumbent maximum, in one sift. Without this type, the usual BCL substitute is `SortedSet<T>` (`SortedList<,>` also reaches both ends, but inserts in `O(n)`). That is a red-black tree with a heap node per entry, and it **rejects duplicates**, so repeating priorities have to be packed into the key with a tie-breaking sequence number, e.g. `SortedSet<(TPriority, long Seq)>`. The other workaround is two one-ended heaps kept in step by lazy deletion, which doubles the memory and needs a tombstone probe per pop.

Measured against `SortedSet<(int Priority, int Seq)>` with `int` priorities drawn from `[0, ItemCount)`, so they repeat (Apple M-series, .NET 10, default BenchmarkDotNet job). The CI series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=MinMaxHeap) is the contract:

| Workload | n | `SortedSet` | `MinMaxHeap` | Speed-up | Allocated |
|---|---|---|---|---|---|
| Double-ended drain: fill, then alternate `DequeueMin` / `DequeueMax` | 1,000 | 64.0 µs | 24.8 µs | **2.58x** | 48 KB → 8 KB |
| | 100,000 | 26.3 ms | 10.1 ms | **2.60x** | 4.8 MB → 0.8 MB |
| Bounded queue: a tenth of `n` capacity, serve the minimum every second step, evict the maximum when full | 1,000 | 37.9 µs | 12.9 µs | **2.94x** | 43 KB → 0.9 KB |
| | 100,000 | 12.9 ms | 5.3 ms | **2.45x** | 4.4 MB → 80 KB |

Both pre-registered bars from [#524](https://github.com/marius-bughiu/Celerity/issues/524) (at least 2x on each workload at 100,000) clear. The heap's allocation in those rows is its one pre-sized array, which a `SortedSet` cannot have.

**Where it loses:** a queue served from one end only. Being double-ended costs comparisons, and the BCL `PriorityQueue` is a 4-ary heap tuned for exactly that case. Filling and then draining with `DequeueMin` alone measures **1.30x slower** than `PriorityQueue<int, int>` at 1,000 entries and **1.07x slower** at 100,000. If you never need the maximum, use the BCL type.

### Constructors

```csharp
public MinMaxHeap()
public MinMaxHeap(int capacity)
public MinMaxHeap(TComparer comparer)
public MinMaxHeap(int capacity, TComparer comparer)
public MinMaxHeap(IEnumerable<(TElement Element, TPriority Priority)> items)
public MinMaxHeap(IEnumerable<(TElement Element, TPriority Priority)> items, TComparer comparer)
```

- The `capacity` overloads size the backing array to exactly `capacity` entries before the first growth.
- The overloads without a `comparer` use `default(TComparer)`. The two-parameter alias has the `()`, `(int capacity)` and `(items)` forms only.
- The `items` overloads keep every pair, duplicates included, and build the heap in `O(n)`.

**Throws:**

- `ArgumentOutOfRangeException` if `capacity < 0`.
- `ArgumentNullException` if `items` is `null`.

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of entries in the heap. |
| `int Capacity` | Entries the backing array can hold before it must grow. |
| `TComparer Comparer` | The comparer that orders priorities. |
| `void Enqueue(TElement element, TPriority priority)` | Adds an entry. `O(log n)`. |
| `TElement PeekMin()` / `TElement PeekMax()` | The minimum- / maximum-priority element. `O(1)`. Throws `InvalidOperationException` if empty. |
| `bool TryPeekMin(out TElement, out TPriority)` / `bool TryPeekMax(out TElement, out TPriority)` | Non-throwing peeks. |
| `TElement DequeueMin()` / `TElement DequeueMax()` | Removes and returns the minimum- / maximum-priority element. `O(log n)`. Throws `InvalidOperationException` if empty. |
| `bool TryDequeueMin(out TElement, out TPriority)` / `bool TryDequeueMax(out TElement, out TPriority)` | Non-throwing dequeues. |
| `TElement EnqueueDequeueMin(TElement element, TPriority priority)` | Adds the entry, then removes and returns the minimum, in one sift. This is the BCL `PriorityQueue.EnqueueDequeue` with the same tie rule: when the heap is empty, or `priority` is no greater than the minimum, it returns `element` and leaves the heap unchanged. |
| `TElement EnqueueDequeueMax(TElement element, TPriority priority)` | The max-end mirror: when the heap is empty, or `priority` is no smaller than the maximum, it returns `element` and leaves the heap unchanged. Otherwise it evicts and returns the maximum. |
| `void Clear()` | Removes every entry. The backing array is retained. |
| `int EnsureCapacity(int capacity)` | Grows the backing array to hold at least `capacity` entries, and returns the resulting capacity. |
| `void TrimExcess()` | Shrinks the backing array to the current count. |
| `Enumerator GetEnumerator()` | A struct enumerator over the entries in **heap order**. |

Ties are broken arbitrarily, as in any binary heap: two entries with equal priority come out in no guaranteed order, from either end. Enumeration walks the backing array, which is neither priority nor insertion order. Reads, `Clear` on an empty heap, `EnsureCapacity` that does not grow, `TrimExcess` on an exact-sized array, and a fused push-pop that returns its own argument do not invalidate an in-flight enumerator. Every other call does. A `null` priority is ordered wherever the comparer puts it, and `DefaultComparer<T>` puts it first. This type is not thread-safe; concurrent callers must synchronize externally.

### Choosing it

Reach for `MinMaxHeap` when you need **both ends of a priority order**, and the order changes too often for a sorted container to pay off: a capped queue that evicts its worst entry, a frontier trimmed from the bottom while it is expanded from the top, or a running window of the best and worst seen. If you only need one end, use `PriorityQueue<TElement, TPriority>`. If a queued element's priority must change, or a specific element must be removed, use [`IndexedPriorityQueue`](#indexedpriorityqueuetelement-tpriority-thasher). If you need ordered iteration or range queries rather than only the extremes, use [`BTreeSet`](#btreesett-tcomparer).

### Usage example

```csharp
using Celerity.Collections;

// A capped work queue: serve the most urgent job (lowest number first), and when the queue is
// full, admit a newcomer only if it is more urgent than the least urgent job, which it evicts.
const int Capacity = 3;
var queue = new MinMaxHeap<string, int>(Capacity);

void Submit(string job, int urgency)
{
    if (queue.Count < Capacity)
    {
        queue.Enqueue(job, urgency);
        return;
    }

    string dropped = queue.EnqueueDequeueMax(job, urgency);
    Console.WriteLine($"dropped {dropped}");
}

Submit("reindex", 5);
Submit("page-oncall", 1);
Submit("rotate-logs", 9);
Submit("renew-cert", 2);         // dropped rotate-logs
Submit("defrag", 7);             // dropped defrag (no more urgent than the worst queued job)

Console.WriteLine(queue.DequeueMin());   // page-oncall
Console.WriteLine(queue.PeekMax());      // reindex
```

## RadixHeap&lt;TElement&gt;

A **monotone priority queue** over `ulong` priorities. `Enqueue` is an `O(1)` append and `Dequeue` is amortized `O(log C)` in the priority range, with no comparison on the push path. The price is a contract the BCL heap does not ask for: **no priority enqueued may be smaller than the last one dequeued**. Dijkstra and A\* with non-negative integer weights meet it, and so do discrete-event simulation over integer timestamps and a scheduler draining deadlines in order. Implements `IReadOnlyCollection<(TElement Element, ulong Priority)>`.

```csharp
public class RadixHeap<TElement> : IReadOnlyCollection<(TElement Element, ulong Priority)>
```

Elements are **payload, not keys**. The same element may be queued any number of times, and so may the same priority. The heap never hashes or compares an element. Priorities of another integer type map in directly: cast a non-negative `int` or `long`, or shift a signed range by its minimum.

### How it works

This is the radix heap of Ahuja, Mehlhorn, Orlin and Tarjan (1990), in its 64-bit form. `Floor` is the priority of the last entry dequeued (0 to begin with). The heap keeps 65 buckets, and an entry with priority `k` sits in bucket `bitlength(k XOR Floor)`. Bucket 0 holds the entries equal to `Floor`, and bucket `i` holds those that first differ from it at bit `i - 1`. Since every queued priority is at least `Floor`, everything in a lower bucket is smaller than everything in a higher one.

- **`Enqueue`** computes the bucket with one `LeadingZeroCount` and appends. It never compares priorities.
- **`Dequeue`** pops bucket 0. When bucket 0 is empty, it finds the lowest non-empty bucket with one `TrailingZeroCount` over an occupancy mask, makes that bucket's minimum the new `Floor`, and redistributes the bucket's entries into strictly lower buckets. The minimum and anything tied with it land in bucket 0.

An entry can only move down, so it moves at most 64 times over its life. Each move is part of a sequential pass over one array, where a binary or 4-ary heap sifts through `O(log n)` levels and takes a cache miss on each one at scale.

### The documented BCL-beating workload

A **large monotone queue**: a single-source shortest path over integer weights, an event simulation holding many pending events, or a priority-ordered drain of a big batch. The BCL `PriorityQueue<TElement, TPriority>` is a comparison-based 4-ary heap. It pays a full sift on every enqueue and dequeue and cannot use the monotonicity.

Measured against `PriorityQueue<int, ulong>`, both constructed without a capacity (Apple M-series, .NET 10, default BenchmarkDotNet job). The CI series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=RadixHeap) is the contract:

| Workload | n | `PriorityQueue` | `RadixHeap` | Speed-up | Allocated |
|---|---|---|---|---|---|
| Lazy-deletion Dijkstra from one source, over a random graph of `n` vertices with 8 out-edges each and weights in `[1, 1000)` | 1,000 | 40.8 µs | 43.7 µs | ⚠️ **1.07x slower** | 64 KB → 92 KB |
| | 100,000 | 17.8 ms | 7.07 ms | **2.52x** | 4.0 MB → 10.3 MB |
| Drain: enqueue `n` random priorities in `[0, 2^30)`, then dequeue them all | 1,000 | 16.7 µs | 19.5 µs | ⚠️ **1.17x slower** | 32 KB → 44 KB |
| | 100,000 | 7.71 ms | 3.72 ms | **2.07x** | 4.0 MB → 4.0 MB |
| Hold: fill with `n`, then `n` times take the minimum and re-enqueue it up to 1,000 later | 1,000 | 17.2 µs | 10.9 µs | **1.58x** | 32 KB → 42 KB |
| | 100,000 | 3.89 ms | 2.56 ms | **1.52x** | 4.0 MB → 4.1 MB |

Both pre-registered bars from [#568](https://github.com/marius-bughiu/Celerity/issues/568) clear: at least 1.8x on the drain and at least 1.4x on the hold model, both at 100,000 entries.

**Where it loses:** a **small** queue. At 1,000 entries, Dijkstra measures 1.07x slower and a drain 1.17x slower than `PriorityQueue`. The radix heap allocates and grows up to 65 bucket arrays, while a 1,000-entry heap fits in cache, so the sift never misses. The hold model still wins at that size: each re-enqueued priority sits at most 1,000 above `Floor`, so it lands in a low bucket and has little distance left to move. The Allocated column also counts that growth: Dijkstra at 100,000 allocates 2.6x the bytes, because each of the 65 buckets grows by doubling on its own, and every redistribution re-pushes entries into buckets that may themselves have to grow. That is garbage made during the run, not memory the heap retains; `TrimExcess` gives back the capacity drained buckets keep.

### Constructors

```csharp
public RadixHeap()
public RadixHeap(IEnumerable<(TElement Element, ulong Priority)> items)
```

- Both start with a `Floor` of 0.
- The `items` overload keeps every pair, duplicates included, in any order. Each is an `O(1)` append, so seeding is `O(n)`.
- There is no capacity overload. The heap holds 65 bucket arrays whose sizes depend on the priorities, not on the count, so no single number could pre-size it.

**Throws:** `ArgumentNullException` if `items` is `null`.

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of entries in the heap. |
| `ulong Floor` | The smallest priority `Enqueue` accepts: the priority of the last entry dequeued, or 0 for a heap never dequeued from or cleared since. Every queued priority is at least this. |
| `void Enqueue(TElement element, ulong priority)` | Adds an entry. `O(1)` amortized. Throws `ArgumentOutOfRangeException` if `priority < Floor`. |
| `TElement Peek()` | The minimum-priority element. `O(1)` when an entry at `Floor` is queued, otherwise a scan of the lowest non-empty bucket. Never changes `Floor`. Throws `InvalidOperationException` if empty. |
| `bool TryPeek(out TElement, out ulong)` | Non-throwing peek. |
| `TElement Dequeue()` | Removes and returns the minimum-priority element and raises `Floor` to its priority. Amortized `O(log C)`. Throws `InvalidOperationException` if empty. |
| `bool TryDequeue(out TElement, out ulong)` | Non-throwing dequeue. |
| `void Clear()` | Removes every entry and resets `Floor` to 0. The bucket arrays are retained. |
| `void TrimExcess()` | Shrinks every bucket array to its count. An empty bucket gives its array up. |
| `Enumerator GetEnumerator()` | A struct enumerator over the entries in **bucket order**. |

`Peek` deliberately moves nothing. If it redistributed the way `Dequeue` does, it would have to raise `Floor` to the peeked minimum, and a later `Enqueue` between the old `Floor` and that minimum would be rejected for no reason a caller could see. Ties are broken arbitrarily: two entries with equal priority come out in no guaranteed order. Enumeration visits every entry of a lower bucket before any entry of a higher one, but in no particular order within a bucket, so it is not priority order. Reads, `Clear` on an empty heap and a `TrimExcess` that frees nothing do not invalidate an in-flight enumerator. Every other call does.

A drained bucket keeps its array, so after a large drain the heap can hold a few times its current count in capacity. Call `TrimExcess` to release it. This type is not thread-safe; concurrent callers must synchronize externally.

### Choosing it

Reach for `RadixHeap` when the queue is **large and monotone, with integer priorities**. If a priority can go below the last one taken, or isn't an integer, use `PriorityQueue<TElement, TPriority>`. Use `PriorityQueue` for a small queue too (see the loss above). If a queued element's priority must change, use [`IndexedPriorityQueue`](#indexedpriorityqueuetelement-tpriority-thasher). If you need the maximum as well as the minimum, use [`MinMaxHeap`](#minmaxheaptelement-tpriority-tcomparer). For a timer with cancellation handles and a coarse tick, use [`TimerWheel`](#timerwheeltvalue).

### Usage example

```csharp
using Celerity.Collections;

// Dijkstra over non-negative integer weights. Every priority pushed is the popped vertex's
// distance plus a non-negative weight, so it is never below Floor, which is the radix heap's contract.
(int To, int Weight)[][] graph =
[
    [(1, 4), (2, 1)],   // 0
    [(3, 1)],           // 1
    [(1, 2), (3, 5)],   // 2
    [(4, 3)],           // 3
    [],                 // 4
];

var dist = new ulong[graph.Length];
Array.Fill(dist, ulong.MaxValue);
dist[0] = 0;

var queue = new RadixHeap<int>();
queue.Enqueue(0, 0);
while (queue.TryDequeue(out int u, out ulong du))
{
    if (du > dist[u])
        continue;                    // a stale duplicate: u was already settled closer

    foreach ((int v, int w) in graph[u])
    {
        ulong candidate = du + (ulong)w;
        if (candidate < dist[v])
        {
            dist[v] = candidate;
            queue.Enqueue(v, candidate);
        }
    }
}

Console.WriteLine(string.Join(", ", dist));   // 0, 3, 1, 4, 7
Console.WriteLine(queue.Floor);               // 7: the last distance settled
```

## Trie&lt;TValue&gt;

An ordered **prefix tree** (trie) mapping `string` keys to values. Every key is stored as a path of characters from a shared root, so keys sharing a prefix share that prefix's nodes. Implements `IReadOnlyDictionary<string, TValue?>`.

```csharp
public sealed class Trie<TValue> : IReadOnlyDictionary<string, TValue?>
```

The BCL ships no trie. `Dictionary<string, TValue>` answers an exact-key lookup in `O(1)` but has **no efficient prefix operation**: listing every key that starts with a prefix, or finding the longest stored key that is a prefix of a query, both force an `O(n)` scan of the whole dictionary plus a `StartsWith` per key. A trie answers those directly from its structure.

### How it works

Each node holds its child edges in two parallel arrays kept sorted ascending by edge character, so a child lookup is a binary search and a pre-order walk visits children in ordinal order — which is why enumeration is sorted for free. A key terminates at the node reached by walking its characters from the root; the empty string is a valid key (it terminates at the root). Removal prunes bottom-up any node that no longer leads to a key, so the structure never retains dead paths, and the `Count` / `ContainsPrefix` invariants hold.

Keys are compared and ordered by their UTF-16 code units (ordinal) — the same comparison `Dictionary<string, TValue>` uses with the ordinal comparer. Culture-aware comparison is not applied.

### The documented BCL-beating workload

The **prefix operations**:

- `GetByPrefix` / `GetKeysWithPrefix` yield every entry whose key starts with a prefix in `O(prefix length + matches)` — autocomplete, typeahead, listing a namespace or route table — where a `Dictionary` must scan and `StartsWith`-filter every entry.
- `TryGetLongestPrefix` finds the longest stored key that is a prefix of a query in `O(query length)` — routing tables, tokenizer / dictionary matching, filesystem-style longest-match.
- Enumeration yields keys in ascending ordinal order for free, where a `Dictionary` is unordered.

An exact `Add` or `TryGetValue` walks the key character by character rather than hashing it once, so for **pure exact-key** workloads a `Dictionary` is competitive or faster — the trie's value is the prefix and ordering operations, not raw exact-lookup speed. See the [trie benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=Trie) on the dashboard.

> The complexities above count each character step as `O(1)`. Strictly, navigating one node's children is a binary search, so a character step is `O(log b)` in that node's branching factor `b`; for the common bounded-alphabet case `b` is a small constant and the length-proportional forms hold, while on a pathologically wide alphabet the character-length terms gain a `log b` factor.

### Constructors

```csharp
public Trie()
public Trie(IEnumerable<KeyValuePair<string, TValue>> entries)
```

- The parameterless constructor starts empty.
- The `entries` overload bulk-loads the pairs; a later duplicate key overwrites the value set by an earlier one (indexer semantics).

**Throws:**

- `ArgumentNullException` if `entries` is `null`, or any key in it is `null`.

### Indexer

```csharp
public TValue this[string key] { get; set; }
```

The getter throws `KeyNotFoundException` if `key` is absent (an interior prefix that was never stored counts as absent). The setter adds the key or overwrites its existing value. Both throw `ArgumentNullException` if `key` is `null`.

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of keys. |
| `void Add(string key, TValue value)` | Adds a key. Throws `ArgumentException` if it already exists. |
| `bool TryAdd(string key, TValue value)` | Adds a key, leaving an existing entry unchanged. Returns `false` if already present. |
| `bool ContainsKey(string key)` | Whether `key` is a stored key (an interior-only prefix returns `false`). |
| `bool ContainsKey(ReadOnlySpan<char> key)` | The same, from a character span — no `string` is materialized. See [span-keyed lookups](#span-keyed-lookups). |
| `bool TryGetValue(string key, out TValue? value)` | Non-throwing exact lookup. |
| `bool TryGetValue(ReadOnlySpan<char> key, out TValue? value)` | The same, from a character span. |
| `bool Remove(string key)` | Removes a key, pruning any newly-dead nodes. Returns `false` if absent. |
| `bool Remove(string key, out TValue? value)` | `Remove` returning the removed value (`default` when the key was absent). |
| `void Clear()` | Removes all keys. |
| `bool ContainsPrefix(string prefix)` | Whether any stored key starts with `prefix` (a key equal to the prefix counts). The empty prefix matches iff the trie is non-empty. |
| `bool ContainsPrefix(ReadOnlySpan<char> prefix)` | The same, from a character span. |
| `IEnumerable<KeyValuePair<string, TValue?>> GetByPrefix(string prefix)` | Every entry whose key starts with `prefix`, in ascending key order (lazy). |
| `IEnumerable<string> GetKeysWithPrefix(string prefix)` | The keys of `GetByPrefix`, in ascending order (lazy). |
| `bool TryGetLongestPrefix(string query, out string? key, out TValue? value)` | The longest stored key that is a prefix of `query` (an exact match qualifies and is longest). On a miss (`false`), `key` is `null` and `value` is `default`. |
| `IEnumerable<string> Keys` / `IEnumerable<TValue?> Values` | Keys in ascending order and their aligned values. Live views: the modification check starts when a view is enumerated, not when the property is read. |
| `Enumerator GetEnumerator()` | An allocation-free struct enumerator over the entries in ascending key order (the traversal lazily allocates a small stack only when the trie has children to walk). |

Every key-taking member throws `ArgumentNullException` on a `null` argument. `Add`, `TryAdd` (when it adds), the setter when it adds a new key, `Remove` (when it removes), and `Clear` are structural changes that invalidate an in-flight enumerator (including a `GetByPrefix` stream). A pure lookup does not, and neither does the setter overwriting an existing key's value — matching `Dictionary<TKey, TValue>`, so `foreach (var kv in trie) trie[kv.Key] = …` is legal. `GetByPrefix`, `GetKeysWithPrefix`, `Keys`, `Values` and `GetEnumerator` all take their modification snapshot when enumeration starts, not when called — a prefix stream looks its prefix up then too — and every one of them keeps failing fast after it is exhausted and supports `Reset`.

### Empty-string and default handling

The empty string is an ordinary key. The trie stores no `TValue` out-of-band, so any `TValue` — including `default`/`null` — is a valid value. `null` keys are rejected.

### Choosing it

Reach for `Trie<TValue>` when the workload needs **prefix or ordered** access: autocomplete / typeahead, longest-prefix routing, ordered key iteration, or listing everything under a namespace. If you only ever do exact-key `Add` / `TryGetValue` / `Remove`, a `Dictionary<string, TValue>` (or `CelerityDictionary`) is the better fit — the trie earns its place only when you use the prefix operations. That holds for probes from a `ReadOnlySpan<char>` too: `Dictionary`'s `GetAlternateLookup<ReadOnlySpan<char>>()` takes one, and the trie's span overload is 3.5–4.1x slower than it. It is not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

var routes = new Trie<string>();
routes["/"] = "home";
routes["/api"] = "api-root";
routes["/api/v1/users"] = "users-v1";
routes["/api/v1/orders"] = "orders-v1";

// Autocomplete: every route under a prefix, already in sorted order.
foreach (var (path, target) in routes.GetByPrefix("/api/v1/"))
    Console.WriteLine($"{path} -> {target}");         // /api/v1/orders, then /api/v1/users

// Longest-prefix routing: the most specific stored route that prefixes the request.
if (routes.TryGetLongestPrefix("/api/v1/users/42", out string? route, out string? handler))
    Console.WriteLine($"matched {route} -> {handler}"); // matched /api/v1/users -> users-v1
```

## SuccinctTrie&lt;TValue&gt;

An **immutable** prefix tree whose **tree shape costs two bits per node**: the build-once counterpart to [`Trie<TValue>`](#trietvalue), answering the same prefix questions from a succinct encoding rather than from a graph of node objects. Implements `IReadOnlyDictionary<string, TValue?>`.

```csharp
public sealed class SuccinctTrie<TValue> : IReadOnlyDictionary<string, TValue?>
```

### The gap it fills

[`RankSelectBitVector`](#rankselectbitvector) shipped as the primitive that "succinct and compressed **tries**, and **wavelet trees**" compose on — a phrase that appears in its own source, in the section above, and in the [decision table](../choosing-a-collection.md). [`WaveletTree`](#wavelettree) closed the second half. This closes the first: it is that composition, and it is the same **build-once half of a shipped axis** that `SparseTable` is to `SegmentTree` and `FrozenCelerityDictionary` is to `CelerityDictionary`.

The gap is a footprint one. `Trie<TValue>` is the right shape for a prefix tree that changes, and the wrong one for the very common case where it does not: every node is a heap object carrying an object header, a `char[]` of edge labels, a `Node[]` of child references, a child count, a value slot and a flag. A routing table, tokenizer dictionary, autocomplete corpus or static allow-list pays that per node forever and gets nothing back for it. The BCL has no answer either — `Dictionary<string, TValue>` has no prefix operation at all, and .NET ships no succinct structures.

### How it works

The tree shape is a **level-order unary degree sequence** (LOUDS). Visiting nodes in breadth-first order, each contributes one `1` per child followed by a terminating `0`, so a tree of `n` nodes is `2n - 1` bits held in one `RankSelectBitVector`. Navigation is the textbook pair:

- node `v`'s child block starts at `Select0(v - 1) + 1` and ends at the next `0`;
- the first child's node number is `Rank(start) + 1`, and the rest follow consecutively.

Textbook LOUDS names that second bound `Select0(v)`. Because the block is a run of `1`s starting at a position already in hand, the terminating `0` is found by scanning forward instead — `O(1 + b / 64)` words for a node of branching factor `b`, rather than a second binary search of the index. (The block can start anywhere in a word, so even a narrow one may straddle two; the point is that it is a small constant, not that it is always one.) That change alone measured **1.78× on `PrefixMatch` and 1.74× on `SpanLookup`** at 100,000 keys, the two arms timed on both sides of it.

So the *shape* is two bits a node. The rest of the encoding is one `char` of label per node, one terminal bit, and the 25% rank/select index over each of the two vectors — about **3 bytes a node** all told, before the values, which `IndexSizeInBytes` reports exactly. Edge labels live in one `char` array indexed by node number, with a node's children contiguous and their labels ascending, so a descent step is a binary search over that slice and enumeration comes out in ascending ordinal order for free. Which nodes end a key is a *second* `RankSelectBitVector` over the node numbers, whose `Rank` indexes a compact value array — so a node that is only a waypoint costs no value slot at all, and the keys themselves are never stored: a key exists only as a path through the labels.

Keys are compared and ordered by their UTF-16 code units (ordinal), matching `Trie<TValue>`. The empty string is a valid key, terminating at the root.

### When *not* to use this — read first

The key set is fixed at construction and there is no mutating member: no `Add`, no `Remove`, no indexer setter. Adding one key means rebuilding, which costs a sort of every key plus one level-order pass — so this is the wrong type for an index that grows as it is queried. Use `Trie<TValue>` there, and snapshot into a `SuccinctTrie<TValue>` (there is a constructor for exactly that) once the keys have settled.

It is also the wrong type when **query latency**, not memory, is the binding constraint. Every measured query arm below is slower than the pointer-based trie, and the exact-key arms are much slower than a `Dictionary`. This type is bought for its footprint.

### Measured

Apple Silicon, .NET 10, 100,000 keys of the form `ab_00012345` — the same key shape `TrieBenchmark` uses, so the two tries read side by side.

**Footprint**, as bytes *retained* by the built structure (measured by settling the GC around a build from a source that is kept alive throughout, so no figure counts the key strings):

| Structure | Retained | vs `SuccinctTrie` |
| --- | --- | --- |
| `Trie<int>` | 40.16 MB | **38.1× larger** |
| `Dictionary<string, int>` | 3.04 MB | 2.9× larger — *and* it alone must keep every key `string` alive (~48 bytes each here, ~4.8 MB) |
| `SuccinctTrie<int>` | 1.05 MB | — (`IndexSizeInBytes` reports 938 KB of it) |

**Query time**, from `SuccinctTrieBenchmark` on the default BenchmarkDotNet job:

| Category | `Dictionary` | `SuccinctTrie` | `Trie` |
| --- | --- | --- | --- |
| `PrefixProbe` — the few completions of a nearly-complete token | 3.71 ms | **3.43 µs — 1,082× faster** | 1.36 µs |
| `PrefixMatch` — enumerate a sixteenth of the table, per prefix | 3.17 ms | 11.61 ms — 3.7× *slower* | 4.27 ms |
| `Lookup` — exact key, every key | 0.94 ms | 26.44 ms — 28× *slower* | 4.28 ms |
| `SpanLookup` — exact key from a span, neither side allocating | 1.29 ms, through `GetAlternateLookup` | 26.39 ms — 20× *slower* | — |
| `Build` — from the whole key set | 1.24 ms | 20.56 ms — 16.6× *slower* | — |

Two **pre-registered kill criteria** were set before the type was written, and both are recorded here as measured rather than rounded away:

1. **≥5× smaller than `Trie<TValue>`.** Passed at **38.1×** — but only on the right quantity. The criterion was originally written as *allocated* bytes for the build, and by that measure the ratio is **1.19×**, essentially a wash: the succinct build allocates a sort buffer and several transient lists that it then drops. Allocated-during-build is not what this type is sold on; *retained* is, and that is the column above. It is also why the benchmark class deliberately charts no footprint arm — `[MemoryDiagnoser]` would confidently report the wrong number.
2. **Still beats `Dictionary` on `GetByPrefix` by the margin `Trie` does.** Passed on `PrefixProbe` (1,082× against `Trie`'s 2,737×) and **missed on `PrefixMatch`**, where it is 3.7× slower than the dictionary. The measurement then showed the criterion was written on a false premise: `Trie` does not win that arm either (1.35× slower than the dictionary). Bulk enumeration of a sixteenth of the table finds the dictionary a match every sixteen entries and charges either trie for materializing 100,000 result strings, so it does not isolate the prefix index at all. `PrefixProbe` — the same operation at the selectivity a prefix index is actually reached for — does, and both tries win it by three orders of magnitude. Both arms are on the dashboard and **the pair has to be read together**; either alone misstates the trade.

See the [succinct-trie benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=SuccinctTrie) on the dashboard.

### Constructors

```csharp
public SuccinctTrie(IEnumerable<KeyValuePair<string, TValue>> entries)
public SuccinctTrie(Trie<TValue> source)
```

- The `entries` overload takes the whole key set; a later duplicate key overwrites the value set by an earlier one, matching `Trie<TValue>`'s bulk-load constructor.
- The `source` overload snapshots a mutable `Trie<TValue>` — the "fill it, then freeze it" flow, mirroring `RankSelectBitVector(BitSet)`. Later changes to `source` do not affect the snapshot. It is also the cheaper path: a `Trie` already holds unique keys in ascending ordinal order, so its entries fill pre-sized arrays directly instead of going through the deduplicating sort the `entries` overload needs.

**Throws:**

- `ArgumentNullException` if `entries` or `source` is `null`, or any key in `entries` is `null`.

### Indexer

```csharp
public TValue this[string key] { get; }
```

Getter only — the type is immutable. Throws `KeyNotFoundException` if `key` is absent (an interior prefix that was never stored counts as absent), and `ArgumentNullException` if `key` is `null`.

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of keys. |
| `int NodeCount` | Nodes in the encoded tree: the root plus one per distinct prefix of the stored keys. The tree shape occupies `2 × NodeCount - 1` bits. |
| `long IndexSizeInBytes` | Bytes the encoding occupies — both bit vectors with their rank/select indexes, the labels, and the values. A *floor* for a reference-type `TValue`, which contributes pointers rather than objects. |
| `bool ContainsKey(string key)` | Whether `key` is a stored key (an interior-only prefix returns `false`). |
| `bool ContainsKey(ReadOnlySpan<char> key)` | The same, from a character span — no `string` is materialized. See [span-keyed lookups](#span-keyed-lookups). |
| `bool TryGetValue(string key, out TValue? value)` | Non-throwing exact lookup. |
| `bool TryGetValue(ReadOnlySpan<char> key, out TValue? value)` | The same, from a character span. |
| `bool ContainsPrefix(string prefix)` | Whether any stored key starts with `prefix` (a key equal to the prefix counts). The empty prefix matches iff the trie is non-empty. |
| `bool ContainsPrefix(ReadOnlySpan<char> prefix)` | The same, from a character span. |
| `IEnumerable<KeyValuePair<string, TValue?>> GetByPrefix(string prefix)` | Every entry whose key starts with `prefix`, in ascending key order (lazy). |
| `IEnumerable<string> GetKeysWithPrefix(string prefix)` | The keys of `GetByPrefix`, in ascending order (lazy). |
| `bool TryGetLongestPrefix(string query, out string? key, out TValue? value)` | The longest stored key that is a prefix of `query` (an exact match qualifies and is longest). On a miss (`false`), `key` is `null` and `value` is `default`. |
| `IEnumerable<string> Keys` / `IEnumerable<TValue?> Values` | Keys in ascending order and their aligned values. |
| `Enumerator GetEnumerator()` | An allocation-free struct enumerator over the entries in ascending key order (the traversal lazily allocates a small frame stack and path buffer only when the trie has children to walk). |

Every key-taking `string` member throws `ArgumentNullException` on a `null` argument. Nothing can modify the trie, so no enumerator can ever be invalidated and none carries a version check; instances hold no mutable state after construction and are safe to share across threads.

### Empty-string and default handling

The empty string is an ordinary key, terminating at the root. Any `TValue` — including `default`/`null` — is a valid value, since the terminal flag is held out of band in its own bit vector. `null` keys are rejected.

### Choosing it

Reach for `SuccinctTrie<TValue>` when the key set is **large, fixed, and its memory is the thing that hurts**: a shipped routing or tokenizer dictionary, an autocomplete corpus, a static allow/deny list, a prefix index held per-tenant or per-shard where 40 MB against 1 MB decides how many fit. Reach for [`Trie<TValue>`](#trietvalue) when the keys change, or when query latency matters more than footprint — it is several times faster on every arm. Reach for a `Dictionary<string, TValue>` when there are no prefix queries at all.

### Usage example

```csharp
using Celerity.Collections;

// Build once, from the whole route table.
var routes = new SuccinctTrie<string>(
[
    new("/",                "home"),
    new("/api",             "api-root"),
    new("/api/v1/users",    "users-v1"),
    new("/api/v1/orders",   "orders-v1"),
]);

// Autocomplete: every route under a prefix, already in sorted order.
foreach (var (path, target) in routes.GetByPrefix("/api/v1/"))
    Console.WriteLine($"{path} -> {target}");         // /api/v1/orders, then /api/v1/users

// Longest-prefix routing: the most specific stored route that prefixes the request.
if (routes.TryGetLongestPrefix("/api/v1/users/42", out string? route, out string? handler))
    Console.WriteLine($"matched {route} -> {handler}"); // matched /api/v1/users -> users-v1

Console.WriteLine($"{routes.NodeCount} nodes in {routes.IndexSizeInBytes} bytes");

// Or freeze a trie that was filled incrementally.
var built = new Trie<string> { ["a"] = "1", ["ab"] = "2" };
var frozen = new SuccinctTrie<string>(built);
```

## Span-keyed lookups

The string-keyed collections below can be probed with a `ReadOnlySpan<char>` — a slice of a buffer the caller already holds — without first materializing a `string`.

| Type | Span members |
|------|--------------|
| `FrozenCelerityDictionary<TValue, THasher>` | `TryGetValue(ReadOnlySpan<char>, out TValue?)`, `ContainsKey(ReadOnlySpan<char>)` |
| `FrozenCeleritySet<THasher>` | `Contains(ReadOnlySpan<char>)` |
| `CelerityDictionary<string, TValue, THasher>` | `TryGetValue(ReadOnlySpan<char>, out TValue?)`, `ContainsKey(ReadOnlySpan<char>)` |
| `CeleritySet<string, THasher>` | `Contains(ReadOnlySpan<char>)` |
| `Trie<TValue>` | `TryGetValue(ReadOnlySpan<char>, out TValue?)`, `ContainsKey(ReadOnlySpan<char>)`, `ContainsPrefix(ReadOnlySpan<char>)` |
| `SuccinctTrie<TValue>` | `TryGetValue(ReadOnlySpan<char>, out TValue?)`, `ContainsKey(ReadOnlySpan<char>)`, `ContainsPrefix(ReadOnlySpan<char>)` |

### Why it matters

Without them, a tokenizer, CSV / log reader, or route dispatcher holding a `ReadOnlySpan<char>` must call `new string(span)` to probe the collection: **one allocation plus a copy per lookup**, on the hot path of exactly the workloads these types exist for. The span overloads delete both. Nothing else changes — stored keys are compared ordinally against the span, which is what `EqualityComparer<string>.Default` does, so a span lookup and the equivalent string lookup always agree.

> **Against the BCL's span probe.** `Dictionary<string, V>`, `HashSet<string>` and `FrozenDictionary<string, V>` probe with a span too, through `GetAlternateLookup<ReadOnlySpan<char>>()`, and every runtime Celerity targets has it. These overloads put the span probe on the collection itself; they do not make it cheaper than the BCL's. Measured against the alternate lookups (Apple Silicon, .NET 10, default BenchmarkDotNet job), at 1,000 and 100,000 keys: `FrozenCelerityDictionary` is 3.4x and 2.5x slower than `FrozenDictionary`, `Trie` 4.1x and 3.5x slower than `Dictionary`, and `SuccinctTrie` 21x and 20x slower. A span probe costs about what the same collection's `string` probe costs, so the overloads are for using these types without allocating, when you chose them for something else — prefix queries, ordered enumeration, a pluggable hasher — and not a reason to choose them.

### How they are exposed

On the four hashed collections the span overloads are **extension methods** in `Celerity.Collections` (`SpanLookupExtensions`), because the span probe needs the hasher to implement [`ISpanHashProvider`](hashing.md#ispanhashprovider) as well as `IHashProvider<string>` — and adding that to the class's own constraint would break every existing instantiation. The extra constraint therefore lives on the methods:

```csharp
where THasher : struct, IHashProvider<string>, ISpanHashProvider
```

They bind only when the hasher supplies both, resolve statically (no boxing — the JIT still devirtualizes the hash call through the struct type parameter), and read like instance methods at the call site as long as `Celerity.Collections` is in scope. Every built-in `String*Hasher` implements both. `Trie<TValue>` and `SuccinctTrie<TValue>` take no hasher, so their span overloads are ordinary instance methods.

### The empty span

A span has no `null` state, so an **empty span means the empty string `""`** — an ordinary key — and never the out-of-band `null` key. Look the `null` key up through the `string` overload.

### Usage example

```csharp
using Celerity.Collections;
using Celerity.Hashing;

var routes = new FrozenCelerityDictionary<int, StringXxHash3Hasher>(
[
    new("/api/v1/users",  1),
    new("/api/v1/orders", 2),
]);

ReadOnlySpan<char> line = "GET /api/v1/users HTTP/1.1".AsSpan();
ReadOnlySpan<char> path = line.Slice(4, 13);

if (routes.TryGetValue(path, out int handler))   // no string allocated
    Dispatch(handler);
```

## StringInternTable

A canonicalizing table of strings: probe it with a `ReadOnlySpan<char>` and it returns the one shared `string` for those characters, allocating **only on a miss**.

```csharp
public sealed class StringInternTable : StringInternTable<StringCityHash64Hasher>

public class StringInternTable<THasher> : IReadOnlyCollection<string>
    where THasher : struct, IHashProvider<string>, ISpanHashProvider
```

### The workload

**A 10M-cell CSV or log parse over ~100 distinct tokens.** Interning allocates **100 strings instead of 10,000,000** — only the miss path materializes one. Downstream reference equality then works, and the GC never sees the other 9,999,900 copies.

`string.Intern` is not a substitute: it is process-wide, never collected for the life of the process, and still requires a `string` to hand it. A `StringInternTable` is an ordinary object — its scope is yours, `Clear` releases everything it holds, and dropping the table drops the interned strings with it.

### Against `HashSet<string>`

The BCL does the same with `HashSet<string>.GetAlternateLookup<ReadOnlySpan<char>>()`, which every runtime Celerity targets has: its `TryGetValue` returns the stored instance from a span, and a miss materializes the token once for `Add`. That allocates exactly the strings this type does, so **this type saves no string allocations over it**. With its default hasher it probes **faster than the set in a half-full table on mixed, mostly short tokens**: by 1.16–1.46x on the sweep's two mixes (2 to 20 and 2 to 48 characters, below) on all three CPUs it ran on. At a fixed length it depends on the length: its hasher's cost steps up just past 8, 16 and 32 characters and every 32 after that (below), and just past a step it can be slower than the set; on x64 it also trailed at some path ends. On Apple Silicon it was faster at 3, 8, 16, 32, 64 and 128 characters and slower at 17, 36 and 48. On x64 it was faster at 3 and 16 characters and slower at 17, 32 and 36, by up to 1.61x at 36, and the two runners measured disagreed at 8, 48 and 64. How much faster depends on whether the token order repeats. A branch predictor learns an order that repeats, including which tokens collide, and that helps this table more than the set.

`StringInternTableBenchmark` is the repeating case: a stream that cycles through 64 distinct 16-character tokens in a fixed order (.NET 10, default BenchmarkDotNet job; the x64 column is the two [CI runs](https://marius-bughiu.github.io/Celerity/dev/bench/) on GitHub's ubuntu-latest runners for the merges of #634 and #636 on 2026-11-16, one on an Intel Xeon and one on an AMD EPYC, which measured this code as their `*CityHash64` arms):

| Against `HashSet<string>` with `GetAlternateLookup` | Apple M4, 1,000 tokens | Apple M4, 100,000 tokens | x64 CI, both sizes |
|---|---|---|---|
| Dedupe the stream | 1.39x faster | 1.39x faster | 1.2–1.37x faster |
| Probe a warm table | 1.51x faster | 1.56x faster | 1.1–1.43x faster |
| Dedupe the stream, `StringFnV1AFullHasher` (the default before 4.0) | **2.19x slower** | **2.24x slower** | **2.05–2.56x slower** |
| Probe a warm table, `StringFnV1AFullHasher` | **2.05x slower** | **2.01x slower** | **2.24–2.56x slower** |

In this benchmark the default is 3.0–3.1x faster than `StringFnV1AFullHasher` on the M4, and 2.5–3.5x on the two x64 runners. The repeating order widens that gap too: in random order the sweep below measured 2.26–2.31x at 16 characters on the M4, and 1.82–2.35x on the sweep's two x64 runners.

`StringInternTableTokenLengthBenchmark` is the case of an order too long to learn, across token lengths. Each invocation probes sixteen warm tables in random order, each holding its own 64 random tokens and so half full, and the next invocation probes sixteen others: 1.6 million probes over 256 vocabularies, which is more than the predictor learns and evens out which tokens happen to collide. Tokens are fixed at 3 to 128 characters, or drawn log-uniformly from a range and average about 8 and 14 characters. Default-job runs on the Apple M4: four at most lengths, two of them on other draws of vocabularies, and three at 17, 36, 48 and 128 characters, one of them on another draw. `StringXxHash3Hasher`'s 128-character cell is from two later runs, made after its loop for long inputs moved onto SIMD vectors; before that it measured 1.78–1.81x slower than the set:

| Probe a warm table, against the set | 3 chars | 8 | 16 | 17 | 32 | 36 | 48 | 64 | 128 | 2–20, mixed | 2–48, mixed |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Default hasher | 1.17–1.21x faster | 1.08–1.12x faster | 1.19–1.22x faster | **1.02–1.03x slower** | 1.15–1.2x faster | **1.18–1.19x slower** | **1.05–1.06x slower** | 1.06–1.07x faster | 1.23–1.25x faster | 1.44–1.46x faster | 1.16–1.25x faster |
| `StringXxHash3Hasher` | 1.11–1.13x faster | 1.12–1.15x faster | 1.21–1.24x faster | 1.1–1.12x faster | 1.3–1.33x faster | 1.25–1.26x faster | 1.39–1.42x faster | 1.47–1.48x faster | 1.61x faster | 1.27–1.36x faster | 1.17–1.31x faster |
| `StringFnV1AFullHasher` | 1.09–1.11x faster | **1.38–1.4x slower** | **1.89–1.91x slower** | **1.94–2x slower** | **2.93–2.96x slower** | **3.19–3.22x slower** | **3.78–3.88x slower** | **4.57–4.6x slower** | **6.3–6.46x slower** | 1.04–1.1x faster | **1.33–1.47x slower** |

The default, `StringCityHash64Hasher`, reads a token eight bytes at a time. Above 8 characters it hashes 9 to 16 and 17 to 32 characters on two paths and longer tokens 32 characters at a time, so its cost is flat up to the end of a path or block and steps up just past it, while the set's hash costs more as tokens grow. So on the M4 the default is ahead of the set at the end of a path or block (16, 32, 64 and 128 characters), at 3 and 8 characters and on both mixes, from 1.06–1.07x at 64 characters to 1.44–1.46x on the 2–20 mix, and behind it past a step: 1.02–1.03x at 17 characters, 1.18–1.19x at 36 and 1.05–1.06x at 48. It is ahead of `StringFnV1AFullHasher` at every length, from 1.05–1.11x at 3 characters to 7.83–7.95x at 128. `StringXxHash3Hasher`'s cost grows more evenly up to 64 characters, and it is ahead of the set at every length up to 64. It is ahead of the default from 17 to 64 characters (1.13–1.15x at 17, 1.1–1.13x at 32, 1.48–1.49x at 36 and 48, and 1.38x at 64), 1–5% ahead at 8 and 16 characters and 2–7% on the 2–48 mix, and behind it at 3 characters (1.04–1.09x) and on the 2–20 mix (1.08–1.15x). Above 120 characters it switches to its vectorized loop for long inputs, and at 128 it is 1.30–1.31x faster than the default and 1.61x faster than the set.

On x64, one default-job run of the same class on each of two GitHub ubuntu-latest runners, an AMD EPYC 9V74 and an Intel Xeon 6975P-C, made before the 128-character cell was added:

| Probe a warm table, against the set, x64 | 3 chars | 8 | 16 | 17 | 32 | 36 | 48 | 64 | 2–20, mixed | 2–48, mixed |
|---|---|---|---|---|---|---|---|---|---|---|
| Default hasher, AMD EPYC | 1.05x faster | **1.06x slower** | 1.02x faster | **1.13x slower** | **1.05x slower** | **1.61x slower** | **1.4x slower** | **1.18x slower** | 1.38x faster | 1.24x faster |
| Default hasher, Intel Xeon | 1.09x faster | 1.04x faster | 1.1x faster | **1.15x slower** | **1.09x slower** | **1.3x slower** | 1.13x faster | 1.39x faster | 1.38x faster | 1.35x faster |
| `StringXxHash3Hasher`, AMD EPYC | level | 1.03x faster | 1.05x faster | level | 1.03x faster | **1.01x slower** | 1.12x faster | 1.22x faster | 1.31x faster | 1.33x faster |
| `StringXxHash3Hasher`, Intel Xeon | 1.02x faster | 1.11x faster | 1.1x faster | 1.03x faster | **1.01x slower** | 1.03x faster | 1.57x faster | 1.68x faster | 1.28x faster | 1.29x faster |
| `StringFnV1AFullHasher`, AMD EPYC | 1.04x faster | **1.52x slower** | **2.31x slower** | **2.25x slower** | **3.68x slower** | **3.81x slower** | **4.56x slower** | **5.1x slower** | 1.12x faster | **1.29x slower** |
| `StringFnV1AFullHasher`, Intel Xeon | 1.07x faster | **1.27x slower** | **1.66x slower** | **1.71x slower** | **2.45x slower** | **2.67x slower** | **2.5x slower** | **2.71x slower** | 1.16x faster | **1.27x slower** |

The default follows the same sawtooth as on the M4, but it also trails the set at the end of some paths: at 32 characters on both runners, and at 8 and 64 on the AMD runner. It is ahead of the set on both mixes (1.24–1.38x) and at 3 and 16 characters, and behind it at 17 (1.13–1.15x), 32 (1.05–1.09x) and 36 (1.3–1.61x); at 8, 48 and 64 the two runners disagree, and the Intel runner's set slowed more steeply past 36 characters. It is ahead of `StringFnV1AFullHasher` at every length, from 1.01–1.02x at 3 characters to 3.76–4.31x at 64. `StringXxHash3Hasher` is within 1% of the set or faster at every length up to 64 on both runners. It is ahead of the default at every fixed length from 8 characters (level at 16 on the Intel runner), by up to 1.59x at 36, and behind it at 3 characters (1.05–1.06x) and on the 2–20 mix (1.05–1.08x); on the 2–48 mix the runners disagree. These are single runs on shared runners, which move by several percent, and nothing past 64 characters has run on x64. Both benchmarks measure half-full tables; nearer its 0.75 load factor the table visits more slots per hit, and that case has not been measured against the set. The sweep also runs weekly in the extended suite. What this type adds over the set is the pattern as one `GetOrAdd` call, a table that holds only the string references (it allocated 18% less than the set in the dedupe run), and the hasher as a type parameter.

### Default hasher

The non-generic `StringInternTable` uses `StringCityHash64Hasher`: it reads eight bytes at a time and is **full Unicode width**, so tokens that differ only in a character's high byte do not collide. Until 4.0 the default was `StringFnV1AFullHasher`, also full width, which folds each code unit a byte at a time and so measured slower at every token length in the sweep; `StringInternTable<StringFnV1AFullHasher>` keeps its hash values and enumeration order. Code built against an earlier version must be recompiled: it still calls the old hasher's code, without an error (see the [migration note](../migration.md#stringinterntables-default-hasher--after-36x)). (Both differ deliberately from the frozen collections' `StringFnV1AHasher` default, which folds only the low byte: an intern table's inputs are arbitrary parsed text rather than curated identifiers.) A collision is never a correctness problem — the ordinal span comparison resolves it — but it costs probes. Supply any `String*Hasher` through `StringInternTable<THasher>` for a different speed/quality point. **For tokens mostly 17 to 64 characters long, such as GUIDs or logger category names, try `StringXxHash3Hasher`**: in the sweep it probed faster than the default at every length from 17 to 64 characters, by up to 1.49x on Apple Silicon and 1.59x on x64, and at those lengths was never more than 1% slower than the set. It also leads at 128 characters, a length many full file paths reach: above 120 characters `StringXxHash3Hasher` switches to its vectorized loop for long inputs, and there it probed 1.30–1.31x faster than the default and 1.61x faster than the set on Apple Silicon. The sweep has no cell between 64 and 128 characters, and x64 none past 64, so measure there. Measure either hasher in your own call shape, too, because how much of it the JIT inlines depends on the calling method. On Apple Silicon, with the probe in a small helper method, `StringXxHash3Hasher` lost more than the default on tokens of up to 32 characters, and the default lost more from 33 characters; and through `GetOrAdd(string)` on 16-character tokens `StringXxHash3Hasher` measured 1.41x slower than the default ([#634](https://github.com/marius-bughiu/Celerity/pull/634)). The default is `StringCityHash64Hasher` because it measured no slower than the 3.6.x default at any length on Apple Silicon or x64, while `StringXxHash3Hasher` was 4–5% slower at 3 characters on x64; because it leads `StringXxHash3Hasher` at 3 characters and on the 2–20 mix on all three CPUs the sweep ran on; and because on Apple Silicon its speed depended less on the call site on tokens of up to 32 characters.

### Constructors

```csharp
public StringInternTable(int capacity = 16, float loadFactor = 0.75f)
```

**Throws:**

- `ArgumentOutOfRangeException` if `capacity` is negative, or `loadFactor` is not in the open interval (0, 1).

### Methods and properties

| Member | Description |
|--------|-------------|
| `int Count` | Number of distinct strings interned. |
| `string GetOrAdd(ReadOnlySpan<char> key)` | The canonical instance for those characters, allocating one only on a miss. |
| `string GetOrAdd(string key)` | The canonical instance; on a miss the supplied instance itself becomes canonical, so this never allocates a `string` (an insert past the load factor still grows the backing array). Throws `ArgumentNullException` on `null`. |
| `bool TryGet(ReadOnlySpan<char> key, out string? value)` | Pure lookup — never interns. `value` is `null` on a miss. |
| `bool Contains(ReadOnlySpan<char> key)` | Whether those characters are already interned. |
| `bool Contains(string key)` | The same. Throws `ArgumentNullException` on `null`. |
| `void Clear()` | Drops every interned string; the backing capacity is preserved. |
| `Enumerator GetEnumerator()` | An allocation-free struct enumerator over the interned strings. Order is unspecified. |

`GetOrAdd` (when it interns) and `Clear` are structural changes that invalidate an in-flight enumerator; `TryGet` and `Contains` never mutate.

### Empty-string and `null` handling

The empty string is an ordinary entry, and an empty span means `""`. `null` is not storable — the `string` overloads reject it.

### Choosing it

Reach for `StringInternTable` when you are producing **many occurrences of few distinct strings** from a buffer you already hold: parsers, tokenizers, log ingestion, column stores, header dispatch. A `HashSet<string>` probed through `GetAlternateLookup` does the same job just as frugally. With the default hasher this type probes faster than the set on mixed, mostly short tokens on all three CPUs the sweep ran on, but slower at some fixed lengths, mostly from 17 characters up: on Apple Silicon at 17, 36 and 48 characters (by up to 1.19x), and on x64 at 17, 32 and 36 on both runners measured (by up to 1.61x) and at 8, 48 and 64 on one. Choose this type for the one-call `GetOrAdd`, the hasher parameter and the faster probe on mixed, mostly short tokens; for tokens mostly 17 to 64 characters long, try `StringXxHash3Hasher` (above), and on Apple Silicon at 128 characters too. If you need to associate a *value* with each token, use a `CelerityDictionary<string, TValue, THasher>` with the [span lookups](#span-keyed-lookups) instead. It is not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

var interned = new StringInternTable();

foreach (ReadOnlySpan<char> cell in SplitCells(line))
{
    string token = interned.GetOrAdd(cell);   // allocates only the first time each token is seen
    Consume(token);
}

Console.WriteLine(interned.Count);            // distinct tokens, == strings allocated
```

## FenwickTree&lt;T&gt;

```csharp
public sealed class FenwickTree<T> : IReadOnlyCollection<T>
    where T : struct, INumber<T>
```

A **Fenwick tree** (Binary Indexed Tree) is a fixed-length, array-backed sequence of numeric values that answers **prefix sums** — and therefore arbitrary **range sums** — and applies **point updates** in `O(log n)` each, over a single flat array of `n + 1` elements (index `0` is unused by the 1-based layout), with no per-node object overhead. It is generic over `System.Numerics.INumber<T>`, so it works for `int`, `long`, `uint`, `ulong`, `double`, `decimal`, and any other value type with generic-math addition and subtraction.

The BCL ships nothing for the **interleaved point-update + prefix-sum-query** workload, and a plain `T[]` forces a losing tradeoff: keep the raw values and every prefix / range query is `O(n)` (sum a slice); precompute a running-total array and queries are `O(1)` but every point update is `O(n)` (fix the whole suffix). A Fenwick tree gives **both** in `O(log n)`.

### How it works

Each stored cell holds the partial sum of a contiguous range of the logical sequence whose length is the lowest set bit of its (1-based) index. A prefix query accumulates `O(log n)` cells by repeatedly stripping the lowest set bit (`k -= k & -k`); a point update touches the `O(log n)` cells whose ranges cover the changed index by repeatedly adding it back (`k += k & -k`). A range sum is the difference of two prefix sums. The constructor from a value sequence builds the tree in `O(n)` (one ascending pass that pushes each cell into its parent), not `O(n log n)` point-inserts.

### The documented BCL-beating workload

Any stream that **mixes updates with range-sum queries**: running / rolling aggregates, order-statistics and rank counters (counting inversions, "how many seen values are ≤ x"), cumulative-frequency tables, sliding-window sums over a mutating history, and gradient / weight accumulators. Against a plain array these are `O(n·q)`; against the Fenwick tree they are `O(q·log n)`. See the [Fenwick-tree benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=FenwickTree) on the dashboard.

### Constructors

```csharp
public FenwickTree(int length)                 // length logical elements, all zero
public FenwickTree(IEnumerable<T> values)      // O(n) build seeded with values, in order
```

`length` must be non-negative and at most `Array.MaxLength - 1` — the 1-based Fenwick layout reserves one array slot (`ArgumentOutOfRangeException` otherwise). The length is **fixed** at construction — the tree does not grow; `Clear` resets the values to zero but keeps the length. The `IEnumerable<T>` overload throws `ArgumentNullException` on a null source and never aliases a caller-supplied array (it copies).

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of logical elements (the fixed length). |
| `T Total { get; }` | The sum of every logical element — `PrefixSum(Count)`. |
| `T this[int index] { get; set; }` | Get/set the logical value at `index`. Both are `O(log n)`; the getter is `RangeSum(index, index + 1)`, the setter applies the delta to reach the new value. Assigning the value already stored is a no-op. |
| `void Add(int index, T delta)` | Add `delta` to the value at `index`, in `O(log n)`. A negative `delta` subtracts (for signed `T`); a zero `delta` is a no-op. |
| `T PrefixSum(int endExclusive)` | Sum of the logical elements in `[0, endExclusive)`, in `O(log n)`. `PrefixSum(0)` is zero; `PrefixSum(Count)` is `Total`. |
| `T RangeSum(int start, int endExclusive)` | Sum of the logical elements in the half-open range `[start, endExclusive)`, in `O(log n)`. An empty range sums to zero. |
| `void Clear()` | Reset every logical element to zero (`O(n)`); the length is unchanged. |
| `Enumerator GetEnumerator()` | Struct enumerator yielding the logical values in index order (`O(n log n)` total). |

Index and range arguments are bounds-checked (`ArgumentOutOfRangeException`): `index` must be in `[0, Count)`, a prefix bound in `[0, Count]`, and a range must satisfy `0 ≤ start ≤ endExclusive ≤ Count`. Reads never mutate, so they never invalidate an enumerator. `Add` and the indexer setter do, except when they are no-ops (a zero delta, or assigning the value already stored), which leave both the state and any active enumerator untouched. `Clear` always does, even on a tree whose values are already all zero. Not thread-safe.

### Choosing it

Reach for `FenwickTree<T>` when you maintain a **mutable numeric sequence** and repeatedly ask for prefix or range sums *while* the values change — running totals, rank / order-statistics counters, cumulative-frequency tables, or windowed aggregates over a history you also edit. If your data is **immutable** after you build it, a one-shot precomputed prefix-sum `T[]` answers queries in `O(1)` with less code; if you **only ever update** and never query a partial sum, a raw array is simpler. The Fenwick tree wins precisely when both happen — updates *and* partial-sum queries interleave. For range **updates** with point queries, apply the tree to the difference array. For a fold with **no inverse** — minimum, maximum, gcd, bitwise and/or — a Fenwick tree cannot answer the query at all, because it computes a range as the *difference* of two prefix sums; reach for [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) instead. This type is not thread-safe; concurrent callers must synchronize externally.

### Usage example

```csharp
using Celerity.Collections;

// Count inversions with a rank counter: how many already-seen values exceed the current one.
int[] data = { 5, 2, 6, 1, 3, 4 };
int maxValue = 6;

var seen = new FenwickTree<int>(maxValue + 1); // one counter slot per possible value
long inversions = 0;
foreach (int x in data)
{
    // values already seen that are strictly greater than x -> an inversion each
    inversions += seen.RangeSum(x + 1, maxValue + 1);
    seen.Add(x, 1); // record that we have now seen x
}

Console.WriteLine(inversions); // 8
```

## SegmentTree&lt;T, TMonoid&gt;

```csharp
public sealed class SegmentTree<T, TMonoid> : IReadOnlyList<T>
    where TMonoid : struct, IMonoid<T>
```

A **segment tree** is a fixed-length, array-backed sequence that answers the aggregate of any half-open range under an arbitrary **associative** operation, and applies point updates, in `O(log n)` each — over a single flat array of `2n` elements with no per-node object overhead.

It is the half of the range-query space [`FenwickTree<T>`](#fenwicktreet) cannot reach. A Fenwick range query is the *difference* of two prefix folds, so the operation must have an inverse — which is why that type is constrained to `INumber<T>` and answers sums only. A segment tree stores each node's fold outright and never subtracts, so range **minimum**, **maximum**, **gcd**, bitwise **and**/**or** — and any fold you write yourself — are all in reach. Where sums are what you want, prefer `FenwickTree<T>`: it does the same job in half the memory.

The BCL has no range-aggregate structure at all, so the baseline is a plain `T[]` and a loop that folds the slice element by element — `O(n)` per query, whatever the fold — while precomputing the answers instead makes every point update `O(n)`. There is not even a span helper to lean on: `Span<T>` has no `Min` or `Max`, let alone an arbitrary combine, so the loop is written out by hand. (The benchmark measures the range-**minimum** instance of it, which is the cheapest per element the baseline gets.)

### The fold: `IMonoid<T>`

```csharp
public interface IMonoid<T>
{
    T Identity { get; }
    T Combine(T left, T right);
}
```

`TMonoid` is a `struct, IMonoid<T>` **type parameter** rather than an interface-typed instance, for the same reason the hashed collections take their hasher that way: the JIT specializes the tree for the concrete struct and inlines `Combine` instead of emitting an interface call, and a query or an update calls it `O(log n)` times.

An implementation must satisfy the two monoid laws, because the tree relies on both to answer a query from precomputed partial folds:

- **Associativity** — `Combine(Combine(a, b), c)` equals `Combine(a, Combine(b, c))`. The tree chooses its own bracketing, so a non-associative operation gives an unspecified answer.
- **Identity** — `Combine(Identity, a)` and `Combine(a, Identity)` both equal `a`. `Identity` is the aggregate of an empty range and the value of every element of a freshly constructed tree.

Both laws are required only over the implementation's **domain** — the set of values it declares itself defined for — not over every bit pattern `T` can hold. An implementation that restricts its domain must say so, because a value outside it produces an unspecified aggregate rather than a thrown exception. Two of the shipped monoids do restrict it: `MinMonoid<T>` and `MaxMonoid<T>` are defined over the *finite* values of a floating-point `T` (see the caveat below). The other three are defined over all of `T`.

**Commutativity is not required.** The query folds the nodes it takes from the left and from the right into two separate accumulators and combines them in index order at the end, so a non-commutative operation (matrix product, "first non-zero wins", string concatenation) gets the same answer a left-to-right scan would.

Five folds ship with the library:

| Monoid | `Identity` | `Combine` | Constraint on `T` |
| --- | --- | --- | --- |
| `SumMonoid<T>` | `T.Zero` | `left + right` | `struct, INumberBase<T>` |
| `MinMonoid<T>` | `T.MaxValue` | the smaller | `struct, INumber<T>, IMinMaxValue<T>` |
| `MaxMonoid<T>` | `T.MinValue` | the larger | `struct, INumber<T>, IMinMaxValue<T>` |
| `BitwiseAndMonoid<T>` | `~T.Zero` (all ones) | `left & right` | `struct, INumberBase<T>, IBitwiseOperators<T, T, T>` |
| `BitwiseOrMonoid<T>` | `T.Zero` | `left \| right` | `struct, INumberBase<T>, IBitwiseOperators<T, T, T>` |

Anything else is a field-free struct you write:

```csharp
public readonly struct GcdMonoid : IMonoid<uint>
{
    public uint Identity => 0;                  // gcd(0, a) == a

    public uint Combine(uint left, uint right)
    {
        while (right != 0)
            (left, right) = (right, left % right);

        return left;
    }
}

var tree = new SegmentTree<uint, GcdMonoid>(values);
```

That example is written over `uint` deliberately. A signed gcd has to normalize its sign, and the obvious `Math.Abs` throws on `int.MinValue` — whose true gcd with `0` is `2147483648`, a value no `int` can hold. Restricting the domain to unsigned values removes the corner rather than papering over it.

**Floating-point caveat on `MinMonoid<T>` / `MaxMonoid<T>`.** The identity is `T.MaxValue` / `T.MinValue`, which for `float` and `double` are the largest and smallest *finite* values, not the infinities. A stored `+∞` therefore aggregates to `T.MaxValue` under `MinMonoid<double>`. And `NaN` loses every `<` comparison, so `Combine(NaN, x)` is `x` while `Combine(x, NaN)` is `NaN` — the aggregate of a range containing a `NaN` depends on where it sits. Both are the ordinary consequences of ordering IEEE values by `<`; if you need IEEE-exact semantics, pass a custom monoid that calls `T.Min` / `T.Max`.

### How it works

The logical element at index `i` lives at `tree[n + i]`, and every internal node `k` in `[1, n)` holds `Combine(tree[2k], tree[2k + 1])` — exactly `2n` cells, with index `0` unused. A point update writes the leaf and refolds each ancestor from its two children. A range query walks outward from both ends, taking each node that is fully inside the range and halving the bounds one level per step.

The usual segment-tree layout pads the leaf count up to a power of two and pays up to `4n` cells. This one does not, and the reason it can get away with `2n` is worth stating: at a length that is not a power of two the leaves sit in a rotated order, so an internal node can span a wrapped, non-contiguous range — but a query that keeps its two directions in separate accumulators never combines such a node into the wrong side. One visible consequence is that `tree[1]` is the whole-sequence fold *only* at power-of-two lengths, which is why `Aggregate` is a query rather than a root read. The claim is pinned by an exhaustive differential sweep over every length and every range under a non-commutative fold, which is the only kind that can observe a violation.

### Range updates are not supported

Applying an operation to every element of a range in `O(log n)` needs lazy propagation, which needs a second contract describing how updates compose plus a distributive law relating it to the fold. That is a different type, not an overload of this one: [`LazySegmentTree<T, TUpdate, TMonoid, TAction>`](#lazysegmenttreet-tupdate-tmonoid-taction).

### The documented BCL-beating workload

Any stream that **mixes point updates with range-aggregate queries under a non-invertible fold**: sliding-window minima and maxima over a mutating history, "cheapest offer in this price band" over a live order book, per-window capability masks (`BitwiseAndMonoid`), and range gcd. Against a plain array these are `O(n·q)`; against the segment tree they are `O(q·log n)`. Measured on the short-run local sweep at 100,000 elements: interleaved update + range-minimum **14.8x** faster than the array scan, and a batch of range-minimum queries against a pre-built tree **81x** faster. At 1,000 elements the margins narrow to **1.4x** and **3.7x** — a scan of a thousand contiguous `long`s is cache-friendly enough that `O(log n)` barely pays for itself. See the [segment-tree benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=SegmentTree) on the dashboard.

### Constructors

```csharp
public SegmentTree(int length)                              // length elements, all Identity
public SegmentTree(int length, TMonoid monoid)
public SegmentTree(IEnumerable<T> values)                   // O(n) build seeded with values, in order
public SegmentTree(IEnumerable<T> values, TMonoid monoid)
```

`length` must be non-negative and at most `Array.MaxLength / 2` — the layout stores two cells per element (`ArgumentOutOfRangeException` otherwise). The length is **fixed** at construction; the tree does not grow. `Clear` resets the values to the identity but keeps the length. The `IEnumerable<T>` overloads throw `ArgumentNullException` on a null source and never alias a caller-supplied array (they copy). The `monoid`-taking overloads exist for a fold that carries state; a field-free monoid needs neither, since the other two close over `default(TMonoid)`.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of logical elements (the fixed length). |
| `T Aggregate { get; }` | The fold of every logical element — `Query(0, Count)`, and `Identity` for an empty tree. `O(log n)`, not a root read. |
| `T this[int index] { get; set; }` | Get/set the logical value at `index`. The getter is `O(1)` (a direct leaf read); the setter is `O(log n)` (it refolds the path to the root). |
| `void Combine(int index, T value)` | Fold `value` into the element at `index` — it becomes `Combine(current, value)` — in `O(log n)`. The monoid-native update: it needs no inverse, and the stored value stays on the left. |
| `T Query(int start, int endExclusive)` | The fold of the logical elements in the half-open range `[start, endExclusive)`, in `O(log n)`. An empty range yields `Identity`. |
| `void Clear()` | Reset every logical element to `Identity` (`O(n)`); the length is unchanged. |
| `Enumerator GetEnumerator()` | Struct enumerator yielding the logical values in index order (`O(n)` total — the leaves are stored outright). |

It implements `IReadOnlyList<T>`, not merely `IReadOnlyCollection<T>` as `FenwickTree<T>` does, because the leaves are stored outright: the indexer is a direct array read, so a consumer that indexes in a loop pays what it expects. A Fenwick tree recovers each value from a difference of prefix folds, which would make the same loop `O(n log n)`.

Index and range arguments are bounds-checked (`ArgumentOutOfRangeException`): `index` must be in `[0, Count)`, and a range must satisfy `0 ≤ start ≤ endExclusive ≤ Count`. Reads never mutate, so they never invalidate an enumerator. **Every** mutation bumps the version: unlike `FenwickTree<T>`, an assignment that stores the value already there is not detected as a no-op, because `IMonoid<T>` carries no equality obligation and the tree will not impose one. Not thread-safe.

### Choosing it

Reach for `SegmentTree<T, TMonoid>` when you maintain a **mutable sequence** and repeatedly ask for the aggregate of a range *while* the values change, under a fold with **no inverse**. If the fold is addition, use `FenwickTree<T>` — same asymptotics, half the memory, shorter constant. If the sequence is **immutable** after you build it, [`SparseTable<T, TMonoid>`](#sparsetablet-tmonoid) answers any idempotent fold in `O(1)` — at an `O(n log n)` build and `levels · n` cells — and a precomputed prefix array answers sums in `O(1)` with less code than either. If you **only ever update** and never query a range, a raw array is simpler. And if you need to update whole ranges at a time, use [`LazySegmentTree<T, TUpdate, TMonoid, TAction>`](#lazysegmenttreet-tupdate-tmonoid-taction). This type is not thread-safe; concurrent callers must synchronize externally.

### Usage example

```csharp
using Celerity.Collections;

// A live order book: the cheapest ask in any price band, while prices keep moving.
long[] asks = { 105, 102, 108, 101, 110, 103, 107, 104 };
var book = new SegmentTree<long, MinMonoid<long>>(asks);

Console.WriteLine(book.Query(0, 4));   // 101 — cheapest in the first band
Console.WriteLine(book.Aggregate);     // 101 — cheapest overall

book[3] = 999;                         // that order was filled and replaced

Console.WriteLine(book.Query(0, 4));   // 102 — refolded in O(log n)
Console.WriteLine(book.Aggregate);     // 102

// A different fold over the same shape: which flags does every entry in the window still set?
var masks = new SegmentTree<int, BitwiseAndMonoid<int>>(new[] { 0b1111, 0b1110, 0b1100, 0b0101 });
Console.WriteLine(Convert.ToString(masks.Query(0, 3), 2));   // 1100
```

## AggregatingQueue&lt;T, TMonoid&gt;

```csharp
public sealed class AggregatingQueue<T, TMonoid> : IReadOnlyCollection<T>
    where TMonoid : struct, IMonoid<T>
```

A FIFO queue that keeps the **fold of everything it holds** under an arbitrary associative operation. `Aggregate` is an `O(1)` read, and `Enqueue` / `Dequeue` are `O(1)` amortized. This is **sliding-window aggregation** with no inverse required. It takes the same [`IMonoid<T>`](#the-fold-imonoidt) folds as `SegmentTree`.

The usual rolling aggregate is a running total: add what enters, subtract what leaves. That needs an inverse, so it covers a sum and little else. There is no "un-max" or "un-gcd", and undoing an OR takes a count per bit. Without one, the BCL answer is a `Queue<T>` re-folded on every read, which is `O(w)` per step for a window of `w`. A [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) over a ring of `w` slots gets that to `O(log w)`, but only for a window whose length is fixed up front. This type does it in `O(1)` for any window. The caller decides when to dequeue, so a window bounded by count, by time ("the last five seconds") or by anything else is the same code.

### How it works

It is the classic **two-stacks queue**, laid out in one ring buffer with a power-of-two capacity. The older part of the contents (the *front*) stores, beside each element, the fold of that element and everything after it up to the front's end. The newer part (the *back*) keeps only a running fold. `Aggregate` is one combine: the first front slot's fold, then the back's.

An enqueue folds the new element into the back. A dequeue removes the oldest front element. When a dequeue finds the front empty, the whole back becomes the front in one pass from newest to oldest that stores each suffix fold. Each element is combined a constant number of times over its life, so the cost is `O(1)` amortized. The dequeue that triggers the pass pays `O(n)`.

Commutativity is not required. `Aggregate` folds oldest to newest, so a non-commutative monoid (composing affine maps, "last write wins", string concatenation) gets the answer a left-to-right scan of the queue would give. The differential suite and the fuzz target both run on non-commutative folds, since a commutative one cannot tell whether front and back were combined in the right order.

### The documented BCL-beating workload

A rolling aggregate under a fold with **no inverse**, read after every step: the bitwise OR of capability or error flags seen in the last *n* events, the gcd of recent periods, a composed transform over the last *n* operations, or a window maximum. A `Queue<T>` re-fold is `O(w)` per step. This is a constant number of combines.

BenchmarkDotNet, Apple M4, .NET 10, a full window sliding by 1,000 samples per invocation with the aggregate read after each one:

| Window | Fold | `Queue<int>` re-fold | `AggregatingQueue` | Ratio |
| --- | --- | --- | --- | --- |
| 1,000 | max | 640–659 µs | 4.3–5.5 µs | **116–152x** |
| 100,000 | max | 60.5 ms | 4.4–5.0 µs | **12,000–13,900x** |
| 1,000 | or (flag words, 1–3 bits) | 581 µs | 4.6 µs | **127x** |
| 100,000 | or (flag words, 1–3 bits) | 57.1 ms | 3.9 µs | **~14,800x** |

The ranges span two runs of the same code. The OR rows come from the second run only, since its flag data changed between them. Nothing allocates on either side in the steady state.

The in-library alternative for a fixed-length window, a `SegmentTree` over a ring of `w` slots, measured **5.3–6.7x** slower at 1,000 and **9.4–10x** slower at 100,000 in the same runs, since it pays a `log w` descent per step.

A window OR or AND has a hand-roll of its own: a count per bit of the window's words that set it, which is an inverse after all. It costs one update per set bit of the word entering and the word leaving, so it depends on the data. On flag words with one to three bits set, its best case, the same benchmark measured it **1.5–1.8x** slower than this type at 1,000 and 100,000 across two runs. A Stopwatch probe that runs each loop once put it about **1.3x faster**, so on sparse flags call the two close. On dense random words (about 15 bits set) the probe measured it **5x** slower.

The baseline itself is the plain one. A re-fold over an `int[]` ring with `Vector<int>` is about **6x** faster than walking the `Queue<int>` (a Stopwatch probe at 1,000: ~100 ns a step against 566–718 ns). Against that hand-roll the lead at a 1,000-value window is about 20x, not 120x.

See the [benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=AggregatingQueue) on the dashboard.

### Where it loses

- **A window minimum or maximum specifically.** A hand-written **monotonic deque** is the tighter structure there. It drops every element that can never be the extremum again and reads the answer off its front, so it does fewer comparisons, and since it keeps positions it gives the argmin or argmax for free. The same benchmark class measures one: at 1,000 and 100,000 it measured between 1.1x faster and 1.1x slower than this type across two runs, which is a wash. A Stopwatch probe at a window of 16 measured the deque **2x faster**. This type is for the folds that trick does not cover (or, and, gcd, composed functions), and for code that wants one structure for all of them.
- **A sum over an integer type.** A running total is simpler and does one add and one subtract per step.
- **A small window with a cheap fold.** The re-fold's cost grows with the window, and at a few dozen elements a contiguous walk is cheap. A Stopwatch probe at a window of 16 measured the bitwise-or re-fold only 1.3x slower than this type.
- **Latency-sensitive single steps.** The amortized `O(1)` hides a dequeue that costs `O(n)` combines once per `n` dequeues. A monotonic deque has the same shape: one push can pop every dominated element. If one slow step matters more than the average, a `SegmentTree` ring, at `O(log w)` on every step, is the safer pick.

### Constructors

```csharp
public AggregatingQueue()                                            // empty, no capacity yet
public AggregatingQueue(int capacity)                                // rounded up to a power of two
public AggregatingQueue(int capacity, TMonoid monoid)
public AggregatingQueue(IEnumerable<T> collection)                   // enqueued in enumeration order
public AggregatingQueue(IEnumerable<T> collection, TMonoid monoid)
```

`capacity` must be in `[0, 2^30]` (`ArgumentOutOfRangeException` otherwise) and is rounded up to a power of two, so the ring wraps with a mask. The `IEnumerable<T>` overloads throw `ArgumentNullException` on a null source and `ArgumentException` when a counted source reports more than `2^30` elements, checked before anything is allocated. A counted source only sizes the ring. Its elements are enumerated, so the queue holds exactly what the source yielded. The `monoid`-taking overloads exist for a fold that carries state; a field-free monoid needs neither.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of elements. |
| `int Capacity { get; }` | The ring's size before it grows: zero or a power of two. |
| `T Aggregate { get; }` | The fold of every element, oldest to newest, or `Identity` when empty. `O(1)`: one combine. |
| `void Enqueue(T item)` | Add `item` as the newest element. `O(1)` amortized: one combine, plus a copy of both arrays when the ring is full. Throws `InvalidOperationException` past `2^30` elements. |
| `T Dequeue()` | Remove and return the oldest element. `O(1)` amortized; the call that finds the front empty pays `O(n)` combines. Throws `InvalidOperationException` when empty. |
| `bool TryDequeue(out T item)` | `Dequeue` that returns `false` instead of throwing. |
| `T Peek()` / `bool TryPeek(out T item)` | The oldest element, without removing it. |
| `void Clear()` | Remove everything and reset `Aggregate` to `Identity`, keeping the capacity. |
| `Enumerator GetEnumerator()` | Struct enumerator over the elements, oldest first. |

The ring stores two slots per element: the value and its suffix fold. When `T` holds references, a dequeue clears both slots and `Clear` clears both arrays, so a removed element is not kept alive. Every enqueue and dequeue bumps the version, so a live enumerator throws. A `Clear` of an already-empty queue changes nothing and does not. Not thread-safe.

### Choosing it

Reach for `AggregatingQueue<T, TMonoid>` when you add at one end, remove at the other, and need the fold of what is in between after every step, under a fold with no inverse. If the window is a fixed span of a sequence you also edit in the middle, use [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid). If the question is a quantile of the window rather than a fold, use `RollingQuantile<T>` in `Celerity.Statistics`. If you need both ends, use [`Deque<T>`](#dequet), which keeps no aggregate.

### Usage example

```csharp
using Celerity.Collections;

// Which error flags fired in the last 1,000 requests? A plain running OR cannot forget the request that
// just left the window. The queue keeps the fold instead.
var recent = new AggregatingQueue<int, BitwiseOrMonoid<int>>(1_000);

foreach (int flags in requestFlags)
{
    if (recent.Count == 1_000)
        recent.Dequeue();
    recent.Enqueue(flags);

    if ((recent.Aggregate & TimeoutFlag) != 0)
        AlertTimeoutsInWindow();
}

// A time-bounded window is the same code with a different eviction rule.
var lastFiveSeconds = new AggregatingQueue<long, MaxMonoid<long>>();
var stamps = new Queue<long>();

void Record(long nowMs, long latency)
{
    while (stamps.Count > 0 && stamps.Peek() <= nowMs - 5_000)
    {
        stamps.Dequeue();
        lastFiveSeconds.Dequeue();
    }

    stamps.Enqueue(nowMs);
    lastFiveSeconds.Enqueue(latency);
    Console.WriteLine(lastFiveSeconds.Aggregate);   // worst latency in the last five seconds
}
```


## LazySegmentTree&lt;T, TUpdate, TMonoid, TAction&gt;

```csharp
public sealed class LazySegmentTree<T, TUpdate, TMonoid, TAction> : IReadOnlyCollection<T>
    where TMonoid : struct, IMonoid<T>
    where TAction : struct, IRangeAction<T, TUpdate>
```

A **lazy segment tree** is a fixed-length, array-backed sequence that applies an update to **every element of a half-open range** and answers the aggregate of any range, both in `O(log n)`: range add with range minimum, range assign with range sum, and any other update that distributes over the fold.

It is the type [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) points to when it declines range updates. That tree updates one element at a time, so adding to every element of `[a, b)` costs `b − a` point updates at `O(log n)` each; a plain array makes the update a loop over the slice and every query another loop. The BCL has neither kind of range-aggregate structure. Here an update rewrites only the `O(log n)` nodes that tile its range and parks itself on them ("lazy propagation"); a later operation pushes a parked update one level down only where it has to look underneath.

### The update: `IRangeAction<T, TUpdate>`

```csharp
public interface IRangeAction<T, TUpdate>
{
    TUpdate Identity { get; }                          // the update that changes nothing
    TUpdate Compose(TUpdate earlier, TUpdate later);   // one update with the effect of earlier, then later
    T Apply(TUpdate update, T aggregate, int count);   // a range's aggregate after the update, given its length
}
```

The fold is the same `IMonoid<T>` the [segment tree](#segmenttreet-tmonoid) takes. The update is a second struct type parameter, so the JIT inlines both. An action must satisfy three laws against the monoid it is paired with:

- **Identity** — `Apply(Identity, a, n)` is `a`, and `Identity` composes away on either side.
- **Composition** — `Apply(Compose(f, g), a, n)` is `Apply(g, Apply(f, a, n), n)`. `Compose` must be associative but need not be commutative: "set to 3, then add 1" is not "add 1, then set to 3".
- **Distributivity** — updating a range's aggregate is the same as updating its two halves and folding them: `Apply(f, Combine(a, b), n + m)` is `Combine(Apply(f, a, n), Apply(f, b, m))`.

The `count` argument is what makes the third law reachable for a fold that is not idempotent. Adding `d` to every element moves a range's *minimum* by `d` whatever its length, but its *sum* by `d × count`. That is also why an action is written for a particular fold. Four ship, each naming the folds it is lawful with:

| Action | `TUpdate` | Lawful with | `Apply(u, a, n)` |
| --- | --- | --- | --- |
| `SumAddAction<T>` | `T` | `SumMonoid<T>` | `a + u × n` |
| `MinMaxAddAction<T>` | `T` | `MinMonoid<T>`, `MaxMonoid<T>` | `a + u` |
| `SumAssignAction<T>` | `T?` | `SumMonoid<T>` | `u × n`, or `a` when `u` is `null` |
| `IdempotentAssignAction<T>` | `T?` | any `IIdempotentMonoid<T>` (min, max, and, or, gcd) | `u`, or `a` when `u` is `null` |

The two assign actions take a `Nullable<T>` update so that `null` is the update that changes nothing, and a later assignment replaces an earlier one. The sum actions convert the count with `T.CreateTruncating`, which is exact for a wrapping fixed-width integer: adding `d` to `n` elements moves a wrapping sum by `d × n` modulo the width, the same residue the truncated count gives. `Half` cannot hold a count above 65,504, so the sum actions scale it in `float` instead, and a zero update over 65,536 elements stays zero rather than becoming `0 × ∞ = NaN`. `MinMaxAddAction` holds its laws only while no element overflows, since a wrapped value no longer orders where it should.

**Floating-point updates must be exact.** A node's pending update is the composition of every update parked on it, applied in one step, and floating-point addition is not associative. Under `MaxMonoid<double>` over `[1.0, 2.0]`, adding `1e20` and then `-1e20` to the whole range makes the root `0` (each element rounds to `1e20` and back), while the pending update composes to exactly `0`, so a later read of element 0 sees `1`. The add actions are lawful over floating-point `T` only while every sum involved is exact — for `double`, integer values below `2^53` — so prefer an integer `T`.

Pairing an action with a fold it does not distribute over compiles, because an action and a monoid are separate type arguments, but gives unspecified answers. A custom action is a field-free struct. Here is range-multiply over sums:

```csharp
public readonly struct SumScaleAction : IRangeAction<long, long>
{
    public long Identity => 1;
    public long Compose(long earlier, long later) => earlier * later;
    public long Apply(long update, long aggregate, int count) => aggregate * update;   // count-independent
}
```

### How it works

The leaf count is padded to the next power of two, `size`, and the tree keeps `2 · size` aggregates (the leaf for index `i` at `size + i`) plus `size` pending updates, one per internal node. A node at depth `d` covers `size >> d` leaves, so the count an action needs comes from the node index rather than a stored field. Padding leaves hold the identity and never receive an update, because an update lands only on nodes lying wholly inside its range.

`Apply` and `Query` first push the pending updates on the two paths from the root to the range's ends, then walk the range bottom-up as the segment tree does: `Apply` rewrites each covering node and parks the update on it, then refolds the boundary paths; `Query` folds the covering nodes into a left and a right accumulator, which keeps a non-commutative fold in index order. Pending updates compose in the order they were applied. The padding is also why `Aggregate` is a constant-time root read here, where `SegmentTree.Aggregate` is a query.

### The documented BCL-beating workload

Any stream that **interleaves range updates with range queries**: reservations ("book a seat on every slot of `[a, b)`", "what is the peak occupancy over `[c, e)`?"), span painting with span totals, capacity checks over a schedule. Against a plain array both halves are `O(n)` per operation; here both are `O(log n)`. Measured with BenchmarkDotNet on Apple M4 (.NET 10.0.10, 15 measured iterations of 250 ms and six warmup iterations), `long` values, one range update followed by one range query over an independently drawn range:

| Workload | 1,000 elements | 100,000 elements |
| --- | --- | --- |
| Range add + range max (`MinMaxAddAction` over `MaxMonoid`) vs a `long[]` loop | **2.5x** faster (97.1 µs vs 242.8 µs) | **31.8x** faster (1.107 ms vs 35.219 ms) |
| Range assign + range sum (`SumAssignAction` over `SumMonoid`) vs `Span<T>.Fill` + a sum loop | ⚠️ **roughly tied** (139.1 µs vs 139.7 µs) | **28.4x** faster (0.795 ms vs 22.604 ms) |

Each figure is 1,000 (at 1k) or 2,000 (at 100k) update-and-query pairs, including building the structure. ⚠️ At 1,000 elements range assign + range sum has **no reliable speed advantage**: the measured means are within 1%, with roughly 8% standard deviation. `Span<T>.Fill` is vectorized, so filling and summing a few hundred contiguous `long`s can match or beat the tree’s node visits. Memory is the other price: the tree takes 24 bytes per padded leaf for `long` with `long` updates and 32 with `long?` updates, and the leaf count pads up to the next power of two. That is 3–6x a `long[]` of the same length with `long` updates and 4–8x with `long?` ones; the high end is a length just past a power of two (65,537 pads to 131,072). See the [lazy segment tree benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=LazySegmentTree) on the dashboard.

`SegmentTree` is not a separate arm: it would turn a `k`-element range update into `k` point updates at `O(log n)` each, strictly more work than the array's `k` stores, so the array is the stronger baseline.

### Constructors

```csharp
public LazySegmentTree(int length)                                          // length elements, all Identity
public LazySegmentTree(int length, TMonoid monoid, TAction action)
public LazySegmentTree(IEnumerable<T> values)                               // O(n) build seeded with values, in order
public LazySegmentTree(IEnumerable<T> values, TMonoid monoid, TAction action)
```

`length` must be non-negative and at most `2^29` (536,870,912): the leaf count rounds up to a power of two and the layout stores two cells per leaf (`ArgumentOutOfRangeException` otherwise; the `IEnumerable<T>` overloads report an oversized source as `ArgumentException`, checking a counted source before allocating). The length is **fixed** at construction. The `IEnumerable<T>` overloads throw `ArgumentNullException` on a null source and copy what the source yields. The instance-taking overloads exist for a fold or an action that carries state; field-free ones need neither.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of logical elements (the fixed length). |
| `T Aggregate { get; }` | The fold of every element — `Query(0, Count)`, and `Identity` for an empty tree. `O(1)`, a root read. |
| `T this[int index] { get; set; }` | Get/set the logical value at `index`, `O(log n)` either way: both push the pending updates above the element down to it first. |
| `void Apply(int start, int endExclusive, TUpdate update)` | Apply `update` to every element of `[start, endExclusive)`, in `O(log n)`. An empty range is a no-op and does not bump the version. |
| `T Query(int start, int endExclusive)` | The fold of the elements in `[start, endExclusive)`, in `O(log n)`. An empty range yields `Identity`. |
| `void Clear()` | Reset every element to `Identity` and discard every pending update (`O(n)`); the length is unchanged. |
| `Enumerator GetEnumerator()` | Struct enumerator yielding the logical values in index order. Pushes every pending update down once (`O(n)`), then reads the leaves directly. |

It implements `IReadOnlyCollection<T>`, not `IReadOnlyList<T>`: the indexer is `O(log n)`, so a consumer that indexes in a loop would pay `O(n log n)` where it expects `O(n)`. Enumerate instead.

**Reads write.** `Query`, the indexer's getter and `GetEnumerator` push pending updates down the paths they read. That changes no logical value, so it does not bump the version or invalidate an enumerator, but it does write to the tree's arrays: unlike `SegmentTree`, two threads must not even *read* one tree at the same time. Every mutation bumps the version — a non-empty `Apply`, an indexer assignment, and `Clear` — even when it leaves the values as they were, since neither contract carries an equality obligation. Index and range arguments are bounds-checked (`ArgumentOutOfRangeException`) under the same half-open convention as `SegmentTree`. Not thread-safe, reads included.

**Callback failures and recovery.** If a monoid or range-action callback throws during an update, query, indexer access or enumeration preparation, the original exception propagates and the tree becomes faulted. Existing enumerators are invalidated; subsequent reads and writes, including `Aggregate`, throw `InvalidOperationException` instead of exposing partially updated values. `Count` remains available. Call `Clear()` to reset every element to the monoid identity and restore normal use, or construct a new tree. `Clear` obtains both identities before changing any data, so an identity getter that throws leaves the previous state intact; recovery succeeds only when both getters succeed. Invalid index or range arguments do not fault a healthy tree.

### Choosing it

Reach for `LazySegmentTree` when range **updates** and range **queries** interleave. If updates touch one element at a time, [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) does the same job with no more aggregate cells and no update array. If the workload is range add and range **sum** and nothing else, two [`FenwickTree<T>`](#fenwicktreet) instances over a difference sequence do it in less memory. If the sequence never changes after you build it, [`SparseTable<T, TMonoid>`](#sparsetablet-tmonoid) answers idempotent folds in `O(1)`.

### Usage example

```csharp
using Celerity.Collections;

// Seat reservations over 24 hourly slots: book a seat for a time range, ask for the peak occupancy.
var seats = new LazySegmentTree<int, int, MaxMonoid<int>, MinMaxAddAction<int>>(new int[24]);

seats.Apply(9, 12, 1);                    // 09:00–12:00
seats.Apply(10, 14, 1);                   // 10:00–14:00
seats.Apply(11, 13, 1);                   // 11:00–13:00

Console.WriteLine(seats.Aggregate);       // 3 — the busiest hour of the day
Console.WriteLine(seats.Query(9, 11));    // 2 — peak between 09:00 and 11:00
Console.WriteLine(seats.Query(13, 24));   // 1

seats.Apply(10, 14, -1);                  // the second booking is cancelled
Console.WriteLine(seats.Aggregate);       // 2

// Range assign over sums: repaint a span, total another.
var ledger = new LazySegmentTree<long, long?, SumMonoid<long>, SumAssignAction<long>>(new long[] { 5, 5, 5, 5, 5, 5 });
ledger.Apply(1, 4, 2);                    // set elements 1–3 to 2
Console.WriteLine(ledger.Query(0, 6));    // 21 — 5 + 2 + 2 + 2 + 5 + 5
```

## SparseTable&lt;T, TMonoid&gt;

```csharp
public sealed class SparseTable<T, TMonoid> : IReadOnlyList<T>
    where TMonoid : struct, IIdempotentMonoid<T>
```

A **sparse table** is an immutable, array-backed sequence that answers the aggregate of any half-open range under an **idempotent** associative operation in `O(1)` — two array reads and one combine, with no loop and no descent.

It is the **build-once** half of the range-aggregate space. [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) answers the same question in `O(log n)` and accepts point updates; when the sequence never changes after you build it, that descent is paid on every query for a mutability nobody uses. A sparse table precomputes the fold of every window whose length is a power of two, and answers an arbitrary range from the two such windows that cover it.

The BCL has no range-aggregate structure of any kind, so the outside baseline is the same one the segment tree measures against: a plain `T[]` and a hand-written loop folding the slice, `O(n)` per query. There is not even a span helper to lean on — `Span<T>` has no `Min` or `Max`, let alone an arbitrary combine.

### The extra law: `IIdempotentMonoid<T>`

```csharp
public interface IIdempotentMonoid<T> : IMonoid<T>
{
}
```

The interface declares no members. It exists so a law can be stated in the type system rather than only in prose.

The `O(1)` query works by covering `[start, endExclusive)` with the two widest power-of-two windows that fit, one anchored at each end. Those windows **always overlap**, by `2·2ᵏ - length` elements — and since `2ᵏ ≤ length < 2ᵏ⁺¹`, that count is never zero. At an exact power of two the two windows are the *same* window and the whole range is folded twice; at any other length the overlap is partial. Everything in it is folded into the answer **twice**, which is harmless exactly when re-folding a value changes nothing — `Combine(a, a) == a` — and wrong otherwise.

Sum is the operation this excludes, and it is not hypothetical: `SumMonoid<T>` ships, and without the constraint `SparseTable<int, SumMonoid<int>>` would compile and quietly return inflated answers for **every non-empty range** — a one-element query alone would compute `a + a`. Constraining the table to `IIdempotentMonoid<T>` makes that a **compile error** instead.

Four of the five shipped folds are idempotent and declare it:

| Fold | `Combine(a, a)` | Accepted by `SparseTable` |
| --- | --- | --- |
| `MinMonoid<T>` | `a` | ✅ |
| `MaxMonoid<T>` | `a` | ✅ |
| `BitwiseAndMonoid<T>` | `a` | ✅ |
| `BitwiseOrMonoid<T>` | `a` | ✅ |
| `SumMonoid<T>` | `2a` | ❌ — does not compile |

For sums over an immutable sequence, a precomputed prefix array answers in `O(1)` with two lines of code; over a mutable one, use [`FenwickTree<T>`](#fenwicktreet).

`SegmentTree<T, TMonoid>` is unaffected by the addition. Its query never overlaps, so it keeps the plain `IMonoid<T>` constraint and still accepts all five folds.

To fold by an idempotent operation the built-in monoids do not cover, implement the derived interface on a field-free struct. Greatest common divisor is the standard example — `gcd(a, a)` is `a`:

```csharp
public readonly struct GcdMonoid : IIdempotentMonoid<uint>
{
    public uint Identity => 0;   // gcd(0, a) == a

    public uint Combine(uint left, uint right)
    {
        while (right != 0)
            (left, right) = (right, left % right);

        return left;
    }
}

var table = new SparseTable<uint, GcdMonoid>(values);
```

Declaring the interface is an assertion the compiler cannot check. A fold that is not actually idempotent gives an unspecified answer for any non-empty range, in the same way a non-associative `IMonoid<T>` gives an unspecified answer to a segment-tree query.

The **domain** rule from [`IMonoid<T>`](#the-fold-imonoidt) carries over: idempotence is required only over the values the implementation declares itself defined for. For a floating-point `T`, `MinMonoid<T>` and `MaxMonoid<T>` are defined over the finite values, where idempotence holds; `NaN` is outside the domain and fails it, as it fails the identity law.

### How it works

The table is one flat array of `levels` rows, each `n` wide, where `levels` is `floor(log2(n)) + 1`. Row `k` holds, at offset `i`, the fold of the window `[i, i + 2ᵏ)`. Row `0` is the original values, which is why the indexer is a direct array read and enumeration streams a contiguous slice. Each later row is built from the one below it — `row[k][i] = Combine(row[k-1][i], row[k-1][i + 2ᵏ⁻¹])` — one combine per cell, so the build is `O(n log n)`.

A query takes `k = floor(log2(length))`, the widest window that still fits inside the range, and combines the row-`k` entries at `start` and at `endExclusive - 2ᵏ`. Their union is exactly the range; their intersection is `2·2ᵏ - length` elements — not `length - 2ᵏ`, which is the width of the non-overlapping prefix — and idempotence is what lets it be folded in twice. When `length` is exactly `2ᵏ` the two entries are the same cell, so the query combines a value with itself; that degenerate case is deliberately not special-cased, since a branch to skip the second combine would cost more on the hot path than the combine it saves, and idempotence is required for the partial overlaps regardless.

The layout is flat rather than jagged. Only the first `n - 2ᵏ + 1` entries of row `k` are meaningful, so the rectangle carries exactly `2^levels - 1 - levels` unused cells — between roughly one and two rows' worth, since `2^levels` lies in `(n, 2n]`; at `n = 8` that is 11 of the 32 cells. In exchange: a single allocation, one bounds check per read, and rows contiguous with each other.

Non-commutative folds are safe: the left window is combined first, so a fold like "keep the leftmost non-empty value" gets the answer a left-to-right scan would give. An exhaustive differential sweep over every length and every range, under a fold that is both idempotent and non-commutative, pins both the overlap and the ordering.

### What it costs

The `O(1)` query is bought with an `O(n log n)` build into `levels · n` cells, against a segment tree's `O(n)` build into `2n`. At a thousand elements that is ten rows rather than two; at a hundred thousand, seventeen. `IndexSizeInBytes` reports the figure so the trade can be measured rather than guessed.

This is the number to check first, because it decides the type. Measured on the short-run local sweep over `long` values, against a `SegmentTree<long, MinMonoid<long>>` over the same sequence — the same provenance as the `SegmentTree` figures above, and the dashboard carries the CI-run series:

| | 1,000 elements | 100,000 elements |
| --- | --- | --- |
| Query batch, vs the array scan | **~100–120x** | **~8,200x** |
| Query batch, vs `SegmentTree` | **~9–11x** | **~16–19x** |
| Build, vs `SegmentTree` | **~4–5x slower** | **~4–5x slower** |
| Memory, vs `SegmentTree` | **5x** (80 KB) | **8.5x** (13.6 MB) |

The timing figures are **ranges because they are ranges**: two short local runs of identical code disagree by up to 25% on these arms, so a single-run figure would read more precise than the measurement is. The memory column is exact — it is an allocation count, not a timing. The dashboard's CI series is the one to trust for regressions.

So the build is repaid somewhere around **800–1,000** queries at a thousand elements and **65,000** at a hundred thousand. Below that a segment tree is the better type even on a sequence that never changes, and on a range short enough to scan the array beats both.

### The documented BCL-beating workload

A sequence that is **built once and queried many times**, under a fold with no inverse: range minima and maxima over a fixed history, per-window capability masks (`BitwiseAndMonoid`), range gcd, "cheapest offer in this band" over a book snapshot that is replaced rather than edited. Against a plain array these are `O(n·q)`; against the table they are `O(q)`. See the [sparse-table benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=SparseTable) on the dashboard, and read its **Build** card alongside its **RangeMin** card — either one alone misstates the trade.

### Constructors

```csharp
public SparseTable(IEnumerable<T> values)                   // O(n log n) build over values, in order
public SparseTable(IEnumerable<T> values, TMonoid monoid)
```

The constructors take `IEnumerable<T>` rather than `ReadOnlySpan<T>` — unlike [`WaveletTree`](#wavelettree), and like `SegmentTree<T, TMonoid>`, the type a caller arrives here from. Offering both would make `new SparseTable<…>(anArray)` ambiguous under C# 12, and the table copies its input either way, so nothing is lost. A counted source (`T[]`, `List<T>`, …) is measured and copied straight into the first row; an uncounted one is materialized once.

They throw `ArgumentNullException` on a null source, and never alias a caller-supplied array — later writes to the source are not observed. `ArgumentException` is thrown when the source is long enough that `levels · n` would exceed `Array.MaxLength`; unlike the segment tree's ceiling this is not a fixed fraction of that limit, since the cells per element grow with the length. The product is computed as a `long` for exactly that reason: as an `int` it would wrap, and the constructor would allocate a nonsensically small array rather than report anything. The `monoid`-taking overload exists for a fold that carries state; a field-free monoid needs it not, since the other closes over `default(TMonoid)`.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of elements in the indexed sequence. |
| `int LevelCount { get; }` | The number of precomputed window rows — `floor(log2(Count)) + 1`, and `0` for an empty table. Row `k` holds the fold of every window of length `2ᵏ`. |
| `T Aggregate { get; }` | The fold of every element — `Query(0, Count)`, and `Identity` for an empty table. `O(1)`, unlike `SegmentTree.Aggregate`. |
| `long IndexSizeInBytes { get; }` | The backing array's size: `LevelCount · Count` cells, each `sizeof(T)`. A `long`, because the product can exceed `int.MaxValue` for a wide `T` before the cell count does. For a reference-type `T` it measures the references and nothing they point at, so it is a **floor**: the first row holds your own objects, but every row above holds whatever `Combine` returned, and a lawful idempotent fold may allocate a fresh aggregate per cell (immutable-set union) rather than selecting an operand. |
| `T this[int index] { get; }` | The value at `index`, in `O(1)` — the values are the table's first row, so this is a direct array read. Get-only. |
| `T Query(int start, int endExclusive)` | The fold of the elements in the half-open range `[start, endExclusive)`, in `O(1)`. An empty range yields `Identity`. |
| `Enumerator GetEnumerator()` | Struct enumerator yielding the values in index order (`O(n)` total, over a contiguous slice). |

`Query` takes the same arguments, in the same order, under the same half-open convention as `SegmentTree.Query`, so a caller who discovers their sequence is static can change the type and leave the call sites alone. What is *not* there is the rest of the segment tree's surface: there is no indexer setter, no `Combine`, and no `Clear`. The table is immutable, which is the whole trade.

Index and range arguments are bounds-checked (`ArgumentOutOfRangeException`): `index` must be in `[0, Count)`, and a range must satisfy `0 ≤ start ≤ endExclusive ≤ Count`. Because nothing mutates after construction there is no version counter and an enumerator can never be invalidated, and concurrent readers need no synchronization *as far as the table itself is concerned*. One caveat, the same one [`IntervalTree`](#intervaltreetkey-tvalue-tcomparer) carries: every query calls `TMonoid`, so a monoid that is not itself thread-safe makes concurrent queries unsafe however immutable the table is. The five shipped folds are stateless, so the ordinary case is safe; a stateful monoid — which the two-argument constructor exists to accept — is the caller's to reason about.

### Choosing it

Reach for `SparseTable<T, TMonoid>` when the sequence is **immutable after you build it**, the fold is **idempotent**, and you will query it **many** times — enough to clear the crossover in [What it costs](#what-it-costs). If the sequence changes, this is not the type: there is no point update, and rebuilding costs `O(n log n)` — use [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid). If you will query it only a handful of times, the segment tree's cheaper build wins even on a static sequence. If the fold is addition, a precomputed prefix array answers in `O(1)` with less code and less memory than either. And if the ranges you ask about are short, the array scan beats both — a scan of a few dozen contiguous values never leaves cache. Once built, an instance is safe to share for reading, provided the fold is too — see the member notes above.

### Usage example

```csharp
using Celerity.Collections;

// A finished run's latency history: fixed once the run ends, questioned repeatedly afterwards.
long[] latencies = { 105, 102, 108, 101, 110, 103, 107, 104 };
var history = new SparseTable<long, MinMonoid<long>>(latencies);

Console.WriteLine(history.Query(0, 4));   // 101 — fastest request in the first window
Console.WriteLine(history.Query(4, 8));   // 103 — and in the second
Console.WriteLine(history.Aggregate);     // 101 — fastest overall, in O(1)

// Every one of those is two array reads and one comparison, whatever the window's width.
Console.WriteLine(history.Query(1, 7));   // 101 — a six-wide window costs the same as a two-wide one

// A different fold over the same shape: which flags did every entry in the window still set?
var masks = new SparseTable<int, BitwiseAndMonoid<int>>(new[] { 0b1111, 0b1110, 0b1100, 0b0101 });
Console.WriteLine(Convert.ToString(masks.Query(0, 3), 2));   // 1100

// SumMonoid<long> is deliberately not accepted — a sparse table would double-count the overlap:
// var wrong = new SparseTable<long, SumMonoid<long>>(latencies);   // CS0315: SumMonoid<long> has no
//                                                                 // conversion to IIdempotentMonoid<long>
```

## KdTree&lt;TValue&gt;

```csharp
public sealed class KdTree<TValue> : IReadOnlyList<SpatialPoint<TValue>>
```

A **2-D k-d tree**: a build-once, immutable spatial index over points in the plane. It answers *which point is nearest to this one*, *which points lie within this radius* and *which lie inside this box* without measuring every stored point.

.NET ships nothing for this question. There is no k-d tree, no quadtree, no R-tree and no spatial index of any kind in the BCL — `System.Drawing` ships geometry *primitives* with no index over them, and `System.Numerics` ships vectors, not containers. So the idiomatic answer is an array of points and a loop that measures all of them: `O(n)` per query, on every query.

The sibling range structures index one ordered axis and cannot stand in. [`BTreeSet<T, TComparer>`](#btreesett-tcomparer) orders keys and [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) folds values stored at positions, but neither expresses proximity in two dimensions at once, because there is no total order on the plane under which near points are neighbours — sorting by x puts two points a hair apart vertically at opposite ends of the array.

### The element: `SpatialPoint<TValue>`

```csharp
public readonly struct SpatialPoint<TValue>
{
    public SpatialPoint(double x, double y, TValue? value);

    public double X { get; }
    public double Y { get; }
    public TValue? Value { get; }

    public void Deconstruct(out double x, out double y, out TValue? value);
}
```

Coordinates are `double` rather than a generic numeric type. `INumber<T>` would admit `int` or `float` coordinates, but every query compares *squared* distances, and a squared distance silently overflows an integer type at coordinates a map or a game world reaches easily.

### How it works

The points are permuted into one interleaved coordinate array (`x, y, x, y, …`) and a balanced binary tree is laid over them *implicitly*: the node for the index range `[lo, hi)` sits at its midpoint and its subtree is exactly `[lo, hi)`. Each level splits on the axis the level before it did not — x, then y, then x — and the build puts the median on that axis at the midpoint, so everything left of a node is at or before it on that axis and everything right is at or after.

There are no nodes, no child pointers and no per-point heap object: the whole structure is one coordinate array and one payload array. The coordinates are interleaved (`x, y, x, y, …`) rather than kept in an array per axis, which keeps a node contiguous; that was measured against the split layout and came out inside the run-to-run spread, so it is a simpler invariant rather than a speed win, and the field comment says so. The median is found by **introselect** rather than a full sort, which keeps the build to an *expected* `O(n log n)` rather than the `O(n log² n)` a sort per level would cost — and the depth budget behind the *intro* bounds the **worst** case at that same `O(n log² n)` rather than letting it go quadratic.

That budget earns its keep on an input that is not exotic. A middle-element pivot settles ordered and reverse-ordered data in `log m` passes, but an **organ pipe** — ascending values interleaved with descending ones, which is the shape of any path that goes out and comes back — puts an extreme at the midpoint of every subrange and peels off one element per pass: 4,096 points take 2,048 passes against a budget of 24. After the budget runs out the range is sorted outright and the answer read off it. This mirrors `PartialSort.SelectCore` in `Celerity.Sorting` deliberately, so there is one introselect idea in the library rather than two.

### What the complexity really is

A k-d tree has **no useful worst-case query bound**. An adversarial point set forces every query to visit every node, and even on friendly data the classic `O(log n)` figure for nearest-neighbour is an average over uniformly distributed points, not a guarantee. What *is* guaranteed is that a query visits at most `n` nodes, so each family stays bounded by the hand-written loop it replaces: `O(n)` for the nearest and range queries, whose per-node work is constant, and `O(n log k)` for the k-nearest queries, whose per-candidate work is a sift through the `k`-element heap — the same factor the equivalent hand-rolled bounded-heap scan pays.

The useful statement is empirical, and it is about **selectivity** rather than size: pruning works by discarding subtrees that cannot hold a result, so a query whose answer is a large fraction of the tree prunes little and converges on the scan.

### Two dimensions specifically, not a generic `k`

The dimensionality is a design decision rather than a type parameter. A generic-`k` tree has to take every coordinate as a `ReadOnlySpan<double>` at the API boundary and store an array per point in the layout, which costs exactly the flat-array design this type exists for. The plane is where the .NET workloads above live.

### Constructors

```csharp
public KdTree(IEnumerable<SpatialPoint<TValue>> points)
```

Builds the index. The sequence is read once and copied; when it implements `ICollection<T>` it is sized and copied in one pass.

**Throws:**

- `ArgumentNullException` if `points` is `null`.
- `ArgumentException` if a point has a coordinate that is **not finite**, or that exceeds **`1e153`** in magnitude. A `NaN` coordinate has no position, so it can be neither ordered at build nor measured at query time; an infinite one measures `NaN` against *itself* (`Infinity - Infinity`), so a stored infinite point could not be found even by a query for its own coordinates. The magnitude bound exists because every query compares *squared* distances: past ~`1e153` a squared separation overflows to infinity, at which point two far-apart points compare equal rather than merely losing precision. All three are rejected at build rather than stored as points no query could answer for.

### Methods and properties

| Member | Description |
| --- | --- |
| `Count` | Number of points, counting duplicate coordinates separately. |
| `this[int index]` | The point at that position in the tree's **layout order** — deterministic for a given input, but neither insertion nor spatial order, and an implementation detail. |
| `TryFindNearest(x, y, out point)` | The closest point by Euclidean distance. `false` only for an empty tree or a `NaN` query coordinate. Allocation-free. |
| `TryFindNearest(x, y, maxDistance, out point)` | The closest point no further than `maxDistance` away. The bound **seeds the search's pruning radius**, so a tight bound is materially cheaper than an unbounded query followed by a distance test. |
| `CopyNearest(x, y, destination, destinationIndex = 0)` | Fills the buffer's remaining room with that many nearest points, in ascending distance. Allocation-free. |
| `GetNearest(x, y, count)` | The `count` nearest points in ascending distance. Allocates. |
| `ContainsWithin(x, y, radius)` | Whether any point lies within the (inclusive) radius. Stops at the first match. |
| `CountWithin(x, y, radius)` | How many points lie within the radius. |
| `CopyWithin(x, y, radius, destination, destinationIndex = 0)` | Writes the matches into a caller buffer. Allocation-free. |
| `GetWithin(x, y, radius)` | The matches as an array. Allocates. |
| `ContainsInRectangle(minX, minY, maxX, maxY)` | Whether any point lies inside the **closed** box. Stops at the first match. |
| `CountInRectangle(...)` / `CopyInRectangle(...)` / `GetInRectangle(...)` | The same three tiers for a box query. |
| `GetEnumerator()` | Struct enumerator over every stored point in layout order. |

**Throws:**

- `ArgumentOutOfRangeException` if a radius or distance bound is negative or `NaN`, if `count` is negative, or if `destinationIndex` is outside `[0, destination.Length]`.
- `ArgumentException` if a box's upper edge precedes its lower edge.
- `ArgumentNullException` if a destination buffer is `null`.

### Boundaries, ties and `NaN`

- **Radius and distance bounds are inclusive.** A point exactly `r` away is within radius `r`, and `CountWithin(x, y, 0)` counts the points exactly at `(x, y)`.
- **The box is closed** on all four edges, so a degenerate box with `minX == maxX` matches the points on that line.
- **Ties are unspecified.** Which of several equidistant points a nearest query returns, and the relative order of equidistant results, are not part of the contract. The *distances* are.
- **A `NaN` query coordinate matches nothing**: the nearest queries return `false` and the range queries return empty. Stored coordinates can never be `NaN`, infinite, or past the magnitude bound. *Query* coordinates are not range-checked — that would be a per-query cost for a case no real coordinate system reaches — so a query beyond the same magnitude yields distances the type cannot order.
- **The domain has a floor as well as a ceiling**, documented rather than enforced because no build-time check could see it: a separation below roughly `1e-162` squares below the smallest subnormal and underflows to zero, so two points that close are indistinguishable from coincident ones. Points that genuinely coincide are unaffected. Comparing squared distances is what keeps every query off the square root; paying a scaled comparison on the hot path to resolve separations no coordinate system produces is not a trade this type makes.
- **Duplicate coordinates stay distinct.** Two points at the same position are two entries and every query reports both.
- **Match order is unspecified** for the radius and box queries; only `GetNearest` and `CopyNearest` order their results, by ascending distance.

### Allocation-free and convenience tiers

`TryFindNearest`, the `Contains` and `Count` members and the three `Copy` methods allocate nothing at all. `GetNearest`, `GetWithin` and `GetInRectangle` are the convenience tier and allocate the result array; the two range ones walk the tree twice, once to size the array exactly and once to fill it.

The k-nearest copy tier is allocation-free by a small trick worth knowing about: the caller's buffer *is* the search's bounded max-heap, and each candidate's distance is recomputed from its own stored coordinates rather than parked in a parallel array — five floating-point operations against the cache miss that array would cost. The results are heapsorted in place at the end, which is where the ascending order comes from.

All queries share two traversals — one for the range queries, generic over both a `struct` region and a `struct` visitor, and one for the nearest queries — so the JIT specializes each per call site and inlines the per-match work rather than paying a delegate or an interface call per hit.

### Build-once

The tree is immutable; adding a point means building a new one, as with `FrozenCelerityDictionary<TValue>` and [`RankSelectBitVector`](#rankselectbitvector). Keeping a k-d tree balanced under insertion needs periodic subtree rebuilds, which is a different type with a different cost profile, not an overload of this one.

Because nothing mutates, enumeration is never invalidated and concurrent readers need no synchronization — and unlike the comparer-parameterized trees there is no caveat to attach to that, since every query is arithmetic on `double` and calls nothing the caller supplied.

### Choosing it

Reach for `KdTree<TValue>` when you build a set of points once and then query it for proximity **repeatedly** — nearest store, driver or sensor to a coordinate; viewport and map-tile culling; collision broadphase; the neighbour queries inside k-means and DBSCAN; snap-to-nearest in an editor; duplicate-coordinate detection.

Do not reach for it when the points **change constantly** — it is build-once, and rebuilding per frame costs more than the queries save — or when you have only a **few thousand points**, where the measurements below put a hand-rolled sorted scan roughly level with it. If your queries only ever discriminate on **one** axis, an ordered array and a binary search is the smaller tool.

### The documented BCL-beating workload

Against the array-and-a-loop the BCL leaves you with, at 100,000 uniformly scattered points and 1,000 queries, the nearest-neighbour query is **348x** faster and the radius query **53x** — measured on CI's same-runner A/B; the full table, and the important caveat beside it, are on the [benchmarks page](../benchmarks.md#spatial-index).

The caveat is that a **hand-rolled** partial index does much better than the naive scan: order the points by x, binary-search to the query's x and work outward, abandoning each direction once the horizontal gap alone exceeds the best distance so far. That is a real optimization and effectively a one-dimensional spatial index, and against it the tree's margin is **2.5x** on the nearest query and **3.5x** on the radius one rather than two orders of magnitude — falling to 1.4x and to nothing at all at 1,000 points. Both baselines are measured, and the second is the one to judge the type by.

### Usage example

```csharp
using Celerity.Collections;

// A depot network, indexed once and queried per request.
var depots = new KdTree<string>(new[]
{
    new SpatialPoint<string>(51.51, -0.13, "London"),
    new SpatialPoint<string>(53.48, -2.24, "Manchester"),
    new SpatialPoint<string>(55.95, -3.19, "Edinburgh"),
    new SpatialPoint<string>(52.49, -1.89, "Birmingham"),
});

// Which depot serves this address?
if (depots.TryFindNearest(52.20, -2.00, out SpatialPoint<string> nearest))
    Console.WriteLine(nearest.Value);                  // Birmingham

// The three closest, nearest first — for a fallback list.
foreach (SpatialPoint<string> depot in depots.GetNearest(52.20, -2.00, 3))
    Console.WriteLine(depot.Value);                    // Birmingham, Manchester, London

// Everything inside a delivery radius, counted without allocating.
Console.WriteLine(depots.CountWithin(53.00, -2.00, 1.5));   // 2 — Manchester and Birmingham

// Everything inside the current map viewport, into a buffer you own.
var visible = new SpatialPoint<string>[4];
int shown = depots.CopyInRectangle(51.0, -3.0, 54.0, 0.0, visible);
Console.WriteLine(shown);                              // 3

// A tight bound is not just a filter — it prunes the search.
Console.WriteLine(depots.TryFindNearest(0, 0, maxDistance: 1, out _));   // False
```

## SpatialGrid&lt;TValue&gt;

```csharp
public sealed class SpatialGrid<TValue> : IReadOnlyCollection<SpatialPoint<TValue>>
```

A **mutable uniform-cell spatial index** over points in the plane: constant-time `Move` and `Remove`, amortized constant-time `Add`, and radius, rectangle and nearest queries that touch only the cells the query covers. It is the counterpart to [`KdTree<TValue>`](#kdtreetvalue) for points that **move**, and it shares that type's element, [`SpatialPoint<TValue>`](#the-element-spatialpointtvalue).

`KdTree` is build-once and its own documentation says where that leaves you: *do not reach for it when the points change constantly — it is build-once, and rebuilding per frame costs more than the queries save*. That is a hole the docs point at and nothing filled, and it is the **commonest** spatial workload rather than an edge case — game entities and projectiles, drivers and couriers on a map, cursors and drag targets, particles in a simulation, agents in a model. All of them move every tick, and all of them ask *what is near me* every tick. .NET has nothing here either.

### The baseline is not a strawman

What a caller writes instead is a bucketed grid:

```csharp
var cells = new Dictionary<(int, int), List<Entity>>();
```

Insert by `(x / cellSize, y / cellSize)`, query by walking the cells the radius covers. That is a genuinely reasonable structure — the same cell idea, the same query shape — and it is the baseline this type is measured against, not the linear scan. What it costs is a tuple hash and a bucket probe per cell touched, a `List<T>` object per occupied cell, and a pointer chase into it. One honest qualification the benchmark insists on: in steady state neither side allocates, because a cell that empties keeps its list, so the difference is resident memory and per-cell work rather than garbage.

### How it works

A populated grid is three arrays and no per-cell or per-entry object. One holds the cells' list heads; one holds fixed-size entry records — coordinates, owning cell, and the two links that thread the entry through its cell's **intrusive doubly-linked list**; and one holds the payloads, kept separate precisely so the cell walk never touches them and a query reads coordinates and links without dragging `TValue` through the cache.

The double links are what make `Remove` and a cell-crossing `Move` unlink in constant time instead of scanning the cell to find the predecessor. A vacated slot goes on a free list and is reused by the next `Add`.

The world rectangle and the cell size are **declared up front**, which buys a dense cell array and index arithmetic in place of hashing a cell key. A point outside the declared world is *clamped* into the nearest edge cell rather than rejected: the clamp is monotone, and a query's own cell range is clamped the same way, so every query stays exactly correct — but a population that drifts outside piles onto the edge cells and degrades to a scan of them.

### Handles

```csharp
public readonly struct SpatialGridHandle : IEquatable<SpatialGridHandle>
```

`Add` returns a handle, and `Move` / `Remove` / `TryGetPoint` take one. That is what makes `Move` a coordinate write plus — only when the point crossed a cell boundary — an unlink and a relink, rather than a search: there is no hash of the coordinates and no comparison of `TValue`, so the type needs no equality contract on its payload and holds duplicates happily. It is the same idea that makes [`IndexedPriorityQueue`](#indexedpriorityqueuetelement-tpriority-thasher)'s decrease-key addressable.

A handle stays valid, addressing the same entry, for as long as that entry is in the grid — through any number of moves, and through other entries being added and removed around it. `Remove` and `Clear` **retire** it: each slot carries a version that is stepped when the slot is vacated, so a stale handle is rejected rather than silently addressing whatever reused the storage. The `default` handle refers to nothing and is always rejected.

A handle belongs to the grid that issued it. Passing one to a *different* `SpatialGrid<TValue>` is a programming error the type cannot detect, because the versions are per-grid — keep handles with their grid, as you would an index into an array.

### The two failure modes

A uniform grid is the right structure for **evenly spread** moving objects and the wrong one for heavily clustered ones. Both are stated on the type rather than left to be discovered:

1. **Non-uniform density.** If most of the population lands in one cell, every query in that neighbourhood degenerates to a scan of that cell.
2. **A query radius much larger than the cell.** The number of cells a query touches grows with the square of `radius / cellSize`, so a wide query over a fine grid is worse than a scan.

The first is worse than "it degrades to a scan", and it is measured rather than rounded to a caveat: on clustered data this type is **1.7x slower than the hand-roll it replaces** in a CI run on .NET 10. Inside a cell the two layouts genuinely differ — the hand-roll walks a contiguous `List<T>` and issues independent loads per candidate, which the processor overlaps, while this type walks an intrusive linked list, so each step is a load that must complete before the next address is known. A cell holding two entries never shows that; a cell holding five hundred is a five-hundred-long chain of dependent cache misses.

**And there is no way out elsewhere in this library**, which was worth measuring rather than assuming. An earlier draft of this page sent clustered points to [`KdTree<TValue>`](#kdtreetvalue), reasoning that pruning adapts to density where a fixed cell size cannot. The measurement does not support it: on clustered *moving* points a per-frame `KdTree` rebuild takes **22% less time than this type**, but still 1.3x the hand-roll's. So the honest advice for heavily clustered points that move is the unflattering one: the bucketed `Dictionary` of contiguous lists wins, and neither type here beats it.

`cellSize` is the knob that trades these against each other, and it is a constructor parameter for that reason: roughly one that puts a handful of points in the average cell, and no smaller than the typical query radius.

### What the complexity really is

`Move`, `Remove` and `TryGetPoint` are `O(1)` outright. `Add` is `O(1)` **amortized**: the one call in a growth cycle that finds the free list empty and the entry array full resizes and copies both backing arrays, which is `O(n)` for that call. A range query is `O(cells touched + points in them)` — a statement about density rather than about `Count`. That is asymptotic and nothing more: the clustered measurement above is the reminder that a matching bound does not mean matching time, since the intrusive list adds a dependent load per candidate that a contiguous bucket does not.

The nearest query expands square rings outward from the query's cell and stops once the next ring's own distance floor cannot beat what it has, so on a populated grid it settles in a handful of rings. On a **sparse** one it can walk out to the world's edge, which is `O(cells)`; pass the `maxDistance` overload when there is a distance beyond which the answer does not interest you, since the bound caps the ring expansion rather than merely filtering the result.

### Constructors

```csharp
public SpatialGrid(double minX, double minY, double maxX, double maxY, double cellSize, int capacity = 0)
```

Creates an empty grid over the world rectangle `[minX, maxX] × [minY, maxY]`, divided into square cells of side `cellSize`. `capacity` pre-sizes the entry storage; it grows as needed. A degenerate world — a point, or a line — is a legal one-cell or one-row grid rather than an error.

**Throws:**

- `ArgumentException` if an upper edge precedes its lower edge.
- `ArgumentOutOfRangeException` if an edge is not finite or exceeds `1e153` in magnitude, if `cellSize` is not a positive finite number, if `capacity` is negative, or if the world and cell size together call for more cells than an array can hold.

### Methods and properties

| Member | Description |
| --- | --- |
| `Count` | Number of points currently in the grid. |
| `CellSize` / `Columns` / `Rows` | The cell side, and how many cells span the world's width and height. Always at least one of each. |
| `MinX` / `MinY` / `MaxX` / `MaxY` | The declared world rectangle. |
| `Add(x, y, value)` | Adds a point and returns its handle. `O(1)` amortized — the call that grows the entry array is `O(n)`. |
| `Move(handle, x, y)` | Relocates the entry. `O(1)`: two coordinate writes, plus an unlink and relink only if the cell changed. |
| `Remove(handle)` | Removes the entry and retires the handle. `O(1)`. |
| `TryGetPoint(handle, out point)` | Reads the point back, or `false` when the handle is not live. Also the way to test a handle without risking an exception. |
| `Clear()` | Removes every entry and retires every handle. Storage is kept and returned to the free list. |
| `ContainsWithin(x, y, radius)` | Whether any point lies within the (inclusive) radius. Stops at the first match. |
| `CountWithin(x, y, radius)` | How many points lie within the radius. |
| `CopyWithin(x, y, radius, destination, destinationIndex = 0)` | Writes the matches into a caller buffer. Allocation-free. |
| `GetWithin(x, y, radius)` | The matches as an array. Allocates. |
| `ContainsInRectangle(minX, minY, maxX, maxY)` | Whether any point lies inside the **closed** box. Stops at the first match. |
| `CountInRectangle(...)` / `CopyInRectangle(...)` / `GetInRectangle(...)` | The same three tiers for a box query. |
| `TryFindNearest(x, y, out point)` | The closest point by Euclidean distance. `false` only for an empty grid or a `NaN` query coordinate. |
| `TryFindNearest(x, y, maxDistance, out point)` | The closest point no further than `maxDistance` away. The bound **caps the ring expansion**, so it is materially cheaper than an unbounded query followed by a distance test. |
| `GetEnumerator()` | Struct enumerator over every live entry, in an unspecified order. |

**Throws:**

- `ArgumentException` if a handle does not address a live entry of this grid, or if a box's upper edge precedes its lower edge.
- `ArgumentOutOfRangeException` if a coordinate passed to `Add` or `Move` is not finite or exceeds `1e153` in magnitude, if a radius or distance bound is negative or `NaN`, or if `destinationIndex` is outside `[0, destination.Length]`. **Query** coordinates are not range-checked — see below.
- `ArgumentNullException` if a destination buffer is `null`.

### Boundaries, ties and `NaN`

- **Radius, distance bounds and the box are inclusive**, matching `KdTree`: a point exactly `r` away is within radius `r`, and a degenerate box matches the points on its line.
- **Stored coordinates must be finite and at most `1e153` in magnitude** — the same domain `SpatialPoint<TValue>` documents, and for the same reason: every query compares *squared* distances, and past that bound a squared separation overflows and two far-apart points stop comparing as far apart. `Add` and `Move` reject anything outside it.
- **The domain has a floor as well as a ceiling**, documented rather than enforced because no check could see it, and identical to [`KdTree<TValue>`](#kdtreetvalue)'s: a separation below roughly `1e-162` squares below the smallest subnormal and underflows to zero, so two points that close are indistinguishable from coincident ones *by the distance test*, and a nearest query may order them arbitrarily. Whether a query even **reaches** the other point is a second question with no promise attached — the cell range comes from the same coordinates, so two points astride a cell boundary at that separation are in different cells and a zero-radius query visits only one. Below this scale the type says nothing either way. Points that genuinely coincide are unaffected.
- **Query coordinates are *not* range-checked**, exactly as on [`KdTree<TValue>`](#kdtreetvalue) — that would be a per-query cost for a case no real coordinate system reaches. One beyond the same magnitude does not throw; it yields distances the type cannot order, so the answer is meaningless rather than merely imprecise.
- **A `NaN` query coordinate matches nothing**: the nearest queries return `false` and the range queries return empty. That is the one query coordinate that *is* special-cased.
- **Ties are unspecified.** Which of several equidistant points a nearest query returns is not part of the contract; the *distance* is.
- **Duplicate coordinates stay distinct.** Two points at the same position are two entries with two handles, and every query reports both.
- **Match order is unspecified** for the radius and box queries.

### Mutation and enumeration

Enumeration yields every live entry in slot order — deterministic for a given sequence of operations, but neither insertion nor spatial order, and an implementation detail. It is invalidated by `Add`, `Remove` and a `Clear` that removes something.

`Move` deliberately does **not** invalidate it. Moving neither adds nor removes an entry nor changes which slot holds it, so the sequence an enumerator is walking is unaffected — an entry not yet reached is simply reported at its new position. That is the family's own rule (an operation that changes nothing about the sequence must not invalidate) applied to the operation this type exists for.

### Capacity only grows, and k-nearest is absent

There is no `TrimExcess`: a handle *is* a position in the entry array, so compacting it would invalidate every handle a caller is holding, which is the one thing this type promises not to do. `Clear` retires all outstanding handles and returns the storage to the free list for reuse, but keeps it.

There is no k-nearest query either. Bounding a ring search by the *k*-th best rather than the best turns it into a heap walk whose ring bound is much weaker, and the workload this type exists for — one proximity query per moving entity per frame — is a radius query. Use `CopyWithin`, or `KdTree<TValue>` when the point set is static enough to build.

### Choosing it

Reach for `SpatialGrid<TValue>` when the points **move** and you query them as often as you move them, and when they are spread reasonably evenly over a world whose extent you can declare.

Reach for [`KdTree<TValue>`](#kdtreetvalue) instead when the point set is **static** enough to build once, when you need **k-nearest** rather than a radius, or when there is no natural world rectangle to declare. Clustered moving points are no reason to reach for it on their own: a per-frame rebuild takes 22% less time than this type there, but both lose to the hand-roll, which is the one to use.

### The documented BCL-beating workload

The unit is a **frame**: move 10% of the population, then run one radius query per moved entity. `SpatialGridBenchmark` measures that against the `Dictionary<(int, int), List<int>>` hand-roll above and against rebuilding a `KdTree` each frame, at 1,000 and 100,000 entities over a 10,000-unit square with a 30-unit cell and a 25-unit query radius — the cell sized just over the radius, which is the tuning rule the type documents. At 100,000 entities the frame measures **5.0x** the hand-roll and **13.3x** the per-frame `KdTree` rebuild, on CI's same-runner A/B. Note how little room that leaves: the issue's hard bar was ≥5x, and 9.83 ms / 1.96 ms is 5.02x — cleared by 0.4%, against a combined run spread of about 1.5%. Met, but marginally.

**The margin is a property of how full the cells are, not of the type**, and the [benchmarks page](../benchmarks.md#moving-points) carries that next to the headline rather than underneath it. Both structures walk the same cells and run the same distance test on the same candidates; everything gained here is *per cell*, so the ratio is per-cell overhead against per-candidate work and it collapses as the cells fill. The figure above is the broadphase shape — about one point per cell, about two matches per query — measured on .NET 8. `SpatialGridShapeBenchmark` in the extended suite measures that shape and two denser ones, plus a per-frame `KdTree` rebuild for each, and a single CI run of it on .NET 10 puts the broadphase shape at **2.3x**. At ten points per cell and twenty-five matches, with the cell size still tuned to the radius, the hand-roll is already ahead: **0.86x**. On clustered points it is **0.60x** and the hand-roll wins outright. Full tables are on the [benchmarks page](../benchmarks.md#moving-points).

### Usage example

```csharp
using Celerity.Collections;

// A world 10,000 units square, in 100-unit cells — roughly the query radius, which is the tuning rule.
var world = new SpatialGrid<string>(0, 0, 10_000, 10_000, cellSize: 100, capacity: 4);

SpatialGridHandle courier = world.Add(120, 340, "courier-7");
SpatialGridHandle rider   = world.Add(180, 300, "rider-3");
world.Add(9_000, 9_000, "depot");

// Every tick: move what moved. No search, no rehash — the handle addresses the entry directly.
world.Move(courier, 150, 320);

// ...then ask what is near it, without allocating.
Console.WriteLine(world.CountWithin(150, 320, 90));          // 2 — the courier itself and the rider

var nearby = new SpatialPoint<string>[8];
int found = world.CopyWithin(150, 320, 90, nearby);
Console.WriteLine(found);                                     // 2

// Nearest, with a bound that caps the search rather than just filtering it.
if (world.TryFindNearest(150, 320, maxDistance: 200, out SpatialPoint<string> closest))
    Console.WriteLine(closest.Value);                         // courier-7

Console.WriteLine(world.TryFindNearest(5_000, 5_000, maxDistance: 100, out _));   // False

// Everything in the current viewport.
Console.WriteLine(world.CountInRectangle(0, 0, 1_000, 1_000)); // 2

// Removing retires the handle: it is rejected afterwards rather than addressing a recycled slot.
world.Remove(rider);
Console.WriteLine(world.TryGetPoint(rider, out _));           // False
```

## RTree&lt;TValue&gt;

```csharp
public sealed class RTree<TValue> : IReadOnlyList<SpatialBox<TValue>>
```

An **R-tree**: a build-once, immutable spatial index over axis-aligned *rectangles*. It answers *which of these boxes overlap this box* and *which contain this point* without testing every stored box.

.NET ships nothing for this question either. There is no R-tree, no bounding-volume hierarchy and no spatial index of any kind in the BCL — `System.Drawing` ships a `Rectangle` with an `IntersectsWith` on it and no index over a *collection* of them. So the idiomatic answer is an array of boxes and a loop that tests all of them: `O(n)` per query, on every query.

[`KdTree<TValue>`](#kdtreetvalue) cannot stand in. A point index answers *what is near this coordinate*; it has nothing to say about an object that **occupies an area**, because a box can overlap the query while its centre sits far outside it — a long thin road segment crossing the viewport is the ordinary case, not a contrived one. That is the two-dimensional form of exactly the argument that made [`IntervalTree`](#intervaltreetkey-tvalue-tcomparer) necessary next to `BTreeSet` on one axis.

### The element: `SpatialBox<TValue>`

```csharp
public readonly struct SpatialBox<TValue>
{
    public SpatialBox(double minX, double minY, double maxX, double maxY, TValue? value);

    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }
    public TValue? Value { get; }

    public void Deconstruct(out double minX, out double minY, out double maxX, out double maxY, out TValue? value);
}
```

The edges are **closed**: a box covers `[MinX, MaxX] × [MinY, MaxY]`, so two boxes sharing only an edge or a corner do overlap and a point exactly on an edge is inside. A box may be degenerate — equal edges make it a point, equal edges on one axis make it a segment — which is deliberate, since that is how a point is filed alongside extents in the same index.

Coordinates are `double`, matching `SpatialPoint<TValue>` so the two spatial element types agree at the boundary. Unlike the point, nothing here is ever squared — every query is a comparison — so there is **no magnitude bound**; only finiteness and non-inverted edges are required.

### How it works

The boxes are permuted by **STR (Sort-Tile-Recursive) packing** and a fixed-fanout tree (16 children) is laid over them *implicitly*: leaf `i` owns entries `[i×16, i×16+16)`, and a node at any level above owns the same fixed run of the level below it. There are no per-node heap objects and no child pointers — the whole structure is one flat array of entry extents, one payload array, and one flat array of node bounding boxes with the leaf level first and the root last.

STR is what makes the implicit layout legitimate. Sorting a level by centre-x, cutting it into `√(node count)` vertical slices and sorting each slice by centre-y puts spatially near boxes at adjacent indices, so a run of consecutive entries has a **tight** bounding box rather than an arbitrary one. The `√` is what leaves the tiles roughly square, which is what keeps a node's box tight in *both* axes instead of one.

The packing is applied **recursively from the root down** rather than once per level, which is what keeps the tree implicit: the tiling at the root partitions the entries into the subtree-sized runs its children own, and each run is then tiled again for the level below. A sort per level makes the build `O(n log n)` times the level count — five sorts at 100,000 boxes — which is the price of the index and what a caller amortizes by querying it repeatedly.

The sort is `Array.Sort` over a `(double[] keys, SpatialBox<TValue>[] items)` pair rather than an `IComparer<SpatialBox<TValue>>`, which would box on the way in and pay an interface call per comparison on the one path whose whole cost *is* comparisons. Centres are computed as `0.5·min + 0.5·max` rather than `(min + max) / 2`, which cannot overflow for any pair of finite doubles.

### What the complexity really is

An R-tree has **no useful worst-case query bound**. Overlapping node boxes mean a query can descend into several children at each level, and an adversarial box set forces it into all of them. What *is* guaranteed is that a query visits each node and each entry at most once, so every family is `O(n)` — bounded by the hand-written loop it replaces rather than by anything worse.

The useful statement is empirical and about **selectivity**: pruning discards subtrees whose bounding box misses the query, so a query whose answer is a large fraction of the tree prunes little and converges on the scan.

### The shape of the data — measured, and not what the received wisdom says

The standard advice is that an R-tree earns its keep only when **extents vary by orders of magnitude** — a few huge boxes among many small ones, which is what real map and scene data looks like — and that for boxes of roughly **uniform** size a bucketed uniform-cell grid is the simpler and faster answer, because then a cell size exists that fits them all.

`RTreeShapeBenchmark` measures that rather than repeating it, with a bucketed grid as its own arm, and **it does not hold on query cost**. At 100,000 boxes and 1,000 queries:

| Extents | vs sorted hand-roll | vs bucketed grid |
| --- | --- | --- |
| Varying (three orders of magnitude) | 10.0x | 1.30x |
| Uniform | **13.4x** | **3.01x** |

Both shapes hold the same **mean extent** (the log-uniform range's arithmetic mean, 72.3), so they carry the same expected box area and the same grid cell size, and the control varies only the spread. An earlier version used the *geometric* mean instead and was confounded: those boxes had 21x less area, which shrank the grid's cells and made it walk 48 cells per query instead of 2.3. The conclusion survived the correction and strengthened — but it was not established until the control stopped moving two things at once.

The R-tree's margin is *widest* on the shape it was expected to give way on. An R-tree's node boxes get **tighter** as the extents get more alike, so the same query settles in a shorter descent — the tree goes from 1.71 ms to 0.74 ms across the two shapes. The grid barely moves (2.21 ms to 2.24 ms), because with the mean extent held equal its cell size is the same on both and its query cost is dominated by the cells a query covers rather than the boxes in them.

The honest qualification is that a grid's cell size is a tuning knob, and this one is sized by the data (twice the mean extent, the standard heuristic) rather than by the query; a grid tuned to a known query size would close some of that gap. **What is not supported is the flat claim that uniform extents belong to the grid.** The real reason to reach for a grid is that it is *mutable* and this type is not.

The same benchmark also settles the **packing** choice rather than assuming it: against ordering the boxes along a Hilbert curve and cutting the result into runs — the standard alternative, on a common harness where only the permutation differs — sort-tile is 1.04x ahead on varying extents and 1.21x ahead on uniform ones.

### Constructors

```csharp
public RTree(IEnumerable<SpatialBox<TValue>> boxes)
```

Builds the index. The sequence is read once and copied; when it implements `ICollection<T>` it is sized and copied in one pass.

**Throws:**

- `ArgumentNullException` if `boxes` is `null`.
- `ArgumentException` if a box has a coordinate that is **not finite**, or an **upper edge that precedes its lower edge**. A `NaN` edge fails every comparison, so such a box could not be found even by a query for its own extent; an infinite one would overlap every query while giving the packing a centre it cannot order. An inverted box describes no region at all.

### Methods and properties

| Member | Description |
| --- | --- |
| `Count` | Number of boxes, counting duplicate extents separately. |
| `this[int index]` | The box at that position in the tree's **packed order** — deterministic for a given input, but neither insertion nor spatial order, and an implementation detail. |
| `TryGetBounds(out minX, out minY, out maxX, out maxY)` | The bounding box of every stored box, read straight off the root, so it costs nothing. `false` for an empty tree. The cheapest way to reject a query that cannot match anything. |
| `ContainsOverlapping(minX, minY, maxX, maxY)` | Whether any stored box overlaps the **closed** query box. Stops at the first match. |
| `CountOverlapping(...)` | How many stored boxes overlap the query. |
| `CopyOverlapping(..., destination, destinationIndex = 0)` | Writes the matches into a caller buffer. Allocation-free. |
| `GetOverlapping(...)` | The matches as an array. Allocates. |
| `ContainsAtPoint(x, y)` | Whether any stored box contains the point, edges included. Stops at the first match. |
| `CountAtPoint(x, y)` / `CopyAtPoint(...)` / `GetAtPoint(x, y)` | The same three tiers for a point query. |
| `GetEnumerator()` | Struct enumerator over every stored box in packed order. |

**Throws:**

- `ArgumentException` if a query box's upper edge precedes its lower edge.
- `ArgumentOutOfRangeException` if `destinationIndex` is outside `[0, destination.Length]`, or an indexer index is outside `[0, Count)`.
- `ArgumentNullException` if a destination buffer is `null`.

### Boundaries, degenerate boxes and `NaN`

- **Edges are closed** on all four sides, so boxes touching along an edge or at a corner do overlap, and a point exactly on an edge is inside. That is also what makes a point query an overlap query against a degenerate box rather than one that matches nothing.
- **Degenerate boxes are legal.** Equal edges on both axes store a point; equal edges on one axis store a segment. Both are indexed and queried like any other extent.
- **A `NaN` query coordinate matches nothing** — it fails every comparison, so the query prunes the root and reports nothing rather than throwing. Stored coordinates can never be `NaN` or infinite.
- **Duplicate extents stay distinct.** Two boxes with the same edges are two entries and every query reports both.
- **Match order is unspecified** for every query. There is no distance ordering here to fall back on, as there is for a nearest query.
- **Writing stops when the buffer is full**, so a `Copy*` return value equal to the remaining room may mean the matches were truncated. Size the buffer with the matching `Count*` when every match is needed.

### Allocation-free and convenience tiers

The `Contains` and `Count` members and the two `Copy` methods allocate nothing at all. `GetOverlapping` and `GetAtPoint` are the convenience tier and allocate the result array, walking the tree twice — once to size the array exactly and once to fill it.

All queries share **one** traversal, generic over a `struct` visitor, so the JIT specializes it per call site and inlines the per-match work rather than paying a delegate or an interface call per hit. There is one query *region* rather than two, because a point query is an overlap query against a degenerate box and splitting them would buy nothing.

### Build-once

The tree is immutable; adding a box means building a new one, as with [`KdTree<TValue>`](#kdtreetvalue), `FrozenCelerityDictionary<TValue>` and [`RankSelectBitVector`](#rankselectbitvector). Keeping an R-tree balanced under insertion needs node splits and reinsertion, which is a different type with a different cost profile, not an overload of this one.

Because nothing mutates, enumeration is never invalidated and concurrent readers need no synchronization, with no comparer caveat to attach to that: every query is a comparison on `double` and calls nothing the caller supplied.

### Choosing it

Reach for `RTree<TValue>` when you build a set of **sized** objects once and then query it **repeatedly** — collision broadphase for bodies with an extent rather than particles; map label and marker placement; hit-testing a UI or a canvas; viewport culling of sized objects; spatial joins between two box sets.

Do not reach for it when the extents **change every frame** — it is build-once, and rebuilding per frame costs more than the queries save, which is the case a mutable bucketed grid exists for. Do not reach for it for **points** — that is [`KdTree<TValue>`](#kdtreetvalue), which additionally answers nearest-neighbour, a question an extent index does not. And do not reach for it for **a few thousand boxes**, where the measurements below put a hand-rolled sorted scan nearly level with it.

Note that *uniform* extents are **not** a reason to avoid it, despite the received wisdom — see the section above, where that claim is measured and does not survive.

### The documented BCL-beating workload

At 100,000 boxes whose extents span three orders of magnitude, 1,000 queries per measurement:

| Query | Selectivity | vs naive scan | vs sorted hand-roll |
| --- | --- | --- | --- |
| Overlap (`CountOverlapping`) | 0.0835% (83.5 matches) | **141x** | **9.6x** |
| Point (`CountAtPoint`) | 0.0050% (5.04 matches) | **240x** | **10.6x** |

All figures are from CI's same-runner A/B on `ubuntu-latest` rather than a development machine, which matters here: the two disagreed on the *sign* of the 1,000-box point comparison below.

**The two rows are not like-for-like.** The query box is tuned so the overlap query lands on the ~0.1% the kill criterion names; a point query has no such knob, because its answer size is fixed by the extents alone. On this distribution it is twenty times more selective, which flatters its ratio — a more selective query prunes more. Raising it to 0.1% would need boxes that blanket the map, and would drag the overlap arm far above 0.1% in the process, so the difference is inherent rather than an oversight. `RTreeBenchmark` fails its own run if either figure drifts out of band.

The second column is the honest one, and it was the bar set **before** implementation: the hand-roll orders the boxes by `minX`, binary-searches to `query.minX` less the widest stored box, and scans forward while `minX` stays at or below `query.maxX`. That is effectively a one-dimensional R-tree, and the second dimension plus the extent hierarchy are the whole of what this type adds over it.

Building the index costs **~144x** what merely copying the box array costs (436 µs → 62.6 ms), which is what the queries above amortize. A sort per level is what "Sort-Tile-Recursive" costs, and the multiple is much worse on CI than on a development machine because the hosted runner's array copy is quicker and its sorts slower.

**The small-`n` crossover is real, and on the point query it goes negative.** At 1,000 boxes the margin against that hand-roll falls to **1.48x** on the overlap query, and the point query **loses outright at 0.91x** — the scan is ahead. The index has not paid for its indirection at that size, and a slab scan over a thousand boxes is a handful of cache lines. And the ratios track **selectivity**: a query ten times wider narrows the gap considerably, because a query answering with much of the tree prunes little.

Figures are measured in `RTreeBenchmark`; the [benchmarks page](../benchmarks.md#extent-index) carries the same table.

### Usage example

```csharp
using Celerity.Collections;

// Map features, indexed once and queried per frame. Note the extents: a country-sized box
// alongside street-sized ones is exactly the shape this type is for.
var features = new RTree<string>(new[]
{
    new SpatialBox<string>(-8.6, 49.9, 1.8, 60.9, "United Kingdom"),
    new SpatialBox<string>(-0.51, 51.28, 0.33, 51.69, "Greater London"),
    new SpatialBox<string>(-0.14, 51.50, -0.12, 51.51, "Covent Garden"),
    new SpatialBox<string>(-3.20, 55.94, -3.18, 55.96, "Edinburgh Old Town"),
});

// Which features cover this coordinate? Every enclosing extent, whatever its size.
foreach (SpatialBox<string> feature in features.GetAtPoint(-0.13, 51.51))
    Console.WriteLine(feature.Value);        // United Kingdom, Greater London, Covent Garden

// Which features are visible in the current viewport, counted without allocating.
Console.WriteLine(features.CountOverlapping(-1.0, 51.0, 0.5, 52.0));   // 3

// Hit-testing: stop at the first match rather than collecting them all.
Console.WriteLine(features.ContainsAtPoint(-3.19, 55.95));             // True

// Into a buffer you own, on a hot path.
var visible = new SpatialBox<string>[8];
int shown = features.CopyOverlapping(-4.0, 55.0, 2.0, 61.0, visible);
Console.WriteLine(shown);                              // 2 — the UK and Edinburgh Old Town

// The root's extent, free — the cheapest way to reject a query outright.
features.TryGetBounds(out double minX, out double minY, out double maxX, out double maxY);
Console.WriteLine($"{minX}, {minY} .. {maxX}, {maxY}");                // -8.6, 49.9 .. 1.8, 60.9
```

## HnswIndex&lt;TValue, TDistance&gt;

```csharp
public sealed class HnswIndex<TValue, TDistance> : IReadOnlyList<TValue>
    where TDistance : struct, IVectorDistance
```

An **approximate nearest-neighbour index** over fixed-length `float` vectors: embeddings for retrieval and RAG, recommendation candidates, image or audio fingerprints, near-duplicate rows. Given a query vector it returns the `k` stored vectors nearest to it, after looking at several hundred of them rather than all `n`.

.NET has no nearest-neighbour index at any dimension. [`KdTree<TValue>`](#kdtreetvalue) and the other spatial types here index only the plane, and a space-partitioning tree stops pruning past a dozen or so dimensions anyway, because every query box then touches nearly every cell. So at 64 to 1,536 dimensions the alternative is the **exact scan**: measure every stored vector, keep the best `k`. That is `O(n · d)` a query, which is about half a millisecond at 100,000 64-dimensional vectors.

### How it works

The index is a **Hierarchical Navigable Small World** graph (Malkov & Yashunin, *IEEE TPAMI* 2018), the structure behind hnswlib, FAISS's `IndexHNSW`, pgvector and Lucene's vector search. Every vector is a node linked to up to `M` near neighbours (`2 · M` on the base layer). Each node also gets a random top layer, drawn so that each layer holds about `1 / M` of the one below it, which makes the upper layers a sparse express network over the dense base.

A query walks greedily down from the top layer, moving to whichever neighbour is nearer, and then runs a best-first search of the base layer that keeps the `EfSearch` nearest nodes it has seen and stops once no unexplored node can beat them. Adding a vector runs the same search with `EfConstruction` as its width, then links the new node to a diverse subset of what it found: a candidate is skipped when it is nearer to an already chosen neighbour than to the new node, so the links point in different directions.

The textbook heuristic can cut nodes off: re-selecting a full row can drop a node's every way in, after which no search, however wide, returns it. The randomized suites found that within minutes, on small `M` and on duplicate-heavy data, so the index adds three things:

- **A spanning tree whose links are never dropped.** Each new node takes a base-layer parent — the nearest node its search found that has fewer than `M` children, or, if none has, the node added just before it — and the links between a node and its parent, in both directions, survive every re-selection. Every node can walk up to the root and back down, so the base layer is strongly connected.
- **A full neighbour row loses exactly one link.** Re-selection tops the row back up with the nearest of the candidates the heuristic passed over, rather than shrinking it to its diverse core.
- **Under `SquaredEuclideanDistance`, a duplicate never costs a node links.** A candidate at distance zero from a neighbour already chosen is the same point again and adds no direction, so the heuristic passes over it; a new node's row is topped up with those duplicates, but not with candidates rejected for pointing the same way, which measurably cost recall. `CosineDistance` and `DotProductDistance` can leave a vector a rounding error away from its own copy. A copy of a neighbour already chosen then counts as pointing the same way and is passed over, so a new node can get fewer links; a new node that is itself a copy sits exactly as far from its copies as they sit from each other, so it keeps them all and fills its row with them. On duplicate-heavy data, narrow searches lose a little recall. Reachability does not depend on this: the spanning tree provides it.

### The answer is approximate

A search can miss a true neighbour, and nothing reports when it did. The measure is **recall**: the fraction of the true `k` nearest that a search returns. On the benchmark's embedding-shaped data (64 dimensions, 100 Gaussian clusters, 100,000 vectors), over 4,800 distinct queries per width, recall@10 measured:

| `EfSearch` | Recall@10 | Query time vs. the exact scan |
| --- | --- | --- |
| 16 | 0.857 | 44x faster |
| 32 | 0.956 | 28x faster |
| **64 (default)** | **0.992** | **16x faster** |
| 128 | 0.999 | 10x faster |

These are a development machine's Stopwatch figures, with every query timed once, so no width reruns queries the caches have already seen; the benchmark section below has BDN's. Raise `EfSearch` for recall, lower it for speed; it can be changed between queries and does not change the graph. A higher `M` or `EfConstruction` builds a better graph, more slowly and, for `M`, with more memory.

Because the spanning tree keeps every node reachable, a search whose width covers the index — `EfSearch` at least `Count` — keeps every node it can reach, which is all of them, and so returns the **exact** answer (with ties broken arbitrarily). That is a scan with extra steps, not a mode to run in; it is what the randomized suites check on every build, and what over 200,000 generated indexes, duplicate-heavy ones included, confirmed during development. At practical widths the answer is approximate as described above. When the exact answer matters, scan.

### The metric: `IVectorDistance`

```csharp
public interface IVectorDistance
{
    float Compute(ReadOnlySpan<float> x, ReadOnlySpan<float> y);
}
```

The metric is a struct passed as a generic argument, the same rule as the hashers: the JIT specializes the index for it and inlines the distance into the search loop. A smaller result is nearer. Three ship, each computed with `Vector<float>`:

| Metric | Computes | Use it for |
| --- | --- | --- |
| `SquaredEuclideanDistance` | `Σ (xᵢ − yᵢ)²` | Raw feature vectors and coordinates. The root is skipped, since it does not change which vector is nearest. |
| `CosineDistance` | `1 − (x · y) / (‖x‖ ‖y‖)` | Vectors whose length means nothing. A zero vector is at distance `1` from everything, itself included; vectors so small that their component products underflow a `float` are recomputed in `double`, so they keep their direction. |
| `DotProductDistance` | `1 − x · y` | Embeddings already normalised to unit length, where it equals the cosine distance without the two norms. |

`DotProductDistance` on vectors that are *not* unit length still orders by inner product, but the result can be negative and the graph's neighbour selection assumes something close to a metric, so recall suffers; normalise first or use `CosineDistance`. Each metric throws `ArgumentException` when the two spans differ in length.

### The result: `HnswMatch<TValue>`

```csharp
public readonly struct HnswMatch<TValue>
{
    public int Id { get; }         // the id Add returned
    public float Distance { get; } // under the index's metric
    public TValue Value { get; }
}
```

### Constructor

```csharp
public HnswIndex(int dimension, int capacity = 0, int m = 16, int efConstruction = 200, ulong seed = DefaultSeed)
```

| Parameter | Meaning |
| --- | --- |
| `dimension` | Components per vector, `1` to `MaxDimension` (`2^20`). |
| `capacity` | Vectors to allocate room for up front. |
| `m` | Links per node on the upper layers; the base layer keeps `2 · m`. `MinM` (2) to `MaxM` (512); 12–48 is the usual range. |
| `efConstruction` | The search width used while adding. At least 1; raised to `m` if lower. |
| `seed` | Seeds the generator that draws each node's top layer, so a given seed and insertion order build the same graph on one machine and runtime configuration. Across them the graph can differ, because the distance kernels sum `Vector<float>` lanes, whose width depends on the hardware. |

**Throws** `ArgumentOutOfRangeException` for a `dimension` or `m` out of range, an `efConstruction` below 1, or a `capacity` that is negative or more vectors than an index of this shape can address — checked before anything is allocated.

### Methods and properties

| Member | Description |
| --- | --- |
| `Add(vector, value)` | Copies the vector in, links it into the graph, and returns its **id**: `0` for the first vector and one more for each after. Costs a search of width `EfConstruction` per layer the node joins. |
| `Search(query, destination)` | Writes the `destination.Length` nearest matches, nearest first, and returns how many it wrote. Searches with width `max(EfSearch, k)`. Allocation-free once its scratch buffers have grown to the largest search the workload makes: the frontier of nodes still to expand is not bounded by the width, so a query that explores more of the graph than any before can still grow them. |
| `Search(query, count)` | The `count` nearest, as a new array. |
| `GetVector(id)` | The stored components, as a span over the index's own storage, valid until the next `Add` or `Clear`. |
| `this[id]` | The value stored with that vector. |
| `EfSearch` | The query's search width (default 64). Settable, at least 1. |
| `Count`, `Dimension`, `M`, `EfConstruction` | As constructed. |
| `Clear()` | Removes every vector and reseeds the level generator, so re-adding the same vectors in order rebuilds the same graph. A no-op on an empty index, which leaves enumerators valid. |
| `GetEnumerator()` | Struct enumerator over the values in id order; fails fast if the index is modified. |

**Throws** `ArgumentException` when a vector or query has the wrong length, or a component that is `NaN`, infinite, or larger than `MaxMagnitude` (`1e15`) in magnitude. That bound keeps every squared distance, dot product and squared norm finite at the largest dimension, so no comparison is ever between two infinities. `ArgumentOutOfRangeException` for an id not handed out or a negative `count`. `InvalidOperationException` from `Add` once the index holds as many vectors as an index of this shape can address.

### Append-only, and a query is a write

There is no `Remove`. Deleting a node from an HNSW graph without eroding its connectivity has no good answer; the tombstone schemes other libraries ship skip deleted nodes at query time and let recall decay as they accumulate. If vectors must go, rebuild.

The index is not thread-safe, and that includes reads: a search reuses the index's own heaps and visited marks, so **two concurrent searches with no writer still need a lock**. Per vector it holds `4 · Dimension` bytes of components, `4 · (2 · M + 1)` bytes of base-layer links, 18 bytes of bookkeeping (in a 64-bit process) and the value; about one node in `M` also holds upper-layer links. At 100,000 64-dimensional vectors that came to 1.6x the flat `float[]` the scan needs.

### Choosing it

Reach for `HnswIndex` when you hold **tens of thousands of vectors or more** and query them repeatedly: semantic search and RAG over embedded chunks, "more like this" recommendations, fingerprint and near-duplicate lookup. Pair it with `DotProductDistance` for normalised embeddings, which most embedding models emit.

Do not reach for it when the set is **small** — at 1,000 vectors the exact scan is more than twice as fast, and exact — when **every answer must be exact**, when vectors are **deleted often**, or when the data is **two-dimensional**, where [`KdTree<TValue>`](#kdtreetvalue) answers exactly. For near-duplicate *sets* rather than vectors, see [`MinHashLshIndex`](#minhashlshindextkey-t-thasher).

### The documented BCL-beating workload

Against the exact scan with the same `Vector<float>` distance kernel and a sorted top-10 buffer (the honest hand-roll), 100 queries for the 10 nearest, on an Apple M4 under BenchmarkDotNet. Each invocation takes the next 100 of 16,000 distinct queries, so none replays a batch the caches and the branch predictor have already learned:

| Vectors (64-d) | Exact scan | `HnswIndex` at `EfSearch` 64 | |
| --- | --- | --- | --- |
| 100,000 | 52.2 ms | 3.37 ms | **15.5x faster**, recall@10 ≈ 0.99 |
| 1,000 | 0.69 ms | 1.58 ms | **2.3x slower** |

Neither side allocates per query in this benchmark. Building costs about **64 µs a vector** at 100,000 (6.4 s, against 2.2 ms to copy the vectors into a flat array) and 38 µs a vector at 1,000, so the index pays for itself only across many queries.

### Usage example

```csharp
using Celerity.Collections;

// 384-dimensional sentence embeddings, already normalised to unit length.
var index = new HnswIndex<string, DotProductDistance>(dimension: 384, capacity: chunks.Count);
foreach (var (text, embedding) in chunks)
    index.Add(embedding, text);

// The 5 passages nearest a question, nearest first.
foreach (HnswMatch<string> match in index.Search(Embed(question), 5))
    Console.WriteLine($"{1 - match.Distance:F3}  {match.Value}"); // cosine similarity, passage

// Allocation-free form for a hot path (reuse the buffer), and a wider search for higher recall.
index.EfSearch = 128;
var top = new HnswMatch<string>[10];
int found = index.Search(Embed(question), top);
```

## HammingIndex&lt;TValue&gt;

```csharp
public sealed class HammingIndex<TValue> : IReadOnlyCollection<KeyValuePair<ulong, TValue>>
```

An **exact near-duplicate index** over 64-bit fingerprints: given a query fingerprint it finds every stored fingerprint within a Hamming distance of it — the number of bits in which the two differ — without comparing the query against every fingerprint. Mutable: `Add`, `Remove` and `Clear` at any time.

Near-duplicate detection hashes each item to a short fingerprint built so that similar items get fingerprints that differ in few bits: SimHash for text (the scheme Google's web crawler used to drop near-duplicate pages, at a distance of 3), aHash / dHash / pHash for images (distances up to about 10), or a binary code from a learned hash. .NET has no index for "which stored fingerprints are within `k` bits of this one", so the alternative is a scan: one `BitOperations.PopCount(stored ^ query)` per stored fingerprint. That is cheap per item and linear in the collection. [`EditDistanceIndex`](#editdistanceindex) answers the same question for strings under Levenshtein distance and [`MinHashLshIndex`](#minhashlshindextkey-t-thasher) for sets under Jaccard similarity (approximately); neither takes a fingerprint, and [`HnswIndex`](#hnswindextvalue-tdistance) is approximate float-vector search.

### How it works

`MaxDistance` (`k`) is fixed at construction, and the 64 bits are cut into `k + 1` contiguous blocks as evenly as they divide (four 16-bit blocks at `k = 3`; 22, 21 and 21 bits at `k = 2`; one 64-bit block at `k = 0`). Two fingerprints that differ in at most `k` bits cannot differ in all `k + 1` blocks, so they agree exactly on at least one — the pigeonhole principle, and the block-table scheme of Manku, Jain and Das Sarma (*WWW* 2007). Each block keeps a hash table keyed by that block's bits. A query makes `k + 1` lookups and computes a distance only for the fingerprints that agree with it on some block.

- **Exact.** Every fingerprint within the distance is reported, with its true distance; none outside it is.
- **No duplicates.** A fingerprint that agrees with the query on several blocks is reported only from the first, decided by checking the earlier blocks of `stored ^ query`, so no seen-set is kept.
- **Contiguous buckets.** Each block's table maps a key (the block's bits) to a bucket that holds every matching fingerprint inline, back to back in one array, so a query reads exactly its candidates from contiguous memory and touches an entry itself only for the matches it reports.
- **Cheap adds whatever the duplicates.** A full bucket moves to twice the room and the arena compacts when it runs out, so `Add` is `O(k + 1)` amortized even when many entries share a block's bits (copies of one fingerprint, or a block that is constant across the collection). `Remove` swaps the bucket's last entry into the gap in `O(1)`, but first it has to find the entry, in the smallest of the fingerprint's `k + 1` buckets. That bucket holds every copy of the fingerprint and every other fingerprint that shares that block's bits. For a fingerprint stored once among 100,000 uniformly random ones, the smallest of its buckets held 1.4 entries on average at `k = 3`, and 364 at `k = 7`, where 8-bit blocks leave about `Count / 256` fingerprints on each block value. A fingerprint stored `c` times puts all `c` copies in that bucket, so removing every copy can take `O(c²)`. A bucket that falls to a quarter full gives back half its room for the next compaction to reuse, so churn does not accumulate oversized buckets. The arrays themselves never shrink (there is no `TrimExcess`), so memory stays sized for the peak entry count, within a constant factor; rebuild the index to release it.
- **Failure-safe.** Every allocation an `Add` needs happens before anything observable changes, so an `OutOfMemoryException` leaves the index as it was.

### The cost: memory and wide distances

Every fingerprint is stored once per block: 12 bytes in its bucket (with room to grow), 4 for its position and a share of the key table, on top of the dense entry arrays (8 bytes plus one `TValue`). In an index pre-sized for 100,000 fingerprints, each block came to about 30 to 40 bytes a fingerprint at `k ≥ 3`, and 52 at `k ≤ 2`; the capacity rounds up to a power of two, so a count just past one pays up to twice as much a fingerprint as a count at one (at `k = 3`, 80 bytes a block for 16,385 or 32,769 fingerprints, and 62 for 65,537). At `k = 3` such a `HammingIndex<int>` allocated **17.8 MB** and kept all of it: **22x** a flat `ulong[]` of the same fingerprints, and 15x a `ulong[]` plus an `int[]` of values.

Blocks narrow as `k` grows. A block of `w` bits has `2^w` values, so with uniformly random fingerprints about `Count / 2^w` others share each value, and every one of them is a candidate the query checks. At `k = 3` that is about 60 candidates a query even at a million fingerprints. At `k = 7` (8-bit blocks) it is about `Count / 32` candidates per query, at `k = 10` (nine 6-bit and two 5-bit blocks) about a fifth of the collection, and at `MaxSupportedDistance`, 15, where the blocks are four bits wide, all of it: the scan's work, with the lookups on top. Where the scan catches up is measured below. Fingerprints whose bits are far from uniform inflate candidates the same way — a block that is constant across the collection makes every fingerprint a candidate on it — without affecting correctness. Memory grows with the distance too: pre-sized for 100,000 fingerprints, a `HammingIndex<int>` kept 24.8 MB at `k = 7` (31x the flat array), 33.9 MB at `k = 10` (42x) and 50.9 MB at `k = 15` (64x). Building each allocated about 1.75x what it kept (43.7, 59.9 and 88.6 MB): a bucket that outgrows its room moves, and the arena is compacted into fresh arrays, leaving the old ones to the garbage collector.

### The result: `HammingMatch<TValue>`

```csharp
public readonly struct HammingMatch<TValue>
{
    public ulong Fingerprint { get; } // the stored fingerprint
    public int Distance { get; }      // bits it differs from the query in, 0 to 64
    public TValue Value { get; }
}
```

### Constructor

```csharp
public HammingIndex(int maxDistance, int capacity = 0)
```

| Parameter | Meaning |
| --- | --- |
| `maxDistance` | The largest distance any query may ask for, `0` to `MaxSupportedDistance` (15). It decides the block layout, so pick the threshold the workload uses rather than a generous upper bound: a larger value costs memory and query time. |
| `capacity` | Entries to allocate room for up front. |

**Throws** `ArgumentOutOfRangeException` for a `maxDistance` outside `[0, 15]`, or a `capacity` that is negative or above 2²⁷.

### Methods and properties

| Member | Description |
| --- | --- |
| `Add(fingerprint, value)` | Stores an entry. A fingerprint already present is added again, as a separate entry: the index is a multimap. `O(k + 1)` amortized, however many entries share its blocks. |
| `Remove(fingerprint, value)` | Removes one entry whose fingerprint and value (under `EqualityComparer<TValue>.Default`) both match, and returns whether it found one. Finding it scans the smallest of the fingerprint's `k + 1` buckets: the fingerprint's copies, plus every other fingerprint that shares that block's bits. The entry in the last position (the last one enumerated) moves into the freed position. |
| `ContainsWithin(query, maxDistance)` | Whether any entry lies within `maxDistance` bits. Stops at the first match: the "is this a near-duplicate?" check. |
| `CountWithin(query, maxDistance)` | How many entries lie within `maxDistance` bits. |
| `CopyWithin(query, maxDistance, destination, destinationIndex = 0)` | Writes the matches into a caller buffer, allocating nothing, and returns how many it wrote; stops when the buffer is full. |
| `GetWithin(query, maxDistance)` | The matches as a new array (empty when none). Searches twice: once to size, once to fill. |
| `TryFindNearest(query, out nearest)` | The nearest entry within `MaxDistance`; stops early on an exact match. Ties are broken arbitrarily. |
| `TryFindNearest(query, maxDistance, out nearest)` | The same within `maxDistance`. |
| `MaxDistance`, `Count` | As constructed / current. |
| `Clear()` | Removes every entry and keeps the capacity. A no-op on an empty index, which leaves enumerators valid. |
| `GetEnumerator()` | Struct enumerator over the entries as `KeyValuePair<ulong, TValue>` (fingerprint, value), in an unspecified order; fails fast if the index is modified. |

Every query's `maxDistance` must lie in `[0, MaxDistance]` (`ArgumentOutOfRangeException` otherwise): a query wider than the index was built for could miss matches, so it is refused rather than answered wrongly. Matches are reported in an unspecified order. `Add` throws `InvalidOperationException` once the index holds 2²⁷ entries. Not thread-safe.

### Choosing it

Reach for `HammingIndex` when you hold **thousands of fingerprints or more** and ask whether new items are near-duplicates of stored ones at a **small distance**: SimHash dedup of crawled pages, documents or log lines at `k = 3`, perceptual-hash dedup of images at `k` up to about 10, or near-match lookup over binary codes. It suits a stream: an add costs `O(k + 1)`, and a removal scans no more than a `CountWithin` of the same fingerprint does.

Do not reach for it when **memory is the constraint** (22x a flat array at `k = 3`, rising to 42x at `k = 10`, for 100,000 fingerprints), or when the fingerprints are **wider than 64 bits** (split a 128- or 256-bit code into 64-bit words and query on one, verifying the rest, or scan). At wide distances weigh what that memory buys: on an Apple M4 the index was about 4–5x as fast as the scan at `k = 10`, about 2x at 12, and slightly slower at 15 (measured below). For near-duplicate *sets*, see [`MinHashLshIndex`](#minhashlshindextkey-t-thasher); for float vectors, [`HnswIndex`](#hnswindextvalue-tdistance).

### The documented BCL-beating workload

Against the scan a caller writes — a flat `ulong[]` and one `BitOperations.PopCount(stored ^ query)` per fingerprint — with uniformly random fingerprints and 100 queries per invocation, half near-duplicates of a stored fingerprint (1 to 3 bits flipped) and half fresh. Each invocation takes the next 100 of a pool of 1,000,000 queries, which timed within 2% of a stream that never repeats; a first pool of 16,000 repeated often enough for the branch predictor to learn it, and overstated the index's lead about 2x at 1,000 fingerprints. Apple M4, BenchmarkDotNet:

| Fingerprints | Distance (blocks) | `PopCount` scan | `HammingIndex` | |
| --- | --- | --- | --- | --- |
| 100,000 | 3 (four 16-bit) | 16.0 ms | 7.0 µs | **~2,300x faster** |
| 100,000 | 7 (eight 8-bit) | 15.9 ms | 503 µs | **32x faster** |
| 1,000 | 3 (four 16-bit) | 161 µs | 4.2 µs | **38x faster** |
| 1,000 | 7 (eight 8-bit) | 160 µs | 13.7 µs | **12x faster** |

Building is the price: adding 100,000 fingerprints to a pre-sized index took 9.1 ms (about 91 ns an `Add`), **395x** copying them into an array, and allocated 17.8 MB against 0.8 MB (**22x**); at 1,000 it was 26 µs, 99x the copy, and 22x the memory.

Neither query arm allocates. The scan's per-item cost depends on the CPU: on Arm64 a scalar population count is a round trip through a vector register, so the scan above runs at about 1.6 ns a fingerprint, where an x64 `POPCNT` is a single instruction. None of these figures were measured on x64. A cheaper population count speeds the scan, and the index's candidate checks too; at `k = 3`, though, a query's time goes mostly to its `k + 1` lookups rather than to its few candidates, so the gap there would narrow, by an unmeasured amount.

Past `k = 7`, `HammingIndexDistanceBenchmark` in the extended suite runs the same stream against an index built for each of the distances 10, 12, 14 and 15, to find where the scan catches up (Apple M4, BenchmarkDotNet):

| Distance (blocks) | Share a query checks | 1,000 fingerprints | 100,000 fingerprints |
| --- | --- | --- | --- |
| 10 (nine 6-bit, two 5-bit) | 20% | 4.0x faster (40.4 µs against 162 µs) | 4.9x faster (3.27 ms against 16.1 ms) |
| 12 (twelve 5-bit, one 4-bit) | 44% | 2.0x faster (80.2 µs against 161 µs) | 2.2x faster (7.09 ms against 16.0 ms) |
| 14 (four 5-bit, eleven 4-bit) | 81% | 1.13x faster (141 µs against 160 µs) | 1.22x faster (13.1 ms against 15.9 ms) |
| 15 (sixteen 4-bit) | 100% | **1.08x slower** (173 µs against 161 µs) | **1.02x slower** (16.2 ms against 16.0 ms) |

The lead tracks the inverse of the share of the collection a query checks, as it should when both sides pay one population count a fingerprint, and it is gone at 15, where the index checks every fingerprint and pays its lookups on top. On x64, where that count is cheaper for both, the crossover is unmeasured. Past about 10 bits the index is a few times faster at most, for 42x the flat array's memory or more, so memory rather than speed is the reason to prefer the scan there.

### Usage example

```csharp
using Celerity.Collections;

// Drop near-duplicate pages from a crawl: SimHash fingerprints within 3 bits are the same page.
var seen = new HammingIndex<string>(maxDistance: 3);
foreach (var (url, text) in crawl)
{
    ulong fingerprint = SimHash(text);
    if (seen.TryFindNearest(fingerprint, out HammingMatch<string> original))
    {
        Console.WriteLine($"{url} duplicates {original.Value} ({original.Distance} bits apart)");
        continue;
    }

    seen.Add(fingerprint, url);
}

// Every stored page within 2 bits of a fingerprint, into a reused buffer.
var buffer = new HammingMatch<string>[32];
int found = seen.CopyWithin(SimHash(draft), 2, buffer);

// A page taken down: remove its entry.
seen.Remove(SimHash(removedText), removedUrl);
```

## IntervalTree&lt;TKey, TValue, TComparer&gt;

```csharp
public class IntervalTree<TKey, TValue, TComparer> : IReadOnlyList<Interval<TKey, TValue>>
    where TComparer : struct, IComparer<TKey>

public sealed class IntervalTree<TKey, TValue> : IntervalTree<TKey, TValue, DefaultComparer<TKey>>
```

An **interval tree** is a build-once, immutable index over half-open `[start, end)` ranges that answers *which ranges cover this point* and *which ranges overlap this window* in time that tracks the matches found rather than the intervals stored — `O(log n + k)` when the matches cluster and `O(min(n, (k + 1) log n))` when they are scattered, where `k` is the number of matches. Both assume no stored *empty* intervals; with those the worst case is `O(n)`, for the reason given below.

.NET ships nothing for this question — there is no interval tree, no interval map, and no range-overlap query anywhere in `System.Collections`. The idiomatic answer is a `List<T>` of ranges and a linear scan, which is `O(n)` per query. Sorting that list by start helps less than it looks, and the benchmark measures both: a sorted scan can stop once a start passes the query, roughly halving the work on a uniformly distributed query, but it cannot skip the *front* — an interval that begins far to the left can still cover the query point, so there is no lower bound to seek to and the scan stays linear. That is the gap this type fills — booking- and scheduling-conflict checks, IP-range and CIDR-to-owner lookup, effective-dated pricing and feature-flag windows, "which trace spans were live at time `t`", and the genomics overlap query the structure is named for.

The sibling range structures index the *position* axis and cannot answer it. [`FenwickTree<T>`](#fenwicktreet) and [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) fold values stored **at** positions; neither can enumerate the intervals that stab one.

### The entry type: `Interval<TKey, TValue>`

```csharp
public readonly struct Interval<TKey, TValue>
{
    public Interval(TKey start, TKey end, TValue? value);

    public TKey Start { get; }        // inclusive
    public TKey End { get; }          // exclusive
    public TValue? Value { get; }

    public void Deconstruct(out TKey start, out TKey end, out TValue? value);
}
```

`Interval<TKey, TValue>` is shared by `IntervalTree` and [`RangeMap`](#rangemaptkey-tvalue-tcomparer). Intervals are **half-open**, matching `SegmentTree`'s range convention and the BCL's own start/length slicing. Two non-empty intervals overlap when each starts strictly before the other ends, so adjacent ranges such as `[0, 10)` and `[10, 20)` tile a line without reporting a conflict at the seam.

An interval whose endpoints compare equal is **empty**: it covers no point, so no query ever reports it. `IntervalTree` retains empty intervals in its `IReadOnlyList<T>` surface; `RangeMap` ignores empty assignments, including those supplied to its source constructor. The `Interval` constructor does not validate endpoint order because it carries no comparer. Both consuming collections reject an interval whose end *orders before* its start under their comparer with `ArgumentException`.

### How it works

The intervals are sorted by start into flat parallel arrays, and a balanced binary search tree is laid over that array **implicitly**: the node for the index range `[lo, hi)` sits at its midpoint, and its subtree is exactly `[lo, hi)`. There are no nodes, no child pointers and no per-interval heap object — the whole structure is four arrays. Each node additionally carries the **maximum end over its subtree**, and that augmentation is what turns the scan into a search: a subtree whose maximum end is at or before the query start cannot hold a match and is skipped whole, as is one whose starts are all at or after the query end.

Every query shape shares a single traversal that is generic over a `struct` visitor, so the JIT specializes it per call site and inlines the per-match work rather than paying a delegate or an interface call per hit — the same zero-cost-abstraction rule the struct hashers, `IMonoid<T>` and `DefaultComparer<T>` follow.

**What the bound really is.** The augmentation proves only that a subtree *contains* a candidate, not where it sits, so `k` matches spread across the tree can force up to `k` separate root-to-match descents: the bound is `O(min(n, (k + 1) log n))` — the `+ 1` because a query that matches nothing still descends — rather than the `O(log n + k)` a *centered* interval tree with per-node sorted endpoint lists would guarantee. The clustered case is the common one here because entries are stored in start order, so overlapping ranges are neighbours and their descents share almost the whole path. A query never does more work than the full scan the baseline pays on every query regardless.

**One input defeats the pruning outright, and it is why `O(n)` is the unconditional worst case: stored empty intervals.** An empty `[x, x)` raises its subtree's maximum end exactly as a real interval would, but is then rejected by the per-node emptiness test *after* the walk has already descended to it — so it can never be pruned in bulk, only discarded one node at a time. A tree of nothing but empty intervals is therefore `O(n)` per query with `k = 0` matches. Neutralizing that inside the tree would need a second per-node array marking the subtrees that hold no real interval, which is a per-query cost on every caller to make a degenerate input asymptotically nicer, so it is documented rather than paid for. If your data carries many zero-length entries and you do not need them back out of the `IReadOnlyList<T>` surface, filter them before building — they can never match anything. Measured by CI's same-runner A/B at 100,000 intervals: **129x** on the point query, **75x** on the window query and **19x** on the first-overlap conflict check. Against the *better* baseline — the start-sorted list that stops at the upper bound, benchmarked as the `SortedScan` arm — the point query is **19x** (7x at 1,000), and that is the number to judge the type by. A local control on a shape with roughly 1,250 matches per point instead of ~70 falls to **8.3x** against the unsorted scan. This type is for *selective* interval sets.

### API

Queries come in two tiers. The **allocation-free** tier allocates nothing at all; the **convenience** tier allocates the result array and walks the tree twice, once to size it exactly and once to fill it.

| Member | Behaviour |
| --- | --- |
| `IntervalTree(IEnumerable<Interval<TKey, TValue>> intervals)` | Build over a sequence, read once and copied. `ArgumentNullException` on `null`, `ArgumentException` when an interval's end precedes its start. |
| `IntervalTree(IEnumerable<Interval<TKey, TValue>> intervals, TComparer comparer)` | The same, with an explicit comparer — pass this only when the comparer carries state. |
| `int Count { get; }` | Number of stored intervals, counting duplicates and empty ranges. |
| `Interval<TKey, TValue> this[int index] { get; }` | The interval at that position in ascending start order. |
| `bool ContainsPoint(TKey point)` | Does any interval cover `point`? Stops at the first match. |
| `bool Overlaps(TKey start, TKey end)` | Does any interval overlap `[start, end)`? Stops at the first match — the member to use for a conflict check. |
| `int CountContaining(TKey point)` / `CountOverlapping(TKey start, TKey end)` | How many match. |
| `int CopyContaining(TKey point, Interval<TKey, TValue>[] destination, int destinationIndex = 0)` | Write the matches into a caller-owned buffer; returns how many were written. |
| `int CopyOverlapping(TKey start, TKey end, Interval<TKey, TValue>[] destination, int destinationIndex = 0)` | The window form of the same. |
| `Interval<TKey, TValue>[] GetContaining(TKey point)` / `GetOverlapping(TKey start, TKey end)` | The convenience tier: allocates and returns an exactly-sized array. |
| `Enumerator GetEnumerator()` | Struct enumerator over every stored interval in ascending start order. |

Both `Copy` methods stop when the buffer fills, so a return value equal to the remaining room may mean the matches were truncated; size the buffer with the matching `Count` method when every match is needed. The window members throw `ArgumentException` when `end` precedes `start`; an **empty** window (`start` equal to `end`) is well defined and matches nothing.

Intervals are kept distinct: two overlapping ranges stay two entries and a query reports both. This is **not a coalescing interval map**, and duplicates are preserved; for that, see [`RangeMap<TKey, TValue, TComparer>`](#rangemaptkey-tvalue-tcomparer). Two entries with the same start and end have an unspecified relative order.

### Caveats

- **Build-once.** The tree is immutable; adding an interval means building a new one, as with [`FrozenCelerityDictionary<TValue>`](#frozenceleritydictionarytvalue), `XorFilter<T, THasher>` and [`RankSelectBitVector`](#rankselectbitvector). Keeping the augmentation correct under insertion needs a rebalancing tree with a fix-up per rotation — a different type with a different cost profile, not an overload of this one.
- **Nothing mutates, so nothing can be invalidated.** An enumerator survives any concurrent query, and concurrent *readers* need no synchronization as far as the tree is concerned — with one caveat: every query calls `TComparer`, so a comparer that is not itself thread-safe makes concurrent queries unsafe however immutable the tree is. `DefaultComparer<T>` is stateless, so the default case is safe; a stateful comparer, which the two-argument constructor exists to accept, is yours to reason about.
- **The comparer defines everything.** `TComparer` orders the endpoints, decides which intervals are empty, and therefore decides what overlaps what. Use the two-parameter `IntervalTree<TKey, TValue>` alias for the natural order.
- **Build costs a sort.** Construction is `O(n log n)` and the sort is the one comparer call in the type that is not devirtualized. It is paid once; every query after it runs on the specialized path.

### Usage example

```csharp
using Celerity.Collections;

// A room's bookings for the day. Build once; query many.
DateTime day = DateTime.Today;
var bookings = new IntervalTree<DateTime, string>(new[]
{
    new Interval<DateTime, string>(day.AddHours(9),  day.AddHours(10), "standup"),
    new Interval<DateTime, string>(day.AddHours(11), day.AddHours(12), "1:1"),
    new Interval<DateTime, string>(day.AddHours(13), day.AddHours(15), "design review"),
});

// The conflict check: stops at the first overlap, allocates nothing.
bool free = !bookings.Overlaps(day.AddHours(10), day.AddHours(11));   // true — the seam does not conflict

// Who is in the room at 14:00?
foreach (Interval<DateTime, string> meeting in bookings.GetContaining(day.AddHours(14)))
    Console.WriteLine(meeting.Value);                                 // design review

// The allocation-free form of the same query, into a buffer you own.
var matches = new Interval<DateTime, string>[8];
int found = bookings.CopyOverlapping(day.AddHours(9), day.AddHours(12), matches);
Console.WriteLine(found);                                             // 2
```

## RangeMap&lt;TKey, TValue, TComparer&gt;

```csharp
public class RangeMap<TKey, TValue, TComparer> : IReadOnlyCollection<Interval<TKey, TValue>>
    where TComparer : struct, IComparer<TKey>

public sealed class RangeMap<TKey, TValue> : RangeMap<TKey, TValue, DefaultComparer<TKey>>
```

A **range map** is a mutable map from **disjoint half-open ranges** `[start, end)` of keys to values. Assigning a value to a range overwrites whatever that range held — splitting any stored range that straddles either edge — and ranges left adjacent with equal values merge into one. A point lookup is one `O(log n)` descent, and an assignment costs `O((k + 1) log n)` for the `k` stored ranges it overwrites.

It is the structure [`IntervalTree<TKey, TValue, TComparer>`](#intervaltreetkey-tvalue-tcomparer) says it is not. That type is build-once and keeps overlapping ranges as distinct entries, answering *which ranges cover this point*; this one is mutable and never holds two ranges over the same key, so a point maps to at most one value. It is Guava's `TreeRangeMap`, boost's `interval_map`, and the Rust `rangemap` crate.

.NET ships nothing for this. The idiomatic hand-roll is a `List<T>` of ranges kept sorted by start: binary search answers a lookup well, but every assignment in the middle memmoves the tail, so an edit is `O(n)`. `SortedDictionary<TKey, TValue>` cannot even answer the lookup, because it has no floor query. The workloads are an IP-range or keyspace ownership table edited as shards move, an allocator's used-versus-free map, effective-dated configuration edited in place, a text editor's style runs, and a calendar's availability.

### How it works

The ranges live in a [`BTreeDictionary<TKey, TValue, TComparer>`](#btreedictionarytkey-tvalue-tcomparer) keyed by each range's **end**. Because the ranges are disjoint, ordering them by end is ordering them by start, and the range covering a key `x`, if any, is simply the first one ending after `x` — one upper-bound descent through nodes of up to 31 keys. An assignment trims or removes each stored range it touches, one tree operation apiece, then checks the two neighbours for an equal value to merge with. The map allocates only as that tree grows; lookups, both enumerators and `EnumerateOverlapping` allocate nothing.

**Canonical form.** Stored ranges are non-empty, pairwise disjoint and in ascending order, and no two adjacent ranges — one ending exactly where the next begins — carry equal values; those are always merged. So the same set of point-to-value facts produces the same ranges whatever order it was assigned in, and `Count` is the number of maximal runs rather than the number of assignments made. Equality is the value comparer's, `EqualityComparer<TValue>.Default` unless one is supplied, and a merged range carries the value most recently stored in it.

**A write that changes nothing is a no-op.** Assigning a value to a range that one stored range already covers with an equal value, removing a range that holds nothing, assigning or removing an empty range, and clearing an empty map all leave the map untouched — including which of two equal values it holds — and do not invalidate active enumerators.

### What it wins, and what it does not

Measured against the hand-roll — a `List<Interval<int, int>>` kept sorted by start, binary-searched for reads and patched in place with at most one shift per assignment, and *not* merging neighbours, so it does strictly less work — over 1,000 operations on Apple M4 / .NET 10.0.10, with the shared warmup policy and two process launches. Assignment figures span two separate runs; read figures come from the full-class run:

| | 1,000 ranges | 100,000 ranges |
| --- | --- | --- |
| `Set` — a short random assignment | 3.4–3.6x **slower** | **8.6–8.8x faster** |
| `TryGetValue` | 1.5x slower | 1.5x slower |
| `EnumerateOverlapping` — a window touching about five ranges | 3.7x slower | 3.1x slower |

The write is the reason to use it, and the gap grows with the map: the list's assignment is an `O(n)` memmove, this one's `O((k + 1) log n)`. Every read loses, because a binary search over one flat array is the best a lookup can be and a B-tree descent is several dependent node visits; the window walk pays that plus setting up a struct enumerator. A map built once and then only read belongs in a sorted array. The benchmark dashboard carries the same three cards.

### API

| Member | Behaviour |
| --- | --- |
| `RangeMap()` / `RangeMap(TComparer comparer)` | An empty map ordered by `default(TComparer)` or by the supplied comparer. |
| `RangeMap(TComparer comparer, IEqualityComparer<TValue>? valueComparer)` | The same, with the equality that decides when neighbours merge and when an assignment is a no-op; `null` for `EqualityComparer<TValue>.Default`. |
| `RangeMap(IEnumerable<Interval<TKey, TValue>> source)` / `(source, TComparer comparer)` / `(source, TComparer comparer, IEqualityComparer<TValue>? valueComparer)` | Assign each interval in turn, so a later one overwrites an earlier one where they overlap; seeded neighbours merge by the value comparer when one is given. `ArgumentNullException` on `null`, `ArgumentException` when an interval's end orders before its start. |
| `RangeMap<TKey, TValue>(IEqualityComparer<TValue>? valueComparer)` / `(source, IEqualityComparer<TValue>? valueComparer)` | The two-parameter alias's value-comparer forms, empty or seeded, ordered by `Comparer<TKey>.Default`. An untyped `null` or `default`, or an argument whose static type implements both source and comparer interfaces, matches both one-argument overloads; cast it to the intended parameter type. |
| `TComparer Comparer { get; }` | The comparer defining the map's key order. |
| `int Count { get; }` | The number of stored ranges — maximal runs, not assignments. |
| `TValue this[TKey key] { get; }` | The value at `key`. `KeyNotFoundException` when no range contains it. |
| `bool TryGetValue(TKey key, out TValue? value)` / `bool ContainsKey(TKey key)` | Point lookup, `O(log n)`. |
| `bool TryGetRange(TKey key, out Interval<TKey, TValue> range)` | The whole stored range containing `key` — its bounds and its value. |
| `void Set(TKey start, TKey end, TValue? value)` | Map `[start, end)` to `value`, splitting straddlers and merging equal neighbours. `O((k + 1) log n)`. |
| `bool Remove(TKey start, TKey end)` | Unmap `[start, end)`, splitting straddlers. Returns whether any key there was mapped. |
| `bool Overlaps(TKey start, TKey end)` | Is any key in `[start, end)` mapped? `O(log n)`. |
| `OverlapEnumerable EnumerateOverlapping(TKey start, TKey end)` | Every stored range overlapping the window, ascending, reported **whole** rather than clipped. `O(log n + k)`, allocation-free. |
| `void Clear()` | Remove every range. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator over the stored ranges, ascending. |

Every member taking a range throws `ArgumentException` when `end` orders before `start`. An **empty** range (`start` equal to `end`) covers no key: assigning or removing it changes nothing, and it overlaps nothing.

### Caveats

- **Not thread-safe.** Concurrent callers must synchronize externally. Both enumerators fail fast on any write that changes the map — including one made after the walk has finished — and survive every write that does not.
- **Adjacency is exact.** Two ranges merge only when one ends exactly where the next begins under `TComparer`. Over `int` keys, `[0, 5)` and `[5, 8)` merge but `[0, 5)` and `[6, 8)` do not, since key `5` is unmapped between them.
- **The comparer defines everything.** `TComparer` orders the keys, decides which ranges are empty, and therefore decides what overlaps what — over a descending comparer, `[10, 0)` holds `10` down to `1`. A `null` key is legal wherever the comparer orders it. Use the two-parameter `RangeMap<TKey, TValue>` alias for the natural order.
- **Merging needs a meaningful equality.** A reference-typed value without an `Equals` override merges only with the *same instance*, which is usually what you want for shared configuration objects and never what you want for freshly allocated ones; pass a value comparer when it is not — `new RangeMap<int, Config>(configComparer)`, or `new RangeMap<int, Config>(source, configComparer)` to seed it.

### Usage example

```csharp
using Celerity.Collections;

// Who owns each slice of a 0..1,024 keyspace, edited as shards move.
var owners = new RangeMap<int, string>();
owners.Set(0, 1024, "node-a");
owners.Set(256, 512, "node-b");           // splits node-a's range in two
owners.Set(512, 768, "node-b");           // merges with node-b's adjacent range

Console.WriteLine(owners[300]);           // node-b
Console.WriteLine(owners.Count);          // 3 — [0, 256) a, [256, 768) b, [768, 1024) a

owners.TryGetRange(300, out Interval<int, string> run);
Console.WriteLine(run);                   // [256, 768) = node-b

// Decommission a slice: the straddled ranges are trimmed, not dropped.
owners.Remove(700, 800);

// Everything touching a window, reported whole, without scanning the map.
foreach (Interval<int, string> range in owners.EnumerateOverlapping(200, 300))
    Console.WriteLine(range);             // [0, 256) = node-a, then [256, 700) = node-b
```

## BTreeDictionary&lt;TKey, TValue, TComparer&gt;

```csharp
public class BTreeDictionary<TKey, TValue, TComparer>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where TComparer : struct, IComparer<TKey>

// Ordered by Comparer<TKey>.Default:
public class BTreeDictionary<TKey, TValue> : BTreeDictionary<TKey, TValue, DefaultComparer<TKey>>
```

A **sorted dictionary backed by a B-tree**. Keys are kept in ascending `TComparer` order across nodes that hold up to **31 keys each in flat arrays**, so a lookup visits `log₃₂(n)` nodes instead of chasing `log₂(n)` pointers, and it adds the ordered surface a hash table cannot answer: `Min`, `Max`, `TryGetLowerBound`, `TryGetUpperBound`, `EnumerateRange`, and in-order enumeration.

### When to choose it over `SortedDictionary` / `SortedList`

The BCL has no B-tree. `SortedDictionary<TKey, TValue>` is a red-black tree: one heap object per entry and roughly `log₂(n)` dependent pointer chases — about 20 potential cache misses at `n = 1M` — for a single lookup. `SortedList<TKey, TValue>` is array-backed, so lookups are a clean binary search but every insert in the middle memmoves the tail (`O(n)`). `OrderedDictionary<TKey, TValue>` (.NET 9) is *insertion*-ordered and does not close the gap at all.

With a fan-out of 32, the same million entries sit about **4 node visits** deep, the keys inside a node are one or two cache lines the prefetcher handles well, and allocation drops from one object per entry to one node per 31 entries (a leaf holds a key and a value array; an internal node adds a child array). The documented BCL-beating workload is a large ordered map under an **interleaved insert + lookup + in-order range-scan** load — time-series keyed by timestamp, order books, LSM-style memtables. See the [BTreeDictionary benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=BTreeDictionary) on the dashboard.

Where it does **not** win: small maps (at a thousand entries the red-black tree is competitive, and a `SortedList` of a few dozen entries is hard to beat); a **delete-dominated** load, where rebalancing by borrow/merge measures a few percent behind `SortedDictionary`'s rotations; and any workload that never needs order — a hash table answers those in `O(1)`, so reach for `CelerityDictionary` instead.

Measured on the short-run local sweep at 100k entries (see the dashboard for the tracked CI numbers): mixed insert + lookup + range-scan **0.59x** the time of `SortedDictionary`, bulk add **0.74x**, lookup **0.84x**, remove **1.12x** (the loss above), and **0.36x** the allocation. `BTreeSet` against `SortedSet` at the same size: mixed **0.79x**, add **0.72x**, contains **0.91x**, `GetViewBetween`-equivalent range scan **0.43x**, remove **1.06x**, allocation **0.24x**.

### Why the struct comparer?

`TComparer` is a `struct, IComparer<TKey>` type parameter rather than an `IComparer<TKey>` instance for the same reason the hashers are struct type parameters: an interface-typed comparer costs a virtual call for **every key inspected inside a node** — several per node visit, on the hottest path in the tree. `DefaultComparer<T>` wraps `Comparer<T>.Default`, and the two-parameter `BTreeDictionary<TKey, TValue>` alias closes over it so the common case needs no extra type argument. To order by something else, write your own struct comparer and pass it as the type argument.

### Constructors

```csharp
public BTreeDictionary()
public BTreeDictionary(TComparer comparer)
public BTreeDictionary(IEnumerable<KeyValuePair<TKey, TValue>> source)
public BTreeDictionary(IEnumerable<KeyValuePair<TKey, TValue>> source, TComparer comparer)
```

There is no capacity or load-factor parameter — a B-tree grows one node at a time, and an empty dictionary owns no node arrays at all. The `comparer` overloads exist for a **stateful** `TComparer` (a culture, a sort direction, a key selector); without one the ordering is `default(TComparer)`. The `IEnumerable` overloads throw `ArgumentNullException` on a null source and `ArgumentException` on a duplicate key, and never alias a caller-supplied collection.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of entries. |
| `TComparer Comparer { get; }` | The comparer defining the key order. |
| `TValue this[TKey key] { get; set; }` | Get throws `KeyNotFoundException` when absent; set inserts or overwrites. Both `O(log n)`. An in-place overwrite is not a structural change and does not invalidate active enumerators. |
| `KeyCollection Keys { get; }` / `ValueCollection Values { get; }` | Allocation-free views in ascending key order. Read-only `ICollection<T>`s: the mutating members throw `NotSupportedException`. |
| `void Add(TKey key, TValue? value)` | Insert; throws `ArgumentException` when the key is already present. |
| `bool TryAdd(TKey key, TValue? value)` | Non-throwing insert. A rejected duplicate is a true no-op — it does not restructure the tree or invalidate enumerators. |
| `bool TryGetValue(TKey key, out TValue? value)` / `bool ContainsKey(TKey key)` | `O(log n)` lookup. |
| `bool ContainsValue(TValue? value)` | `O(n)` scan — the tree is indexed by key, not by value. |
| `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` | `O(log n)` removal, rebalancing by borrowing from a sibling or merging two nodes. Removing an absent key is a true no-op: it does not restructure the tree or invalidate enumerators. |
| `void Clear()` | Drop every entry; the tree releases all of its nodes. |
| `KeyValuePair<TKey, TValue?> Min { get; }` / `Max { get; }` | First / last entry in key order, `O(log n)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out KeyValuePair<TKey, TValue?> entry)` / `TryGetMax(...)` | The non-throwing forms. |
| `bool TryGetLowerBound(TKey key, out KeyValuePair<TKey, TValue?> entry)` | First entry with a key **≥** `key` (`lower_bound`); an exact match is its own lower bound. |
| `bool TryGetUpperBound(TKey key, out KeyValuePair<TKey, TValue?> entry)` | First entry with a key **>** `key` (`upper_bound`). |
| `RangeEnumerable EnumerateRange(TKey fromInclusive, TKey toExclusive)` | The entries of the half-open range `[fromInclusive, toExclusive)`, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `Enumerator GetEnumerator()` | Struct enumerator over the entries in ascending key order. The traversal path is held in an inline buffer, so a `foreach` allocates nothing. |
| `void CopyTo(KeyValuePair<TKey, TValue?>[] array, int arrayIndex)` | Copy every entry in key order. |

Unlike `SortedDictionary`, a **`null` key is legal**: `Comparer<TKey>.Default` orders `null` before every non-`null` key (a custom `TComparer` that rejects `null` overrides that). There is no out-of-band `default(TKey)` slot as in the hash-based family — a value-type `default(TKey)` is an ordinary key that sorts wherever the comparer puts it, so `0` follows every negative `int` rather than coming first. Adding, removing, and clearing invalidate active enumerators (`InvalidOperationException` from `MoveNext`); lookups, a rejected duplicate `TryAdd`, a `Remove` of an absent key, and an in-place value overwrite do not. Not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// A time-series keyed by timestamp: append as samples arrive, then scan a window in order.
var series = new BTreeDictionary<long, double>();
foreach ((long timestamp, double value) in ReadSamples())
{
    series[timestamp] = value;
}

// Every sample in [start, end) — O(log n) to seek, then a walk over contiguous node arrays.
double sum = 0;
int count = 0;
foreach (KeyValuePair<long, double> sample in series.EnumerateRange(start, end))
{
    sum += sample.Value;
    count++;
}

Console.WriteLine($"window mean: {sum / count}");

// The ordered questions a hash table cannot answer.
Console.WriteLine(series.Min.Key);                       // earliest timestamp
Console.WriteLine(series.Max.Key);                       // latest timestamp
series.TryGetLowerBound(start, out var firstAtOrAfter);  // first sample at or after `start`
```

## BTreeSet&lt;T, TComparer&gt;

```csharp
public class BTreeSet<T, TComparer> : ISet<T>, IReadOnlySet<T>
    where TComparer : struct, IComparer<T>

// Ordered by Comparer<T>.Default:
public class BTreeSet<T> : BTreeSet<T, DefaultComparer<T>>
```

The set counterpart of `BTreeDictionary`: elements kept in ascending `TComparer` order, up to **31 per node** in flat arrays, with the same ordered surface — `Min`, `Max`, `TryGetLowerBound`, `TryGetUpperBound`, `EnumerateRange`, and in-order enumeration.

### When to choose it over `SortedSet`

`SortedSet<T>` is a red-black tree with one heap object per element and roughly `log₂(n)` dependent pointer chases per lookup; this type reaches the same element in about `log₃₂(n)` node visits — around 4 instead of 20 potential cache misses at `n = 1M`. Because it stores no values, a node is a single element array plus its children, so the memory saving over `SortedSet` is larger still. The documented BCL-beating workload is a large ordered set under an **interleaved insert + membership + in-order range-scan** load — sorted id sets, sweep-line event sets, interval endpoints. See the [BTreeSet benchmark](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=BTreeSet) on the dashboard.

Where it does **not** win: small sets (at a thousand elements `SortedSet` is competitive), a delete-dominated load (a few percent behind its rotations), and any workload that never needs order — `CeleritySet` or `IntSet` answer those in `O(1)`.

### Constructors

```csharp
public BTreeSet()
public BTreeSet(TComparer comparer)
public BTreeSet(IEnumerable<T> source)
public BTreeSet(IEnumerable<T> source, TComparer comparer)
```

As with the dictionary, there is no capacity or load factor. The `IEnumerable` overloads throw `ArgumentNullException` on a null source and silently ignore duplicates.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `TComparer Comparer { get; }` | Element count; the comparer defining the order. |
| `void Add(T item)` | Insert; throws `ArgumentException` when the element is already present (the family-wide set convention). |
| `bool TryAdd(T item)` | Non-throwing insert. `ISet<T>.Add` and `ICollection<T>.Add` both map to this. |
| `bool Contains(T item)` / `bool Remove(T item)` | `O(log n)`. Removing an absent element is a true no-op: it does not restructure the tree or invalidate enumerators. |
| `void Clear()` | Drop every element; the tree releases all of its nodes. |
| `T Min { get; }` / `T Max { get; }` | Smallest / largest element, `O(log n)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out T item)` / `TryGetMax(out T item)` | The non-throwing forms. |
| `bool TryGetLowerBound(T item, out T bound)` / `TryGetUpperBound(T item, out T bound)` | Smallest element **≥** / **>** `item`, `O(log n)`. |
| `RangeEnumerable EnumerateRange(T fromInclusive, T toExclusive)` | The elements of the half-open range, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `UnionWith` / `IntersectWith` / `ExceptWith` / `SymmetricExceptWith` | In-place `ISet<T>` algebra, with `HashSet<T>` semantics. One exception: `ExceptWith` over a lazy view of the same set throws, as described under [`CeleritySet`](#celeritysett-thasher). |
| `IsSubsetOf` / `IsProperSubsetOf` / `IsSupersetOf` / `IsProperSupersetOf` / `Overlaps` / `SetEquals` | The `ISet<T>` / `IReadOnlySet<T>` queries. |
| `void CopyTo(T[] array, int arrayIndex)` | Copy every element in ascending order. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in ascending order. |

Membership is defined by `TComparer` — two elements are the same element when the comparer orders them equal — and that holds throughout, including the set algebra. The members that need the *distinct* elements of their right-hand side collapse it with the set's own comparer rather than with `EqualityComparer<T>.Default`, so a comparer that calls two values equal when the default equality comparer does not answers exactly as `SortedSet<T>` with the equivalent `IComparer<T>` would: under a case-insensitive order a set holding `"a"` answers `true` to `Contains("A")` and *keeps* that member under `IntersectWith(["A"])`. Collapsing `other` with the comparer costs a sort where a `HashSet<T>` would have cost a hash pass, and that is not free: on `BTreeSet<int>` at 100,000 elements `SetEquals` measures **5.7 ms** against the **0.73 ms** the default-equality materialization took, and `IsProperSupersetOf` **0.89 ms** against **0.60 ms**. Against `SortedSet<T>` — the type this one replaces, and the only fair baseline now that the answers agree — that buys a win on the large `SetEquals` (**8.8 ms** there) and ⚠️ **a loss everywhere else measured**: `IsProperSupersetOf` at 100,000 is **0.89 ms against its 0.62 ms**, and at 1,000 elements both members lose (`SetEquals` **22.1 µs** against **15.7 µs**, `IsProperSupersetOf` **2.7 µs** against **1.2 µs**). Allocation goes the other way throughout — a `List<T>` copy instead of a `HashSet<T>` is about **4x less** than the path this replaces. `Add`, `Contains`, `Remove` and the range scans are untouched — set algebra is not this type's hot path, and the numbers above are a local short-job run; the CI series on the dashboard is the contract. A `null` element is legal and `Comparer<T>.Default` orders it before every non-`null` one; a value-type `default(T)` is just an ordinary element, sorted wherever the comparer puts it. Not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// A sweep line over interval endpoints: insert as events arrive, query the neighbourhood in order.
var active = new BTreeSet<int>();
foreach (int endpoint in endpoints)
{
    active.TryAdd(endpoint);
}

// The nearest active endpoint at or after `x`, and the next one strictly after it.
if (active.TryGetLowerBound(x, out int atOrAfter))
{
    Console.WriteLine(atOrAfter);
}

if (active.TryGetUpperBound(x, out int strictlyAfter))
{
    Console.WriteLine(strictlyAfter);
}

// Everything in the window, in order, without scanning the whole set.
foreach (int endpoint in active.EnumerateRange(windowStart, windowEnd))
{
    Process(endpoint);
}
```

## RankedSet&lt;T, TComparer&gt;

```csharp
public class RankedSet<T, TComparer> : ISet<T>, IReadOnlySet<T>, IReadOnlyList<T>
    where TComparer : struct, IComparer<T>

// Ordered by Comparer<T>.Default:
public class RankedSet<T> : RankedSet<T, DefaultComparer<T>>
```

An **order-statistics set**: everything `BTreeSet` offers, plus the two positional questions `SortedSet<T>` cannot answer — *where does this element rank?* (`IndexOf` for one that is present, `CountLessThan` for the rank one *would* take whether or not it is) and *what is the k-th smallest?* (`this[int]`) — both in `O(log n)`, on a set that is still being inserted into and removed from. It is the only mutable set in this library that is also an `IReadOnlyList<T>` (the immutable [`FrozenSortedSet`](#frozensortedsett) is the other), and it can be for exactly that reason.

The mutations are the other half of the trade and are **not** `O(log n)`: `Add` and `Remove` are `O(√n)`, spelled out under [how it is laid out](#layout-rankedset) below. That is the sqrt-decomposition bargain — `O(√n)` of the cheapest work a CPU does, in exchange for positional queries no tree of this shape answers at all.

### The gap it fills

This library could already rank and select three ways, and never over a set that changes: [`RankSelectBitVector`](#rankselectbitvector) over an *immutable* bit vector, [`FenwickTree<T>`](#fenwicktreet) and [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid) over a *fixed-length* sequence of positions. The ordered containers — [`BTreeSet<T, TComparer>`](#btreesett-tcomparer), [`BTreeDictionary<TKey, TValue, TComparer>`](#btreedictionarytkey-tvalue-tcomparer), [`Trie<TValue>`](#trietvalue) — have no rank at all.

The BCL's answers, beside this type's:

| The BCL answer | Mutation | Rank | Select |
| --- | --- | --- | --- |
| `SortedSet<T>` | `O(log n)` | none — `set.Count(x => x < v)` is `O(n)` | none — `set.ElementAt(k)` is `O(k)` |
| `SortedList<TKey, TValue>` | `O(n)` memmove | `O(log n)` (`IndexOfKey`) | `O(1)` |
| A hand-rolled sorted `List<T>` | `O(n)` memmove | `O(log n)` (`BinarySearch`) | `O(1)` |
| `ImmutableSortedSet<T>` (its `Builder` edits in place) | `O(log n)` | `O(log n)` (`IndexOf`) | `O(log n)` (indexer) |
| `RankedSet<T, TComparer>` | `O(√n)` memmove | `O(log n)` | `O(log n)` |

`ImmutableSortedSet<T>` answers the positional questions on a changing set without an `O(n)` step: its AVL nodes carry subtree counts. Otherwise its `Builder` pays what `SortedSet<T>` pays: a heap node per element, a pointer chase per level and an `IComparer<T>` interface call per comparison. The immutable set also copies the `O(log n)` nodes on each edit's path, where `SortedSet<T>` allocates at most one node per edit. Its `Builder` is [measured below](#rankedset-vs-the-builder) too, on an Apple M4: this type runs the churn-plus-query workload 1.4–1.7x faster at both sizes and leads every other measured group at 100,000 elements, while at 1,000 ranks and lookups are within 10% either way. This type's `O(√n)` mutation is one bounded, contiguous memmove rather than a whole-array one: it is what this layout pays for the two right-hand columns, where `ImmutableSortedSet<T>` pays a subtree count per node, updated on every edit. The workloads that need both are ordinary: live leaderboards (*what rank is this score, and who is 500th*), exact percentiles over a moving window, a sweep line that needs the median of its active set, a rate limiter naming the *n*-th busiest key exactly rather than sketched. Those workloads need **distinct** elements here, because this is a set: a window of samples with repeated values, or a leaderboard with tied scores, would lose its repeats and report wrong percentiles. [`RankedMultiSet`](#rankedmultisett-tcomparer) is the same layout with every copy kept.

<a id="layout-rankedset"></a>

### How it is laid out

**Sqrt decomposition.** Elements live in a jagged array of sorted buckets. Finding an element is a binary search over the per-bucket maxima followed by a binary search inside one contiguous array. The positional half is carried by a **Fenwick tree over the bucket lengths** — a few thousand `int`s at a million elements, which stay in cache: `IndexOf` is one prefix sum plus an in-bucket offset, and the indexer is one binary-lifting descent plus a direct array index.

The bucket capacity is the smallest power of two whose square is at least the element count, never below 512 — so `Θ(√n)`. A full bucket **grows in place** while it is under that capacity, and only **splits** once it has reached it; it merges with a neighbour when it falls below a quarter of its capacity and the union fits in half, so a quarter of a bucket's worth of operations has to pass before either boundary is crossed again.

**The one place that bound is off.** Neither a bucket's array nor the slot array behind the Fenwick tree is ever narrowed as elements leave, so after a contraction both terms are in the *high-water* count `Nmax` rather than the current `n`:

| After a contraction | Cost |
| --- | --- |
| An ordinary insert or remove — it shifts a bucket sized for what the set used to hold | `O(min(n, √Nmax))` |
| A **structural** one — the merge or bucket drop a removal can trigger — it rebuilds the tree across every historical slot | `Θ(√Nmax)`, with no `min` to save it |

So a set that grew to a hundred million and shrank to ten thousand pays those rather than `O(√n)`. Growth exercises the capacity rule and contraction does not, so this costs nothing to a set whose size is roughly stable — a sliding window, a leaderboard — and `TrimExcess()` is the way back: one `O(n)` rebuild at the current size puts both bounds back. `Clear()` resets them too, by releasing everything.

That capacity rule is not a tuning knob — it is what makes the cost stated below true. A split inserts a bucket between two others, shifting every later slot and rebuilding the Fenwick tree over them, which is `Θ(b)`. With a *fixed* capacity `C` the bucket count `b` grows as `n / C` and a split happens every `C / 2` inserts, so that `Θ(b)` work amortizes to `Θ(n / C²)` **per insert** — it grows with `n`, and past a few tens of millions of elements it dominates everything else. Holding `C` at `Θ(√n)` pins `b` at `Θ(√n)` and the number of splits at `Θ(√n)`, so their total is `Θ(n)` and the amortized structural cost per mutation is a constant.

**The cost, stated exactly:**

| | |
| --- | --- |
| `Contains`, `IndexOf`, `CountLessThan`, `CountLessThanOrEqual`, the bounds, `this[int]` | `O(log n)` |
| `Add`, `TryAdd`, `Remove`, `RemoveAt` | **`O(√n)`** — two binary searches and an `O(log b)` Fenwick update, plus a memmove of at most one bucket |
| `EnumerateRange`, enumeration | `O(log n + k)` / `O(n)`, over contiguous arrays |

The `√n` term is the in-bucket memmove, and it is the cheapest linear-time operation the machine has: one bounded, contiguous copy of at most a bucket, against a tree's chain of dependent pointer loads. It is also why the measured `Add` and `Remove` **beat** `SortedSet<T>`'s `O(log n)` at 100,000 elements (1.52x and 1.83x) rather than losing to it.

That layout, rather than subtree counts hung off `BTreeSet`'s nodes, is why this ships as its own type: a B-tree select lands at a leaf after `log₃₂(n)` dependent pointer chases, and augmenting the existing type would charge every `BTreeSet` user memory and per-level update work for a query class they did not ask for.

Footprint is one array object per bucket — roughly one per three quarters of a bucket capacity in steady state — and no per-element node, against `SortedSet<T>` and its one heap object per element. Bucket arrays are allocated at their full capacity, so element storage runs about `1.3x` the elements themselves in steady state and up to `2x` immediately after a round of splits. The capacity only ever rises with the element count, so a set that has been large and is now small keeps the wider arrays — and the memory that goes with them — until `TrimExcess()` rebuilds it at the current size, or `Clear()` releases everything.

### When to choose it over `SortedSet` — and when not to

Reach for it when the positional questions are asked of a set that changes. Reach for [`BTreeSet<T, TComparer>`](#btreesett-tcomparer) when they are never asked, for [`CeleritySet`](#celeritysett-thasher) or [`IntSet`](#intsetthasher) when order itself is not part of the question, and for a sorted `List<T>` when the set is built once and only queried — indexing one array is `O(1)` and unbeatable, and this type does not pretend otherwise. At a thousand elements the hand-rolled list wins the mixed workload outright — the numbers are below, and tracked on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=RankedSet).

<a id="measured-rankedset"></a>

### Measured

CI's sharded A/B run, `int` elements, shuffled inserts. That run had three arms per group: `SortedSet<T>` (the
baseline), a sorted `List<T>` kept by hand with `BinarySearch` + `Insert`, and this type. The
`ImmutableSortedSet<T>.Builder` arm added since is [measured separately below](#rankedset-vs-the-builder). The
ratios are *this type against that arm* — above 1 means it is faster.

| Group | vs `SortedSet<T>` @100k | vs sorted `List<T>` @100k | vs `SortedSet<T>` @1k | vs sorted `List<T>` @1k |
| --- | ---: | ---: | ---: | ---: |
| **Select** (k-th smallest) | **33,900x** | 0.07x | **1,440x** | 0.28x |
| **Rank** (`CountLessThan`) | **9,240x** | 1.04x | **190x** | 1.25x |
| **Mixed** (churn + a rank and a select per step) | **137x** | **1.62x** | **11.7x** | 0.93x |
| RangeScan | 6.18x | 0.57x | 5.97x | 1.09x |
| Remove | 1.83x | **11.9x** | 2.21x | 0.41x |
| Add | 1.52x | **10.8x** | 1.14x | 1.08x |
| Contains | 1.41x | 1.15x | 1.07x | 1.21x |

**The two left columns are the gap**, and they are not close: `SortedSet<T>` has no rank and no indexer, so
its answers are `set.Count(x => x < v)` and `set.ElementAt(k)`, and at 100,000 elements those are 22.7 ms and
31.9 ms against 2.5 µs and 944 ns here. Nothing about that is a tuning result — it is `O(n)` against
`O(log n)`.

**The right-hand columns are the honest ones.** A sorted `List<T>` indexes in `O(1)` and binary-searches in
`O(log n)` over one contiguous array, so it **wins selection outright** (14x at 100k, 3.5x at 1k) and wins the
range walk. It loses where it has to *move*: an insert or a remove memmoves half the array, which is 11x this
type at 100,000 elements. The `Mixed` group is where both weaknesses are charged at once, and it is the only
row that decides anything — **1.62x** the hand-roll and **137x** `SortedSet<T>` at 100k.

Two things worth saying plainly rather than rounding away:

- **At a thousand elements this type is not the answer.** The hand-rolled list beats it on `Mixed` (0.93x),
  on `Remove` (0.41x) and on `Select`; everything fits in cache and an `O(n)` memmove over 1,000 `int`s is
  nothing. The crossover is between the two sizes measured, closer to the small end.
- **The `Mixed` margin over the hand-roll is 1.62x, not an order of magnitude.** A short local sweep put it at
  8.9x; CI's A/B is the number published here, and the difference is why. Against `SortedSet<T>` the margin is
  two orders of magnitude, but that arm is winning on the *queries*, which the first two rows already isolate.

<a id="rankedset-vs-the-builder"></a>

**Against `ImmutableSortedSet<T>.Builder`.** Local runs on an Apple M4 (.NET 10, BenchmarkDotNet's default
job); x64 is not measured yet, and these arms have no dashboard card. The builder is filled by `Add` and never
frozen, so it edits in place. It has no range view, so its range scan is an `IndexOf` and then one indexer
descent per element. The ratios are *this type against the builder*, so above 1 means this type is faster.

The benchmark replays its input: every invocation asks the same 100 selects and ranks, and the other groups
insert, remove or look up the same key order each time. A CPU can learn input that repeats (the branch
predictor can memorize the paths, and at 100,000 elements the nodes on them can stay cached), so each size also
has a *rotated* column from [a scratch harness](https://github.com/marius-bughiu/Celerity/pull/640#issuecomment-6932418744)
that runs the same operations on input rotated across invocations: 1,024 probe batches for select and rank, and
16 key orders for the other groups. RangeScan was not rerun that way. The `SortedSet<T>` and sorted-`List<T>`
columns above come from the same replayed benchmark and have no rotated measurement.

| Group (vs the builder) | @100k, committed | @100k, rotated | @1k, committed | @1k, rotated |
| --- | ---: | ---: | ---: | ---: |
| **Mixed** (churn + a rank and a select per step) | **1.41x** | **1.44x** | **1.44x** | **1.73x** |
| Select (k-th smallest) | 1.82x | 4.29x | 3.68x | 8.37x |
| Rank (`CountLessThan` against `IndexOf`) | 1.22x | 1.46x | 1.08x | 0.99x |
| RangeScan | 9.28x | — | 4.16x | — |
| Remove | 1.70x | 1.74x | 1.23x | 1.23x |
| Add | 1.71x | 1.81x | 1.44x | 1.20x |
| Contains | 1.42x | 1.51x | 1.02x | ⚠️ 0.93x |

Replaying helps both arms, so it moves the ratios either way: it hides most of this type's select lead, and at
1,000 elements it flatters this type's rank, `Contains` and `Add`. No real query stream repeats itself, so the
rotated columns are the closer guide; the committed ones are what the benchmark records. The committed
`Contains` and `Remove` also query the builder in the order its nodes were allocated. At 100,000 elements,
rotating the `Contains` order slowed the builder by about 10% and this type not at all, and `RankedDictionary`'s
`Lookup` behaves the same way (10% against 3%). The rotated `Remove` keeps the allocation order, so if anything
it still flatters the builder. ⚠️ marks a cell that stays below 1 even with the builder at the slow end of its
99.9% confidence interval and this type at the fast end of its own.

This is the one baseline with no `O(n)` step, so outside the range walk, where the builder pays a descent per
element, these margins are the layout's rather than the complexity class's: contiguous buckets against a
48-byte heap node per `int` and a pointer chase per level. At 100,000 elements this type leads every measured
group with either input, and on rotated input its select lead is more than twice the committed benchmark's.
⚠️ At 1,000 elements, on rotated input, the builder ties it on rank and is 7% faster on `Contains`. The builder
also allocates a node per insert, so at 100,000 elements its `Add` allocates 8.7x this type's bytes and its
`Mixed` 141x. A second launch of the committed `Add`, `Remove` and `RangeScan` groups agreed within 10%.

### Constructors

```csharp
public RankedSet()
public RankedSet(TComparer comparer)
public RankedSet(IEnumerable<T> source)
public RankedSet(IEnumerable<T> source, TComparer comparer)
```

There is no capacity and no load factor. The `IEnumerable` overloads throw `ArgumentNullException` on a null source and silently ignore duplicates.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `TComparer Comparer { get; }` | Element count; the comparer defining the order. |
| `T this[int index] { get; }` | The `index`-th smallest, `O(log n)`. Throws `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `int IndexOf(T item)` | The rank of `item`, `O(log n)`, or `-1` when it is absent. |
| `int CountLessThan(T item)` / `int CountLessThanOrEqual(T item)` | The rank `item` *would* occupy, whether or not it is present — what a percentile query needs. |
| `void RemoveAt(int index)` | Remove by rank, `O(√n)` — `O(log n)` to find it, then at most one bucket shifts. No BCL sorted set has a `RemoveAt`; `SortedList<,>.RemoveAt` removes by rank from a map, in `O(n)`. |
| `void Add(T item)` | Insert, `O(√n)`; throws `ArgumentException` when the element is already present (the family-wide set convention). |
| `bool TryAdd(T item)` | Non-throwing insert, `O(√n)`. `ISet<T>.Add` and `ICollection<T>.Add` both map to this. |
| `bool Contains(T item)` | `O(log n)`. |
| `bool Remove(T item)` | `O(√n)` — `O(log n)` to find it, then at most one bucket shifts. |
| `void Clear()` | Drop every element; the set releases all of its bucket arrays and resets the bucket capacity. |
| `void TrimExcess()` | Rebuild at the capacity the *current* count calls for, `O(n)`, packing buckets three-quarters full. The remedy for the high-water bound above; invalidates active enumerators. |
| `T Min { get; }` / `T Max { get; }` | Smallest / largest element, `O(1)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out T item)` / `TryGetMax(out T item)` | The non-throwing forms. |
| `bool TryGetLowerBound(T item, out T bound)` / `TryGetUpperBound(T item, out T bound)` | Smallest element **≥** / **>** `item`, `O(log n)`. |
| `RangeEnumerable EnumerateRange(T fromInclusive, T toExclusive)` | The elements of the half-open range, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `UnionWith` / `IntersectWith` / `ExceptWith` / `SymmetricExceptWith` | In-place `ISet<T>` algebra, with `HashSet<T>` semantics. One exception: `ExceptWith` over a lazy view of the same set throws, as described under [`CeleritySet`](#celeritysett-thasher). |
| `IsSubsetOf` / `IsProperSubsetOf` / `IsSupersetOf` / `IsProperSupersetOf` / `Overlaps` / `SetEquals` | The `ISet<T>` / `IReadOnlySet<T>` queries. |
| `void CopyTo(T[] array, int arrayIndex)` | Copy every element in ascending order. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in ascending order. |

Membership is defined by `TComparer` — two elements are the same element when the comparer orders them equal — and that holds throughout, including the set algebra and the positional surface. The ten algebra members split only by *how* they reach the right-hand side, not by what keys it:

| Stream `other` against this set | Collapse `other` with `TComparer` first |
| --- | --- |
| `UnionWith`, `ExceptWith`, `Overlaps`, `IsSupersetOf` | `IntersectWith`, `SymmetricExceptWith`, `SetEquals`, `IsSubsetOf`, `IsProperSubsetOf`, `IsProperSupersetOf` |

The right-hand column needs the *distinct* elements of `other` — for a membership probe, a toggle, or a cardinality test — and collapses runs the comparer orders equal, so `["a", "A"]` is one element under a case-insensitive order just as it is to the set itself. So a set holding `"a"` answers `true` to `Contains("A")`, reports `IndexOf("A")` as `0`, and *keeps* that member under `IntersectWith(["A"])` — the answers `SortedSet<T>` gives with the equivalent `IComparer<T>`. Collapsing `other` with the comparer costs a sort where a `HashSet<T>` would have cost a hash pass, and that is not free: on `BTreeSet<int>` at 100,000 elements `SetEquals` measures **5.7 ms** against the **0.73 ms** the default-equality materialization took, and `IsProperSupersetOf` **0.89 ms** against **0.60 ms**. Against `SortedSet<T>` — the type this one replaces, and the only fair baseline now that the answers agree — that buys a win on the large `SetEquals` (**8.8 ms** there) and ⚠️ **a loss everywhere else measured**: `IsProperSupersetOf` at 100,000 is **0.89 ms against its 0.62 ms**, and at 1,000 elements both members lose (`SetEquals` **22.1 µs** against **15.7 µs**, `IsProperSupersetOf` **2.7 µs** against **1.2 µs**). Allocation goes the other way throughout — a `List<T>` copy instead of a `HashSet<T>` is about **4x less** than the path this replaces. `Add`, `Contains`, `Remove` and the range scans are untouched — set algebra is not this type's hot path, and the numbers above are a local short-job run; the CI series on the dashboard is the contract. Whether a `null` element is legal is `TComparer`'s decision, not this type's: under `DefaultComparer<T>` — and so under the `RankedSet<T>` alias — `Comparer<T>.Default` orders `null` before every non-`null` element and it is an ordinary member, while a hand-written comparer that dereferences its arguments will throw on one. A value-type `default(T)` is just an ordinary element, sorted wherever the comparer puts it. Not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// The top N *distinct* scores, kept live as they arrive. This is a set, so an equal score is not a second
// entry — which is what makes evicting by rank 0 exactly right here: the lowest distinct score is the one
// that falls out of the top N. To keep every sample instead, use RankedMultiSet<int>, which keeps equal
// scores as separate entries in arrival order.
var top = new RankedSet<int>();

foreach (int score in arriving)
{
    top.TryAdd(score);

    if (top.Count > keep)
    {
        top.RemoveAt(0);      // drop the lowest distinct score, by rank — O(√n)
    }
}

// Where does this score stand, and who is at a given position?
Console.WriteLine(top.IndexOf(myScore));          // rank, or -1 if it is not in the set
Console.WriteLine(top.CountLessThan(myScore));    // the rank it would take, present or not
Console.WriteLine(top[top.Count / 2]);            // the median of the scores retained
Console.WriteLine(top[top.Count - 10]);           // the tenth from the top

// The ordered surface is all there too.
foreach (int score in top.EnumerateRange(1000, 2000))
{
    Process(score);
}
```

## RankedDictionary&lt;TKey, TValue, TComparer&gt;

```csharp
public class RankedDictionary<TKey, TValue, TComparer>
    : IDictionary<TKey, TValue?>, IReadOnlyDictionary<TKey, TValue?>
    where TComparer : struct, IComparer<TKey>

// Ordered by Comparer<TKey>.Default:
public class RankedDictionary<TKey, TValue> : RankedDictionary<TKey, TValue, DefaultComparer<TKey>>
```

An **order-statistics dictionary**: the map counterpart of [`RankedSet`](#rankedsett-tcomparer). It has the ordered map surface of [`BTreeDictionary`](#btreedictionarytkey-tvalue-tcomparer) (bounds, `EnumerateRange`, `Min` / `Max`, struct `Keys` / `Values` views), plus the two positional questions: *where does this key rank?* (`IndexOfKey`, or `CountLessThan` for a key that may be absent) and *which entry is k-th?* (`GetKeyAtIndex`, `GetValueAtIndex`, `GetEntryAtIndex`). Both are `O(log n)` on a map that is still being inserted into and removed from. The positional names are `SortedList<TKey, TValue>`'s, so code written against that type moves over with few changes.

### The gap it fills

| The BCL answer | Insert / remove | Rank of a key | Entry at rank k |
| --- | --- | --- | --- |
| `SortedDictionary<TKey, TValue>` | `O(log n)` | none: a walk, `O(n)` | none: `ElementAt(k)`, `O(k)` |
| `SortedList<TKey, TValue>` | `O(n)` memmove of two arrays | `O(log n)` (`IndexOfKey`) | `O(1)` |
| A key-ordered `ImmutableSortedSet<KeyValuePair<TKey, TValue>>` (its `Builder` edits in place) | `O(log n)` | `O(log n)` (`IndexOf` of a probe pair) | `O(log n)` (indexer) |
| `RankedDictionary<TKey, TValue, TComparer>` | `O(√n)` memmove of one bucket | `O(log n)` | `O(log n)` |

The `ImmutableSortedSet` row is a set of pairs ordered by key, standing in for a map: no BCL map is `O(log n)` on both halves. Its `Builder` is [measured below](#rankeddictionary-vs-the-builder) on an Apple M4: this type is faster in every measured group at 100,000 entries. ⚠️ At 1,000 the set of pairs inserts faster, and the benchmark as committed, which replays its input, also has it ahead on removes, ranks and the mixed workload. The workloads are the ones `RankedSet` serves where each key carries a payload: a live leaderboard keyed by score that reports a player's rank and who holds a given place, an order book that reads its k-th price level and the size resting there, a time-keyed window that reads its median entry.

### How it is laid out

`RankedSet`'s layout, with a value array beside each bucket's key array: sorted buckets of `Θ(√n)` capacity (never below 512) and a Fenwick tree over the bucket lengths. See [how RankedSet is laid out](#layout-rankedset) for the capacity rule, the cost table and the high-water caveat. All three apply unchanged, and `TrimExcess()` is the remedy after a sharp contraction. A lookup searches only key arrays; the value array is touched only to read or write the matching value, or by the same memmove that shifts the keys.

| | |
| --- | --- |
| `TryGetValue`, `ContainsKey`, the indexer getter, `IndexOfKey`, `CountLessThan`, `CountLessThanOrEqual`, the bounds, `GetKeyAtIndex` / `GetValueAtIndex` / `GetEntryAtIndex` | `O(log n)` |
| An overwrite: the indexer setter on an existing key, `SetValueAtIndex` | `O(log n)` |
| `Add`, `TryAdd`, the indexer setter on a new key, `Remove`, `RemoveAt` | **`O(√n)`**: a memmove of at most one bucket's keys and the same span of its values |
| `EnumerateRange`, enumeration | `O(log n + k)` / `O(n)` |

### When to choose it — and when not to

Use it when the positional questions are asked of a map that changes. Use [`BTreeDictionary`](#btreedictionarytkey-tvalue-tcomparer) when they are never asked: its mutations are `O(log n)`. Use `SortedList<TKey, TValue>` when the map is built once and then only queried, because its `O(1)` select cannot be beaten. Use a hash dictionary when order is not part of the question.

<a id="measured-rankeddictionary"></a>

### Measured

A local run on an Apple M-series machine on .NET 10 (BenchmarkDotNet's default job), with `int` keys inserted in shuffled order. The ratios are *this type against that arm*, so above 1 means this type is faster. CI's series is on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=RankedDictionary), and that series is the contract.

| Group | vs `SortedList` @100k | vs `SortedList` @1k |
| --- | ---: | ---: |
| **Mixed** (a key removed and re-inserted, then a rank and a select, per step) | **94x** | **1.40x** |
| **Remove** | **30.4x** | 1.15x |
| **Add** | **27.7x** | 1.10x |
| Rank (`IndexOfKey`) | 1.16x | 1.04x |
| Lookup (`TryGetValue`) | 1.15x | 1.05x |
| RangeScan | ⚠️ 0.80x | 1.10x |
| Select (`GetValueAtIndex`) | ⚠️ **0.10x** | ⚠️ 0.35x |

The pre-registered bar was 5x `SortedList` on `Mixed` at 100,000 entries; it measured **94x**. On the same workload `SortedDictionary`, which has to walk the tree for both queries, is **6,650x** slower than this type at 100,000 and 44x at 1,000. `Add` at 100,000 also allocates about half what `SortedList` does (1.09 MB against 2.10 MB), because `SortedList` doubles two arrays.

⚠️ **Select is an outright loss.** `SortedList` reads the k-th value with one array index; this type does a Fenwick descent first, which is 9.7x slower at 100,000 entries and 2.8x slower at 1,000. The range scan also loses at 100,000 (0.80x), because `SortedList` walks one array and this type crosses bucket boundaries. If the map is built once and only queried, use `SortedList`. At 1,000 entries everything fits in cache and the two are close everywhere except select.

<a id="rankeddictionary-vs-the-builder"></a>

**Against a key-ordered `ImmutableSortedSet<KeyValuePair<int, int>>.Builder`.** Local runs on an Apple M4 (.NET 10, BenchmarkDotNet's default job); x64 is not measured yet, and these arms have no dashboard card. The builder is filled by `Add` and never frozen, so it edits in place. A lookup is `TryGetValue` of a probe pair, a rank is `IndexOf` of one, and the range scan is an `IndexOf` and then one indexer descent per entry, since the set has no range view. The columns follow [`RankedSet`'s](#rankedset-vs-the-builder): the benchmark as committed, which replays its input, beside the same operations on rotated input from the same [scratch harness](https://github.com/marius-bughiu/Celerity/pull/640#issuecomment-6932418744) (1,024 probe batches for select and rank, 16 key orders for add, remove and lookup, and 16 draws of the 1,000 mixed steps). The table above replays its input too. The ratios are *this type against the builder*, so above 1 means this type is faster, and ⚠️ marks a cell that stays below 1 even with the builder at the slow end of its 99.9% confidence interval and this type at the fast end of its own.

| Group (vs the builder) | @100k, committed | @100k, rotated | @1k, committed | @1k, rotated |
| --- | ---: | ---: | ---: | ---: |
| **Mixed** (a key removed and re-inserted, then a rank and a select, per step) | **1.44x** | **1.29x** | ⚠️ 0.91x | **1.16x** |
| Select (`GetValueAtIndex` against the indexer) | 1.94x | 4.21x | 3.45x | 8.00x |
| Rank (`IndexOfKey` against `IndexOf`) | 1.26x | 1.60x | ⚠️ 0.94x | 1.14x |
| RangeScan | 7.14x | — | 3.38x | — |
| Remove | 1.51x | 1.44x | ⚠️ 0.82x | 0.96x |
| Add | 1.41x | 1.47x | ⚠️ 0.94x | ⚠️ 0.95x |
| Lookup (`TryGetValue`) | 1.47x | 1.67x | 1.10x | 1.04x |

At 100,000 entries this type leads every measured group with either input, by 1.26x or more, and its `Add` allocates under a quarter of the builder's bytes (1.09 MB against 4.80 MB). ⚠️ **At 1,000 entries the set of pairs inserts faster with either input**, and the committed benchmark also has it ahead on removes, ranks and the mixed workload. On rotated input this type wins rank and the mixed workload by 1.14–1.16x, and removes are close to level (0.96x). Those 1,000-entry cells also vary between runs: a second draw of the rank probes put rank at 1.04x, and three launches of the same `Remove` input ranged from 0.68x to 0.82x.

### Constructors

```csharp
public RankedDictionary()
public RankedDictionary(TComparer comparer)
public RankedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> source)
public RankedDictionary(IEnumerable<KeyValuePair<TKey, TValue>> source, TComparer comparer)
```

There is no capacity and no load factor. The `IEnumerable` overloads throw `ArgumentNullException` on a null source and `ArgumentException` on a duplicate key, as `BTreeDictionary`'s do.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `TComparer Comparer { get; }` | Entry count; the comparer defining the key order. |
| `TValue this[TKey key] { get; set; }` | Lookup, `O(log n)`; throws `KeyNotFoundException` when the key is absent. The setter inserts (`O(√n)`) or overwrites in place (`O(log n)`). |
| `KeyCollection Keys` / `ValueCollection Values` | Allocation-free struct views in key order. Read-only `ICollection<T>`s: their mutators throw `NotSupportedException`. |
| `void Add(TKey key, TValue? value)` / `bool TryAdd(TKey key, TValue? value)` | Insert, `O(√n)`. `Add` throws `ArgumentException` on a duplicate key; `TryAdd` returns `false` and leaves the entry untouched. |
| `bool TryGetValue(TKey key, out TValue? value)` / `bool ContainsKey(TKey key)` | `O(log n)`. |
| `bool ContainsValue(TValue? value)` | `O(n)` scan with `EqualityComparer<TValue>.Default`. |
| `int IndexOfKey(TKey key)` | The rank of `key`, `O(log n)`, or `-1` when it is absent. |
| `int CountLessThan(TKey key)` / `int CountLessThanOrEqual(TKey key)` | The rank `key` *would* occupy, whether or not it is present. |
| `TKey GetKeyAtIndex(int index)` / `TValue? GetValueAtIndex(int index)` | The key or value of the entry at rank `index`, `O(log n)`. |
| `KeyValuePair<TKey, TValue?> GetEntryAtIndex(int index)` | The whole entry at rank `index` in one descent. |
| `void SetValueAtIndex(int index, TValue? value)` | Overwrite the value at rank `index`, `O(log n)`. Not a structural change, so it does not invalidate enumerators. |
| `bool Remove(TKey key)` / `bool Remove(TKey key, out TValue? value)` | `O(√n)`; the second form returns the removed value. |
| `void RemoveAt(int index)` | Remove by rank, `O(√n)`. |
| `void Clear()` | Drop every entry and release every bucket array. |
| `void TrimExcess()` | Rebuild at the capacity the *current* count calls for, `O(n)`, packing buckets three-quarters full. Invalidates active enumerators. |
| `KeyValuePair<TKey, TValue?> Min { get; }` / `Max { get; }` | First / last entry, `O(1)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out …)` / `TryGetMax(out …)` | The non-throwing forms. |
| `bool TryGetLowerBound(TKey key, out …)` / `TryGetUpperBound(TKey key, out …)` | First entry whose key is **≥** / **>** `key`, `O(log n)`. |
| `RangeEnumerable EnumerateRange(TKey fromInclusive, TKey toExclusive)` | The entries of the half-open key range, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `void CopyTo(KeyValuePair<TKey, TValue?>[] array, int arrayIndex)` | Copy every entry in key order. |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in key order. |

Every positional member throws `ArgumentOutOfRangeException` for an `index` outside `[0, Count)`. Key identity is `TComparer`'s: two keys are the same key when the comparer orders them equal. Under `DefaultComparer<TKey>` a `null` key is an ordinary key that orders first, which `SortedDictionary` rejects. A value-type `default(TKey)` sorts wherever the comparer puts it; there is no out-of-band slot as in the hash family. An overwrite of an existing key's value does not invalidate enumerators, matching `Dictionary<TKey, TValue>`. Not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// Leaderboard: score -> player. Scores are distinct keys here; for tied scores, key by (score, playerId).
var board = new RankedDictionary<int, string>();
board[120] = "ada";
board[340] = "brian";
board[90]  = "cleo";
board[500] = "dmitri";

Console.WriteLine(board.GetValueAtIndex(board.Count - 1)); // dmitri, the top score
Console.WriteLine(board.IndexOfKey(340));                  // 2, two scores below it
Console.WriteLine(board.CountLessThan(300));               // 2, the rank 300 would take
Console.WriteLine(board.GetEntryAtIndex(board.Count / 2)); // [340, brian], the median entry

// A score changes: remove the old key and insert the new one, O(√n) each.
board.Remove(120, out string? player);
board[410] = player!;

board.RemoveAt(0);                                         // drop the lowest score, by rank
foreach (var (score, name) in board.EnumerateRange(300, 450))
{
    Console.WriteLine($"{score}: {name}");                 // 340: brian, 410: ada
}
```

## RankedMultiSet&lt;T, TComparer&gt;

```csharp
public class RankedMultiSet<T, TComparer> : ICollection<T>, IReadOnlyList<T>
    where TComparer : struct, IComparer<T>

// Ordered by Comparer<T>.Default:
public class RankedMultiSet<T> : RankedMultiSet<T, DefaultComparer<T>>
```

An **order-statistics multiset**: [`RankedSet`](#rankedsett-tcomparer) with duplicates kept. `Add` never rejects an element. `CountOf` says how many copies there are, `CountLessThan` gives the rank a value would take, and `this[int]` gives the k-th smallest counting every copy. All three are `O(log n)` on a collection that is still being inserted into and removed from.

### The gap it fills

.NET has no sorted collection that keeps duplicates. `SortedSet<T>`, `SortedList<TKey, TValue>` and `SortedDictionary<TKey, TValue>` all reject a second equal element. `RankedSet` rejects it too, which matters because its two headline workloads are full of ties. A window of latency samples repeats values, and a leaderboard has tied scores. A set silently drops the repeats, so its percentiles are wrong.

| The workaround | Duplicates | Mutation | Rank | Select |
| --- | --- | --- | --- | --- |
| `SortedSet<(T, long Seq)>`: a tie-break sequence number in every element | yes, by widening the element | `O(log n)` | none, `O(n)` | none, `O(k)` |
| `SortedDictionary<T, int>`: a count per distinct value | counts only, not the elements | `O(log n)` | none, `O(n)` | none, `O(n)` |
| A hand-rolled sorted `List<T>` with lower- and upper-bound searches | yes | `O(n)` memmove | `O(log n)` | `O(1)` |
| `ImmutableSortedSet<(T, long Seq)>` (its `Builder` edits in place): the same composite in an AVL tree that counts its subtrees | yes, by widening the element | `O(log n)` | `O(log n)` (`IndexOf`) | `O(log n)` (indexer) |
| `RankedMultiSet<T, TComparer>` | yes | `O(√n)` memmove | `O(log n)` | `O(log n)` |

The `ImmutableSortedSet` composite's `Builder` is [measured below](#rankedmultiset-vs-the-builder) on an Apple M4, in separate runs from the `SortedSet` composite and the sorted list: this type is faster in every group at both sizes, 1.39–1.69x on the sliding-window workload.

### Equal elements keep insertion order

`Add` places a new element **after** every element the comparer orders equal to it, and `Remove` takes the **earliest-added** of them. So the type is stable: among ties it is first in, first out. Enumeration, `this[int]`, `Min` and the bounds all see equal elements in arrival order, and splits, merges and `TrimExcess` preserve it. That matters when the comparer looks at only part of the element. For example, events ordered by timestamp keep their arrival order within one timestamp, and `Remove` with any event of that timestamp takes the oldest one. The `IEnumerable` constructors insert in enumeration order, so they are stable too.

### How it is laid out

The layout is `RankedSet`'s: sorted buckets of `Θ(√n)` capacity (never below 512), with a Fenwick tree over the bucket lengths for the positional half. See [how RankedSet is laid out](#layout-rankedset) for the capacity rule and the high-water caveat. Both apply unchanged, and `TrimExcess()` is the remedy after a sharp contraction. One thing differs: a run of equal elements can span several buckets, and several buckets can then share the same maximum. So every query searches for a **boundary**, either the first element not less than the probe or the first element greater than it, rather than for any match.

| | |
| --- | --- |
| `Contains`, `CountOf`, `IndexOf`, `LastIndexOf`, `CountLessThan`, `CountLessThanOrEqual`, the bounds, `this[int]` | `O(log n)` |
| `Add`, `Remove`, `RemoveAt` | **`O(√n)`**: an `O(log n)` search (two binary searches, or a Fenwick descent for `RemoveAt`) and an `O(log b)` Fenwick update, plus a memmove of at most one bucket |
| `RemoveAll(item)` | One pass over a run of `k` copies: trim its two end buckets, drop the buckets between in one shift, rebuild the index once. `O(√n + k)`, not `k` separate removals |
| `EnumerateRange`, enumeration | `O(log n + k)` / `O(n)`, over contiguous arrays |

### When to choose it, and when not to

Reach for it when a sorted collection has to keep repeats and answer rank or select questions while it changes: a sliding-window percentile over raw samples, a leaderboard with ties, or the "sorted list with duplicate keys" the BCL does not have. Reach for [`RankedSet`](#rankedsett-tcomparer) when the elements really are distinct, since it adds the `ISet<T>` algebra. Use [`RollingQuantile`](statistics.md#rollingquantile) when only one fixed quantile of a window is needed. Use a sorted array when the data is built once and only queried, because indexing one array is `O(1)`. At about a thousand elements the hand-rolled sorted `List<T>` wins the mixed workload, because its memmove fits in cache.

<a id="measured-rankedmultiset"></a>

### Measured

A local short-job run (Apple M-series, .NET 8), `int` elements drawn from `ItemCount / 320` distinct values (at least 16). So the `Mixed` window holds about sixteen copies of each value at 100,000. That run had three arms per group: `SortedSet<(int, long)>` (the composite workaround, and the baseline), a sorted `List<int>` with hand-written lower- and upper-bound searches, and this type. The composite's `ImmutableSortedSet` builder arm added since is [measured separately below](#rankedmultiset-vs-the-builder). The ratios are *this type against that arm*, so above 1 means it is faster. The CI series on the [dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/?collection=RankedMultiSet) is the contract.

| Group | vs `SortedSet<(T, long)>` @100k | vs sorted `List<T>` @100k | vs `SortedSet<(T, long)>` @1k | vs sorted `List<T>` @1k |
| --- | ---: | ---: | ---: | ---: |
| **Mixed** (sliding window + a rank and a select per step) | **166x** | **1.82x** | **8.6x** | ⚠️ 0.76x |
| Select (k-th smallest) | 57,700x | 0.08x | 920x | 0.14x |
| Rank (`CountLessThan`) | 16,600x | 0.72x | 262x | 0.78x |
| CountOf | 72x | 0.75x | 31x | 0.75x |
| Add | 1.48x | **17.4x** | 1.20x | 0.95x |
| Remove (one copy per call) | 1.44x | **18.6x** | — | — |

The 1k `Remove` cells are left out because that group runs with `[IterationSetup]`, so BenchmarkDotNet takes one invocation per iteration and a short job is mostly warm-up there.

**The Mixed row is the one that decides anything.** At 100,000 this type beats both pre-registered bars: 1.5x the hand-rolled list and 10x the composite `SortedSet`. At a thousand elements the list wins (0.76x), because a 50-element window fits in cache. This is a large-collection type. On pure queries the sorted list is ahead, since it indexes one array and searches one contiguous span. It loses only where it has to move elements, at 17–19x on `Add` and `Remove` at 100,000.

<a id="rankedmultiset-vs-the-builder"></a>

**Against the composite in an `ImmutableSortedSet<(int, long)>.Builder`.** Local runs on an Apple M4 (.NET 10, BenchmarkDotNet's default job); x64 is not measured yet, and these arms have no dashboard card. The builder is filled by `Add` and never frozen, so it edits in place. No element carries `long.MinValue` or `long.MaxValue` as its sequence number, so a rank is the complement of one `IndexOf((value, long.MinValue))`, and a count is the gap between that and the same search with `long.MaxValue`. The columns follow [`RankedSet`'s](#rankedset-vs-the-builder): the benchmark as committed, which replays its input, beside the same operations on rotated input from the same [scratch harness](https://github.com/marius-bughiu/Celerity/pull/640#issuecomment-6932418744) (1,024 probe batches for select, rank and `CountOf`, and 16 value draws for add, remove and the mixed workload). The table above replays its input too. The ratios are *this type against the builder*, so above 1 means this type is faster.

| Group (vs the builder) | @100k, committed | @100k, rotated | @1k, committed | @1k, rotated |
| --- | ---: | ---: | ---: | ---: |
| **Mixed** (sliding window + a rank and a select per step) | **1.39x** | **1.41x** | **1.60x** | **1.69x** |
| Select (k-th smallest) | 1.98x | 4.40x | 3.56x | 7.88x |
| Rank (`CountLessThan`) | 2.55x | 1.95x | 2.09x | 1.43x |
| CountOf | 2.47x | 2.47x | 2.39x | 1.98x |
| Add | 1.62x | 1.65x | 1.87x | 1.25x |
| Remove (one copy per call) | 1.53x | 1.49x | 1.31x | 1.08x |

This type is faster in every group at both sizes with either input. Rotating the input widens its select lead and narrows its rank lead at both sizes, and at 1,000 elements it also narrows the count and mutation leads. The builder also allocates a 56-byte node per composite element, so at 100,000 elements its `Add` allocates 8.8x this type's bytes and its `Mixed` 152x.

### Constructors

```csharp
public RankedMultiSet()
public RankedMultiSet(TComparer comparer)
public RankedMultiSet(IEnumerable<T> source)
public RankedMultiSet(IEnumerable<T> source, TComparer comparer)
```

There is no capacity and no load factor. The `IEnumerable` overloads throw `ArgumentNullException` on a null source and keep every element, with equal elements in enumeration order.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` / `TComparer Comparer { get; }` | Element count, counting every copy; the comparer defining the order. |
| `T this[int index] { get; }` | The `index`-th smallest counting duplicates, `O(log n)`. Throws `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `void Add(T item)` | Insert after every equal element, `O(√n)`. Never rejects. `ICollection<T>.Add` is the same call. |
| `bool Contains(T item)` | Whether at least one equal element is present, `O(log n)`. |
| `int CountOf(T item)` | How many elements are equal to `item`, `O(log n)` however many there are. |
| `int IndexOf(T item)` / `int LastIndexOf(T item)` | The position of the first / last equal element, `O(log n)`, or `-1` when there is none. |
| `int CountLessThan(T item)` / `int CountLessThanOrEqual(T item)` | The rank `item` would take, before / after its own copies, whether or not it is present. |
| `bool Remove(T item)` | Remove one copy, the earliest added, `O(√n)`. Returns `false` when none is equal. |
| `int RemoveAll(T item)` | Remove every copy in one pass, however many buckets the run spans. Returns the number removed. |
| `void RemoveAt(int index)` | Remove by rank, `O(√n)`. |
| `void Clear()` | Drop every element and release every bucket and slot array. A no-op on an empty multiset does not invalidate enumerators. |
| `void TrimExcess()` | Rebuild at the capacity the current count calls for, `O(n)`, preserving the order of equal elements. Invalidates active enumerators. |
| `T Min { get; }` / `T Max { get; }` | Smallest (earliest of its ties) / largest (latest of its ties), `O(1)`. Throws `InvalidOperationException` when empty. |
| `bool TryGetMin(out T item)` / `TryGetMax(out T item)` | The non-throwing forms. |
| `bool TryGetLowerBound(T item, out T bound)` / `TryGetUpperBound(T item, out T bound)` | First element **≥** / **>** `item`, `O(log n)`. |
| `RangeEnumerable EnumerateRange(T fromInclusive, T toExclusive)` | Every element of the half-open range, duplicates included, ascending, in `O(log n + k)`. Throws `ArgumentException` when the bounds are inverted. |
| `void CopyTo(T[] array, int arrayIndex)` | Copy every element in ascending order, one array copy per bucket. Follows [the `CopyTo` argument contract](#the-copyto-argument-contract). |
| `Enumerator GetEnumerator()` | Allocation-free struct enumerator in ascending order. |

Equality is defined by `TComparer`: two elements are copies of the same value when the comparer orders them equal, even if they differ otherwise. Under `DefaultComparer<T>`, `null` orders first and is an ordinary element, and it can repeat like any other. Adding (always), a `Remove` that finds a copy, a `RemoveAll` that finds at least one, `RemoveAt`, a `Clear` that removes something, and `TrimExcess` on a non-empty multiset invalidate active enumerators. Lookups and a removal that finds nothing do not. Not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// The last 1,000 latency samples, ties and all, with any percentile on demand.
var window = new RankedMultiSet<int>();
var arrivals = new Queue<int>();

foreach (int latency in samples)
{
    window.Add(latency);
    arrivals.Enqueue(latency);
    if (arrivals.Count > 1_000)
    {
        window.Remove(arrivals.Dequeue());   // one copy, not every equal sample
    }
}

Console.WriteLine(window[(window.Count - 1) / 2]);          // p50
Console.WriteLine(window[(window.Count - 1) * 99 / 100]);   // p99
Console.WriteLine(window.CountOf(250));                      // samples at exactly 250 ms
Console.WriteLine(window.Count - window.CountLessThan(250)); // samples at or above 250 ms

// Stability: events ordered by timestamp alone keep their arrival order within a timestamp.
var timeline = new RankedMultiSet<(long At, string Name), ByTimestamp>();
timeline.Add((10, "first"));
timeline.Add((10, "second"));
Console.WriteLine(timeline[0].Name);   // first

readonly struct ByTimestamp : IComparer<(long At, string Name)>
{
    public int Compare((long At, string Name) x, (long At, string Name) y) => x.At.CompareTo(y.At);
}
```

## CompressedGraph

```csharp
public sealed class CompressedGraph : IReadOnlyList<GraphEdge>
```

A **compressed sparse row (CSR) graph**: a build-once, immutable directed graph over dense vertex ids `[0, VertexCount)`, stored as two flat `int[]` so a vertex's neighbours are a `ReadOnlySpan<int>` slice of one contiguous array rather than a heap object of their own.

.NET ships nothing for this. There is no graph, no adjacency list, no adjacency matrix and no traversal anywhere in `System.Collections`, so the idiom that fills the vacuum is `Dictionary<int, List<int>>` — or, once a developer notices the ids are dense, `List<int>[]`. Both are benchmarked. What they pay is a hash lookup per vertex visited (the dictionary form only), one `List<int>` object plus its backing array per vertex, and an indirection through both on the one loop a traversal actually runs.

The shipped types that sit next to graphs do not replace this and are not replaced by it. [`SparseSet`](#sparseset) is the **visited set** a traversal needs — its own documentation says so — which is bookkeeping, not the graph. [`DisjointSet<T>`](#disjointsett) answers *are these two connected* after a sequence of unions, which is a connectivity oracle: it cannot enumerate a vertex's neighbours, and it is undirected by construction. [`AncestryIndex`](#ancestryindex) answers *is `a` above `b`* and the lowest common ancestor in `O(1)`, but only over a **rooted forest** given as a parent array: at most one parent per node, and no cycles.

### The entry type: `GraphEdge`

```csharp
public readonly struct GraphEdge : IEquatable<GraphEdge>
{
    public GraphEdge(int source, int target);

    public int Source { get; }
    public int Target { get; }

    public void Deconstruct(out int source, out int target);
}
```

Both endpoints are dense vertex ids. The edge is **directed**, so `(1, 2)` and `(2, 1)` are different edges and compare unequal. The struct carries no payload deliberately: a graph on dense ids lets you keep per-**vertex** data in a parallel array of your own indexed by the same id, which is why `CompressedGraph` is not generic. Per-**edge** data is a different matter and this does not give it to you — the build sorts each vertex's targets and collapses duplicates, so an array parallel to the *input* edge order no longer lines up with anything the graph exposes.

### How it works

`_offsets` holds `VertexCount + 1` entries, where vertex `v`'s targets occupy `_targets[_offsets[v].._offsets[v + 1]]`; the trailing entry is the edge count, which removes the bounds special case from every slice. Building is a counting scatter — count each vertex's out-degree, prefix-sum it into starting positions, scatter the targets — then one sort per vertex, so `O(V + E log d)` for maximum out-degree `d`. The sort is what makes each target slice ascending, which is what makes `ContainsEdge` a binary search rather than a scan.

Duplicate edges **collapse** during that pass: this is an edge *set*, which is what makes `Degree` a count of distinct neighbours. A self-loop `(v, v)` is a legal edge and is preserved. An **undirected** graph is built by supplying each edge in both directions; there is no factory for it, because silently doubling your input is worse than one documented line.

Both traversals use the caller's destination buffer as the traversal queue, so the only other state is a bitmap or an in-degree array rented from `ArrayPool<T>` and returned. Once the pool is warm a repeated traversal allocates nothing — `ArrayPool<T>.Shared` allocates when it has no suitable buffer, so a first or contended call can still allocate.

<a id="measured-compressedgraph"></a>

### Measured

At 100,000 vertices and 800,000 distinct edges (average degree 8, a random DAG), against the two hand-rolls:

The figures below are **ranges across two CI same-runner A/B runs of identical code**, not single measurements. That is deliberate, and the spread is the point: the allocation-heavy arms move by up to 20% between runs while the pure-compute ones are stable to about 1%. A single ratio quoted to three digits here would imply a precision this benchmark does not have — an earlier draft of this section did exactly that, twice, from local runs that were wrong by up to 35%.

| Arm | vs `Dictionary<int, List<int>>` | vs `List<int>[]` | vs `int[][]` exact-sized, vertex order |
| --- | --- | --- | --- |
| Neighbour iteration | — | **1.36x** | — |
| Breadth-first traversal | 2.5–2.6x | 1.7–1.8x | **1.15–1.28x** — and a **loss** at 1k vertices |
| Topological order | — | **1.95x** | — (no tight arm; expect the same shrinkage) |
| Transpose | — | 8.6–13.6x | **2.5–3.0x** |
| Build | 3.1–3.8x | — | **1.16–1.29x** — and a **loss** at 1k vertices |
| Retained heap | 3.60x less | 2.98x less | **1.83x less** |

The `int[][]` column is held to the same standard as the type it bounds: it reuses the count array as the scatter cursor rather than allocating a second one (as `CompressedGraph` reuses its own offsets), and it shares `Array.Empty<int>()` for empty rows rather than allocating an object per isolated vertex (`CompressedGraph` has no per-row object at all). Both corrections came out of review and both moved the numbers against this type.

The retained-heap row is a settled-GC measurement rather than a CI benchmark, and is the one row here that is a single figure rather than a range.

**Every ratio above is a statement about one baseline, and the three sets disagree by a lot.** That is the single most important thing to take from them. The same breadth-first walk over the same edge set is about 2.5x, 1.8x or **1.2x** depending only on how the neighbour lists were stored — so a number quoted without its baseline means nothing. The step from `List<int>[]` to `int[][]` is the mechanism: a `List<int>` grows its backing array on demand, in the order the edges happen to arrive, so the neighbour data ends up scattered however tidily the list objects were created. Size the arrays exactly, fill them in vertex order, and a caller has recovered almost everything flattening them into one array would give.

**So the honest case for this type is narrow, and it is not speed.** Against a competent `int[][]` hand-roll the traversal and the build are both within about 1.2x at a hundred thousand vertices — near enough a wash — and both are *losses* at a thousand, with the build allocating about 1.5x more while it runs. What genuinely survives is:

- the **transpose, 2.5–3.0x** — the one operation the flat layout does structurally better, because the jagged form has to allocate a fresh row per vertex where CSR scatters into two arrays it already has;
- the **footprint, 1.83x smaller** — one `int[]` header instead of 100,000 of them;
- and the fact that the breadth-first order, Kahn's algorithm, the transpose, the deduplication and the sorted-target invariant are code you do not write, test or maintain, on a structure the BCL does not ship at all.

If those are not what you want, an `int[][]` you fill yourself is a perfectly good answer and this page will not pretend otherwise.

**One pre-registered kill criterion was missed.** [Issue #381](https://github.com/marius-bughiu/Celerity/issues/381) set two bars before implementation: at least 3x on a full breadth-first traversal against `Dictionary<int, List<int>>`, and at least 2x less managed heap. The heap bar clears at 3.60x; the traversal bar is **missed** on CI's own measurements, which put it at 2.5–2.6x across two runs — short of 3x on both. The first explanation published for that miss was itself wrong — it blamed a consecutive baseline layout the benchmark never built — and the `int[][]` arms were added to test it and refuted it. The type ships on the roadmap's other limb, a genuine BCL gap, which is a judgement call **awaiting maintainer confirmation** rather than something the numbers settle.

**Read the traversal rows as end-to-end comparisons.** The baselines mark visits in a `bool[]`, as a hand-rolled traversal does, while the type packs the same marks into a `ulong` bitmap — 12.5 KB against 100 KB at 100,000 vertices — so a smaller clear and a cache-resident visited set are part of every traversal ratio. The neighbour-iteration row is the only one with no queue and no visited set at all. The topological row has no `int[][]` counterpart measured, so read its 1.95x as being against `List<int>[]` and expect the same shrinkage a tight baseline produced everywhere else.

### API

| Member | Behaviour |
| --- | --- |
| `CompressedGraph(int vertexCount, IEnumerable<GraphEdge> edges)` | Build. `ArgumentNullException` on a `null` sequence, `ArgumentOutOfRangeException` on a negative vertex count or one above `Array.MaxLength - 1` (the offsets array holds one entry more than there are vertices), `ArgumentException` when an edge has an endpoint outside `[0, vertexCount)`. |
| `int VertexCount { get; }` | Number of vertices. Ids run over `[0, VertexCount)`. |
| `int EdgeCount { get; }` | Number of distinct directed edges, after duplicates collapsed. |
| `GraphEdge this[int index] { get; }` | The edge at that position in source-major, then ascending-target, order. `O(log V)` — the `IReadOnlyList<T>` contract, not the member to loop over. |
| `ReadOnlySpan<int> Neighbors(int vertex)` | The vertex's targets, ascending — a window onto the graph's own storage. No copy, no allocation, no enumerator. |
| `int Degree(int vertex)` | The out-degree. |
| `bool ContainsEdge(int source, int target)` | Is that directed edge present? `O(log d)` by binary search. |
| `CompressedGraph Reverse()` | The transpose, `O(V + E)`. |
| `int CopyBreadthFirstOrder(int source, Span<int> destination)` | Reachable vertices in breadth-first order, `source` first. Returns how many were written. |
| `int[] GetBreadthFirstOrder(int source)` | The convenience tier of the same. |
| `bool TryCopyTopologicalOrder(Span<int> destination)` | Kahn's algorithm: every vertex before its targets. `false` when the graph has a cycle. |
| `bool TryGetTopologicalOrder(out int[] order)` | The convenience tier of the same; `order` is empty on `false`. |
| `Enumerator GetEnumerator()` | Struct enumerator over every edge in source-major order. |

`Neighbors`, `Degree` and `ContainsEdge` throw `ArgumentOutOfRangeException` for a vertex outside `[0, VertexCount)` — an absent *edge* is an ordinary answer and returns `false`, but an out-of-range *vertex* is a caller bug. `CopyBreadthFirstOrder` stops when the destination fills, and because the order is generated front to back a truncated result is exactly the first `destination.Length` vertices of the full order rather than an arbitrary subset. `TryCopyTopologicalOrder` is the one member whose buffer may **not** be short: it throws `ArgumentException` below `VertexCount`, because a prefix of a topological order is not a useful answer. Which order it produces among the several a graph may admit is unspecified and may change.

`Count` is implemented **explicitly** and is not on the public surface: a graph has two counts and neither owns the bare name, so `VertexCount` and `EdgeCount` say which one they mean. `((IReadOnlyCollection<GraphEdge>)graph).Count` is the edge count, since the list surface is over the edges.

### Caveats

- **Build-once.** The graph is immutable; adding an edge means building a new one, as with [`KdTree<TValue>`](#kdtreetvalue), [`RTree<TValue>`](#rtreetvalue) and [`IntervalTree<TKey, TValue, TComparer>`](#intervaltreetkey-tvalue-tcomparer). Nothing mutates, so enumeration is never invalidated and concurrent readers need no synchronization — and unlike the ordered types there is no comparer caveat, because nothing but `int` ids is ever compared.
- **Dense ids or nothing.** Vertices are `[0, VertexCount)`. If your domain keys are not already dense integers, map them once through a dictionary and keep the graph on the ids; a sparse id space costs an offset entry per unused id.
- **No weights, no shortest paths.** Those are algorithms over a container rather than the container, and shipping one would commit the type to a weight representation before anything needs it.
- **The traversal win needs scale, and below it there is none.** See the measured tables above: at a thousand vertices the graph fits in cache and both the traversal and the build measure **below 1.0x against the exact-sized `int[][]`** — losses, not merely a narrower win.

### Usage example

```csharp
using Celerity.Collections;

// Five packages; an edge means "must be built before". Vertex 2 depends on nothing.
var builds = new CompressedGraph(5, new[]
{
    new GraphEdge(0, 1),
    new GraphEdge(0, 3),
    new GraphEdge(1, 4),
    new GraphEdge(3, 4),
});

// Neighbour iteration: a slice of the graph's own storage, no allocation and no enumerator.
foreach (int dependent in builds.Neighbors(0))
    Console.WriteLine(dependent);                       // 1, then 3

Console.WriteLine(builds.Degree(0));                    // 2
Console.WriteLine(builds.ContainsEdge(0, 4));           // False - the path is 0 -> 1 -> 4, not a direct edge

// Build order, or false if the dependencies are circular.
if (builds.TryGetTopologicalOrder(out int[] order))
    Console.WriteLine(string.Join(" ", order));         // 0 2 1 3 4

// "What does vertex 4 depend on?" - the transpose, O(V + E), not a rebuild. Mind the direction: an edge
// means "must be built before", so 4's in-neighbours are its dependencies, not its dependents.
CompressedGraph incoming = builds.Reverse();
Console.WriteLine(string.Join(" ", incoming.Neighbors(4).ToArray()));     // 1 3

// Everything reachable from 0, in breadth-first order, into a buffer you own.
var reached = new int[builds.VertexCount];
int count = builds.CopyBreadthFirstOrder(0, reached);
Console.WriteLine(string.Join(" ", reached[..count]));  // 0 1 3 4
```

## IncrementalTopologicalOrder

```csharp
public sealed class IncrementalTopologicalOrder
```

A mutable **directed acyclic graph** over dense vertex ids `[0, VertexCount)` that keeps a topological order of its vertices current as edges arrive, and rejects any edge that would close a cycle. It implements Pearce and Kelly's dynamic topological sort (*A dynamic topological sort algorithm for directed acyclic graphs*, JEA 2006).

[`CompressedGraph`](#compressedgraph) answers "is this graph acyclic, and in what order" once, for a fixed edge set; adding an edge to it means building a new graph. Graphs that grow one dependency at a time and must *stay* acyclic are the commoner shape: build-step and package graphs as a project is edited, spreadsheet and reactive-formula cells, task schedulers, lock-order checkers, and any API that must refuse a dependency that would close a cycle. .NET has nothing for this. The hand-roll keeps a `List<int>[]` adjacency, runs a depth-first search from the new edge's target looking for its source before every insertion, and runs Kahn's algorithm over the whole graph whenever an order is needed.

### How it works

The type stores the order itself: a position per vertex and the vertex at each position, always inverse permutations of each other. Adjacency is kept in both directions, as a growable `int[]` per vertex.

- **An edge that agrees with the order** (`PositionOf(from) < PositionOf(to)`) costs a duplicate check and an append. The duplicate check scans whichever of `from`'s successors and `to`'s predecessors is shorter.
- **An edge that disagrees** can only involve vertices whose positions lie between the two endpoints. The type searches forward from `to` over successors whose position is below `from`'s, and rejects the edge if that search reaches `from`. Otherwise it searches backward from `from` over predecessors whose position is above `to`'s. The two sets are disjoint. Their positions are pooled, and the vertices that reach `from` take the lowest of them, in their existing relative order, followed by the vertices reachable from `to`. Every other vertex keeps its position.
- **Removing an edge** never invalidates an order, so it costs only the two adjacency updates.

Each set's positions are needed in ascending order. When the window is less than eight times wider than the two sets together, the type walks the window once and picks out the visited vertices, which yields both lists already sorted. Otherwise it sorts the two sets. The factor of eight is a fixed rule, not a cost comparison made per insertion. On the 10,000-vertex reversed streams the walk cut a Stopwatch probe from about 139 ms to about 103 ms per stream (1.35x). Most reorderings there still sort (83%), but the 17% that walk account for about 93% of the vertices the reorderings move.

A per-vertex `ushort` visit stamp marks each search, with one stamp for the forward search and the next for the backward one, so the walk can tell the two sets apart and nothing is cleared per insertion: the stamp array is cleared only when the counter is about to wrap, once every 32,767 insertions that contradict the order, whether they reorder or are rejected. The search sets and the reordering buffer are reused, so an insertion allocates only when an adjacency list or a buffer grows. An insertion makes every allocation it needs before it changes the order or an adjacency list, so an `OutOfMemoryException` leaves the graph as it was.

<a id="measured-incrementaltopologicalorder"></a>
### Measured

The baseline is the tight hand-roll: a `List<int>[]` adjacency, an `int[]` stack and an `int` stamp per vertex for the depth-first check, `List.Contains` for deduplication, and a flat `int[]` queue for one Kahn pass at the end. Both arms make the same cycle decisions and produce a complete order. Each stream is `4 × V` edges. Nine in ten join a random vertex pair, oriented by a hidden random ranking, and the two streams differ in the other tenth:

- **AddEdges**: exactly 10% of the edges close a cycle, each drawn along an existing path of 1–8 edges, so every accepted edge agrees with the ranking. This is the stream [#712](https://github.com/marius-bughiu/Celerity/issues/712)'s kill criterion specified.
- **AddEdgesReversed**: each edge is reversed against the ranking with probability 10%. About a fifth of those already have a path running the other way and are rejected. The rest, about 8% of the stream, stay as back edges, and through them another 5% of the stream, edges that agree with the ranking, close a cycle and are rejected too: about 7% of the stream is rejected in all.

Measured with BenchmarkDotNet on an Apple M4 under .NET 10. An invocation inserts one whole stream into an empty graph, and the invocations rotate through streams built the same way from different seeds, 128 at 1,000 vertices and 13 at 10,000, so about 500,000 insertions pass before one repeats: a single replayed 4,000-edge stream is short enough for the branch predictor to learn. Times are per stream:

| Stream | Vertices | Hand-roll | `IncrementalTopologicalOrder` | Speed-up | Allocated |
| --- | --- | --- | --- | --- | --- |
| AddEdges | 1,000 | 283 µs | 154 µs | **1.84x** | 1.39x more |
| AddEdges | 10,000 | 4.85 ms | 2.08 ms | **2.33x** | 1.38x more |
| AddEdgesReversed | 1,000 | 2.34 ms | 1.08 ms | **2.16x** | 1.53x more |
| AddEdgesReversed | 10,000 | 371 ms | 105 ms | **3.51x** | 1.55x more |

**What decides the lead is how far the hand-roll's search reaches**, because it explores everything a new edge's target reaches. A DAG whose edges all agree with one ranking is shallow: each step lands higher in the ranking, where vertices have fewer edges left to take, so reachable sets stay small, and the hand-roll's check visits about 8 vertices per accepted edge at 1,000 vertices and 10 at 10,000. Back edges let a search climb the ranking and come back down, so what a new edge's target reaches grows to a fixed share of the graph: on the reversed streams the hand-roll's check visits about 8% of the vertices per accepted edge, and about 19% in the last quarter of a stream. That is `O(V)` per edge, which is why at 10,000 vertices the same insertion count costs it about 76 times more. The type's searches grow with V on that stream too, but they collect about a seventh as many vertices as the hand-roll's check visits at 1,000 vertices and an eighth at 10,000: 13 and 108 per insertion against 92 and 892, counting every insertion, rejected ones included. Its lead still widens with size because the hand-roll's time per insertion grows faster than its visits do: from 1,000 to 10,000 vertices its visits grow about 10x and its time about 16x, while the type's time grows about 10x. The 10,000-vertex reversed hand-roll figure carries a 7% standard deviation, so read that ratio as roughly 3.3–3.7x. Sizes stop at 10,000 vertices because the reversed hand-roll is `O(V)` per insertion: at 100,000 vertices one stream would take it about a hundred times as long as at 10,000. The type allocates more because it keeps adjacency in both directions plus the two order arrays.

**The pre-registered kill criterion was missed.** [Issue #712](https://github.com/marius-bughiu/Celerity/issues/712) set the bar before implementation: at least 3x over this hand-roll at 10,000 vertices, average out-degree 4, with 10% of the edges closing a cycle. On that stream the type measures **2.33x**. The scratch prototype that motivated the bar had used the reversed stream instead, where the shipped type measures 3.51x, so the issue's estimate described a different workload from the one its criterion named. The issue said a miss means the type does not ship; it shipped anyway, on the maintainer's call.

### API

| Member | Behaviour |
| --- | --- |
| `IncrementalTopologicalOrder()` | An empty graph. Add vertices with `AddVertex`. |
| `IncrementalTopologicalOrder(int vertexCount)` | `vertexCount` vertices and no edges, in the identity order. `ArgumentOutOfRangeException` on a negative count. |
| `int VertexCount { get; }` | Number of vertices. |
| `long EdgeCount { get; }` | Number of distinct edges. A `long`, since the edges sit in per-vertex lists: a complete DAG on 65,537 vertices has more than `int.MaxValue` of them. |
| `ReadOnlySpan<int> Order { get; }` | The vertex at each position: a valid topological order, always current. A view over the type's own array. |
| `int PositionOf(int vertex)` | The vertex's position in `Order`. |
| `ReadOnlySpan<int> Successors(int vertex)` | Targets of the vertex's outgoing edges, in no particular order. A view. |
| `ReadOnlySpan<int> Predecessors(int vertex)` | Sources of the vertex's incoming edges, in no particular order. A view. |
| `int AddVertex()` | Appends a vertex with no edges at the end of the order and returns its id. |
| `bool TryAddEdge(int from, int to)` | Adds the edge, reordering if needed. `true` if the edge is in the graph afterwards (added, or already present). `false` if it would close a cycle, including a self-loop; nothing changes. |
| `void AddEdge(int from, int to)` | The throwing form: `InvalidOperationException` if the edge would close a cycle. |
| `bool RemoveEdge(int from, int to)` | Removes the edge; `false` if it was absent. The order is unchanged. |
| `bool ContainsEdge(int from, int to)` | Is that directed edge present? Scans the shorter of the two adjacency lists. |

Every member that takes a vertex throws `ArgumentOutOfRangeException` naming the parameter (`vertex`, `from` or `to`) when the id is outside `[0, VertexCount)`.

### Caveats

- **Spans are views.** `Order`, `Successors` and `Predecessors` are valid until the next mutation. A successful `TryAddEdge`, `RemoveEdge` or `AddVertex` may change or replace what they show. Copy one with `ToArray()` to keep it.
- **Which valid order you get depends on the insertion sequence.** It is deterministic for a given sequence, and it is not the order Kahn's algorithm would produce. If you need a particular tie-break, such as the smallest id first, compute it from the edges.
- **The worst case is worse than the hand-roll's.** An edge that agrees with the order costs a scan of the shorter of `from`'s successor list and `to`'s predecessor list. A reordering insertion costs every vertex the two searches find between the endpoints **plus the edges they scan** (the forward set's successors and the backward set's predecessors), including edges that lead out of the window and are only checked and skipped. A single high-degree vertex inside a narrow window therefore makes an insertion expensive. The reordering then costs the window's width when that is under eight times the `k` vertices found, and `k log k` otherwise. The backward search from `from` has no counterpart in the hand-roll: an edge whose target reaches little, but whose source has many ancestors placed after the target, costs the type a search through all of those ancestors and a reordering of them, while the hand-roll's check costs only what the target reaches. The losing shape is a long chain with higher ids than the steps it will feed, with each link, in chain order, then made to precede a step with a lower id than the one the previous link precedes (of `m` links and `m` steps, link `j` before step `m - 1 - j`). Every earlier link then lies between the new edge's endpoints, so each link's backward search collects the whole chain before it, and over the whole stream the type does `O(V²)` work where the hand-roll does `O(V)`. On that stream the type ran **55x slower** than the hand-roll at 1,000 vertices and **460x slower** at 10,000 (one BenchmarkDotNet run on an Apple M4, outside the benchmark suite). The order matters: with each link's step given a higher id than the previous link's instead (link `j` before step `j`), the earlier links lie before every window, and each backward search finds only the new link.
- **Dense ids, no vertex removal, no weights.** Per-vertex payload goes in an array of your own indexed by the same id, as with `CompressedGraph`. If the edge set is fixed, build a `CompressedGraph` instead: it is smaller and its traversals are faster.
- **Not thread-safe.**

### Usage example

```csharp
using Celerity.Collections;

// Four build steps; an edge means "must run before".
var steps = new IncrementalTopologicalOrder(4);
steps.TryAddEdge(2, 0);   // true: 2 moves ahead of 0
steps.TryAddEdge(0, 3);   // true: already in order, O(1)
steps.TryAddEdge(3, 2);   // false: 3 -> 2 -> 0 -> 3 would be a cycle

Console.WriteLine(string.Join(" ", steps.Order.ToArray())); // 2 1 0 3
Console.WriteLine(steps.PositionOf(0));                     // 2

steps.RemoveEdge(0, 3);
steps.TryAddEdge(3, 2);   // true now: the cycle is gone
Console.WriteLine(string.Join(" ", steps.Order.ToArray())); // 3 1 2 0
```

## AncestryIndex

```csharp
public sealed class AncestryIndex
```

A build-once, immutable index over a **rooted forest** given as a parent array — an org chart, a category taxonomy, a directory tree, a bill of materials, a commit history's first-parent chain. It answers *is `a` above `b`?* in `O(1)`, the **lowest common ancestor** and the **distance** between two nodes in `O(1)`, the ancestor `k` levels up in `O(log n)`, and hands back every descendant of a node as a `ReadOnlySpan<int>` slice with no traversal.

.NET ships no tree type, so a hierarchy is almost always an `int[] parents` (or a parent property on an entity) and a loop that walks it. Every step of that walk is a load that depends on the one before, so each query costs the tree's depth in dependent cache misses — cheap on a shallow tree that fits in cache, and linear in the depth on a deep one, which is the shape (long management chains, deep folder trees, version histories) where these questions get asked most. The baseline in the benchmark is that walk at its best: given a precomputed depth array, so the deeper node is lifted straight to the other's level.

### How it works

The constructor numbers the nodes in **preorder** — children in ascending id order, trees in ascending root id order — which puts every subtree in one contiguous run. That gives three things at once:

- **Ancestry is a range check.** `a` is an ancestor of `b` exactly when `b`'s preorder number falls inside `a`'s run: one subtraction and one unsigned compare, over a 16-byte per-node entry that holds the parent, depth, preorder number and subtree size together.
- **The lowest common ancestor is a range minimum.** For `u` before `v` in preorder, the shallowest node strictly after `u` and up to `v` is a child of their common ancestor, so the answer is that node's parent. The range minimum is `O(1)`: a sparse table over blocks of 64 positions covers the whole blocks, and a 64-bit mask per position — a monotonic stack recorded as bits — answers the partial blocks at either end with one trailing-zero count each. In a forest, two nodes in different trees always have a root between them in preorder, and a root's parent is `-1`, so the same query answers "no common ancestor" with no separate check.
- **A subtree is a slice.** `GetSubtree(v)` is `Preorder.Slice(GetPreorderIndex(v), GetSubtreeSize(v))`, so "everyone under this manager" needs no traversal and no allocation, and a per-node value array laid out in preorder turns subtree totals into range queries on a [`FenwickTree<T>`](#fenwicktreet) or [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid).

The level ancestor binary-searches the nodes at the target depth, stored in preorder: the ancestor is the last of them before the node, because any later one at that depth would sit inside the ancestor's own subtree, where every node is deeper.

Construction is a counting pass for the child lists, a breadth-first pass for depths, a bottom-up pass for sizes and a top-down pass for preorder numbers — all linear and none recursive, so a path of a million nodes builds without a stack overflow — plus the block sparse table, which holds `(n / 64) · (⌊log₂(n / 64)⌋ + 1)` entries. That makes the whole build `O(n + (n / 64) log(n / 64))`: not strictly linear, but the table stays under `0.4n` entries for any forest an array can hold.

The index retains **40 bytes of array payload per node**, plus the block table (137,544 bytes at 100,000 nodes, about 1.4 per node) and four bytes per distinct depth — negligible on a bushy tree, up to four more per node on a path. `MemoryUsageInBytes` reports the exact payload; it does not count object headers or the temporary arrays the constructor drops.

<a id="measured-ancestryindex"></a>

### Measured

Apple M4, .NET 10, BenchmarkDotNet default job. Each invocation answers the next batch from a fixed pool of query pairs and moves on, rather than replaying one batch: 4,096 queries from a pool of 524,288 pairs on the shallow tree (128 distinct batches), and 256 from a pool of 16,384 on the deep tree (64 batches), where each baseline query already walks hundreds to tens of thousands of levels. Rotating limits how much of the walk's loop-exit pattern the branch predictor can learn from a replayed batch; it does not rule that out. Node ids are shuffled, so neither side gets the locality of a "parents before children" numbering. The baseline is the parent walk **given a precomputed depth array**, its best case.

| Arm | Tree | 1,000 nodes | 100,000 nodes |
| --- | --- | --- | --- |
| `IsAncestor` | shallow (random recursive, depth ≈ ln n) | **4.3x** (42.9 → 9.9 µs) | **4.6x** (65.6 → 14.3 µs) |
| `LowestCommonAncestor` | shallow | **0.97x — a tie** (97.8 → 94.5 µs) | **1.75x** (230 → 132 µs) |
| `LowestCommonAncestor` | deep (depth ≈ 0.4 n) | **12.6x** (51.4 → 4.1 µs) | **~2,700x** (17.6 ms → 6.5 µs) |
| Build | shallow | **7.4x slower** (3.4 → 25.4 µs) | **5.7x slower** (0.94 → 5.36 ms) |

Neither side allocates on a query. The build row compares the whole index against the baseline's only precomputation, the depth array.

**Read the shallow rows as the floor.** A random recursive tree is about 7 levels deep at a thousand nodes and 12 at a hundred thousand, so the walk is a handful of loads; on a thousand nodes the index also fits in L1, and its range-minimum query — itself a chain of about five dependent loads — lands level with the walk. `IsAncestor` still wins there, because it is one range check rather than a range minimum. The deep rows are where the type earns its place: the walk's cost grows with the depth and the index's does not.

**The build is the price.** At 100,000 nodes it costs about 4.4 ms more than computing depths, which `IsAncestor` repays after roughly 350,000 queries on the shallow tree and the deep-tree LCA after about 65. At 1,000 nodes the break-even is about 2,700 and 120 queries. A hierarchy rebuilt more often than that is better served by the walk.

### API

| Member | Behaviour |
| --- | --- |
| `AncestryIndex(ReadOnlySpan<int> parents)` | Build, `O(n + (n / 64) log(n / 64))`. `parents[i]` is node `i`'s parent or `-1` for a root; any number of roots, including none. The span is copied. `ArgumentException` (parameter `parents`) for an entry below `-1`, at or above `parents.Length`, equal to its own index, or a cycle of parent links. |
| `int Count { get; }` | Number of nodes. Ids run over `[0, Count)`. |
| `int RootCount { get; }` | Number of roots. |
| `int Height { get; }` | Number of distinct depths: `0` for an empty forest, otherwise the deepest node's depth plus one. |
| `ReadOnlySpan<int> Preorder { get; }` | Every node in preorder (children by ascending id, trees by ascending root id). |
| `long MemoryUsageInBytes { get; }` | Payload bytes of the arrays the index retains (no object headers, no construction temporaries). |
| `int GetParent(int node)` | The parent, or `-1` for a root. `O(1)`. |
| `int GetDepth(int node)` | Edges to the root; `0` for a root. `O(1)`. |
| `int GetSubtreeSize(int node)` | Nodes in the subtree, itself included. `O(1)`. |
| `int GetPreorderIndex(int node)` | The node's position in `Preorder`; its subtree is the next `GetSubtreeSize(node)` positions. `O(1)`. |
| `ReadOnlySpan<int> GetSubtree(int node)` | The node and its descendants in preorder, as a slice of `Preorder`. `O(1)`, no allocation. |
| `bool IsAncestor(int ancestor, int node)` | Inclusive: `true` when `ancestor == node`. `false` across trees. `O(1)`. |
| `int LowestCommonAncestor(int first, int second)` | The deepest common ancestor, each node counting as its own; `-1` across trees. `O(1)`. |
| `int Distance(int first, int second)` | Edges on the path between them; `-1` across trees. `O(1)`. |
| `int GetAncestor(int node, int levels)` | The ancestor `levels` steps up: the node for `0`, the parent for `1`; `-1` past the root. `O(log n)`. `ArgumentOutOfRangeException` for negative `levels`. |
| `int GetRoot(int node)` | The root of the node's tree. `O(log n)`. |

Every member that takes a node id throws `ArgumentOutOfRangeException` for one outside `[0, Count)`, naming the offending parameter.

### Behaviour notes

- **Build-once.** The index is immutable; a changed hierarchy means building a new one, as with [`CompressedGraph`](#compressedgraph) and [`SparseTable<T, TMonoid>`](#sparsetablet-tmonoid). Nothing mutates, so concurrent readers need no synchronization.
- **Dense ids only.** Node ids are array indices. A hierarchy keyed by strings or GUIDs maps them to `[0, n)` first (a `Dictionary<TKey, int>` built once alongside the parent array), and keeps any per-node payload in arrays indexed the same way.
- **Ancestry is inclusive.** A node is its own ancestor, which is the convention that makes `LowestCommonAncestor(v, v) == v` and `LowestCommonAncestor(a, b) == a` whenever `a` is above `b`. For a strict test, also check `ancestor != node`.
- **No edge weights.** `Distance` counts edges. A weighted path length is `w(u) + w(v) - 2 * w(lca)` over a per-node "weight from the root" array of your own, computed once in `Preorder` order.
- **Where it loses.** On a hierarchy that changes on every request, the walk's zero setup wins; and on a small, shallow tree that fits in cache, the walk is a handful of cached loads, so the margin there is modest — see the 1,000-node rows above.

### Example

```csharp
// parents[i] is the parent of node i, or -1 for a root.
//        0
//      /   \
//     1     2
//    / \     \
//   3   4     5
var tree = new AncestryIndex(new[] { -1, 0, 0, 1, 1, 2 });

tree.IsAncestor(1, 4);            // true
tree.LowestCommonAncestor(3, 5);  // 0
tree.Distance(3, 5);              // 4
tree.GetAncestor(4, 2);           // 0
tree.GetSubtree(1).ToArray();     // [1, 3, 4]

// Subtree totals as range sums: lay a per-node value out in preorder once.
int[] headcountCost = { 10, 20, 30, 40, 50, 60 };
long[] prefix = new long[tree.Count + 1];
for (int i = 0; i < tree.Count; i++)
    prefix[i + 1] = prefix[i] + headcountCost[tree.Preorder[i]];

int start = tree.GetPreorderIndex(1);
long underNode1 = prefix[start + tree.GetSubtreeSize(1)] - prefix[start];   // 20 + 40 + 50 = 110
```

## SuffixArray

```csharp
public sealed class SuffixArray : IReadOnlyList<int>
```

A **suffix array**: a build-once, immutable index over a block of text that answers *where does this substring occur* in time proportional to the **pattern** rather than to the text, plus the longest-common-prefix (LCP) array beside it.

.NET has no text index. `string.IndexOf`, `MemoryExtensions.IndexOf` and `Regex` are vectorized **scans**: every query re-reads the text, so a query costs `O(n)` however many queries follow, and counting every occurrence re-scans from each hit. .NET 9's `SearchValues<string>` is not a counter-example — it indexes the **patterns**, answering "where is the first of these needles" over a haystack it has never seen. Indexing the *text* is the direction none of them go, and it is the one that pays off when the text is fixed and the queries keep coming.

### When to reach for it

Any workload where one block of text is queried many times: log and document search, source-code search, near-duplicate and plagiarism detection, bioinformatics, and any "how many times does X appear" counter over a corpus that does not change. The crossover is the whole story, because **a single query against a text read once is a loss here**, and stays one until the query count amortizes the build — roughly 1,000 counting queries at 100,000 characters, and it *improves* as the text grows. See [Measured](#measured-suffixarray).

It is also the only structure here that can answer *what is the longest substring that occurs twice*. `TryGetLongestRepeatedSubstring` reads that off the LCP array in one linear pass; the naive answer is quadratic and no scan-shaped API can express the question at all.

### How it works

The suffixes are ordered by **prefix doubling**. Every position is first ranked by its opening character; each round then sorts the positions by a *pair* of ranks that already covers a prefix of length `w`, which yields ranks covering `2w`, so `log n` rounds settle the order. Each round is a counting sort rather than a comparison sort, because the ranks are dense — and it only has to sort by the *first* half of each pair, since subtracting `w` from the previous round's order produces the ordering by the second half for free. That makes the build `O(n log n)`.

The text is treated as its **cyclic shifts with a sentinel appended** — a symbol smaller than every character, occurring once — so no shift wraps into a tie and the cyclic order restricted to the real positions is exactly the suffix order. The LCP array follows in `O(n)` by **Kasai's algorithm**: walking the text in position order rather than rank order bounds the total comparison work, because dropping a suffix's first character costs its predecessor's match at most one.

**Locating** a pattern is a binary search over that order — two of them when both ends of the range are needed. The suffixes starting with a pattern are **contiguous** in it, so `CountOccurrences` is the width of that range at `O(m log n)` and nothing is enumerated, and `TryGetOccurrences` hands back a slice of the index's own array with no copy at all. That `O(m log n)` is the floor the members build on and not the cost of every one of them: `Contains` needs only one of the two searches, `IndexOf` adds an `O(k)` pass because the order groups the matches without sorting them by position, `CopyOccurrences` and `GetOccurrences` add an `O(k log k)` sort, and `TryGetLongestRepeatedSubstring` is `O(n)` over the LCP array and does no search at all. The API table below states each.

What the index **retains** is the text copy and the two result arrays and nothing else — every scratch buffer the build needs is rented from `ArrayPool<T>` and returned. That is not the same as allocating nothing: `ArrayPool<T>.Shared` allocates when it has no suitable buffer, so a first or contended build still allocates its scratch, exactly as [`CompressedGraph`](#compressedgraph)'s traversals do.

<a id="measured-suffixarray"></a>

### Measured

Every arm runs a batch of **16 queries** against one index, so a per-query figure is the row divided by 16. The numbers are from this PR's **CI benchmark run**, on the same runner in the same job, rather than from a local machine.

At **100,000 characters** of vocabulary-generated text, against the `string` scan the BCL ships:

| Workload | `string` scan | `SuffixArray` | Ratio |
| --- | ---: | ---: | ---: |
| `Contains`, pattern **absent** | 72.20 µs | 1.12 µs | **64x** |
| `CountOccurrences`, pattern present | 146.55 µs | 2.15 µs | **68x** |
| Every position retrieved into a caller's buffer | 144.96 µs | 12.18 µs | **11.9x** |

And against the `Dictionary<string, int[]>` k-gram index, which is the baseline that matters:

| Workload | k-gram index | `SuffixArray` | Ratio |
| --- | ---: | ---: | ---: |
| `CountOccurrences`, 8-character pattern | 209.5 ns | 2.15 µs | **0.10x — the hand-roll wins by 10.3x** |
| Build | 12.24 ms | 8.78 ms | 1.39x |

At **1,000 characters** the scan margins all but vanish — **1.26x**, **1.34x** and **1.29x** on those same three rows — and the k-gram index still wins the query it can answer, by 6.5x. A small text fits in cache and a vectorized scan over it is already fast; this type is for the case where it is not.

**The crossover, stated rather than left to the reader.** The build is 8.78 ms at 100,000 characters, and a query saves 9.02 µs on counting or 4.44 µs on ruling an absent pattern out. So the index pays for itself at roughly **1,000 counting queries, or 2,000 absent-membership queries**, against the same text. At 1,000 characters the same arithmetic needs about **3,900** queries, because the scan it is replacing costs so little — the crossover improves as the text grows, which is the whole shape of the trade. Below it, `IndexOf` is the right answer and this type is a loss.

**Both pre-registered bars from [#386](https://github.com/marius-bughiu/Celerity/issues/386) clear**, at 100,000 characters: ≥20x the scan on counting a present pattern (**68x**) and ≥20x on ruling out an absent one (**64x**). The k-gram arm is published where it wins, as the issue required, and the build arm sits next to the query arms with the crossover above.

**What the numbers do not say.** The `CountIndexed` row is the honest ceiling on the query claim: if your patterns are all one known length and the text is fixed, an inverted index of that length is an order of magnitude faster per query and you should write one. `SuffixArray` earns its place by answering *every* pattern length out of one structure that costs 10 bytes per character, and by answering the longest-repeated-substring question that neither the scan nor the k-gram index can express at all.

### API

| Member | Behaviour |
| --- | --- |
| `SuffixArray(ReadOnlySpan<char> text)` | Build, `O(n log n)`. The text is copied, so the caller's buffer may be reused. A `null` `string` converts to an empty span and builds an empty index rather than throwing. |
| `int Length { get; }` | Characters in the text, which is also the number of suffixes. |
| `ReadOnlySpan<char> Text { get; }` | The indexed text — slice it to turn a match back into characters. |
| `ReadOnlySpan<int> Suffixes { get; }` | Every start position, ordered by the suffix beginning there. This is the index itself. |
| `ReadOnlySpan<int> LongestCommonPrefixes { get; }` | Entry `i` is the characters shared by the suffixes at ranks `i - 1` and `i`; entry `0` is `0`. |
| `int this[int rank] { get; }` | The start position at that lexicographic rank. `ArgumentOutOfRangeException` outside `[0, Length)`. |
| `bool Contains(ReadOnlySpan<char> pattern)` | Does it occur? `O(m log n)` — **one** binary search, so cheaper than `CountOccurrences`. |
| `int CountOccurrences(ReadOnlySpan<char> pattern)` | How many times, `O(m log n)`. Overlapping occurrences all count. |
| `int IndexOf(ReadOnlySpan<char> pattern)` | The **lowest** matching position, or `-1`. `O(m log n + k)` for `k` matches — the order groups them but does not sort them by position. |
| `bool TryGetOccurrences(ReadOnlySpan<char> pattern, out ReadOnlySpan<int> occurrences)` | The matches as a slice of the index, copying nothing. **Lexicographic** order, not positional. |
| `int CopyOccurrences(ReadOnlySpan<char> pattern, int[] destination, int destinationIndex = 0)` | The matches in **ascending position** order into a caller-owned buffer; returns how many were written. |
| `int[] GetOccurrences(ReadOnlySpan<char> pattern)` | The convenience tier of the same. |
| `bool TryGetLongestRepeatedSubstring(out int start, out int length)` | The longest substring occurring at least twice, `O(n)`. `false` when no character repeats. |
| `Enumerator GetEnumerator()` | Struct enumerator over the start positions in lexicographic order. |

`CopyOccurrences` throws `ArgumentNullException` on a `null` buffer and `ArgumentOutOfRangeException` for a `destinationIndex` outside `[0, destination.Length]`. Writing stops when the buffer fills, so a return value equal to the remaining room may mean the matches were truncated — size the buffer with `CountOccurrences` when every match is needed.

`Count` is implemented **explicitly** and is not on the public surface: the suffix count and the text length are the same number, and `Length` is the name that says which. `((IReadOnlyCollection<int>)index).Count` is that number.

### Caveats

- **Build-once.** The index is immutable; changing the text means building a new one, as with [`KdTree<TValue>`](#kdtreetvalue), [`RTree<TValue>`](#rtreetvalue), [`IntervalTree<TKey, TValue, TComparer>`](#intervaltreetkey-tvalue-tcomparer) and [`CompressedGraph`](#compressedgraph). Nothing mutates, so enumeration is never invalidated and concurrent readers need no synchronization.
- **The build has to be amortized, and one query does not do it.** The build costs what many scans of the same text would. At 100,000 characters it pays for itself at roughly 1,000 counting queries against the same text, and at 1,000 characters at roughly 3,900 — see [Measured](#measured-suffixarray). Below the crossover `IndexOf` is the right answer.
- **Ordinal, over UTF-16 code units.** Suffixes are ordered by `char` value — what `StringComparison.Ordinal` compares. There is no culture-aware, case-insensitive or normalizing mode and there will not be: a linguistic comparison is not a total order over fixed-length units, so the suffixes could not be sorted once and binary-searched. Fold the text and the pattern the same way before indexing when case-insensitive matching is wanted. A surrogate pair sorts as its two code units, so a match can begin at a low surrogate — check the boundary in your own text when that matters.
- **About 10 bytes per character, retained.** The text copy is 2, and the suffix and LCP arrays are 4 each. That is five times what the text alone costs, and it is the other half of the reason to check the crossover. The build's scratch is five more `int` buffers, rented from `ArrayPool<T>` and returned rather than held.

  That arithmetic is also the honest way to compare footprints with the `Dictionary<string, int[]>` k-gram index, and the benchmark's allocation column is **not**: `MemoryDiagnoser` measures allocation *volume* over the run, so it charges the k-gram build for the transient `List<int>` per gram that the finished index does not hold, and it does not charge this type for pooled scratch a warm pool hands back for free. Read that column as build allocations. The retained comparison is arithmetic: 10 bytes per character here, against — for the 8-gram index over `n` positions — a `string` key of about 40 bytes, an `int[]` of at least 32, and the dictionary's own entry and bucket per *distinct* gram, which on text with few exact repeats is an order of magnitude more.
- **The empty pattern matches at every start position.** It occurs `Length` times, so `IndexOf` returns `0` and `Contains` returns `true` on a non-empty text — and over an *empty* text it occurs nowhere, so `CountOccurrences` is `0`, `Contains` is `false` and `IndexOf` is `-1`. That is one rule with no special case, rather than `string`'s, which reports the empty needle as found at `0` even in the empty string.
- **`TryGetOccurrences` is not sorted.** Its span is in suffix order. Use `CopyOccurrences` or `GetOccurrences` when ascending positions are wanted; both pay an `O(k log k)` sort for it.

### Usage example

```csharp
var index = new SuffixArray("the cat sat on the mat");

Console.WriteLine(index.CountOccurrences("at"));        // 3 - one pair of binary searches, no scan
Console.WriteLine(index.IndexOf("the"));                // 0
Console.WriteLine(index.Contains("dog"));               // False

// Every position, ascending.
Console.WriteLine(string.Join(" ", index.GetOccurrences("at")));   // 5 9 20

// The zero-copy tier: a slice of the index itself, in suffix order rather than positional.
if (index.TryGetOccurrences("the", out ReadOnlySpan<int> found))
    Console.WriteLine(found.Length);                    // 2

// The question no scan can express: the longest substring that occurs at least twice.
if (index.TryGetLongestRepeatedSubstring(out int start, out int length))
    Console.WriteLine(index.Text.Slice(start, length).ToString());  // "the "
```

## AhoCorasick

```csharp
public sealed class AhoCorasick : IReadOnlyList<string>
```

An **Aho–Corasick automaton**: a build-once, immutable index over a fixed set of patterns that finds *every* occurrence of *every* pattern in one left-to-right pass over a text, at a cost that does not grow with how many patterns there are.

This is the other half of the text axis, and neither neighbour reaches it. [`Trie<TValue>`](#trietvalue) matches a *prefix of the query* — it walks from the root and stops, so finding its keys *inside* a text means re-walking from every position, at `O(n · m)`. [`SuffixArray`](#suffixarray) indexes *one fixed text* and answers one pattern at a time, which is the wrong way round when the text is what streams past and the pattern set is what is fixed. Here the **patterns** are indexed and the text is read once.

The BCL has nothing that answers the same question. `string.IndexOf` and `MemoryExtensions.IndexOf` are single-needle scans, so `k` patterns cost `k` passes over the text. `Regex` with an alternation is the real workaround and a strong one — it is measured below rather than dismissed. .NET 9's `SearchValues<string>` does index the needles, but it answers `IndexOfAny`: *where is the first of these*, not *every occurrence of every pattern, and which one*.

### When to reach for it

Any workload with many needles and a haystack that keeps arriving: log and alert scanning, keyword / profanity / brand filters, WAF and IOC rule sets, dictionary tokenizers and CJK word segmentation, DLP scanning, ad-block and URL rule matching. **Three things decide, not one**: how many patterns, whether they actually hit, and how long the text is — the last of those is not a tie-breaker but a verdict-flipper, since the 256-pattern absent-membership arm *loses* at 100,000 characters and *wins* at 1,000. See [Measured](#measured-ahocorasick). At a few dozen patterns the k-`IndexOf` loop wins outright and you should write it.

### How it works

The patterns are threaded onto a trie, so a state is a distinct prefix of the pattern set and shared prefixes share their states. That alone finds patterns that start where the scan happens to be. What makes it a single pass is the **failure link**: `fail(s)` is the state for the longest proper suffix of `s`'s path that is also a path from the root, so when a character does not continue the current partial match, the automaton drops to the longest partial match still alive rather than starting over. Each character therefore descends at most one level, and the failure walk can only climb what descending already paid for — the scan is `O(n)` amortized, not `O(n · depth)`.

The second link is the **output link**: several patterns can end at the same position (`"abc"` ends where its suffixes `"bc"` and `"c"` do), and they lie along the failure chain rather than at one state. `outputLink(s)` skips straight to the nearest state up that chain that ends a pattern, so reporting costs the number of matches rather than the depth.

Both are computed in one breadth-first pass, which is also the order the states are **laid out** in. The trie is flattened into a compressed-row child table — an offset per state into one contiguous edge array, sorted by character — so a transition is a binary search over one state's edges and there are no per-node objects. Breadth-first order is what makes the single pass possible: a state's failure target has strictly smaller depth and therefore a smaller id, so it is already written by the time the pass needs it. The scratch trie the flattening reads is rented from `ArrayPool<T>` and returned.

One layer sits on top. The root is where a scan spends most of its steps — every character that continues no partial match resolves there — so the root's ASCII transitions are held in a **direct-mapped 128-entry table** and cost one load instead of a binary search. Non-ASCII falls back to the search. That table is a fixed 512 bytes whatever the pattern set looks like, and it is worth 1.7–2x on the small-pattern-set arms.

<a id="measured-ahocorasick"></a>

### Measured

Every arm scans **one text** with **256 patterns**, except `CountFew`, which is the same workload with **eight**. The numbers are from this PR's **CI benchmark run**, on the same runner in the same job, rather than from a local machine — which matters here more than usual, because the two disagree on a *verdict* and not only on a margin. See [the loop wins an arm](#the-loop-wins-an-arm) below.

At **100,000 characters** of vocabulary-generated text, against one `Regex` alternation of the same patterns — driven through `Regex.EnumerateMatches`, not `Regex.Matches`, so the baseline is not charged for a `Match` object per hit:

| Workload | `Regex` alternation | `AhoCorasick` | Ratio |
| --- | ---: | ---: | ---: |
| `ContainsAny`, patterns **absent** (compiled) | 10.63 ms | 1.06 ms | **10.0x** |
| Every match enumerated (compiled) | 5.23 ms | 1.08 ms | **4.8x** — both allocation-free |
| Build (**uncompiled** — see below) | 288.5 µs | 61.7 µs | **4.7x** |

And against the k-`IndexOf` loop, which is the baseline that decides:

| Workload | k-`IndexOf` loop | `AhoCorasick` | Ratio |
| --- | ---: | ---: | ---: |
| `CountMatches`, 256 patterns, present | 4.29 ms | 1.05 ms | **4.1x** |
| `ContainsAny`, 256 patterns, **absent** | 1.04 ms | 1.06 ms | **0.98x — the loop wins** |
| `CountMatches`, **eight** patterns, present | 99.2 µs | 501.1 µs | **0.20x — the loop wins by 5.0x** |

At **1,000 characters** the `Regex` margin on `ContainsAny` *widens* to 16.4x, because an alternation pays a fixed cost per call that a short text cannot amortize, while enumeration settles at 4.3x. The loop margins go the other way: 2.2x on absent membership and 6.7x on counting, so the arm the loop wins at 100,000 characters it *loses* at 1,000 — a vectorized scan needs a long text to pull ahead. It still wins the eight-pattern arm at both sizes, by 4.0x here.

**Every figure above carries about a tenth of slop, and that is measured rather than assumed.** Two CI runs of this same code — same workflow, same runner class, only a benchmark-arm rename between them — put build at 4.3x and 4.7x, the eight-pattern loop margin at 5.4x and 5.0x, and the 1,000-character counting margin at 6.0x and 6.7x. The tables publish the run on the final commit, which is the one the benchmark comment on this PR shows. **No verdict moved between the two**: every win stayed a win, and the absent-membership loss stayed a loss. But read the ratios as ±10%, and the break-evens below as coarser still — a crossover fitted from two noisy points inherits the noise of both.

### The loop wins an arm

**Ruling out 256 absent patterns is a loss, at 0.98x**, and it is the number to read first because it is the one that decides whether to reach for this at all. `string.Contains` *does* read the whole text here — the benchmark builds each absent needle from a real substring and appends a `#`, so its first character is present and only its last is not — but a scan that never finds a candidate worth verifying stays inside its vectorized sweep, covering many characters per step where this pass covers one. 256 such sweeps beat one scalar pass. Counting *present* patterns is the opposite shape: every hit drops the loop out of that sweep and makes it restart, and there this is 4.1x ahead.

Read that loss knowing the arm is **generous to the loop by construction**: one absent character, at the end, occurring nowhere in the text, is the cheapest possible thing for a vectorized scan to rule out. A pattern set whose absent needles collide more with the text would move the number toward this type. The arm is published as it is measured rather than reshaped until it flatters.

A local run said 1.19x *in this type's favour* on the same arm. CI's same-runner A/B says 0.98x against — and said 0.95x on the previous run, both losses. The published figure is CI's; the local one was measured on a machine with a different cache hierarchy and is not what this repo publishes.

**So the crossover moves with all three.** The loop is `O(k · n)` and this is `O(n + matches)`, so the counting arms bracket it: 8 → 256 patterns costs the loop **43x** (99.2 µs → 4.29 ms) and costs this automaton **2.1x** (501.1 µs → 1.05 ms).

Two cautions on that 2.1x, because it is the number the extrapolation below rests on. It is **not** purely cache footprint: `few` is the first eight of the same `present` set, every one of which occurs at least once, so the 256-pattern arm also reports far more matches — and `CountMatches` is `O(n + matches)`, doing work per match reported. The benchmark does not separate the two, so read 2.1x as *what this generated workload cost*, not as a measured cache effect. And extrapolating two points is an estimate, not a measurement: it puts the counting break-even somewhere around **35–50 patterns**, and — since the loop is still ahead on absent membership at 256 — puts *that* one out past **250**. Both are order-of-magnitude guidance for this text shape at 100,000 characters. At 1,000 characters the absent-membership verdict reverses outright. Below those counts, write the loop.

**What the numbers do not say.** The enumeration row is not like-for-like, and reading it in this type's *favour* would be the wrong way round: a `Regex` alternation consumes the text as it matches, so it reports leftmost **non-overlapping** matches, while this reports every occurrence including the ones that start inside another. The Celerity arm is doing strictly more work for that 4.8x. And the `Build` row deliberately compares against an **uncompiled** `Regex` — `RegexOptions.Compiled` emits IL and would lose by a margin that says nothing about either structure — while the query arms use the compiled form, which is what a caller keeps around.

### API

| Member | Behaviour |
| --- | --- |
| `AhoCorasick(IEnumerable<string> patterns)` | Build, `O(total pattern length)`. Duplicates collapse to one entry, keeping the id of the first appearance. `ArgumentNullException` on a `null` sequence; `ArgumentException` on a `null` or empty pattern. An empty set is legal and matches nothing. |
| `int Count { get; }` | The number of **distinct** patterns — can be smaller than what was supplied. |
| `int StateCount { get; }` | Automaton states including the root: the number of distinct prefixes across the patterns, plus one. The measure of how much the patterns share. |
| `ReadOnlySpan<string> Patterns { get; }` | The patterns in id order, copying nothing. |
| `string this[int patternId] { get; }` | The pattern with that id — how a `PatternMatch` is turned back into a pattern. `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `bool ContainsAny(ReadOnlySpan<char> text)` | Does any pattern occur? The cheapest tier: stops at the first match and forms no `PatternMatch`. |
| `long CountMatches(ReadOnlySpan<char> text)` | How many matches, counting overlaps, `O(n + matches)`. Nothing is materialized. A `long`, because overlapping matches are not bounded by the text length. |
| `bool TryFindFirst(ReadOnlySpan<char> text, out PatternMatch match)` | The first match **in reporting order** — the one that *ends* earliest, not the one that starts earliest. |
| `int CopyMatches(ReadOnlySpan<char> text, PatternMatch[] destination, int destinationIndex = 0)` | Every match into a caller-owned buffer; returns how many were written. The scan stops when the buffer fills. |
| `PatternMatch[] FindAll(ReadOnlySpan<char> text)` | The convenience tier of the same, allocating the result. |
| `MatchEnumerator EnumerateMatches(ReadOnlySpan<char> text)` | An allocation-free `ref struct` enumerator that drives the scan as it is pulled — the tier for a hot path. |
| `Enumerator GetEnumerator()` | Struct enumerator over the **patterns**, in id order. Enumerating the automaton yields patterns, not matches. |

`CopyMatches` throws `ArgumentNullException` on a `null` buffer and `ArgumentOutOfRangeException` for a `destinationIndex` outside `[0, destination.Length]`. Writing stops when the buffer fills, so a return value equal to the remaining room may mean the matches were truncated — size the buffer with `CountMatches`, or use `EnumerateMatches`, which needs no buffer at all.

### The result type: `PatternMatch`

```csharp
public readonly struct PatternMatch : IEquatable<PatternMatch>
```

| Member | Behaviour |
| --- | --- |
| `int PatternId { get; }` | The id of the pattern that matched — an index into the automaton, over `[0, Count)`. |
| `int Start { get; }` | Where the match begins in the text. |
| `int Length { get; }` | How many characters matched, always the pattern's length. |
| `int End { get; }` | `Start + Length`. Matches are reported in ascending order of this. |
| `void Deconstruct(out int patternId, out int start, out int length)` | Destructuring, plus `==` / `!=` / `Equals` / `GetHashCode` / `ToString`. |

The match carries a position and a length rather than the matched text, so producing it costs nothing and `EnumerateMatches` allocates nothing; the substring is `text.Slice(match.Start, match.Length)` when it is actually wanted. Two matches from *different* automatons can compare equal — the id is not qualified by the automaton it came from.

### Caveats

- **Overlapping matches are reported, not resolved.** Over `"ushers"` with `"he"`, `"she"` and `"hers"` there are three matches — `"she"` at 1, `"he"` at 2 and `"hers"` at 2 — and all three are produced. A `Regex` alternation consumes the text as it matches and so reports one of them. Picking a winner is left to the caller, because the caller is the only one who knows whether the right policy is longest, first-listed, or all of them.
- **The reporting order is by end position, not by start.** Ascending `End`, and **longest first** among matches ending together, which is the order the automaton discovers them in. With `"bc"` and `"abcd"` over `"abcd"`, `"bc"` is reported first because it ends first, even though `"abcd"` starts earlier — and `TryFindFirst` returns `"bc"` for the same reason. A single left-to-right pass cannot do better: when `"bc"` completes, the automaton has no way to know whether the longer pattern starting earlier will complete at all. Sort by `Start` when leftmost order is wanted.
- **The pattern count decides, and below the crossover this loses.** At eight patterns the k-`IndexOf` loop is 4–5x faster, and on CI it still wins the 256-pattern *absent-membership* arm outright, because a scan with no candidate to verify stays inside its vectorized sweep and covers many characters per step where this pass covers one. Counting present patterns is the shape that turns over, at 4.1x. See [Measured](#measured-ahocorasick).
- **Build-once.** The automaton is immutable; changing the pattern set means building a new one, as with [`SuffixArray`](#suffixarray), [`KdTree<TValue>`](#kdtreetvalue), [`RTree<TValue>`](#rtreetvalue) and [`CompressedGraph`](#compressedgraph). Nothing mutates, so concurrent readers need no synchronization and an enumerator can never be invalidated.
- **Ordinal, over UTF-16 code units.** Characters are compared by value — what `StringComparison.Ordinal` compares. There is no culture-aware or case-insensitive mode: fold the patterns and the text the same way before building when case-insensitive matching is wanted. A surrogate pair is two code units, so a pattern may match starting at a low surrogate — check the boundary in your own text when that matters.
- **Duplicates collapse; the empty pattern is rejected.** The same pattern supplied twice yields one entry, keeping the id of its first appearance, so `Count` is the number of *distinct* patterns. The empty string would match at every position and make `ContainsAny` vacuously `true`, so it throws rather than being silently absorbed.
- **About 22 bytes per pattern character**, before shared prefixes are counted — a child edge (a `char` and an `int`), a failure link, an output and an output link per state — plus the fixed 512-byte root table. Shared prefixes share their states, so `StateCount` is what the footprint actually tracks. The patterns themselves are retained, because a `PatternMatch` carries an id and the caller needs to resolve it.

### Usage example

```csharp
var automaton = new AhoCorasick(["he", "she", "his", "hers"]);

Console.WriteLine(automaton.ContainsAny("ushers"));    // True
Console.WriteLine(automaton.CountMatches("ushers"));   // 3 - overlaps included

// The allocation-free tier: the enumerator drives the scan as it is pulled.
foreach (PatternMatch match in automaton.EnumerateMatches("ushers"))
    Console.WriteLine($"{automaton[match.PatternId]} at {match.Start}");
// she at 1
// he at 2
// hers at 2

// One pass over a log line, whatever the rule set grows to.
var alerts = new AhoCorasick(["OutOfMemory", "StackOverflow", "Timeout", "Deadlock"]);
string line = "worker-3: Timeout waiting for the lock - possible Deadlock";

if (alerts.TryFindFirst(line, out PatternMatch first))
    Console.WriteLine(alerts[first.PatternId]);        // Timeout
```

## EditDistanceIndex

```csharp
public sealed class EditDistanceIndex : IReadOnlyList<string>
```

A **symmetric-delete index**: a build-once, immutable index over a fixed set of words that finds every word within a Levenshtein distance of a query, **exactly**, without computing a distance to each word.

This is the one question none of the other text types answers. [`Trie<TValue>`](#trietvalue) and [`SuccinctTrie<TValue>`](#succincttrietvalue) match exact prefixes, [`AhoCorasick`](#ahocorasick) finds exact patterns inside a text, and [`SuffixArray`](#suffixarray) finds exact substrings. The BCL has nothing for approximate matching at all. The caller's option is a **linear scan**: a bounded Levenshtein distance to every word. A careful scan skips words whose length differs by more than `k`, computes only the band of each row within `k` of the diagonal, and stops a row early once the distance must exceed `k`, but it still pays one distance computation per word of a plausible length. That careful scan is the baseline below, not a naive one.

### When to reach for it

Spell-check suggestions and did-you-mean, fuzzy lookup of product names, commands, identifiers or SKUs typed by a person, OCR and transcription clean-up against a vocabulary, and near-duplicate detection over short keys. **Two things decide**: how many words there are, and how much memory the index may take. The query margin grows with the word count: the scan is `O(n)`, while a lookup's cost tracks the words that share a deletion variant with the query, which grows far more slowly. The memory cost grows with the word length and steeply with `MaxDistance`. Up to distance 2 over words, the trade is usually right; distance 3 over long strings is not what this is for.

### How it works

If two strings are within distance `k`, some string can be reached from **each** of them by deleting at most `k` characters. A substitution is one deletion from each side, an insertion into one is a deletion from the other, and a deletion is a deletion. So the build generates every **deletion variant** of every word, every string reachable by removing up to `MaxDistance` of its characters. A query generates its own variants and looks each one up. The words found that way are the **candidates**, and each one is verified with an exact bounded Levenshtein distance. Every word within the distance is a candidate, so nothing is missed, and verification removes the rest, so nothing is reported falsely.

The variants are not stored as strings. Each is hashed to 32 bits and paired with its word id as one `ulong` **posting**, `hash << 32 | id`. The postings are sorted, which groups each hash's word ids together and puts them in id order, and deduplicated, which collapses the repeats a word with a repeated letter produces (deleting either `a` of `"aab"` gives `"ab"`). A **radix directory** over the hash's top `floor(log2 P)` bits then maps a hash to its bucket, so a lookup is one directory read and a scan of one or two adjacent postings. A hash collision can only add a candidate, which verification rejects, so the hash affects speed and never correctness. The hash is `string.GetHashCode(ReadOnlySpan<char>)`, which is seeded per process, so a crafted word list cannot aim collisions at one bucket.

Verification trims the shared prefix and suffix first, since they never cost an edit, and rejects a length gap wider than the bound outright. Otherwise it keeps one row of the table and computes only its band, the at most `2k + 1` cells within `k` of the diagonal, since a cell further out exceeds the bound (Ukkonen's cutoff). It stops as soon as a whole band exceeds the bound.

<a id="measured-editdistanceindex"></a>

### Measured

Two measurements: the CI suite's synthetic words, and a real dictionary. Both answer fresh queries, since a batch replayed call after call lets the caches and the branch predictor learn the index's lookups and flatters it several times over.

**BenchmarkDotNet** (the CI suite and the dashboard), 64 queries per call: the next 64 of a pool of 65,536 distinct ones, each a word of the set with one random substitution. The words are synthetic: stems drawn with English letter frequencies and inflected into families (`-s`, `-ed`, `-ing`, `-er`, …), so neighbours one to three edits apart exist as they do in a dictionary. The baseline is the careful scan, verifying with a verbatim copy of the index's own bounded distance, so the ratio is purely the distance computations the index avoids. Times are per call of 64 queries.

| Workload | Words | Scan | `EditDistanceIndex` | Ratio |
| --- | ---: | ---: | ---: | ---: |
| `FindWithin`, distance 1 | 1,000 | 784 µs | 15.4 µs | **51x** |
| `FindWithin`, distance 1 | 100,000 | 88.1 ms | 35.1 µs | **2,510x** |
| `FindWithin`, distance 2 | 1,000 | 1.72 ms | 78.1 µs | **22x** |
| `FindWithin`, distance 2 | 100,000 | 170.1 ms | 613 µs | **277x** |
| `TryFindNearest`, distance 2 | 1,000 | 972 µs | 74.4 µs | **13x** |
| `TryFindNearest`, distance 2 | 100,000 | 89.1 ms | 453 µs | **197x** |

**A real dictionary** gives margins of the same order. A Stopwatch probe over `/usr/share/dict/words` (net10.0 Release, Apple Silicon), shuffled, with one-substitution queries drawn fresh from a pool of 131,072 and never replayed, against the same careful scan, taking the fastest of 15 interleaved rounds. Times are per query:

| Words | Distance | Scan | `EditDistanceIndex` | Ratio | Postings | Index size |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1,000 | 1 | 9.2 µs | 0.31 µs | **30x** | 10,327 | ~115 B / word |
| 1,000 | 2 | 20.8 µs | 1.67 µs | **12x** | 53,034 | ~555 B / word |
| 1,000 | 2, nearest | 11.8 µs | 1.53 µs | **8x** | 53,034 | ~555 B / word |
| 100,000 | 1 | 949 µs | 0.79 µs | **1,200x** | 1.03 M | 10.4 MB |
| 100,000 | 2 | 1,714 µs | 5.17 µs | **331x** | 5.34 M | 59.5 MB |
| 100,000 | 2, nearest | 1,067 µs | 4.71 µs | **226x** | 5.34 M | 59.5 MB |

Real words are longer than the synthetic ones, 9.6 characters on average, so a query generates more variants, and at 1,000 words that costs about 40–45% of the margin: 30x and 12x against the benchmark's 51x and 22x. At 100,000 words the two lists agree within about a factor of two either way. The query cost grows with the word count far more slowly than the scan does. On the real list it is about 1.7 µs at distance 2 for 1,000 words and 5.2 µs for 100,000, while the scan grew 82-fold. Verification is paid per candidate, though, so a denser vocabulary costs more per query: on the benchmark's synthetic families the same query grew 7.9x across the same range. The margin is therefore a function of the word count. For a list of a few hundred short words a scan already takes microseconds, and that is where the index stops being worth its memory. Every pre-registered bar in [#584](https://github.com/marius-bughiu/Celerity/issues/584) (distance 1: 5x at 1,000 and 100x at 100,000; distance 2: 3x and 50x; nearest: 3x at 1,000) clears on both word lists.

**The build is the price, and it carries no bar.** On the benchmark's words, building at distance 2 costs as much as **66–91 scan queries**, measured against the mean of its 64: 1.76 ms for 1,000 words (a scan query averages 27 µs) and 243 ms for 100,000 (2.7 ms). On the real dictionary's longer words it costs about **155–180**: 3.9 ms against a 22 µs scan query at 1,000 words, and 361 ms against 2.3 ms at 100,000. The 100,000-word synthetic build allocates 77.7 MB in total, including the transient posting array before deduplication and the duplicate set. The retained index is the posting array (8 bytes a posting) and the directory (2–4 bytes a posting). An index queried fewer times than that is cheaper as a scan.

### API

| Member | Behaviour |
| --- | --- |
| `EditDistanceIndex(IEnumerable<string> words, int maxDistance)` | Build, `O(P log P)` in the posting count. Duplicates collapse to one entry, keeping the id of the first appearance. The empty string is a legal word. `ArgumentNullException` on a `null` sequence; `ArgumentException` on a `null` word; `ArgumentOutOfRangeException` on a negative `maxDistance`, or when the postings would exceed `Array.MaxLength` (counted before anything is allocated). |
| `int Count { get; }` | The number of **distinct** words, which can be smaller than what was supplied. |
| `int MaxDistance { get; }` | The largest distance a query may ask for. Every query's `maxDistance` must be within `[0, MaxDistance]`. |
| `int PostingCount { get; }` | The number of `(variant, word)` postings, which is what the footprint is proportional to. |
| `ReadOnlySpan<string> Words { get; }` | The words in id order, copying nothing. |
| `string this[int wordId] { get; }` | The word with that id, which is how a `FuzzyMatch` is turned back into a word. `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `bool ContainsWithin(ReadOnlySpan<char> query, int maxDistance)` | Is any word within the distance? The cheapest tier: candidates are verified unsorted, and verification stops at the first that is close enough. |
| `int CountWithin(ReadOnlySpan<char> query, int maxDistance)` | How many distinct words are within the distance. |
| `bool TryFindNearest(ReadOnlySpan<char> query, int maxDistance, out FuzzyMatch match)` | The closest word, and the **lowest id** among words at that distance. The verification bound tightens as closer words are found, and an exact match ends the search. |
| `FuzzyMatch[] FindWithin(ReadOnlySpan<char> query, int maxDistance)` | Every word within the distance, in ascending distance and then ascending id. Allocates the result. |
| `int CopyWithin(ReadOnlySpan<char> query, int maxDistance, FuzzyMatch[] destination, int destinationIndex = 0)` | The same sequence into a caller-owned buffer, allocating nothing. When there are more matches than room, the ones written are the **closest**: a buffer of five holds the five best suggestions. |
| `Enumerator GetEnumerator()` | Struct enumerator over the **words**, in id order. |

Every query throws `ArgumentOutOfRangeException` for a `maxDistance` outside `[0, MaxDistance]`. `CopyWithin` also throws `ArgumentNullException` on a `null` buffer and `ArgumentOutOfRangeException` for a `destinationIndex` outside `[0, destination.Length]`. Queries rent their scratch from `ArrayPool<T>` and return it, and write nothing else, so concurrent readers need no synchronization.

### The result type: `FuzzyMatch`

```csharp
public readonly struct FuzzyMatch : IEquatable<FuzzyMatch>
```

| Member | Behaviour |
| --- | --- |
| `int WordId { get; }` | The id of the word that matched, an index into the index over `[0, Count)`. |
| `int Distance { get; }` | The exact Levenshtein distance between the query and that word. Zero means the word is the query. |
| `void Deconstruct(out int wordId, out int distance)` | Destructuring, plus `==` / `!=` / `Equals` / `GetHashCode` / `ToString`. |

### Caveats

- **Memory is the price.** A word of length `L` contributes `C(L, 0) + C(L, 1) + … + C(L, MaxDistance)` postings, fewer when it repeats a letter: about 11 at distance 1 and about 56 at distance 2 for a ten-letter word. Each posting is 8 bytes, and the directory adds 2 to 4 bytes per posting more. Over a real English word list that is about 104 bytes per word at distance 1 and about 596 at distance 2: 59.6 MB for 100,000 words. Check `PostingCount` against your budget before choosing `MaxDistance`.
- **A query's cost grows with its own length.** It generates `C(m, 0) + … + C(m, d)` variants of a length-`m` query, so it is cheap for words and short phrases. A 400-character query at distance 2 hashes about 80,000 variants. When the count would exceed the number of words, the query verifies every word instead, so no query costs more than one pass over the list, and even a distance of `int.MaxValue` is bounded. This is not a document-search structure.
- **Levenshtein, not Damerau.** A transposition is two edits: `"teh"` is distance 2 from `"the"`. Build for distance 2 when swapped letters matter.
- **Ordinal, over UTF-16 code units.** Characters are compared by value, and a surrogate pair is two code units. There is no culture-aware or case-insensitive mode: fold the words and the query the same way when case should not count.
- **Duplicates collapse; the empty string is a word.** The same word supplied twice yields one entry, keeping the id of its first appearance. An empty word is within distance `d` of every query of length `d` or less.
- **Build-once.** The index is immutable; changing the word set means building a new one, as with [`AhoCorasick`](#ahocorasick) and [`SuffixArray`](#suffixarray).

### Usage example

```csharp
var index = new EditDistanceIndex(["apple", "apply", "ample", "maple", "angle"], maxDistance: 2);

Console.WriteLine(index.ContainsWithin("appel", 1));   // False - a swapped pair is two edits
Console.WriteLine(index.CountWithin("aple", 1));       // 3

foreach (FuzzyMatch match in index.FindWithin("aple", 2))
    Console.WriteLine($"{index[match.WordId]} at {match.Distance}");
// apple at 1
// ample at 1
// maple at 1
// apply at 2
// angle at 2

if (index.TryFindNearest("appl", 2, out FuzzyMatch nearest))
    Console.WriteLine(index[nearest.WordId]);          // apple - apply is as close, and came later

// The five best suggestions, allocating nothing.
var suggestions = new FuzzyMatch[5];
int written = index.CopyWithin("aple", 2, suggestions);
```

## TimerWheel&lt;TValue&gt;

```csharp
public sealed class TimerWheel<TValue> : IReadOnlyCollection<ScheduledTimer<TValue>>
```

A **hierarchical timing wheel**: a container of pending **deadlines**, with constant-time `Cancel`, amortized constant-time `Schedule` — the one call in a growth cycle resizes both backing arrays — and an `Advance` bounded by the wheel's own geometry and the timers it moves — `O(levels x slots + fired + cascaded)` — rather than by the ticks it crosses. It is the structure behind the Linux kernel's timers, Netty's `HashedWheelTimer` and Kafka's request purgatory, and it is what answers *which of these hundred thousand pending things have timed out*.

**It is a data structure, not a scheduler.** There is no thread, no clock and no callback: the caller owns time and drives the wheel with `Advance`. That is what keeps it deterministic, testable, and inside this library's [non-goals](https://github.com/marius-bughiu/Celerity/blob/main/ROADMAP.md#non-goals). A tick is whatever unit you schedule and advance in — milliseconds, frames, sequence numbers.

.NET has nothing for this. `PriorityQueue<TElement, TPriority>` is what a developer reaches for and **it cannot cancel** cheaply: its only removal, the `Remove` .NET 9 added, is documented `O(n)`. `System.Threading.Timer` is a scheduler rather than a container — one object and one registration per timeout, which nobody allocates a hundred thousand of. [`IndexedPriorityQueue<TElement, TPriority, THasher>`](#indexedpriorityqueuetelement-tpriority-thasher) — this library's own addressable heap — *can* cancel, in `O(log n)`, and is the strong baseline this type is measured against rather than a reason to skip it.

### The workload is defined by cancellation

Almost every timeout is cancelled rather than fired: the reply arrived, the lease was renewed, the connection closed cleanly. That is the axis the obvious structures fail on. The standard `PriorityQueue` workaround is **lazy deletion** — push everything, keep a `HashSet` of cancelled ids, discard tombstones on pop — which makes the cancel itself cheap and then charges for it at drain time, on a heap that has grown with the timers that will never fire and still holds their payloads.

Reach for this type when you have a **population** of pending deadlines: request and RPC timeouts, connection idle-reaping, lease and session expiry, retry backoff, rate-limiter windows, delayed-message queues. Do not reach for it for a handful of timers — see [Measured](#measured-timerwheel), where the round falls from 6.81x at a hundred thousand to 2.56x at a thousand, and two of the four groups it decomposes into turn into losses.

### How it works

`levels` wheels of `slotsPerWheel` slots each, both powers of two, so every index is a shift and a mask. Level `L` spans `slots^(L+1)` ticks, and a timer lands in the **lowest level that can express its delay**, in the slot its deadline's level-`L` digit names. The slots are heads of intrusive doubly-linked lists threaded through one flat entry array — the same layout [`SpatialGrid<TValue>`](#spatialgridtvalue) uses for its cells — so there is no object per timer and no allocation per schedule once the array has grown. A cancel is two pointer writes.

**`Advance` is not the textbook tick-at-a-time loop.** The classical wheel steps one tick, then one more, cascading whenever the low wheel wraps, which makes a jump cost `O(ticks)` — a caller that misses a second of wall clock at millisecond granularity would pay a thousand iterations over empty slots for it. This one computes, per level, exactly the slots the move crosses and walks them from the top level down, firing what is due and staging what is not for re-insertion against the new time. The work is `O(levels × slots + fired + cascaded)` **however far the clock jumped**, and `O(ticks + fired + cascaded)` for the ordinary small step — the cascade term belongs in both, because the single tick that carries the clock across a level boundary reaches that level's whole slot and moves everything on it down, which can be any number of timers and fire none of them. A cascade only ever moves a timer *down* a level, so each timer is touched at most once per level over its whole life, which is what keeps that term amortized rather than repeated.

A timer scheduled with a **zero** delay is due at the current tick, which no wheel slot can hold — every slot is strictly in the future — so it goes on a separate already-due list that the next `Advance` drains whatever tick it names.

<a id="measured-timerwheel"></a>

### Measured

Every ratio names its baseline, and there are two: the BCL `PriorityQueue<int, long>` with the lazy-deletion workaround, and `IndexedPriorityQueue`, which cancels for real. **The numbers are from this PR's CI benchmark run**, on the same runner in the same job, rather than from a development machine — which matters more here than usual, because on three arms the local measurement said the opposite of what CI says.

The unit that matters is **Round** — schedule *n* timeouts at random delays across a 10,000-tick span, cancel nine in ten of them, then run the clock out and drain what survived. It is also the only group measured on BenchmarkDotNet's default job rather than one invocation per iteration, so it is the tight measurement as well as the meaningful one:

| Round | `PriorityQueue` | `IndexedPriorityQueue` | `TimerWheel` | vs BCL | vs addressable |
| --- | ---: | ---: | ---: | ---: | ---: |
| 100,000 timers | 16.89 ms | 17.58 ms | 2.48 ms | **6.81x** | **7.09x** |
| 1,000 timers | 43.29 µs | 72.23 µs | 16.91 µs | **2.56x** | 4.27x |

**Both pre-registered bars from [#393](https://github.com/marius-bughiu/Celerity/issues/393) clear on those numbers**: at least 3x both baselines on the round at 100,000 — 6.81x and 7.09x — and at least 2x `IndexedPriorityQueue` on `Schedule` and `Cancel` in isolation, which come in at 2.71x and 17.2x below.

#### Taking the round apart

The four decomposition groups each run **one invocation per iteration**, because each needs its state rebuilt, and they carry 2–53% error as a result. Read them as directions rather than as ratios to two figures — the `Schedule` row in particular, which is the noisiest in the table at ±53% on this type and ±24% on the baseline:

| At 100,000 | `PriorityQueue` | `IndexedPriorityQueue` | `TimerWheel` | vs BCL | vs addressable |
| --- | ---: | ---: | ---: | ---: | ---: |
| Cancel | 1,010 µs | 8,750 µs | 508 µs | 1.99x | 17.2x |
| Drain, nothing cancelled | 11.83 ms | 44.33 ms | 3.33 ms | 3.55x | 13.3x |
| Tick, one tick at a time | 11.07 ms | 44.83 ms | 4.16 ms | 2.66x | 10.8x |
| **Schedule** | 1.20 ms | 6.98 ms | 2.58 ms | **0.47x — the heap wins by 2.2x** | 2.71x |

| At 1,000 | `PriorityQueue` | `IndexedPriorityQueue` | `TimerWheel` | vs BCL | vs addressable |
| --- | ---: | ---: | ---: | ---: | ---: |
| Drain, nothing cancelled | 487.8 µs | 1.64 ms | 34.75 µs | 14.0x | 47.2x |
| Schedule | 74.76 µs | 444.8 µs | 73.81 µs | 1.01x — level | 6.03x |
| **Tick** | 513.7 µs | 1.37 ms | 927.5 µs | **0.55x — the heap wins by 1.8x** | 1.48x |
| **Cancel** | 22.47 µs | 570.1 µs | 49.42 µs | **0.45x — the heap wins by 2.2x** | 11.5x |

**`Schedule` is this type's real loss, and it is worth understanding rather than excusing.** A heap insert appends to a contiguous array and sifts up, which for random priorities is a comparison or two against lines it has just touched. A schedule here computes a level, writes into one of 1,025 scattered slot heads, and writes a back-link into the *previous* occupant of that slot — a near-random access into a 2.4 MB entry array. At 100,000 timers that is roughly twice the BCL heap's cost. Against `IndexedPriorityQueue` it still wins by 2.71x, because that type pays a hash-table write per insert on top of the sift.

**The drain pays for the delivery guarantee.** Handing payloads over is a *second* pass over the fired timers rather than something interleaved with the slot walk, which is what stops a refusing destination stranding them. That cost falls per *fired* timer, so it lands almost entirely on this arm: a development-machine A/B put it at about 80% on the all-fire drain and about 5% on `Round`, where one timer in ten fires. It is a cheap guarantee at the workload the type exists for and an expensive one at the workload it does not.

**`Cancel` loses to something that does not cancel.** The BCL arm adds an id to a `HashSet` and removes nothing from the heap, because it cannot — the work reappears in `Drain`, where every cancelled timer still has to be popped, sifted and discarded. That is why `Round`, which charges both halves to the same arm, is the ship gate and the row this type is sold on. Against the heap that *does* cancel, this one is 17.2x faster at 100,000.

**The clock-driven arm splits by population.** At 100,000 the tick-by-tick drive is 2.66x the BCL heap; at 1,000 it is 1.8x *slower*, because the wheel pays a slot read per tick whatever the population while a thousand-element heap answers a peek from cache. Ten thousand ticks over a thousand timers is the shape this type is worst at.

**On memory, it is the heaviest of the three.** CI publishes times rather than allocations, so this figure is a development-machine measurement, and it is deterministic rather than runner-sensitive: a round at 100,000 allocates 4.01 MB here against the heap's 3.34 MB and the addressable heap's 3.30 MB — about a fifth more, because a 24-byte entry record plus a payload slot plus the handle the caller keeps costs more per timer than the heap's `(int, long)` pair. What the heap holds that this does not is *cancelled* timers, which stay in its array with their payloads reachable until something pops them; that is a statement about when memory is released, not about how much is asked for.

**Where the local measurement disagreed.** A development machine put `Schedule` at 1.68x *ahead* of the BCL heap rather than 2.2x behind it, the thousand-timer `Tick` at a slight win rather than a 1.8x loss, and the round at 9.96x rather than 6.81x. Local runs of the `Schedule` arm also disagreed with each other by a factor of four. CI's same-runner A/B is what is published, and this is the case that shows why.

### API

| Member | Behaviour |
| --- | --- |
| `TimerWheel(int slotsPerWheel = 256, int levels = 4, int capacity = 0)` | The defaults give a 2^32-tick horizon — about 49 days at a millisecond tick — in one flat array of 1,025 slot heads, 4 KiB whatever the wheel goes on to hold. `slotsPerWheel` must be a power of two of at least two, `levels` at least one, and the two together must not put `Horizon` past `2^62`. |
| `TimerHandle Schedule(long delayTicks, TValue? value)` | Schedule `delayTicks` from now, `O(1)` amortized. Zero means due now. `ArgumentOutOfRangeException` for a negative delay, one at or beyond `Horizon`, or one that would put the deadline past `long.MaxValue` — so every timer the wheel accepts is reachable by some advance. |
| `TimerHandle ScheduleAt(long deadline, TValue? value)` | The same, by absolute tick on the same clock as `CurrentTick`. A deadline in the past is rejected rather than silently fired. |
| `bool Cancel(TimerHandle handle)` | Cancel in `O(1)`, releasing the payload. `false` — not an exception — when the handle does not address a pending timer, because losing the race against your own clock is the normal outcome rather than a programming error. |
| `bool TryGetDeadline(TimerHandle handle, out long deadline)` | The absolute deadline, `O(1)`. Also the way to ask whether a timer is still pending. |
| `int Advance(long tick, ICollection<TValue?> expired)` | Move the clock and append the payload of everything due at or before `tick`; returns how many fired. The destination is **not** cleared first, so one reused `List<T>` can collect several advances — reusing one is what makes a steady-state advance allocation-free. A read-only destination is rejected before the clock moves. |
| `List<TValue?> Advance(long tick)` | The convenience tier of the same; allocates a list per call. |
| `void Clear()` | Cancel everything, retiring every handle. Keeps the storage and **leaves `CurrentTick` where it stands** — this empties the container, it does not rewind the clock. |
| `long CurrentTick { get; }` | Where the clock stands. Starts at zero and never moves backwards. |
| `int Count { get; }` | Timers scheduled and neither fired nor cancelled. |
| `long Horizon { get; }` | `slotsPerWheel^levels` — the exclusive upper bound on a schedulable delay. |
| `int SlotsPerWheel { get; }` / `int Levels { get; }` | The geometry, as constructed. |
| `Enumerator GetEnumerator()` | Struct enumerator over the pending timers as `ScheduledTimer<TValue>`, in an unspecified order. |

`TimerHandle` is an opaque generational token — a slot index and a version — mirroring `SpatialGridHandle` exactly: the `default` handle resolves to nothing, a handle is retired the moment its timer fires or is cancelled, and a handle belongs to the wheel that issued it. `ScheduledTimer<TValue>` is a `Deadline` and a `Value`, with a `Deconstruct`.

### Caveats

- **The horizon is the trade.** A wheel buys its constant time by bucketing rather than ordering, and the bucketing is finite: a delay of `Horizon` ticks or more is rejected rather than silently misplaced. Widen it by adding a level — each multiplies the horizon by `slotsPerWheel` and costs another `slotsPerWheel` slot heads, 1 KiB at the default width — or by choosing a coarser tick.
- **A batch of fired timers comes back in no particular order.** Only *due-ness* is promised: every payload `Advance` appends has a deadline at or before the tick advanced to. That holds even when the clock is stepped one tick at a time — a zero-delay schedule, or a timer an earlier advance could not deliver, waits on the already-due list and comes back alongside the next tick's own — so a batch can span deadlines however finely the clock is driven. A caller who needs the earliest deadline first wants a priority queue and pays `O(log n)` for it.
- **Capacity only grows.** There is no `TrimExcess`: a handle *is* a position in the entry array, so compacting it would invalidate every handle a caller is holding, which is the one thing this type promises not to do. `Clear` returns the storage to the free list but keeps it. This is the same trade [`SpatialGrid<TValue>`](#spatialgridtvalue) makes and for the same reason.
- **A destination whose `Add` throws cannot damage the wheel**, which is why `Advance` hands the payloads over as its last step rather than interleaving delivery with the slot walk. A timer that could not be delivered is still pending, still counted, still addressable by its handle, and delivered by the next advance — though not necessarily *before* the timers that advance makes due, since a batch has no promised order. The clock has still moved, because that part succeeded. A read-only destination is rejected before the clock moves at all. The guarantee is not free — see the `Drain` row above — but it is paid per *fired* timer, so the workload the type exists for barely feels it.
- **The wheel may not be modified from the destination it is delivering into.** `Advance` is the one place this type runs code it does not own, and a destination whose `Add` calls back into `Schedule`, `ScheduleAt`, `Cancel`, `Clear` or `Advance` would mutate the buckets and the free list under the loop walking both. Such a call throws `InvalidOperationException` — unless it is an `Advance` whose own arguments are invalid (a `null` or read-only destination, or a tick behind the clock), which is rejected by that argument validation first. Reschedule after the advance returns, which is what a `foreach` over the destination does anyway.
- **Not thread-safe**, like every collection here. One clock, one driver.
- **Enumeration is invalidated** by `Schedule` or `ScheduleAt`, a successful `Cancel`, an `Advance` that fired something, and a `Clear` that removed something. An `Advance` that fires nothing deliberately does *not* invalidate it, even when it cascaded timers between levels: cascading changes neither the set of pending timers nor the slot each occupies, so the sequence an enumerator is walking is unaffected. That is the family's own rule, the one `SpatialGrid<TValue>.Move` is held to.
- **Handle versions cycle** through `[1, uint.MaxValue]`, so they repeat after 4,294,967,295 vacations of the *same* slot. Every generational slot map has this ceiling.

### Usage example

```csharp
// A tick is a millisecond here; the default geometry reaches about 49 days.
var timeouts = new TimerWheel<PendingRequest>();
var fired = new List<PendingRequest?>();          // reused, so a steady-state tick allocates nothing
                                                 // — but Advance appends, so clear it between advances

// Send a request and arm its timeout. Keep the handle with the request.
PendingRequest request = Send(query);
request.Timeout = timeouts.Schedule(delayTicks: 30_000, request);

// The reply beat the clock: cancel in O(1), and the wheel stops holding the payload.
timeouts.Cancel(request.Timeout);

// Drive the clock from wherever your time comes from. Everything due comes back at once.
fired.Clear();
timeouts.Advance(Environment.TickCount64 - started, fired);
foreach (PendingRequest? timedOut in fired)
    timedOut!.Fail(new TimeoutException());

// A jump costs the wheel, not the distance: at worst every slot at every level, never the tick count.
fired.Clear();
timeouts.Advance(timeouts.CurrentTick + 5_000_000, fired);

// What is still pending, and how long each has left.
foreach ((long deadline, PendingRequest? pending) in timeouts)
    Console.WriteLine($"{pending} has {deadline - timeouts.CurrentTick} ticks left");
```

## Rope

```csharp
public sealed class Rope : IReadOnlyList<char>
```

A **rope**: a balanced tree of bounded character runs, so the cost of an edit stops scaling with the document. Where a contiguous buffer shifts `O(n)` characters on every edit whatever its size, this moves at most one leaf — `Insert` is `O(log n + k + ChunkSize)` and `Remove` `O(log n + ChunkSize)`, both **amortized** over the rebuild described below. It is the structure behind every serious text editor's buffer — Xi, CodeMirror 6, Helix — and it answers *change this text in the middle, over and over*.

**This is the library's only mutable text type.** [`Trie<TValue>`](#trietvalue), [`SuffixArray`](#suffixarray) and [`AhoCorasick`](#ahocorasick) all *search* text that does not change; this one *edits* it and does not search it. Reach for those to find something, and for this to change something.

### Why not StringBuilder

A `StringBuilder` is a linked list of chunks whose head is the *end* of the text. That makes appending excellent and everything else linear in the document: `Insert` and `Remove` walk the chunk list to reach the position and then shift what follows. Ten times the document is ten times the cost of one edit — which is a quadratic build if you are assembling a document out of order.

A rope descends a tree instead, so the cost of an edit is set by the **depth** of the document rather than its length, and the only characters that move are the inserted ones and at most a single leaf. An edit that trips the fragmentation gate rebuilds the tree and is `O(n)` for that one call, which is why the `Insert` and `Remove` bounds are amortized. (Inserting `k` characters still costs `O(k)` to copy them wherever they land — what the tree removes is the document-sized term, not the text's own.) It also has two operations the BCL has none of at any cost: `Split` cuts a document in two in `O(log n + ChunkSize)` — the second term being the one leaf the cut lands inside, which it copies — and `AppendAndClear` joins two back together in `O(log n)`, copying nothing at all. `string.Concat`, `Substring` and slice-then-copy are each a full copy of the document.

`List<char>` is worse than either on every editing axis — one flat array, so every edit is a whole-tail `memmove` — and `string` is immutable, so it is not in the running.

### How it works

An AVL tree. Every leaf buffer is exactly `ChunkSize` code units wide (512 by default, one KiB) whatever the leaf currently holds; internal nodes hold no text and cache their subtree's character count, leaf count and height, so locating a position is a descent comparing indices that never touches a leaf until it arrives. Because a rope owns its nodes exclusively, they are mutated in place rather than rebuilt — **an insert whose target leaf has room allocates nothing at all** and is one `Array.Copy` of at most a chunk.

`ChunkSize` is a real bound rather than a preference, and `AppendAndClear` refusing a source of a different chunk size is what makes it one. It is also the reason the complexity bounds below carry a `ChunkSize` term rather than folding it into the constant: it is the caller's own knob, so a rope configured with a chunk size the size of its document has no logarithmic behaviour left to offer. At the default 512 it is a rounding error next to the descent. A join *adopts* the source's leaves, so a wider one entering the tree could later be cut by `Split` into a replacement wider still — at which point "at most `ChunkSize` characters move" on `Insert`, `Remove` and `Split` would silently mean "at most the whole document". Sequential enumeration carries its descent path in a bounded inline buffer, so `GetChunks()` and a `foreach` over the characters visit each node once rather than re-descending from the root per leaf.

**Leaves are built with slack, on purpose.** A rebuild fills each leaf to `ChunkSize - ChunkSize / 4` — three quarters of the capacity, rounded up — rather than to the brim, because a leaf with no room left splits on the very first character inserted into it — and a rope whose leaves are all full splits one on *every* edit, turning what should be an in-place `memmove` into two allocations and a rebalance. That quarter is not an implementation detail: filling leaves to capacity instead measured a **2.9x loss** to `StringBuilder` on inserts into a ten-thousand-character document, and 823 KB allocated per two hundred edits where the shipped version allocates nothing.

**Fragmentation is the remaining cost, and it is amortized away.** Edits still eventually overflow leaves and split them. The rope tracks `LeafCount` and rebuilds itself into three-quarter-full leaves once that passes `2 * ideal + 8`, where `ideal` is the leaf count a compacted rope of the same length would have. The eight-leaf grace window keeps a rope of a handful of leaves from rebuilding on every other edit, and it is why a small rope can sit well above twice its ideal count untouched. The rebuild is `O(n)` for the single call that pays it and cannot recur until `n / ChunkSize` further edits have re-fragmented the tree, which is `O(ChunkSize)` amortized per edit — the same shape as the growth resize inside [`TimerWheel<TValue>`](#timerwheeltvalue). `TrimExcess()` forces one, and `LeafCount` and `Depth` are public so the trade is observable rather than folklore.

<a id="measured-rope"></a>

### Measured

Against `StringBuilder`, with `List<char>` as the naive arm, at ten thousand and a million characters. **These are development-machine numbers**; CI publishes its own on [the dashboard](https://marius-bughiu.github.io/Celerity/dev/bench/) at each merge to `main`.

The unit that matters is **Edit** — two hundred five-character insertions at scattered positions, each paired with a removal elsewhere, so the document ends the round at the length it started:

| Edit | `StringBuilder` | `List<char>` | `Rope` | vs `StringBuilder` |
| --- | ---: | ---: | ---: | ---: |
| 1,000,000 chars | 5.99 ms | 17.4 ms | 61 µs | **98x** |
| 10,000 chars | 41.5 µs | 118 µs | 27.9 µs | **1.49x** |

Taken apart, and with the two operations the BCL cannot express at all:

| At 1,000,000 | `StringBuilder` | `Rope` | Ratio |
| --- | ---: | ---: | ---: |
| Insert ×200 | 2.82 ms | 37 µs | **~76x** |
| Remove ×200 | 3.13 ms | 33 µs | **~94x** |
| Split + rejoin ×100 | 27.5 ms | 38.6 µs | **~713x** |
| **Index ×500** | 621 ns | 4.39 µs | **0.14x — a 7.1x loss** |
| **Append (build by 5-char appends)** | 143 µs | 5.26 ms | **0.03x — a 36.8x loss** |
| **`ToString()`** | 67.3 µs | 113 µs | **0.60x — a 1.68x loss** |

| At 10,000 | `StringBuilder` | `Rope` | Ratio |
| --- | ---: | ---: | ---: |
| Insert ×200 | 21.7 µs | 15.8 µs | 1.38x |
| Remove ×200 | 23 µs | 15.5 µs | ~1.5x |
| Split + rejoin ×100 | 89 µs | 21.5 µs | **4.2x** |
| **Index ×500** | 621 ns | 1.90 µs | **0.33x — a 3.1x loss** |
| **Append** | 1.20 µs | 23.4 µs | **0.05x — a 19.4x loss** |
| **`ToString()`** | 578 ns | 631 ns | 0.92x — a 1.09x loss |

**The editing arms allocate nothing.** `Edit`, `Insert` and `Remove` all measure 0 B for the rope, against 20–21 KB for the `StringBuilder` arms that allocate at all — the leaf slack means the ordinary short edit lands in a leaf that already has room, so it is a `memmove` and nothing more. A hundred split-and-rejoin cycles allocate 186 KB at a million characters against `StringBuilder`'s **400 MB**, because the rope relinks nodes and copies at most one boundary leaf per cut where the baseline copies the whole document twice through `ToString()`.

**The four mutating groups run one invocation per iteration**, because each needs its containers rebuilt, and they move run to run as a result: across four runs `Insert` at a million swung between 64x and 92x, and `Remove` between 77x and 106x. Read those as directions rather than as ratios to three figures. The read groups and the allocation figures are stable.

**Two of the three pre-registered bars from [#404](https://github.com/marius-bughiu/Celerity/issues/404) clear, and the third was pre-registered on a false premise.** The ship gate — at least 10x on the edit round at a million characters — comes in at 98x, and `Remove` in isolation at about 94x against a bar of 10x. The indexer criterion asked for at least 5x and the result is a **7.1x loss**, because the premise was wrong: `StringBuilder`'s indexer is `O(chunks)`, but a builder *constructed from a string* is a **single chunk**, so it indexes directly. The `O(chunks)` walk is what an edited builder degrades into, not what the benchmark's builder does. The bar should never have been set; it is published as a loss rather than quietly dropped.

**Where the crossover actually is.** The issue expected ten thousand characters to be below it. It is not: the edit round wins at every size measured, down to **200 characters (1.6x)**, 1,000 (3.6x) and 4,000 (9.2x). What *is* size-sensitive is the isolated arms — a separate sweep put `Insert` at a **1.11x loss** and `Remove` at a **1.33x loss** at four thousand characters, both within noise of parity, recovering to wins by ten thousand. Read the small-document story as *a wash on single edits, a win on a round of them*, not as a cliff.

**Two harness errors are recorded, because both moved a published figure.** The `Edit` arms originally ran against a persistent instance, since the workload is length-neutral by construction. That is wrong for this baseline: a `StringBuilder` splits a chunk on every mid-document insertion and never merges them back, so its chunk list grows without bound even though its length does not, and the arm got steadily slower the more invocations BenchmarkDotNet chose — per-op cost was still climbing after sixteen warmup iterations at a million characters, and the baseline read 19 ms with a ±63 ms error. Rebuilding every container per iteration puts it at 5.99 ms, and the ratio at 98x rather than the 560x the drifting harness reported. `SplitJoin` had the mirror-image fault: it cut repeatedly at a *fixed* midpoint, and since a split leaves a leaf boundary where it cuts, every invocation after the first took the boundary path and never paid for the one-leaf copy a real cut does. Cutting at varying positions and rebuilding per iteration took that figure from 4,616x to **713x** — still the largest margin this type has, and now an honest one.

### API

| Member | Behaviour |
| --- | --- |
| `Rope()` / `Rope(int chunkSize)` | An empty rope. `chunkSize` is the leaf **capacity**, at least `MinChunkSize` (8); a rebuild fills a leaf to three quarters of it and leaves the rest as room to edit into. |
| `Rope(string text)` / `Rope(ReadOnlySpan<char> text)` (each also with a `chunkSize`) | Builds balanced with three-quarter-full leaves in one pass, so a rope constructed from existing text starts in the shape `TrimExcess()` would put it in. `ArgumentNullException` on a `null` string. |
| `int Length { get; }` | Characters — UTF-16 code units. |
| `char this[int index] { get; set; }` | Get and set, both a descent of `Depth` index comparisons. The setter replaces one code unit in place and moves nothing, so it does **not** invalidate an in-flight enumerator. |
| `void Append(char / string / ReadOnlySpan<char>)` | Append at the end. See the caveats: this is a loss to `StringBuilder`. |
| `void Insert(int index, char / string / ReadOnlySpan<char>)` | Insert at `index`; `Length` appends. **`O(log n + k + ChunkSize)` amortized**, in the document length, the `k` characters inserted, and the leaf width — the `ChunkSize` term is the shift inside the target leaf, written out rather than folded away as a constant because the *caller* chooses it. Text that does not fit in the target leaf is copied into a fresh run of leaves, so inserting a megabyte costs a megabyte however shallow the tree is; what the tree buys is that the *document* never moves. *Amortized* is load-bearing: the one call in a fragmentation cycle that trips the rebuild is `O(n)`, and cannot recur until `n / ChunkSize` further edits. For the short insertions an editor produces the `k` term vanishes and so does the allocation — when the target leaf has room this is one `Array.Copy` inside it and **nothing is allocated at all**. `text` may alias the rope's own storage (a span from `GetChunks()`); that case is detected and copied first. Inserting nothing is a no-op that does not invalidate enumerators. |
| `void Remove(int index, int count)` | **`O(log n + ChunkSize)` amortized** whatever `count` is — the `ChunkSize` term being the compaction of the at most two boundary leaves. The recursion follows only the range's two boundary paths — a subtree lying wholly inside the range is unlinked at its own root without being descended into — so removing a million characters costs no more than removing ten, and the only characters that move are inside the at most two leaves the ends fall in, at most `ChunkSize` each. Removing everything is `O(1)`. *Amortized* for the same reason as `Insert`: a removal can trip the rebuild. Removing nothing is a no-op. |
| `Rope Split(int index)` | Truncates this rope to `index` characters and returns the rest as a new rope with the same `ChunkSize`. **`O(log n + ChunkSize)`, unconditionally** — this does not run the rebuild, so unlike `Insert` and `Remove` there is no amortized term. The tree is cut along one root-to-leaf path and the sides rejoined, and the only characters that move are the suffix of the one leaf the cut falls within, at most `ChunkSize` of them. Splitting at `Length` returns an empty rope and is a no-op. |
| `void AppendAndClear(Rope source)` | Moves every character of `source` onto the end in `O(log n)`, **leaving `source` empty**. `ArgumentException` if `source` is this rope, **or if its `ChunkSize` differs from this rope's** — adoption is the point of the operation, so a source with wider leaves would break the `ChunkSize` bound the other three operations rely on; join across chunk sizes with `rope.Append(other.ToString())`, which copies and is honestly `O(n)`. The rejection is on the pairing rather than the contents, so an empty source of the wrong width throws too. This operation does *not* run the defragmenting rebuild, which is what makes its `O(log n)` unconditional — rebuilding here would turn a node relink into an `O(n)` copy of the document. Any fragmentation it leaves is resolved by the next `Insert` / `Remove` that trips the gate, or by `TrimExcess()`. |
| `int IndexOf(char value)` / `IndexOf(char value, int startIndex)` | A vectorized `MemoryExtensions.IndexOf` per leaf rather than a character at a time. Finding a multi-character *pattern* is not this type's job — build the text into a [`SuffixArray`](#suffixarray), or run a pattern set through [`AhoCorasick`](#ahocorasick). |
| `void CopyTo(Span<char>)` / `CopyTo(int index, Span<char>, int count)` | Copy out, whole or by range. |
| `string ToString()` / `ToString(int index, int count)` | Materialize, whole or by range. A full copy, as it is for `StringBuilder`. |
| `ChunkEnumerator GetChunks()` | The zero-copy read path: each underlying run as a `ReadOnlySpan<char>` over the rope's own storage, in `O(LeafCount)` total — the enumerator carries its descent path in a bounded inline buffer, so it visits each node once instead of re-descending from the root per leaf. Mirrors `StringBuilder.GetChunks()`, but yields spans rather than `ReadOnlyMemory<char>`, so writing a rope out needs no intermediate `string`. |
| `void TrimExcess()` | Force the defragmenting rebuild, `O(n)`. The rope does this for itself once `LeafCount > 2 * ideal + 8`; call this to pay it early. A no-op on an empty rope. |
| `void Clear()` | Release the whole tree. A rope's storage *is* its structure, so there is no retained capacity to reuse. A no-op on an already empty rope. |
| `int ChunkSize { get; }` / `int LeafCount { get; }` / `int Depth { get; }` | The geometry, so the trade is observable: a compact rope has `ceil(Length / fill)` leaves where `fill` is `ChunkSize - ChunkSize / 4` — three quarters of the capacity rounded *up*, so a chunk size of nine fills to seven, not six — and the tree stays within about 1.44 log2(`LeafCount`) deep however the edits arrive. The automatic rebuild fires at `LeafCount > 2 * ideal + 8`, not at twice the ideal count. |
| `Enumerator GetEnumerator()` | Struct enumerator over the characters, in order. |

### Caveats

- **Appending is a loss, and a large one.** Appending to the end of a `StringBuilder` is a bounds check and a store; a rope descends a tree first. If your text is only ever appended to, use a `StringBuilder` — that is what it is for, and this type does not try to beat it.
- **Random access is a loss too**, for a reason worth stating plainly: a `StringBuilder` built from a string is a *single chunk*, so its indexer resolves directly. The `O(chunks)` walk its indexer is famous for is what an *edited* builder degrades into, not what a freshly built one does, and the benchmark measures the favourable shape.
- **`AppendAndClear` requires both ropes to have the same `ChunkSize`**, and throws otherwise. This is the rule that keeps `ChunkSize` a real bound: a join adopts leaves rather than copying them, so a wider source leaf would enter the tree and could later be cut into a wider one still, turning every "at most `ChunkSize` characters move" guarantee into "at most the whole document". Join across chunk sizes with `rope.Append(other.ToString())` and pay the copy.
- **`AppendAndClear` empties its argument, and is named for it.** Joining relinks the source's nodes into this tree instead of copying its characters, so leaving the source pointing at buffers this rope now mutates would alias them. Emptying it is what makes the `O(log n)` honest. For a join that leaves the source intact, pay the copy: `rope.Append(source.ToString())`.
- **Memory is higher than a `StringBuilder`'s.** Every leaf carries a `ChunkSize`-character buffer whatever it currently holds, so a compact rope costs about 2.7 bytes per character against two, plus a node per leaf and per internal node. A fragmented one costs more until it rebuilds.
- **Indices are UTF-16 code units**, exactly as `StringBuilder` and `string` index. A rope will split a surrogate pair or a combining sequence if that is where it is told to cut; find grapheme boundaries with `System.Globalization.StringInfo` first if that matters.
- **A rope holds at most `int.MaxValue` characters**; an insert that would pass that throws `OutOfMemoryException` rather than overflowing.
- **Not thread-safe**, like every collection here.
- **Enumeration is invalidated by whatever rebuilds or relinks leaves, which is not the same thing as whatever changes the text.** The rule is structural, because an enumerator walks the leaf sequence rather than the characters. `Insert`, `Append`, `Remove`, `Clear`, `Split` and `AppendAndClear` invalidate — and so does `TrimExcess`, which rebuilds every leaf while leaving the text *identical*. The one mutation that does **not** invalidate is assignment through the indexer, which changes the text and nothing else: it replaces one code unit inside one leaf, splits nothing, relinks nothing and moves no chunk boundary. That is the family's own rule, the one `SpatialGrid<TValue>.Move` and `TimerWheel<TValue>`'s empty advance are held to. An operation that changes nothing at all — inserting an empty span, removing zero characters, clearing an empty rope, splitting at `Length`, joining an empty source — invalidates nothing either.
- **Chunk boundaries are an implementation detail.** They move as the rope is edited and are not text boundaries of any kind.

### Usage example

```csharp
// A document that keeps changing in the middle: an editor buffer, a template being spliced,
// a log assembled out of order.
var document = new Rope(File.ReadAllText("chapter.md"));

// An edit costs the depth of the tree, not the length of the document. The leaf it lands in
// has room, so this allocates nothing at all.
document.Insert(11, "very ");
document.Remove(0, 7);

// Random access, and a scan for a character.
char first = document[0];
int firstLineBreak = document.IndexOf('\n');

// Cut the document in two and put it back the other way round, both O(log n). Neither copies
// the *document*: a split copies at most the one leaf the cut lands inside, and the join copies
// nothing at all. AppendAndClear *moves*, which is why it empties its argument.
Rope tail = document.Split(firstLineBreak + 1);
tail.AppendAndClear(document);      // document is now empty
document.AppendAndClear(tail);      // and tail is

// The zero-copy read path: write the document out without ever materializing it as one string.
foreach (ReadOnlySpan<char> chunk in document.GetChunks())
    Console.Out.Write(chunk);

// After a burst of edits that will not be followed by more, compact the leaves.
document.TrimExcess();
```

---

## WaveletTree

```csharp
public sealed class WaveletTree : IReadOnlyList<int>
```

An **immutable** succinct index over a fixed sequence of `int` values that answers the
questions a range fold cannot:

- **`Quantile(start, length, k)`** — the `k`-th smallest value inside a positional
  window. One descent, `O(log σ)`.
- **`RangeCount(start, length, min, max)`** — how many values inside a window fall in a
  value band. Two descents, one per band edge, so `O(log σ)` at twice the constant.
- **`Rank(index, value)`** — occurrences of one value below a position. One descent,
  `O(log σ)`.
- **`Select(rank, value)`** — where the `k`-th of them is. The one query outside that
  bound: it binary-searches `Rank`, so it costs `O(log n · log σ)`.

`σ` is the number of *distinct* values, not the range of an `int`: the values are
coordinate-compressed at construction, so a thousand distinct latencies cost ten levels
whatever their magnitude.

### The gap it fills

The library indexes **positions** three ways and every one of them collapses the value
axis:

- [`FenwickTree<T>`](#fenwicktreet) and [`SegmentTree<T, TMonoid>`](#segmenttreet-tmonoid)
  fold a range down to *one* value. `SegmentTree` with `MinMonoid` answers "the smallest
  value in `[i, j)`" and structurally cannot answer "the **k-th** smallest" — a monoid
  fold has no way to keep the `k - 1` values it discarded.
- [`RankSelectBitVector`](#rankselectbitvector) ranks and selects over **bits**, not over
  a sequence of values.
- [`RankedSet<T, TComparer>`](#rankedsett-tcomparer) gives order statistics over the
  **whole set**: `Rank` and `ElementAt` are global, there is no positional window, and
  being a *set* it cannot hold the duplicate values a log of measurements is made of.

This is the structure `RankSelectBitVector`'s own documentation named as one of its
build-once workloads and the library then never shipped.

### When *not* to use this — read first

The sequence is a **snapshot taken at construction** and the type has no mutating member.
A caller who changes an element must build a new `WaveletTree`, which costs
`O(Length · log Length)` — the sort that fixes the coordinate compression dominates the
`O(Length · log σ)` of building the levels, whatever the alphabet. That makes this the wrong type for a sequence still being written —
a live metrics buffer, a ring of the last `n` samples — where a rebuild per update is
strictly *worse* than the scan it replaces. Collect into an array (or a `Deque<T>`) there
and build the index once the window has settled.

It is also the wrong type for a **small** window. Every query is a fixed descent of
`ceil(log2 σ)` levels, so on a short sequence the counting loop it replaces finishes
first — see the measured table below, where the 1024-element arm loses.

### Measured

BenchmarkDotNet short job, .NET 10, Apple Silicon, `WaveletTreeBenchmark`. The sequence
holds exactly 1,024 distinct values — every symbol is seeded once and the sequence then
shuffled, so the alphabet is ten levels at both sizes by construction rather than by luck
— and the window is **1% of the sequence**. The baseline is what a caller writes over the
same `int[]`: a copy of the window plus `Array.Sort` for a quantile, a counting loop for
the rest.

| Query | `ItemCount` | Window | Baseline | `WaveletTree` | Ratio |
| --- | --- | --- | --- | --- | --- |
| `Quantile` | 1,000,000 | 10,000 | 27.57 ms | 8.93 µs | **3,087× faster** |
| `Rank` | 1,000,000 | — | 18.48 ms | 9.20 µs | **2,010× faster** |
| `RangeCount` | 1,000,000 | 10,000 | 870.4 µs | 19.31 µs | **45.1× faster** |
| `Quantile` | 1,024 | 10 | 1.98 µs | 6.22 µs | 3.1× *slower* |
| `RangeCount` | 1,024 | 10 | 0.44 µs | 6.09 µs | 13.7× *slower* |
| `Rank` | 1,024 | — | 18.66 µs | 6.03 µs | 3.1× faster |

(100 queries per measurement, so a per-query `Quantile` at a million values is ~89 ns
against ~276 µs.) The pre-registered kill criteria for the type were **≥10×** on
`RangeCount` and **≥5×** on `Quantile` at a million values; both cleared by a wide margin.
The 1,024-element rows are kept because they are where the fixed ten-level descent loses
to a ten-element loop — that is the boundary the "when not to use this" section above is
drawn from, not a number to round away. `Rank` wins even there because its query position
is random over the *whole* sequence rather than confined to the window.

Build is the price of the index and the row that keeps the tradeoff honest: 129.9 ms
against 258.0 µs to clone the array at a million values, most of it the one `Array.Sort`
that fixes the coordinate compression. It is pure overhead a caller only recovers by
querying many times.

### How it works, and what it costs

The distinct values are sorted once into a symbol table, so a value's *code* is its index
in that table and codes are ascending in value. Each of the `ceil(log2 σ)` levels is one
`RankSelectBitVector` holding one bit of the code per position, and the sequence is
**stably partitioned** by that bit — every clear bit first, in order, then every set bit —
before the next level is built. That is the wavelet *matrix* arrangement: every level is
contiguous and needs a single zero-count rather than a node object per subtree.

Every query is then a descent that maps a position (or a half-open interval) from one
level to the next with a rank, which is why the cost is set by the alphabet and not by the
data. `Quantile` compares `k` against how many *zeros* the window holds at each level and
follows the half that contains the answer; `RangeCount` runs two descents, one per band
edge, banking the whole zeros half whenever the code's bit is set.

Space is one bit per element per level plus each level's rank index at its documented 25%:
`Length · ceil(log2 σ)` bits × 1.25, plus the symbol table. For a million values over a
thousand-symbol alphabet that is about **1.5 MB against the 4 MB** of the `int[]` it
indexes. `IndexSizeInBytes` reports the payload figure for a given instance — the bit
vectors, their rank indexes, the per-level zero counts and the symbol table. It is
payload rather than retained-object size: the CLR's per-array header and the level
references are excluded, the same accounting `RankSelectBitVector.IndexSizeInBytes` uses,
and they are a fixed few tens of bytes per level that do not scale with the data.

### Constructor

```csharp
public WaveletTree(ReadOnlySpan<int> values)
```

Builds an index over `values`, which is copied — the caller's buffer may be reused or
freed. An `int[]` converts implicitly; a `List<int>` reaches it through
`CollectionsMarshal.AsSpan` without a copy, and any other sequence through `ToArray()`.

There is deliberately **no `IEnumerable<int>` overload**: an `int[]` argument converts to
both that and `ReadOnlySpan<int>`, which is an ambiguity at every call site.

Building is `O(n log n)`. The coordinate compression sorts a copy of the whole input and
deduplicates it in place — that is the `O(n log n)` term, and it dominates whatever the
alphabet is, since a million copies of one value still pay for the sort. Building the
levels is the `O(n log σ)` term on top.

The **level-building** buffers (two code arrays and a bit buffer) are rented from
`ArrayPool<T>` and returned. The coordinate compression is **not** pooled: it allocates
the `n`-element array it sorts, and when the input holds duplicates it allocates the
compact symbol table too and leaves the sorted array to the collector. Pooling is also
not the same as allocating nothing — `ArrayPool<T>.Shared` allocates when it has no
suitable buffer.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Length { get; }` | The number of values in the indexed sequence. |
| `int AlphabetSize { get; }` | The number of *distinct* values — the `σ` every query cost is set by. |
| `int LevelCount { get; }` | `ceil(log2(AlphabetSize))` — the depth of a single descent, and so the unit every query cost is counted in: one descent for `Quantile` and `Rank`, two for `RangeCount`, one per binary-search step for `Select`. A sequence of at most one distinct value needs no levels and reports `0`. |
| `ReadOnlySpan<int> Symbols { get; }` | The distinct values, ascending. |
| `long IndexSizeInBytes { get; }` | The index payload — level bit vectors, their rank indexes, the per-level zero counts, and the symbol table. Excludes CLR array headers and the level references, as `RankSelectBitVector.IndexSizeInBytes` does. A `long`, as `CompressedIntSet.MemoryUsageInBytes` is, because a wide enough alphabet passes `int.MaxValue` bytes before any single array does. Compare against `Length * sizeof(int)`. |
| `int this[int index] { get; }` | The value at a position, in `O(log σ)` — not the array's `O(1)`. A caller that reads positions far more often than it queries ranges should keep the array alongside the index. `ArgumentOutOfRangeException` outside `[0, Length)`. |
| `int Rank(int index, int value)` | Occurrences of `value` strictly below `index`, which runs from `0` to `Length` **inclusive**. An absent value yields `0`. |
| `int RangeRank(int start, int length, int value)` | Occurrences of `value` inside the window `[start, start + length)`. |
| `int Select(int rank, int value)` | The position of the `rank`-th occurrence of `value`, counting from zero. `O(log n · log σ)` — a binary search whose predicate is `Rank`. Throws `ArgumentOutOfRangeException` when the occurrence does not exist. |
| `bool TrySelect(int rank, int value, out int position)` | The non-throwing form: returns `false` and sets `position` to `-1`. |
| `int Quantile(int start, int length, int k)` | The `k`-th smallest value in the window, counting from zero and counting duplicates — `Quantile(s, n, 0)` is the minimum and `Quantile(s, n, n - 1)` the maximum. The window must be non-empty and `k` inside `[0, length)`. |
| `int RangeCount(int start, int length, int minValue, int maxValue)` | How many values in the window fall in the **inclusive** band. The band edges need not occur in the sequence. An inverted band (`maxValue < minValue`) is empty and yields `0` rather than throwing. |
| `Enumerator GetEnumerator()` | Replays the sequence in its original order. Each value is reconstructed through the levels, so enumeration is `O(n log σ)` overall. |

Every windowed member throws `ArgumentOutOfRangeException` when `start` or `length` is
negative or the window runs past `Length`.

The type holds no mutable state after construction, so instances are safe to share across
threads.

### Caveats

- **Build-once.** The index is immutable; changing a value means building a new one, as
  with [`RankSelectBitVector`](#rankselectbitvector) and
  [`SuffixArray`](#suffixarray).
- **`int` values only.** The coordinate compression is over `int`, so a `double` or
  `DateTime` axis has to be projected onto one by the caller (latency in µs, a tick count)
  — which is also what keeps the descent branch-free of a comparer call.
- **Position reads are `O(log σ)`, not `O(1)`.** The sequence is not stored; it is
  reconstructed. Keep the array too if random access is the hot path.
- **The window has to be large relative to the descent depth** for the type to pay, and
  the depth is `ceil(log2 σ)` — so a wider alphabet moves the crossover up, it does not
  sit at a fixed window size. The measured case is the ten-level one, where ten levels
  beat a scan of ten thousand and lose to a scan of ten; read the table above as that
  case rather than as a universal boundary.
- **Not thread-safe to build concurrently with use** — but it has no mutable state once
  built, so sharing a finished instance is safe.

### Usage example

```csharp
using Celerity.Collections;

// A million request latencies in arrival order, as an int[] of milliseconds.
var index = new WaveletTree(latencies);

// The median latency of requests 400,000 through 500,000. No sort, no copy, and the
// cost does not grow with the width of the window.
int median = index.Quantile(400_000, 100_000, 50_000);

// The p99 of that same window.
int p99 = index.Quantile(400_000, 100_000, 99_000);

// How many of those requests breached a 250 ms SLO.
int breaches = index.RangeCount(400_000, 100_000, 251, int.MaxValue);

// How many times exactly 200 ms was recorded in the whole run, and where first.
int exact = index.Rank(index.Length, 200);
if (index.TrySelect(0, 200, out int firstAt))
    Console.WriteLine($"first 200 ms request was #{firstAt}");

Console.WriteLine($"{index.AlphabetSize} distinct latencies over {index.LevelCount} levels, "
                + $"index costs {index.IndexSizeInBytes} bytes vs {index.Length * sizeof(int)}");
```

## EliasFanoSequence

```csharp
public sealed class EliasFanoSequence : IReadOnlyList<long>
```

An **immutable**, compressed sequence of non-negative, non-decreasing `long` values: posting
lists, record and byte offsets, monotone timestamps, a graph's row offsets. On a large sequence it
stores them in about `L + 4` bits a value, where `L = floor(log2(max / n))`. The Elias–Fano core (low
parts plus the high-part vector) is under `L + 3` bits a value, close to the information-theoretic
minimum, and the select samples and rank directory that make queries fast add between one and two
more. These are asymptotic per-value costs. Every array rounds up to a whole word or entry, so a
sequence of a handful of values pays a fixed overhead of a few dozen bytes on top;
`MemoryUsageInBytes` reports the exact figure. It still
answers three kinds of query:

- **`this[i]`**: random access, constant-time on typical data and `O(log n)` in the worst case.
- **`CountLessThan(x)`** and **`TryGetLowerBound(x, out bound)`**: successor queries, i.e. the
  position of the first value at or above `x` and the value itself.
- **`Contains` / `IndexOf`**: exact lookups.

Repeats are allowed.

### The gap it fills

.NET has no compressed integer sequence of any kind. A caller holds sorted offsets as a
`long[]`, which costs **64 bits a value however close together the values sit**. It finds
"the first offset at or above `x`" with `Array.BinarySearch` when the values are distinct. With
repeats, an exact match may land on *any* equal element, so matching `CountLessThan` / `IndexOf`
takes a hand-written lower-bound search. The benchmark below uses distinct values, so the two
arms do the same job there.

The ordered containers ([`BTreeSet`](#btreesett-tcomparer), [`RankedSet`](#rankedsett-tcomparer))
hold sorted values and answer a lower bound, but they spend *more* than 64 bits a value, not
less. Nothing else in this library compresses the shape as tightly:

- [`BitPackedArray`](#bitpackedarray) stores each value in a fixed `w` bits with `O(1)` random
  access, but `w` must cover the *largest* value: a million offsets about 100 apart need 27 bits a
  value against Elias–Fano's 10 or so. It has no lower-bound query either.

- [`CompressedIntSet`](#compressedintset) and its 64-bit sibling
  [`CompressedLongSet`](#compressedlongset) are **sets**. They have no duplicates and no
  positional access.
- [`RankSelectBitVector`](#rankselectbitvector) built over the values themselves needs one bit
  per point of the *value range*. That is out of reach for byte offsets into a large file.
- A delta-plus-[`VarInt`](utilities.md#varint-span-varint-codec) stream can be smaller still, but it has no
  random access: reading the `i`-th value means decoding every value before it.

Elias–Fano is the standard encoding for this shape: Lucene, PISA, folly and sdsl all ship it.
This type also composes with the rank/select machinery that `RankSelectBitVector` already provides.

### When *not* to use this — read first

- **The sequence must be final.** The values are encoded at construction and there is no
  mutating member. A changed sequence means a new `O(n)` build. Collect into an array or a
  `List<long>` while it is still growing.
- **Random access is slower than the array's.** The array answers `this[i]` with one load. This
  type answers with a select over its high-part vector and a low-bit read, so expect about
  **12×** the array's time at a million values (measured below). If random reads
  are the hot path and memory is not tight, keep the `long[]`.
- **The win is footprint, and only when the values are sorted and not too spread out.** The
  low parts cost `L = floor(log2(max / n))` bits a value. The more widely the values spread
  relative to their count, the larger `L` gets. At `L ≈ 61` (a handful of values spread
  across the whole `long` range) the encoding is no smaller than the array.

### Measured

BenchmarkDotNet default job, .NET 10, Apple Silicon, `EliasFanoSequenceBenchmark`. The
values are a monotone sequence whose gaps are drawn uniformly from `[1, 200)` (mean ~100),
which splits at `L = 6`. Each query arm runs 1,000 queries per measurement. The baseline is
the `long[]` itself.

| Arm | `ItemCount` | `long[]` | `EliasFanoSequence` | Ratio |
| --- | --- | --- | --- | --- |
| `Access` | 1,000,000 | 582.7 ns | 7.41 µs | 12.7× *slower* |
| `LowerBound` | 1,000,000 | 23.96 µs | 13.47 µs | **1.78× faster** |
| `Enumerate` | 1,000,000 | 248.5 µs | 1.138 ms | 4.6× *slower* |
| `Build` | 1,000,000 | 239.6 µs | 2.311 ms | 9.7× *slower* |
| `Access` | 1,024 | 592.4 ns | 7.04 µs | 11.9× *slower* |
| `LowerBound` | 1,024 | 12.40 µs | 13.09 µs | 1.06× *slower* |
| `Enumerate` | 1,024 | 254.9 ns | 1.04 µs | 4.1× *slower* |
| `Build` | 1,024 | 205.1 ns | 2.32 µs | 11.3× *slower* |

**Random reads.** At a million values a random read costs about 7.4 ns, against the array's
~0.6 ns. The array's figure is the best case for it: a thousand *independent* loads that the
CPU overlaps almost completely. Each read here is a dependent chain (sample, directory search,
word scan, select within the word, low-bit read) that cannot overlap the same way.

**`LowerBound`** is the arm the type wins at scale. Two zero-selects land directly on the run
that shares the probe's high part, where `Array.BinarySearch` takes about twenty dependent
probes across 8 MB. At a thousand values the array is cache-resident and the two come out
even.

**Footprint is the number the type exists for, and the table above does not show it.**
`[MemoryDiagnoser]` reports bytes allocated during a run, not bytes a built structure
retains. On the benchmark's million-value sequence the encoding retains **about 1.27 MB
against the `long[]`'s 8 MB: 6.3× smaller**, or about 10.2 bits a value against 64.
The `Build` row's allocation column happens to show the same figure here, 1,270,703 B
against 8,000,237 B, because building allocates nothing it does not keep.

The pre-registered kill criteria (issue #529) were:

- retained memory at least **5×** smaller: **6.3×**, cleared;
- random access no more than **4×** slower: **12.7×**, **missed**;
- `CountLessThan` no more than **2×** slower than `Array.BinarySearch`: **1.78× faster**,
  cleared.

The issue made only the footprint criterion a ship blocker, because footprint is the type's
whole case. The access miss is published here, not rounded away.

The first layout scanned forward from the nearest sample with no directory. It measured
10.1× on `Access` and 2.20× faster on `LowerBound`, but a sequence with a long gap between
values or a long run of repeats made that scan linear in the gap. The rank directory bounds
it at the cost of one more load per select. Two other attempts were measured and dropped:

- a branch-free select-within-word was **3.6× slower** on ARM64, because its chain of
  dependent popcounts cost more than the mispredictions it removed;
- sampling every 64th one instead of every 128th gained about 12%, within the short job's
  error, for 5% more memory.

If random reads dominate and memory is not the constraint, keep the `long[]`.

These are local figures. The CI series on the dashboard is the contract.

### How it works, and what it costs

For `n` values whose largest is `m`, each value is split at
`L = floor(log2(m / n))` bits (`LowBitCount`):

- **Low parts.** The `L` low bits of every value are packed verbatim, end to end, so value `i`'s
  low part sits at bit offset `i · L`.
- **High parts.** The high part `h` of value `i` is recorded by setting bit `h + i` of a second
  bit vector. That vector holds `n` ones, one per value in order, and one zero per high value
  `0..(m >> L)`. The choice of `L` keeps `m >> L` below `2n`, so the vector is under `3n + 1` bits.

Every query uses the high vector in one of two ways:

- **Reading `this[i]`** is a *select*. The position of the `i`-th one, less `i`, is the high
  part. One read of the low bits then finishes the value.
- **Locating `x`** (`CountLessThan`, `TryGetLowerBound`, `Contains`, `IndexOf`) is two
  *zero*-selects followed by a binary search. Every value whose high part equals `x`'s sits
  between the zeros that end high parts `h − 1` and `h`, sorted by low bits, so the two
  zero-selects bound that run and a binary search of its low bits finishes the query. The cost is
  constant on spread-out data, where a run holds a value or two. A sequence that piles many
  values onto one high part, such as long runs of repeats or a tight cluster far above the rest,
  pays `O(log r)` for a run of `r` values.

Each select is answered in three steps:

1. **A sample.** A `long` records the position of every 128th one and every 128th zero. The sample at or
   below the target and the one after it bracket the target.
2. **A rank directory.** One `int` per 256-bit superblock counts the ones before it, and the zeros
   follow from that. A binary search of the directory between the two samples narrows the bracket
   to one superblock.
3. **A scan** of at most four words finishes.

On data whose values spread out, 128 ones or zeros span a superblock or two, so the search takes
a step or none and a select is `O(1)`. Two shapes widen a bracket:

- a long gap between consecutive values (a million zeros followed by `long.MaxValue`);
- a long run of values sharing one high part (a million repeats).

The cost then grows with the logarithm of that gap rather than linearly, `O(log n)` in the worst
case. Without the directory, a scan from the sample would cross the whole gap. The enumerator needs
no select at all: it walks the high vector's set bits in order with `TrailingZeroCount`.

Space is therefore:

- `n · L` bits of low parts;
- under `3n + 1` bits of high parts;
- one `long` per 128 ones and per 128 zeros;
- one `int` per 256 bits of high parts.

On a large sequence that totals about `L + 4` bits a value; a small one also pays each array's
round-up to a whole word or entry. `MemoryUsageInBytes` reports the payload figure. It
excludes the CLR's per-array header and the instance's own fields, the same accounting
`RankSelectBitVector.IndexSizeInBytes` uses.

### Constructor

```csharp
public EliasFanoSequence(ReadOnlySpan<long> values)
```

Encodes `values`, which must be **non-negative** and in **non-decreasing** order; repeats are
allowed. The values are copied into the encoding, so the caller's buffer may be reused or freed.
A `long[]` converts implicitly, and a `List<long>` reaches the constructor through
`CollectionsMarshal.AsSpan` without a copy. There is deliberately **no
`IEnumerable<long>` overload**, for two reasons:

- the encoding needs the count and the largest value before it writes anything;
- a `long[]` argument would convert to both overloads.

The constructor throws in two cases:

- `ArgumentOutOfRangeException` (`values`) when the first value is negative;
- `ArgumentException` (`values`) naming the index when a value is smaller than the one before it.

Building is `O(n)` in three passes. The first validates the order and the sign of every value.
That has to finish before anything is written, because the split point is chosen from the last
value. The second writes both bit vectors. The third runs over the high vector to fill the rank
directory and take the samples. The only allocations are the five arrays
the instance keeps.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of values. |
| `int LowBitCount { get; }` | `L = floor(log2(max / Count))`, the low bits stored verbatim per value. `0` for an empty sequence or one whose largest value is below its count. |
| `long MemoryUsageInBytes { get; }` | The encoding's payload: low-part words, high-part words, both select samples and the rank directory. Compare against `Count * sizeof(long)`. A `long`, as `CompressedIntSet.MemoryUsageInBytes` is. |
| `long this[int index] { get; }` | The value at a position: one select and one low-bit read, `O(1)` on typical data and `O(log n)` in the worst case. `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `int CountLessThan(long value)` | How many values are strictly less than `value`, which is also the position of the first value at or above it (the `lower_bound`). Any `long` is accepted: a negative bound yields `0`, and a bound above every value yields `Count`. |
| `bool TryGetLowerBound(long value, out long bound)` | The smallest value at or above `value` (the successor), named after [`BTreeSet.TryGetLowerBound`](#btreesett-tcomparer). Returns `false` with `bound = 0` when every value is smaller. |
| `bool Contains(long value)` | Whether any element equals `value`. |
| `int IndexOf(long value)` | The position of the **first** occurrence of `value`, or `-1`. |
| `Enumerator GetEnumerator()` | Decodes the values in order with no select, `O(1)` amortized a value and `O(n)` for the pass, allocation-free. After the last value, `MoveNext` keeps returning `false` and `Current` is `0`. |

The type holds no mutable state after construction, so instances are safe to share across
threads.

### Caveats

- **Build-once**, as with [`RankSelectBitVector`](#rankselectbitvector) and
  [`WaveletTree`](#wavelettree).
- **Non-negative `long` values only.** A sequence that can go negative (a signed delta series,
  say) must be shifted by its minimum first.
- **No positional search window.** `CountLessThan(b) − CountLessThan(a)` counts the values in
  `[a, b)`, but there is no range enumerator. Enumerate from `CountLessThan(a)` with the
  indexer, or walk the whole sequence.

### Usage example

```csharp
using Celerity.Collections;

// The byte offset at which each record of a large append-only log starts, collected while the
// log was written and encoded once it was sealed.
long[] recordOffsets = LoadOffsets();
var offsets = new EliasFanoSequence(recordOffsets);

Console.WriteLine($"{offsets.Count:N0} offsets in {offsets.MemoryUsageInBytes:N0} bytes " +
                  $"(a long[] would take {offsets.Count * sizeof(long):N0})");

// Where does record 123,456 start, and how long is it?
long start = offsets[123_456];
long length = offsets[123_457] - start;

// Which record holds byte 7,000,000,000? The last one starting at or before it.
int record = offsets.CountLessThan(7_000_000_001) - 1;

// How many records start inside the first gigabyte?
int inFirstGiB = offsets.CountLessThan(1L << 30);
```

## CompressedTimeSeries

```csharp
public sealed class CompressedTimeSeries : IReadOnlyCollection<TimeSeriesPoint>
public readonly struct TimeSeriesPoint   // (long Timestamp, double Value)
```

An **append-only**, compressed series of `(timestamp, value)` samples: a gauge or counter sampled
every few seconds, a sensor feed, per-request latencies. Points go in with `Append(timestamp, value)`
in non-decreasing timestamp order and come back out bit for bit, in order, through the enumerator or
a time-range query (`GetRange(from, to)`). On metric-shaped data a point costs **5 to 20 bits**
instead of the 128 a `List<(long, double)>` spends.

### The gap it fills

.NET has no compressed numeric sequence of any kind. Samples held in memory sit in a
`List<(long, double)>`, a `List` of a struct, or two parallel arrays, at **16 bytes a point however
regular the timestamps and however slowly the value moves**. Nothing else in this library covers the
shape:

- [`EliasFanoSequence`](#eliasfanosequence) compresses monotone `long`s, but it is build-once (no
  append) and has no value channel.
- [`BitPackedArray`](#bitpackedarray) sizes every value to the widest one and has no notion of a
  `double`.
- [`CompressedIntSet`](#compressedintset) and [`CompressedLongSet`](#compressedlongset) are sets: no
  duplicates and no payload.

Prometheus's TSDB and InfluxDB both compress float samples with the scheme this type builds on,
Facebook's Gorilla encoding (Pelkonen et al., VLDB 2015).

### When *not* to use this — read first

- **Every read is a decode.** Walking the series costs several times what walking a `List<T>` does,
  and there is **no random access by position**: `GetRange` finds a time window through the block
  index, but the `i`-th point is reached only by decoding up to it. If the samples are read far more
  than they are kept, or read by index, keep the list.
- **The win depends on the data.** Regular timestamps, repeated values, integers and short decimals
  compress well. A value that jumps to an unrelated number every sample (random noise, a hash) costs
  about as much as the raw eight bytes, slightly more with the header. `BitsPerPoint` reports what a
  given series achieved.
- **Append-only.** There is no insert, remove or in-place update, and timestamps must not go
  backwards. `Clear` empties it.

### Measured

Compression on 100,000 points with millisecond timestamps at a 1,000 ms interval (one sample in ten
jittered by up to 5 ms), after `TrimExcess`. `List` is 16 bytes a point.

| Value shape | Bits a point | vs the `List` |
| --- | --- | --- |
| A tenths gauge that moves on 10% of samples | 4.8 | **26.9× smaller** |
| An integer gauge that moves on half the samples | 7.5 | **17.1× smaller** |
| A tenths gauge that moves on half the samples (the benchmark's data) | 9.1 | **14.1× smaller** |
| A two-decimal price that moves by a cent on two samples in three | 9.7 | **13.2× smaller** |
| A counter that grows by 0–50 every sample | 17.2 | **7.5× smaller** |
| A two-decimal sine that changes every sample | 18.0 | **7.1× smaller** |
| Uniformly random doubles | 61.3 | 2.1× smaller (timestamps only) |

The benchmark's row is one draw of its generator (seed 42). Thirty other draws land between 8.8 and
9.1 bits a point, 14.1× to 14.5× smaller.

Timing, BenchmarkDotNet default job, .NET 10, Apple Silicon (M4), `CompressedTimeSeriesBenchmark`. The
data is the tenths gauge that moves on half the samples. The baseline is a
`List<TimeSeriesPoint>`: `List.Add` for `Append` (neither side pre-sized), a `foreach` for
`Enumerate`, a binary search plus a walk for `Range`, sixteen windows each holding 1% of the
points, and a full scan with the window as a filter for `RangeScan`, over the same windows.

| Arm | `ItemCount` | `List<TimeSeriesPoint>` | `CompressedTimeSeries` | Ratio |
| --- | --- | --- | --- | --- |
| `Append` | 100,000 | 396.3 µs | 760.4 µs | 1.92× *slower* |
| `Enumerate` | 100,000 | 65.2 µs | 873.1 µs | 13.4× *slower* |
| `Range` | 100,000 | 9.28 µs | 146.9 µs | 15.8× *slower* |
| `RangeScan` | 100,000 | 428.3 µs | 147.0 µs | **2.91× faster** |
| `Append` | 1,024 | 2.16 µs | 6.04 µs | 2.80× *slower* |
| `Enumerate` | 1,024 | 620.2 ns | 7.19 µs | 11.6× *slower* |
| `Range` | 1,024 | 169.0 ns | 10.02 µs | 59.3× *slower* |
| `RangeScan` | 1,024 | 4.64 µs | 10.03 µs | 2.16× *slower* |

The `Range` and `RangeScan` rows come from a second run on the same machine. Each invocation takes
the next sixteen of 512 windows drawn at setup. A window decodes from the start of its block, so at
100,000 points the pool decodes every block of the series about six times before the windows
repeat: the branch predictor sees the whole series' decode, as in `Enumerate`, rather than the
roughly 20,000 points one replayed set of sixteen decodes. That replay let it learn the series'
decode branches and made the series about a fifth faster. At 1,024 points every window decodes
from one of the series' two blocks, so the decode repeats whatever the windows.

A sequential pass decodes about 8.7 ns a point against the list's 0.65. Roughly a third of that is
the decimal restore (a multiply, a round and a divide per changed value); the rest is the bit-level
decode, whose branches follow the data, so a series whose values change at random mispredicts on
about half its points.

**Footprint is the number the type exists for, and the timing table does not show it.**
`[MemoryDiagnoser]` reports bytes allocated during a run, not bytes a structure retains. On the
benchmark's 100,000 points the series retains **113,264 bytes after `TrimExcess`, against the list's
1,600,000: 14.1× smaller**, or 9.1 bits a point against 128. Untrimmed, with the doubling arrays'
spare capacity, it holds 135,168 bytes against the untrimmed list's 2,097,152 (15.5×). `Append`'s
allocation column shows the growth garbage of each: 271,041 B against 4,195,293 B.

**`Range` is where the block index matters, and where it shows its limit.** The series
binary-searches its block index and decodes from the last block that starts before the window, so a
narrow window costs up to `PointsPerBlock` (512) decoded points before it, plus the first point after
it, which ends the scan. The list's binary search lands on the window directly. A smaller
`PointsPerBlock` narrows the gap at the price of more blocks, each with 192 bits of header and index
and a restart of the interval and the value window: this data takes 9.9 bits a point in 128-point
blocks against 9.1 at 512. Against a full scan of the list, the `RangeScan` rows, the index is what
wins at 100,000 points: the scan compares every point for each window, while the series starts
decoding near it. At 1,024 points scanning the whole list costs less than decoding from the start of
a block.

The kill criteria filed with [#686](https://github.com/marius-bughiu/Celerity/issues/686) were:

- retained memory at least **5×** smaller than `List<(long, double)>` on a slowly varying gauge at
  100,000 points: **14.1×**, cleared. Plain Gorilla reached only **4.4×** on this tenths data, because
  the binary noise of each decimal costs ~50 bits a changed value; decimal erasure is what cleared it;
- `Append` within **4×** of `List.Add`: **1.92×** at 100,000 points and **2.80×** at 1,024, cleared;
- a 1% `GetRange` faster than a full `List` scan with a filter at 100,000 points: **2.91×
  faster**, cleared. The `RangeScan` arm measures that shape over the same windows: the list,
  compared point by point and summing only the points inside each window, took 428.3 µs against
  the series' 147.0 µs. At 1,024 points the scan wins, by 2.16×. Against the stronger baseline, a
  binary search over the list (the `Range` arm), the series is **15.8× slower**.

The issue made only the footprint criterion a ship blocker, because footprint is the type's case.

These are local figures. The CI series on the dashboard is the contract.

### How it works

Points are grouped into blocks of `PointsPerBlock` (512 by default). A block opens with its first
value stored raw; the series keeps its first timestamp and its bit offset in a block index, two
`long`s a block. Every other point is written as a timestamp code followed by a value code, most
significant bit first, into one growable `ulong[]` bit stream. Each block restarts the interval and
the value window, so it decodes on its own; that restart, as well as the header and index, is what a
block costs. Larger blocks pay for themselves only up to about a thousand points: a value window is
kept while it wastes fewer bits than a new one would cost (below), so over a long block it can settle
a few bits wider than most values need, and only a new block resets it. One draw of the benchmark's
generator takes 9.7 bits a point in 16,384-point blocks against 8.9 at 512.

**Timestamps** are stored as the *delta of the delta*: the change in the interval since the previous
sample. A perfectly regular interval is `0`, written as a single bit; otherwise a prefix picks a
bucket of 7, 9, 12, 32 or 64 payload bits (`10`, `110`, `1110`, `11110`, `11111`). Two's-complement
arithmetic carries it through intervals wider than `long.MaxValue`, so any non-decreasing sequence of
`long`s round-trips.

**Values** are XORed with the previous stored value. An unchanged value is one bit. A changed one
pays a bit to say so and a bit for its storage mode (below), then stores only the run of bits that
differ, as Gorilla does: reusing the previous run's position costs one more bit of header, describing
a new run costs twelve, eleven more. A run is reused only while the new bits fit inside it and it
wastes fewer bits around them than those eleven, the check Facebook's Beringei makes. Without it,
one wide run, opened against a value with binary noise in every bit, would cost every value after it
until the block ends.

**Decimal erasure.** A decimal like `50.3` is not exact in binary (it is
`50.29999999999999715…`), so the low mantissa bits of consecutive decimals differ almost at random,
and plain XOR compression pays for that noise on every changed sample. Following Elf (Li et al.,
ICDE 2023), each value is checked for the smallest number of decimal places `d` at which it rounds
back to itself, and the mantissa bits worth less than a quarter of one unit in the `d`-th place are
cleared before the XOR. The decoder restores the value as `Math.Round(stored * 10^d) / 10^d`. An
erasure is kept only if that restore reproduces every bit of the original, so a value the arithmetic
cannot round-trip is stored as is and **nothing is ever lost**: `NaN` payloads, `-0.0`, infinities and
subnormals come back exactly. A `NaN` is always stored as is, never through the restore, whose
arithmetic need not hand a `NaN`'s payload back on every platform (WebAssembly allows it to change).
The decimal mode is sticky: a series of tenths stays in "one decimal place" and pays one bit for it;
switching costs six. A block's first value is stored raw, but its erased form, in its mode, starts
the block's XOR chain, so the block's first change does not pay for the raw value's noise.

### Constructors

```csharp
public CompressedTimeSeries()
public CompressedTimeSeries(int pointsPerBlock)
```

The parameterless form uses `DefaultPointsPerBlock` (512). `pointsPerBlock` below 1 throws
`ArgumentOutOfRangeException`. Neither allocates; the arrays grow on the first append.

### Methods and properties

| Member | Description |
| --- | --- |
| `void Append(long timestamp, double value)` | Appends a sample, amortized `O(1)`. `timestamp` must be at least the last one appended (equal is allowed), or `ArgumentOutOfRangeException` is thrown and nothing changes. A point the bit stream cannot reserve room for without passing `Array.MaxLength` words, about 16 GiB of encoded points, throws `InvalidOperationException`, and one past `int.MaxValue` points throws `OverflowException`, again with nothing changed. |
| `int Count { get; }` | The number of points. |
| `int PointsPerBlock { get; }` | How many points share a block. |
| `double BitsPerPoint { get; }` | The average encoded size of a point: bit stream plus block index, without spare capacity. Compare against 128. `0` when empty. |
| `long MemoryUsageInBytes { get; }` | The payload of the arrays held, spare capacity included, excluding CLR array headers, the same accounting `EliasFanoSequence.MemoryUsageInBytes` uses. |
| `bool TryGetFirst(out TimeSeriesPoint point)` / `TryGetLast(...)` | The first or last point in `O(1)`, without decoding. `false` when empty. |
| `RangeEnumerable GetRange(long fromInclusive, long toInclusive)` | The points with `fromInclusive <= Timestamp <= toInclusive`, in order, allocation-free: `O(log b + k + PointsPerBlock)` for `b` blocks and `k` points returned. An inverted range yields nothing. The block search runs when enumeration starts, so a range taken before further appends sees them. |
| `Enumerator GetEnumerator()` | Decodes every point in order, allocation-free. |
| `void Clear()` | Removes every point and keeps the arrays. The next append may use any timestamp. A clear of an empty series changes nothing and leaves enumerators valid. |
| `void TrimExcess()` | Shrinks the arrays to what the points use, plus one zero word the decoder reads past the last bit. Does not invalidate enumerators. |

`TimeSeriesPoint` is a `readonly struct` with `Timestamp`, `Value`, a constructor, `Deconstruct` and
`ToString`. Enumerators fail fast: an `Append`, or a `Clear` that removes points, makes the next
`MoveNext` or `Reset` throw `InvalidOperationException`. The type is not thread-safe.

### Usage example

```csharp
using Celerity.Collections;

// An hour of a per-second CPU gauge at 0.1% resolution, with millisecond timestamps.
var cpu = new CompressedTimeSeries();
for (int i = 0; i < 3_600; i++)
    cpu.Append(start + i * 1_000L, ReadCpuPercent());

cpu.TrimExcess();
Console.WriteLine($"{cpu.Count} points in {cpu.MemoryUsageInBytes:N0} bytes " +
                  $"({cpu.BitsPerPoint:F1} bits a point; a List would take {cpu.Count * 16:N0})");

// The last five minutes, decoded from the block that holds them rather than from the front.
double sum = 0;
int samples = 0;
foreach ((long timestamp, double percent) in cpu.GetRange(start + 3_300_000, long.MaxValue))
{
    sum += percent;
    samples++;
}

Console.WriteLine($"5-minute average over {samples} samples: {sum / samples:F1}%");   // 300 samples

cpu.TryGetLast(out TimeSeriesPoint latest);   // O(1), nothing decoded
```

## FrozenSortedSet&lt;T&gt;

```csharp
public sealed class FrozenSortedSet<T> : IReadOnlyList<T>, IReadOnlySet<T>
    where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
```

An **immutable** sorted set of integer keys, laid out so that membership, rank and successor
queries are several times faster than a binary search over the same sorted array. Use it for a
key set that is read far more often than it changes: an allow or deny list of IDs, the
boundaries of a range partition, a sorted dimension table, a timestamp index.

- **`Contains` / `IndexOf`**: exact lookups.
- **`CountLessThan(x)`**: the rank of `x`, which is also the position of the first key at or
  above it (`lower_bound`).
- **`TryGetLowerBound` / `TryGetUpperBound`**: the successor at or above `x`, or strictly above
  it. These are named after [`BTreeSet`](#btreesett-tcomparer).
- **`SliceRange(from, toExclusive)`**: the keys in `[from, toExclusive)` as a `ReadOnlySpan<T>`
  over the set's own storage. The span's `Length` is the count in the range.
- **`this[i]`, `AsSpan()`, `Min`, `Max`**: positional reads straight from the sorted keys.

### The gap it fills

The BCL's frozen collections are **unordered**. `FrozenSet<T>` answers membership, but it cannot
answer "the first key at or above `x`", "how many keys are below `x`" or "the keys in `[a, b)`".
`SortedSet<T>` and [`BTreeSet`](#btreesett-tcomparer) answer all three, but they are built to be
mutated and pay for that on every read.

The honest baseline for a key set that has stopped changing is therefore a sorted `T[]` searched
with `MemoryExtensions.BinarySearch`. A binary search is bound by **latency, not work**. It makes
`log2(n)` loads, each depending on the one before it and each a likely cache miss once the array
outgrows L1, and it takes a branch at every step that mispredicts about half the time.

### When *not* to use this — read first

- **The set must be final.** Construction sorts, deduplicates and lays out the keys, and there is
  no mutating member. A changed set means a new build, which costs a sort (see the `Build` row
  below). For a key set that keeps changing, use [`BTreeSet`](#btreesett-tcomparer).
  For an immutable set that you keep editing and republishing, use
  [`PersistentSortedSet`](#persistentsortedsett-tcomparer).
- **Integers only.** The key type must be an unmanaged `IBinaryInteger<T>` with a `MaxValue`, so
  the type's own order is the only order and no comparer can be supplied. For strings or custom
  orders, use a `BTreeSet<T, TComparer>`.
- **Membership alone is a hash set's job.** If you never ask an ordered question, a hash set
  answers `Contains` in about one probe. An [`IntSet`](#intset) or a `FrozenSet<int>` is the
  better fit there.
- **A value per key** belongs in [`FrozenSortedMap<TKey, TValue>`](#frozensortedmaptkey-tvalue), the
  same tree with a parallel value array. Do not keep a value array in step with this set by hand:
  the set drops a repeated key, and every later value then lands one position off its key.

### Measured

BenchmarkDotNet default job, .NET 10, Apple M4, `FrozenSortedSetBenchmark`. There are 1,000,
100,000 and 1,000,000 random distinct `int` keys spread over the whole range. The baseline is the
same keys as a sorted `int[]`, searched with `MemoryExtensions.BinarySearch` (span overload, no
comparer call). Each invocation runs 2^18 probes; the figures below are per lookup. `Contains`
probes are half keys and half non-keys, shuffled together. `LowerBound` probes are uniform random
`int`s.

| Op | Keys | `int[]` + `BinarySearch` | `FrozenSortedSet` | Speedup |
| --- | --- | --- | --- | --- |
| `Contains` (hits counted branch-free) | 1,000 | 33.6 ns | 3.1 ns | **10.9×** |
| `Contains` (hits counted branch-free) | 100,000 | 64.9 ns | 6.9 ns | **9.5×** |
| `Contains` (hits counted branch-free) | 1,000,000 | 89.5 ns | 8.4 ns | **10.7×** |
| `ContainsBranching` (`if (set.Contains(x))`) | 1,000 | 33.8 ns | 17.2 ns | **1.96×** |
| `ContainsBranching` (`if (set.Contains(x))`) | 100,000 | 64.6 ns | 26.5 ns | **2.44×** |
| `ContainsBranching` (`if (set.Contains(x))`) | 1,000,000 | 90.2 ns | 28.2 ns | **3.20×** |
| `LowerBound` (`CountLessThan`) | 1,000 | 33.8 ns | 2.7 ns | **12.5×** |
| `LowerBound` (`CountLessThan`) | 100,000 | 67.5 ns | 6.3 ns | **10.7×** |
| `LowerBound` (`CountLessThan`) | 1,000,000 | 92.4 ns | 7.8 ns | **11.9×** |
| `Build` (from unsorted; baseline is copy + `Array.Sort`) | 1,000 | 6.28 µs | 6.96 µs | 1.11× *slower* |
| `Build` | 1,000,000 | 45.1 ms | 45.8 ms | 1.01× *slower* |

**The two `Contains` rows are the same lookups consumed two ways, and the gap between them is
the honest range.** The search itself has no branch, so a batch of independent lookups lets the
CPU overlap several searches at once. That is the 10× row. When each answer feeds an `if` that
mispredicts (a shuffled half-hit stream is the worst case), every mispredict throws the
overlapped work away. What remains is one search's latency, about 20–25 cycles a level, and
the win narrows to 2–3×. A binary search is limited by latency either way, so it barely notices.
A stream whose answers mostly agree (almost all hits, or almost all misses) predicts well and
lands near the branch-free row.

**The probe batch is 2^18 long on purpose.** With the usual 1,000 probes replayed millions of
times, the M4's branch predictor memorized the binary search's own branch paths. The array then
ran 3.4× faster than on fresh input, and the `ContainsBranching` row turned into a loss for the
tree, which no real query stream would reproduce.

The pre-registered kill criterion (issue #604) was `Contains` at least **2×** the span binary
search at 1k, 100k and 1M keys. It is **cleared** at 10.9× / 9.5× / 10.7×. The latency-bound
`ContainsBranching` shape just misses 2× at 1,000 keys (1.96×), and that figure is published,
not rounded up. The build costs about the sort it contains. **Retained memory** is the leaves
plus about 1/17 of them for the internal levels: 1.063× the sorted `int[]` at a million keys.

These are local figures. The CI series on the dashboard is the contract.

### How it works, and what it costs

This is the static B+ tree that Algorithmica calls the *S+ tree*.

- **Leaves.** The sorted, distinct keys are cut into nodes of `B = 64 / sizeof(T)` keys, one
  64-byte cache line each: 16 for `int`, 8 for `long`, 64 for `byte`. The last node is padded
  with `T.MaxValue`. The leaves stay in order in one array, which is what `AsSpan()`, the indexer
  and the enumerator read.
- **Internal levels.** Each internal node holds `B` separator keys for `B + 1` children.
  Separator `i` is the smallest key under child `i + 1`. Node `k`'s children are the
  consecutive nodes `k · (B + 1) + 0 … B` of the level below, so every subtree covers a
  contiguous run of leaves and the tree needs no pointers.
- **A search** reads one node per level and counts the keys in it that are strictly below the
  probe. That takes four `Vector128` compares and one horizontal add, with no branch. The count
  is the child to descend into, and at the leaf it is the answer's position. When the probe is
  above everything in the chosen subtree, the count runs off the end of the leaf onto the
  first key of the next one, which is exactly the right answer because the leaves are
  contiguous.
- **Padding is never counted**, because no key is strictly below itself. That is why
  `T.MaxValue` can pad the nodes and still be a valid key.

The depth is `ceil(log_(B+1)(n / B)) + 1` node reads: 3 for a thousand `int` keys, 5 for a
million and 6 for ten million. A binary search over the same keys takes 10, 20 and 24 dependent
steps. `Depth` reports the figure for an instance.

Key types without hardware `Vector128<T>` support (`char`, `Int128`, `UInt128`) use the same
layout and scan each node with a scalar loop. That path is correct but is not the one the
measurements above describe.

**Space.** The internal levels add about one key in `B + 1`: 6% for `int` and 11% for `long`.
On top of that comes padding: every level, leaves included, rounds up to whole nodes, so each can
carry up to one node of unused keys. That matters only for small sets: 273 `int` keys take 1,352
bytes against the array's 1,092. `MemoryUsageInBytes` reports the payload,
which is the leaves, the internal levels and the level index. It excludes the CLR's per-array
headers, the same accounting `EliasFanoSequence` uses.

### Constructor

```csharp
public FrozenSortedSet(IEnumerable<T> source)
```

Builds the set from `source`, which may be in **any order** and may **repeat** keys. Repeats are
dropped. A counted source (any `ICollection<T>`, including an array) is copied straight into the
leaf array, so it costs one allocation for the keys. Any other sequence is materialized first.
The build is one sort, `O(n log n)`, then a pass to deduplicate and a pass over the internal
levels, which hold about `n / B` keys. A source with many repeats may be copied once more into a
smaller leaf array.

There is deliberately no `ReadOnlySpan<T>` overload. Under C# 13 and earlier an array argument
would be ambiguous between the two.

The constructor throws in two cases:

- `ArgumentNullException` when `source` is `null`;
- `ArgumentException` (`source`) when `source` holds more keys than one padded array can hold,
  a little under `Array.MaxLength`. A counted source is checked before anything is allocated.

### Methods and properties

| Member | Description |
| --- | --- |
| `static int NodeSize { get; }` | Keys per node, `64 / sizeof(T)`: one cache line. Internal nodes have `NodeSize + 1` children. |
| `int Count { get; }` | The number of distinct keys. |
| `int Depth { get; }` | Nodes read per search, root to leaf: `1` while every key fits in one node. |
| `long MemoryUsageInBytes { get; }` | The payload: padded leaves, internal levels and level index. Compare against `Count * sizeof(T)`. |
| `T Min { get; }` / `T Max { get; }` | The smallest and largest key. `InvalidOperationException` when the set is empty. |
| `T this[int index] { get; }` | The `index`-th smallest key, one array read. `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `ReadOnlySpan<T> AsSpan()` | The keys, ascending and distinct, without copying. They are ready for [`SortedSpan`](utilities.md#sortedspan-sorted-span-set-algebra)'s set algebra. |
| `bool Contains(T item)` | Whether the key is present: `Depth` node reads and one compare. |
| `int IndexOf(T item)` | The key's position in ascending order, or `-1`. |
| `int CountLessThan(T value)` | How many keys are strictly below `value`, which is also the position of the first key at or above it. Any value is accepted, and the result is in `[0, Count]`. |
| `bool TryGetLowerBound(T value, out T bound)` | The smallest key `>= value`. Returns `false` with `bound = default` when every key is smaller. |
| `bool TryGetUpperBound(T value, out T bound)` | The smallest key `> value`. Returns `false` when none is larger, including for `value == T.MaxValue`. |
| `ReadOnlySpan<T> SliceRange(T fromInclusive, T toExclusive)` | The keys in `[fromInclusive, toExclusive)`, as a span over the set's storage. Two searches, no copy. `ArgumentException` when `toExclusive < fromInclusive`. A range ending at `T.MaxValue` inclusive is `AsSpan()[CountLessThan(from)..]`. |
| `Enumerator GetEnumerator()` | Ascending, allocation-free. After the last key, `MoveNext` keeps returning `false` and `Current` is `default`. |
| `SetEquals`, `IsSubsetOf`, `IsProperSubsetOf`, `IsSupersetOf`, `IsProperSupersetOf`, `Overlaps` | The `IReadOnlySet<T>` algebra. `IsSupersetOf` and `Overlaps` stream `other` against `Contains` and may stop early. The other four use another `FrozenSortedSet<T>` as it stands, and copy, sort and deduplicate any other `other` once. All four then count the common keys with one merge. `ArgumentNullException` for a `null` `other`. |

The type holds no mutable state after construction, so instances are safe to share across
threads.

### Usage example

```csharp
using Celerity.Collections;

// Range partitioning: shard i owns the keys from shardStarts[i] up to the next start.
var shardStarts = new FrozenSortedSet<long>(new long[] { 0, 1_000_000, 5_000_000, 20_000_000 });

// The last start at or below key. key + 1 would wrap at long.MaxValue, where every start qualifies.
int ShardOf(long key) => key == long.MaxValue ? shardStarts.Count - 1 : shardStarts.CountLessThan(key + 1) - 1;
Console.WriteLine(ShardOf(4_999_999));   // 1
Console.WriteLine(ShardOf(5_000_000));   // 2

// An allow-list of account ids, checked on every request.
var allowed = new FrozenSortedSet<int>(LoadAllowedIds());
bool ok = allowed.Contains(accountId);

// Every allowed id in [10_000, 20_000), without copying.
ReadOnlySpan<int> band = allowed.SliceRange(10_000, 20_000);
Console.WriteLine($"{band.Length} allowed ids in the band; the first is {(band.IsEmpty ? 0 : band[0])}");

// The next allowed id after this one.
if (allowed.TryGetUpperBound(accountId, out int next))
    Console.WriteLine($"next allowed id: {next}");
```

## FrozenSortedMap&lt;TKey, TValue&gt;

```csharp
public sealed class FrozenSortedMap<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    where TKey : unmanaged, IBinaryInteger<TKey>, IMinMaxValue<TKey>
```

An **immutable** sorted map from integer keys to values: the map sibling of
[`FrozenSortedSet<T>`](#frozensortedsett). The keys sit in that type's static B+ tree and the
values in a parallel array, so the position a search finds indexes the value directly. Use it for
a key-to-value table that is read far more often than it changes and that is queried by **where a
key falls**, not only by exact key:

- range partitions to their shard ("which shard owns key *k*"),
- effective dates or versions to a price, a config or a schema ("the value as of *t*"),
- IP or account-number ranges to their owner,
- a sorted dimension table.

The members:

- **`TryGetFloor(key, out entry)`**: the entry with the largest key `<= key`. This is the "as of" and
  "which range owns *k*" query. `TryGetPredecessor` is the strict form (`< key`).
- **`TryGetLowerBound` / `TryGetUpperBound`**: the entry with the smallest key `>= key`, or `> key`.
- **`GetIndexRange(from, toExclusive)`**: the positions of the entries in `[from, toExclusive)` as a
  `Range`. It slices both `Keys.AsSpan()` and `Values`, with two searches and no copy.
- **`this[key]`, `TryGetValue`, `ContainsKey`**: exact lookups, through `IReadOnlyDictionary<TKey, TValue>`.
- **`CountLessThan`, `IndexOfKey`, `GetKeyAtIndex`, `GetValueAtIndex`, `Min`, `Max`**: rank and
  positional reads. `IndexOfKey`, `GetKeyAtIndex` and `GetValueAtIndex` are `SortedList<TKey, TValue>`'s names.
- **`Keys`**: the map's own `FrozenSortedSet<TKey>`. Its rank, successor, `SliceRange` and set algebra
  apply to the keys without a copy. **`Values`** is a `ReadOnlySpan<TValue>` in key order.

### The gap it fills

The BCL has no ordered frozen map. `FrozenDictionary<TKey, TValue>` is unordered, so "the entry at
or below *x*" on it is a full scan. `SortedList<TKey, TValue>` keeps the keys sorted but has no
floor or ceiling member, `SortedDictionary<,>` has neither, and
[`BTreeDictionary`](#btreedictionarytkey-tvalue-tcomparer) has the ceiling (`TryGetLowerBound`) but no floor.
The usual hand-roll is a sorted `TKey[]` and
a parallel `TValue[]`, sorted together with `Array.Sort(keys, values)` and searched with
`MemoryExtensions.BinarySearch`. That search is latency-bound in exactly the way
[`FrozenSortedSet`](#frozensortedsett) describes.

Before this type, the fast path was a `FrozenSortedSet<TKey>` plus a value array that the caller
kept in step by hand. The set silently drops a repeated key, so a duplicate in the source pushed
every later value off its key by one. The map sorts the values with their keys and **rejects** a
duplicate key, as `Dictionary` and `SortedList` do.

### When *not* to use this — read first

- **Exact lookups alone are a hash map's job.** On a shuffled half-hit stream,
  `FrozenDictionary<int, int>` answers an exact key **2.3–3.6× faster** than this map (table
  below). Reach for this type when you ask ordered questions; if every query is an exact key, use
  `FrozenDictionary<TKey, TValue>`, or an [`IntDictionary`](#intdictionarytvalue) /
  [`LongDictionary`](#longdictionarytvalue) if the table must change.
- **The map must be final.** There is no mutating member, and a changed map means a new build. For
  ranges that keep changing (a shard map, effective-dated configuration edited in place), use
  [`RangeMap`](#rangemaptkey-tvalue-tcomparer). For an immutable map that you keep editing and
  republishing, use [`PersistentSortedMap`](#persistentsortedmaptkey-tvalue-tcomparer), which has
  `TryGetFloor` and `TryGetPredecessor` too. `BTreeDictionary` changes in place but has no floor.
- **Integer keys only**, as for `FrozenSortedSet`. There is no comparer.

### Measured

BenchmarkDotNet default job, .NET 10, Apple M4, `FrozenSortedMapBenchmark`. There are 1,000,
100,000 and 1,000,000 random distinct `int` keys spread over the whole range, each mapped to an
`int`. Each invocation runs 2^18 probes, and the figures are per lookup. `Floor` probes are uniform
random `int`s. `TryGetValue` probes are half keys and half non-keys, shuffled together.

| Op | Keys | Baseline | Baseline | `FrozenSortedMap` | Ratio |
| --- | --- | --- | --- | --- | --- |
| `Floor` (`TryGetFloor`) | 1,000 | sorted `int[]` + `BinarySearch` | 32.6 ns | 3.6 ns | **8.97×** faster |
| `Floor` | 100,000 | sorted `int[]` + `BinarySearch` | 72.4 ns | 8.1 ns | **9.00×** faster |
| `Floor` | 1,000,000 | sorted `int[]` + `BinarySearch` | 96.8 ns | 10.3 ns | **9.39×** faster |
| `TryGetValue` | 1,000 | `FrozenDictionary<int, int>` | 6.2 ns | 14.3 ns | 2.31× *slower* |
| `TryGetValue` | 100,000 | `FrozenDictionary<int, int>` | 7.9 ns | 28.2 ns | 3.59× *slower* |
| `TryGetValue` | 1,000,000 | `FrozenDictionary<int, int>` | 11.3 ns | 29.7 ns | 2.64× *slower* |
| `Build` (from unsorted pairs; baseline is split + `Array.Sort(keys, values)`) | 1,000 | | 7.07 µs | 7.78 µs | 1.10× *slower* |
| `Build` | 1,000,000 | | 47.2 ms | 48.0 ms | 1.02× *slower* |

The pre-registered kill criterion (issue #614) was `TryGetFloor` at least **3×** faster than the
sorted-array hand-roll at 100,000 and 1,000,000 keys. It is **cleared** at 9.00× and 9.39×.

**Why `TryGetValue` is slower than the set's `Contains`.** `TryGetValue` must branch on whether
the key was found before it reads the value. On a shuffled half-hit stream, that branch
mispredicts about half the time, which is the latency-bound case that
[`FrozenSortedSet`'s `ContainsBranching` row](#frozensortedsett) measures (17–28 ns). `Floor`
does not pay this, because almost every probe has a floor and the branch predicts well. The build
costs about the sort it contains. It allocates about twice the hand-roll's bytes,
because the source is copied once as pairs before it is split. The **retained** memory is the two
arrays plus the key tree's internal levels, about 6% of the keys for `int`.

These are local figures. The CI series on the dashboard is the contract.

### Constructor

```csharp
public FrozenSortedMap(IEnumerable<KeyValuePair<TKey, TValue>> source)
```

Builds the map from `source`, which may be in **any order**. The entries are copied, so the
caller's collection may be reused. Any `ICollection<T>` (a `Dictionary`, an array, a `List`) is
sized from its `Count`, and any other sequence is materialized first. The build is one sort of the
keys with their values alongside, `O(n log n)`, then one pass to reject duplicates and one over the
key tree's internal levels.

The constructor throws in three cases:

- `ArgumentNullException` when `source` is `null`;
- `ArgumentException` (`source`) when two entries share a key. The message names the key.
- `ArgumentException` (`source`) when `source` holds more entries than one padded key array can
  hold, a little under `Array.MaxLength`. A counted source is checked before anything is allocated.

### Methods and properties

| Member | Description |
| --- | --- |
| `int Count { get; }` | The number of entries. |
| `FrozenSortedSet<TKey> Keys { get; }` | The keys, as the map's own `FrozenSortedSet<TKey>` (the same instance on every read). `Keys[i]` maps to `Values[i]`. `Keys.Depth` and `Keys.MemoryUsageInBytes` describe the search tree. |
| `ReadOnlySpan<TValue> Values { get; }` | The values in ascending key order, without copying. Through `IReadOnlyDictionary`, `Values` is a read-only wrapper, so it cannot be cast back to the backing array. |
| `KeyValuePair<TKey, TValue> Min { get; }` / `Max { get; }` | The entries with the smallest and largest key. `InvalidOperationException` when the map is empty. |
| `TValue this[TKey key] { get; }` | The mapped value. `KeyNotFoundException` when the key is absent. |
| `bool TryGetValue(TKey key, out TValue value)` | The mapped value, or `default` and `false`. |
| `bool ContainsKey(TKey key)` | Whether the key is present. |
| `bool ContainsValue(TValue value)` | Whether any key maps to `value` under `EqualityComparer<TValue>.Default`. This is a linear scan, `O(n)`, as on `Dictionary`. |
| `int IndexOfKey(TKey key)` | The key's position in ascending order, or `-1`. |
| `TKey GetKeyAtIndex(int index)` / `TValue GetValueAtIndex(int index)` | The `index`-th entry's key or value. `ArgumentOutOfRangeException` outside `[0, Count)`. |
| `int CountLessThan(TKey key)` | How many keys are strictly below `key`, which is also the position of the first entry at or above it. |
| `bool TryGetFloor(TKey key, out KeyValuePair<TKey, TValue> entry)` | The entry with the largest key `<= key`. Returns `false` with `entry = default` when every key is larger. |
| `bool TryGetPredecessor(TKey key, out KeyValuePair<TKey, TValue> entry)` | The entry with the largest key `< key`. |
| `bool TryGetLowerBound(TKey key, out KeyValuePair<TKey, TValue> entry)` | The entry with the smallest key `>= key`. |
| `bool TryGetUpperBound(TKey key, out KeyValuePair<TKey, TValue> entry)` | The entry with the smallest key `> key`. Returns `false` for `key == TKey.MaxValue`. |
| `Range GetIndexRange(TKey fromInclusive, TKey toExclusive)` | The positions of the entries in `[fromInclusive, toExclusive)`, for slicing `Keys.AsSpan()` and `Values`. Two searches, no copy. `ArgumentException` when `toExclusive < fromInclusive`. A range ending at `TKey.MaxValue` inclusive is `CountLessThan(from)..`. |
| `Enumerator GetEnumerator()` | Entries in ascending key order, allocation-free. After the last entry, `MoveNext` keeps returning `false` and `Current` is `default`. |

The type holds no mutable state after construction, so instances are safe to share across
threads, as long as the values themselves are.

### Usage example

```csharp
using Celerity.Collections;

// Range partitioning: each entry is the first key a shard owns.
var shards = new FrozenSortedMap<long, string>(new Dictionary<long, string>
{
    [long.MinValue] = "shard-a",
    [1_000_000] = "shard-b",
    [5_000_000] = "shard-c",
});

shards.TryGetFloor(4_999_999, out var owner);
Console.WriteLine(owner.Value);   // shard-b

// Prices by effective date (days since epoch): the price in force on a given day.
var prices = new FrozenSortedMap<int, decimal>(LoadPriceChanges());
if (prices.TryGetFloor(today, out var inForce))
    Console.WriteLine($"price {inForce.Value} since day {inForce.Key}");

// Every price change in [from, to), as two spans over the map's storage.
Range r = prices.GetIndexRange(from, to);
ReadOnlySpan<int> days = prices.Keys.AsSpan()[r];
ReadOnlySpan<decimal> values = prices.Values[r];
Console.WriteLine($"{days.Length} changes in the window");
```
