# Troubleshooting

Symptoms you might hit when adopting Celerity, and what causes them. Each entry lists the message or behaviour, the cause, and the fix. For conceptual "why does it work this way" questions, see the [FAQ](faq.md).

## Compile-time errors

### `The type 'X' must be ... 'IHashProvider<T>' ... and 'struct'`

```
error CS0315: The type 'MyHasher' cannot be used as type parameter 'THasher'.
error CS0452: The type 'MyHasher' must be a non-nullable value type ...
```

**Cause:** Your hasher is a `class`, or doesn't implement `IHashProvider<T>` for the right `T`.

**Fix:** Hashers must be **structs** — the `where THasher : struct, IHashProvider<TKey>` constraint is what lets the JIT devirtualize and inline `Hash()`. Make it a `struct` and implement `IHashProvider<TKey>` for the dictionary's exact key type:

```csharp
struct MyHasher : IHashProvider<string>          // struct, not class
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Hash(string key) => /* ... */;
}
```

### `Using the generic type 'CelerityDictionary<,,>' requires 3 type arguments`

**Cause:** `CelerityDictionary` always needs a hasher type argument — there's no two-argument form.

**Fix:** Supply a struct hasher, e.g. `new CelerityDictionary<Guid, string, GuidHasher>()`. If you don't have a purpose-built hasher for the key type, use `DefaultHasher<TKey>`. For `int` / `long` keys, prefer the `IntDictionary<TValue>` / `LongDictionary<TValue>` convenience types, which pick the hasher for you.

### `InvalidOperationException` from `ExceptWith` over a filtered view of the same set

**Cause:** `s.ExceptWith(s.Where(...))` removes from `s` while the lazy `Where` view is still enumerating it, and every mutable Celerity set's enumerator fails fast on modification. `HashSet<T>` completes the same call.

**Fix:** Materialize the view first: `s.ExceptWith(s.Where(...).ToList())`.

### Nullable warnings: `Converting null literal or possible null value` after `TryGetValue`

**Cause:** A key can exist with a stored `null`. For example, the `IDictionary<int, string?>` view of `IntDictionary<string>` allows a caller to store one.

**Fix:** If you only need non-null results, check both conditions. To handle a stored null separately from a missing key, use the [three-way lookup example](migration.md#1-missing-keys-and-stored-nulls).

```csharp
if (dict.TryGetValue(key, out string? value) && value is not null)
    Use(value);
```

## Runtime exceptions

### `KeyNotFoundException` from the indexer getter

```csharp
var v = dict[missingKey];   // throws KeyNotFoundException
```

**Cause:** The indexer **getter** throws on a missing key, matching BCL `Dictionary<,>`.

**Fix:** Use `TryGetValue` when the key may be absent. If `Use` requires a non-null string, also check the value.

```csharp
if (dict.TryGetValue(key, out string? v) && v is not null)
    Use(v);
```

Note `CelerityMultiMap`'s indexer is the exception — it returns an **empty group** for an absent key and never throws.

### `ArgumentException: An item with the same key has already been added`

**Cause:** `Add(key, value)` throws on a duplicate key, as does the `IEnumerable<KeyValuePair<,>>` constructor when the source contains duplicate keys (including duplicate `default(TKey)` / zero-key entries). This is intentional BCL parity.

**Fix:** Use `TryAdd` (returns `false` instead of throwing) or the indexer set (overwrites) when duplicates are expected:

```csharp
dict.TryAdd(key, value);   // false if present, no overwrite
dict[key] = value;         // insert or overwrite
```

When building from a source that may contain duplicates, de-duplicate first (e.g. `source.GroupBy(...).Select(g => g.Last())`).

### `InvalidOperationException` during `foreach`

```
Collection was modified; enumeration operation may not execute.
```

**Cause:** You mutated the dictionary/set (add, remove, `Clear`, indexer-insert of a new key) while enumerating it. The struct enumerator detects this on the next `MoveNext` / `Reset`, matching BCL semantics. `IsSubsetOf`, `IsProperSubsetOf` and `SetEquals` enumerate the set they are called on, so they can throw this too, if an element's `Equals` or `GetHashCode` changes the set: see the next entry.

**Fix:** Don't mutate during enumeration. Snapshot the keys to remove, then mutate after the loop:

```csharp
var toRemove = new List<int>();
foreach (var kvp in dict)
    if (ShouldDrop(kvp)) toRemove.Add(kvp.Key);
foreach (var k in toRemove) dict.Remove(k);
```

### `InvalidOperationException: The collection was modified by its own hasher, or by the Equals of a key or value`

**Cause:** The hasher, or the `Equals` of a key or value, added, removed, cleared or resized the very table that was calling it, or moved an entry in it.

**Fix:** Keep `Equals` and the hasher free of side effects on the table. If a comparison has to update it, do that after the call returns. See [Callbacks must not change the table](api/collections.md#callbacks-must-not-change-the-table) for what each call does.

### `ArgumentOutOfRangeException` from a constructor

**Cause:** `capacity < 0`, or a `loadFactor` outside the open interval `(0, 1)` — `NaN` included. The valid load-factor range is strictly `0 < loadFactor < 1`.

**Fix:** Pass a non-negative capacity and a load factor inside `(0, 1)`, e.g. `0.6f`–`0.85f`. See the [performance guide](performance.md#4-tune-the-load-factor).

### `ArgumentNullException` from the enumerable constructor

**Cause:** The `IEnumerable<KeyValuePair<TKey, TValue>>` constructor was passed `null`.

**Fix:** Pass a non-null source. An empty (but non-null) sequence is fine.

## Behavioural surprises

### Key `0`, `null`, or `Guid.Empty` "doesn't work" / seems to collide

**Cause:** *It does work* — this is a frequently-suspected non-bug. `default(TKey)` (zero for `int`/`long`, `null` for reference types, `Guid.Empty` for `Guid`) would normally collide with the empty-slot sentinel used during probing.

**Fix:** Nothing to fix. The open-addressed tables store the default/zero key **out-of-band** in a dedicated slot (the chained `LinkedDictionary`, `LinkedSet` and `BiDictionary` keep it in the table without hashing it), so `dict[0]`, `dict[null]`, and `dict[Guid.Empty]` round-trip correctly and are surfaced through enumeration and every interface member. If you see corruption around the zero key, it's a bug worth [filing](https://github.com/marius-bughiu/Celerity/issues) — the older corruption bugs in this area are fixed and regression-tested.

### Enumeration order differs from `Dictionary<,>` / changed after an upgrade

**Cause:** The hash collections' iteration order reflects the probe layout and is **unspecified**. It can differ from the BCL and may change between versions or after a resize.

**Fix:** Never rely on a hash collection's iteration order. Sort explicitly when you need a stable order: `foreach (var kvp in dict.OrderBy(k => k.Key))`. If the order you need is insertion order, use `LinkedDictionary` / `LinkedSet`, which guarantee it even through removals.

### `FrozenCelerityDictionary.IsPerfectlyHashed` is `false`

**Cause:** Usually the key set is too large for a perfect placement: from about 110 keys up one seeded hash places them without a collision only some of the time, depending on where the count falls between powers of two, and past 333 keys the build does not try. Less often, the chosen hasher gave two keys the same raw hash code. Either way the build used a linear-probing table at most half full, so lookups are still **correct** and a hit inspects at most about 1.5 slots instead of one.

**Fix:** Nothing is broken. For a small key set, a stronger/wider hasher via `FrozenCelerityDictionary<TValue, THasher>` can restore the single-probe layout — e.g. `StringFnV1AFullHasher` for keys with non-ASCII characters (the default `StringFnV1AHasher` folds only the low byte). For a large set no hasher will. See the [performance guide](performance.md#6-build-once-read-many--freeze-it).

### Lookups feel slow / no speedup vs `Dictionary<,>`

**Likely causes and fixes:**

- **Enumerating or querying through the boxed interface or LINQ.** Keep hot loops on the concrete struct type — see [performance §2](performance.md#2-use-the-struct-fast-paths-not-the-boxed-interface).
- **Table repeatedly resizing.** For `IntDictionary`, the constructor's `capacity` counts slots. The load factor limits how many entries fit before growth. Call `EnsureCapacity(n)` before inserting `n` distinct keys. See the [ID counting example](performance.md#3-pre-size-the-table-capacity).
- **Hasher clustering your keys.** Measure with `HashQualityEvaluator` and escalate if the distribution score is poor — [performance §5](performance.md#5-choose-the-hasher-deliberately). An identity or `WangNaive` hasher can slow down a `SwissDictionary` or `SwissSet` even with a perfect score: these two [need a hasher that mixes](api/hashing.md#end-to-end-probe-analysis).
- **Wrong type for the key.** Use `IntDictionary` / `LongDictionary` for integer keys instead of a generic `CelerityDictionary`.
- **Benchmarking in Debug, or trusting noisy CI numbers.** Measure locally in Release — [performance §7](performance.md#7-benchmark-on-your-own-machine).

### AOT / trim warnings in my app

**Cause:** Celerity itself is `<IsAotCompatible>true</IsAotCompatible>` and emits **no** trim/AOT warnings — warnings almost always originate elsewhere in your app or another dependency.

**Fix:** Confirm the warning's source assembly. If it genuinely points at Celerity, that's a bug to [file](https://github.com/marius-bughiu/Celerity/issues). See [`docs/aot.md`](aot.md).

## Still stuck?

- Check the [FAQ](faq.md) for the "why" behind a behaviour.
- Re-read the relevant [API reference](api/collections.md) for exact method semantics and thrown exceptions.
- Search or open an issue on the [tracker](https://github.com/marius-bughiu/Celerity/issues) — include the collection type, hasher, a minimal repro, and your runtime/OS.
